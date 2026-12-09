using System;
using System.Collections.Generic;
using System.Globalization;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal static class GameConditionEvidence
{
    internal static void Verify(JsonObject sample, string mapId, string defName, int limit)
    {
        void Require(bool valid, string reason)
        {
            if (!valid) throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                "ReadGameConditions: " + reason, sample);
        }

        int? tick = GetInt(sample, "gameTick");
        Require(sample != null && sample.FirstDuplicateName() == null && GetBool(sample, "success") == true &&
            GetBool(sample, "readOnly") == true && Guid.TryParseExact(GetString(sample, "gameId"), "N", out var game) &&
            game != Guid.Empty && tick >= 0 && !string.IsNullOrWhiteSpace(GetString(sample, "worldId")),
            "缺少有效的游戏、世界或采样时钟。");
        Require(GetString(sample, "mapId") == mapId && (defName == null ? IsNull(sample, "defName") :
            GetString(sample, "defName") == defName) && GetInt(sample, "limit") == limit,
            "响应选择器与请求不一致。");

        var entries = sample.TryGet("entries", out var rawEntries) ? rawEntries as JsonArray : null;
        int? total = GetInt(sample, "totalCount");
        Require(entries != null && total >= 0 && entries.Count == Math.Min(limit, total.Value) &&
            GetBool(sample, "complete") == (total <= limit) && GetBool(sample, "truncated") == (total > limit),
            "缺少登记明细，或明细与总数、截断标记不一致。");
        var ids = new HashSet<int>();
        for (int i = 0; i < entries.Count; i++)
        {
            var row = entries[i] as JsonObject;
            Require(row != null && row.FirstDuplicateName() == null, "登记条目缺失或含重复字段。");
            string id = GetString(row, "conditionId"), name = GetString(row, "defName");
            Require(TryConditionId(id, out int number) && ids.Add(number) && !string.IsNullOrWhiteSpace(name) &&
                (defName == null || name == defName), "登记条目的实例身份重复、缺失或 Def 不匹配。");
            string source = GetString(row, "source");
            Require((source == "map" && GetString(row, "sourceMapId") == mapId) ||
                (source == "world" && IsNull(row, "sourceMapId")), "登记来源与地图不一致。");
            Require(GetBool(row, "appliesToMap").HasValue || IsNull(row, "appliesToMap"), "缺少作用地图判定。");
            Require(GetInt(row, "questId") >= 0 || IsNull(row, "questId"), "任务引用无效。");
            bool? permanent = GetBool(row, "permanent");
            int? start = GetInt(row, "startTick"), duration = GetInt(row, "durationTicks");
            Require(start.HasValue && permanent.HasValue, "缺少开始时刻或永久标记。");
            Require(permanent.Value
                ? IsNull(row, "durationTicks") && IsNull(row, "remainingTicks")
                : duration.HasValue && GetInt(row, "remainingTicks") == unchecked(duration.Value - (tick.Value - start.Value)),
                "期限与永久标记或采样时钟不一致。");
        }
    }

    private static bool IsNull(JsonObject row, string key) => row.TryGet(key, out var value) && value.IsNull;

    internal static bool ValidConditionId(string id) => TryConditionId(id, out _);

    private static bool TryConditionId(string id, out int number)
    {
        number = 0;
        if (string.IsNullOrWhiteSpace(id) || id.Trim() != id) return false;
        int separator = id.LastIndexOf('_');
        if (separator < 1) return false;
        string suffix = id.Substring(separator + 1);
        return int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
            suffix == number.ToString(CultureInfo.InvariantCulture);
    }
}
