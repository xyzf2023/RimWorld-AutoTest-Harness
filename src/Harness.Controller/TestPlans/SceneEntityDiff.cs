using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using Scope = (string Map, string Category, string Faction, string EntityId, int? X, int? Z, int? Radius);

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal static class SceneEntityDiff
{
    internal static JsonObject Compare(SnapshotComparisonDomain domain, JsonObject before, JsonObject after,
        string defName = null, string category = null, bool requireSingleAdded = false)
    {
        var verified = domain.Verify(before, after, "strictSameGame");
        if (SemanticJson.GetString(verified, "verdict") != "verified" ||
            SemanticJson.GetString(verified, "sampleKind") != "SnapshotScene")
            throw Invalid("domain", "差分需要经同局校验的两次场景采样");

        Scope scope = ReadScope(before);
        if (scope != ReadScope(after))
            throw Invalid("scope", "地图、范围或筛选条件不一致");
        string filterCategory = MapCategory(category?.Trim().ToLowerInvariant() ?? "all");
        if (scope.Category != "all" && filterCategory != "all" && scope.Category != filterCategory)
            throw Invalid("category", "差分请求的类别不在采样范围内");
        if (defName != null && string.IsNullOrWhiteSpace(defName))
            throw Invalid("defName", "筛选 Def 名必须非空");

        var first = ReadRows(before, scope);
        var last = ReadRows(after, scope);
        // 先校验所有共同 ID，再按业务筛选。否则同号换 Def 会被误报为新增或移除。
        foreach (var pair in first)
        {
            if (!last.TryGetValue(pair.Key, out var current)) continue;
            if (Identity(pair.Value) != Identity(current))
                throw Invalid("entityId", "同一 ID 的 Def、类别或运行时类型冲突：" + pair.Key);
        }
        bool Matches(JsonObject row) =>
            (defName == null || defName == SemanticJson.GetString(row, "defName")) &&
            (filterCategory == "all" || filterCategory == SemanticJson.GetString(row, "category"));
        var beforeIds = first.Keys.Where(id => Matches(first[id])).ToArray();
        var afterIds = last.Keys.Where(id => Matches(last[id])).ToArray();
        var added = afterIds.Where(id => !first.ContainsKey(id)).ToArray();
        var removed = beforeIds.Where(id => !last.ContainsKey(id)).ToArray();
        var retained = afterIds.Where(first.ContainsKey).ToArray();
        var result = new JsonObject();
        result.Add("domain", verified);
        result.Add("defName", defName);
        result.Add("category", filterCategory);
        result.Add("addedIds", JsonValue.FromObject(added));
        result.Add("removedIds", JsonValue.FromObject(removed));
        result.Add("retainedIds", JsonValue.FromObject(retained));
        result.Add("addedCount", added.Length);
        result.Add("removedCount", removed.Length);
        result.Add("retainedCount", retained.Length);
        result.Add("singleAdded", added.Length == 1 ? last[added[0]] : JsonValue.Null);
        if (requireSingleAdded && added.Length != 1)
        {
            result.Add("verdict", "mismatch");
            throw new TestPlanException(TestPlanErrorKind.AssertionFailed,
                "DiffScene requires one added entity; found " + added.Length + ".", result);
        }
        result.Add("verdict", "verified");
        return result;
    }

    private static Scope ReadScope(JsonObject sample)
    {
        if (Text(sample, "scope") != "map") throw Invalid("scope", "只支持地图实体");
        string map = Text(sample, "mapId");
        if (!map.StartsWith("Map_", StringComparison.Ordinal) ||
            !int.TryParse(map.Substring(4), NumberStyles.None, CultureInfo.InvariantCulture, out int id) ||
            map != "Map_" + id.ToString(CultureInfo.InvariantCulture))
            throw Invalid("mapId", "缺少规范的地图标识");
        string category = MapCategory(Text(sample, "category"));
        string faction = NullableText(sample, "factionDefName")?.Trim();
        var x = NullableInt(sample, "centerX");
        var z = NullableInt(sample, "centerZ");
        var radius = NullableInt(sample, "radius");
        if (x.HasValue != radius.HasValue || z.HasValue != radius.HasValue || radius < 0)
            throw Invalid("radius", "区域必须同时提供中心坐标和非负半径");
        return (map, category, faction, NullableText(sample, "entityId"), x, z, radius);
    }

    private static SortedDictionary<string, JsonObject> ReadRows(JsonObject sample, Scope scope)
    {
        if (SemanticJson.GetBool(sample, "truncated") != false ||
            !sample.TryGet("entities", out var raw) || !(raw is JsonArray rows) || rows.Count > 4096 ||
            SemanticJson.GetInt(sample, "returnedCount") != rows.Count ||
            SemanticJson.GetInt(sample, "totalCount") != rows.Count)
            throw Invalid("entities", "需要完整实体数组，且总数、返回数与行数一致");
        var byId = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < rows.Count; ++i)
        {
            if (!(rows[i] is JsonObject row) || row.FirstDuplicateName() != null)
                throw Invalid("entities", "实体行缺失或包含同名字段");
            string entityId = Text(row, "entityId");
            var identity = Identity(row);
            string kind = Text(row, "entityKind");
            string rowCategory = identity.Category;
            if (rowCategory != "item" && rowCategory != "thing" && rowCategory != "building" && rowCategory != "pawn" ||
                kind != (rowCategory == "item" ? "thing" : rowCategory))
                throw Invalid("category", "实体类别与 entityKind 冲突：" + entityId);
            var faction = NullableText(row, "factionDefName");
            if (scope.Map != Text(row, "mapId") ||
                (scope.EntityId != null && scope.EntityId != entityId) ||
                (scope.Faction != null && scope.Faction != faction) ||
                (scope.Category != "all" && scope.Category != rowCategory) ||
                SemanticJson.GetBool(row, "spawned") != true || SemanticJson.GetBool(row, "destroyed") != false)
                throw Invalid("entities", "实体不属于声明的地图活体集合或筛选范围：" + entityId);
            int x = Integer(row, "x"), z = Integer(row, "z");
            if (x < 0 || z < 0 || (scope.Radius.HasValue &&
                (Math.Abs((long)x - scope.X.Value) > scope.Radius.Value ||
                 Math.Abs((long)z - scope.Z.Value) > scope.Radius.Value)))
                throw Invalid("entities", "实体坐标不在采样范围内：" + entityId);
            if (byId.ContainsKey(entityId)) throw Invalid("entityId", "采样内重复的实体 ID：" + entityId);
            byId.Add(entityId, row);
            counts.TryGetValue(identity.Def, out int count);
            counts[identity.Def] = count + 1;
        }
        var reported = SemanticJson.GetObject(sample, "countsByDef");
        if (reported == null || reported.Count != counts.Count || reported.FirstDuplicateName() != null ||
            reported.Members.Any(pair => !counts.TryGetValue(pair.Key, out int count) ||
                !(pair.Value is JsonNumber number) || !number.TryGetInt64(out long n) || n != count))
            throw Invalid("countsByDef", "各 Def 计数与实际实体行不一致");
        return byId;
    }

    private static (string Def, string Category, string Type) Identity(JsonObject row) =>
        (Text(row, "defName"), Text(row, "category"), Text(row, "type"));

    // SnapshotScene 的 thing 选择所有地图 Thing，与 map 范围的 all 等价。
    private static string MapCategory(string category) => category switch
    {
        "all" or "thing" => "all",
        "pawn" or "item" or "building" => category,
        _ => throw Invalid("category", "不支持的地图筛选类别：" + category)
    };

    private static string Text(JsonObject obj, string key)
    {
        string value = SemanticJson.GetString(obj, key);
        return !string.IsNullOrWhiteSpace(value) ? value : throw Invalid(key, "需要非空字符串");
    }

    private static string NullableText(JsonObject obj, string key) =>
        obj.TryGet(key, out var raw) && raw.IsNull ? null : Text(obj, key);

    private static int Integer(JsonObject obj, string key) =>
        SemanticJson.GetInt(obj, key) ?? throw Invalid(key, "需要完整的整数值");

    private static int? NullableInt(JsonObject obj, string key) =>
        obj.TryGet(key, out var raw) && raw.IsNull ? null : Integer(obj, key);

    private static TestPlanException Invalid(string field, string reason) => SnapshotComparisonDomain.Insufficient(field, reason);
}
