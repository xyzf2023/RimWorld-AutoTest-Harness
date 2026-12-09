using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;
using static RimWorldAutoTestHarness.Controller.TestPlans.CorpseEvidence;
using Rect = (int X, int Z, int Width, int Height);

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class CorpseTestPlanSteps
{
    private static readonly string[] RectFields = { "x", "z", "width", "height" };

    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(
            new PlanStepSpec("ReadCorpses", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead)
                .Required("mapId", PlanAttrType.LiteralOrRef)
                .Optional("x", PlanAttrType.IntOrRef).Optional("z", PlanAttrType.IntOrRef)
                .Optional("width", PlanAttrType.IntOrRef).Optional("height", PlanAttrType.IntOrRef)
                .WithValidation((validation, step) =>
                {
                    int count = RectFields.Count(step.Attributes.ContainsKey);
                    if (count != 0 && count != RectFields.Length)
                        validation.Error("<ReadCorpses> 需要同时提供 x、z、width 和 height。");
                }), Read);
        registry.RegisterExecutable(
            new PlanStepSpec("AssertCorpseDelta", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                .WithMutation(StepMutationMetadata.PureRead)
                .Required("before", PlanAttrType.ValueOrRef).Required("after", PlanAttrType.ValueOrRef)
                .Required("addedCount", PlanAttrType.IntOrRef)
                .Optional("kind", PlanAttrType.LiteralOrRef)
                .Optional("dead", PlanAttrType.BoolOrRef).Optional("forbiddenToPlayer", PlanAttrType.BoolOrRef)
                .Optional("retainedCorpseId", PlanAttrType.LiteralOrRef).Optional("retainedInnerPawnId", PlanAttrType.LiteralOrRef)
                .Optional("addedCorpseId", PlanAttrType.LiteralOrRef).Optional("addedInnerPawnId", PlanAttrType.LiteralOrRef)
                .WithValidation((validation, step) =>
                {
                    if (step.Attributes.ContainsKey("retainedInnerPawnId") && !step.Attributes.ContainsKey("retainedCorpseId"))
                        validation.Error("<AssertCorpseDelta retainedInnerPawnId> 需要同时提供 retainedCorpseId。");
                }), AssertDelta);
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var args = new JsonObject();
        string mapId = TextAttribute(ctx, step, "mapId");
        args.Add("mapId", mapId);
        Rect? requested = null;
        if (step.Attributes.ContainsKey("x"))
        {
            int Number(string name) => ctx.ResolveInt(step.Attributes[name], "<ReadCorpses " + name + ">");
            Rect rect = (Number("x"), Number("z"), Number("width"), Number("height"));
            if (!ValidRect(rect)) throw InvalidInput("<ReadCorpses> 需要非负坐标和有效矩形尺寸。");
            requested = rect;
            args.Add("x", rect.X);
            args.Add("z", rect.Z);
            args.Add("width", rect.Width);
            args.Add("height", rect.Height);
        }

        var sample = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_corpses", args, ct);
        if (!SceneObservationTestPlanSteps.MatchesMap(mapId, sample) || ReadRect(sample) != requested)
            throw InvalidReceipt(sample, "回执的地图或范围与请求不同。");
        ReadRows(sample, requested);
        return sample;
    }

    private static Task<object> AssertDelta(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var before = ctx.ResolveValue(step.Attributes["before"]) as JsonObject;
        var after = ctx.ResolveValue(step.Attributes["after"]) as JsonObject;
        var domain = ctx.SnapshotDomain.Verify(before, after);
        if (GetString(domain, "sampleKind") != "ReadCorpses")
            throw SnapshotComparisonDomain.Insufficient("sample", "需要两次 ReadCorpses 的完整采样。");
        Rect? rect = ReadRect(before);

        int expectedCount = ctx.ResolveInt(step.Attributes["addedCount"], "<AssertCorpseDelta addedCount>");
        string kind = TextAttribute(ctx, step, "kind");
        string retainedCorpseId = TextAttribute(ctx, step, "retainedCorpseId");
        string retainedPawnId = TextAttribute(ctx, step, "retainedInnerPawnId");
        string addedCorpseId = TextAttribute(ctx, step, "addedCorpseId");
        string addedPawnId = TextAttribute(ctx, step, "addedInnerPawnId");
        bool? Flag(string name) => step.Attributes.TryGetValue(name, out string raw)
            ? ctx.ResolveBool(raw, "<AssertCorpseDelta " + name + ">") : (bool?)null;
        bool? dead = Flag("dead"), forbidden = Flag("forbiddenToPlayer");
        if (expectedCount < 0 || (expectedCount == 0 && (kind != null || dead.HasValue || forbidden.HasValue)) ||
            (expectedCount != 1 && (addedCorpseId != null || addedPawnId != null)))
            throw InvalidInput("<AssertCorpseDelta> 需要非负新增数量。属性期望需要有新增，新增 ID 期望需要恰好一个新增。");

        var first = ReadRows(before, rect);
        var last = ReadRows(after, rect);
        // 先检查共同 ID 的身份，然后按全部尸体的 ID 求差，避免机型筛选隐藏多出的尸体。
        foreach (var pair in first)
        {
            if (last.TryGetValue(pair.Key, out var row) &&
                (GetString(pair.Value, "innerPawnId") != GetString(row, "innerPawnId") ||
                 GetString(pair.Value, "kind") != GetString(row, "kind")))
                throw SnapshotComparisonDomain.Mismatch("corpseId", "共同尸体 ID 的 Pawn 身份或机型变化：" + pair.Key);
        }
        JsonArray added = Difference(last, first);
        JsonArray removed = Difference(first, last);
        var single = added.Count == 1 ? added[0] as JsonObject : null;
        var result = new JsonObject();
        result.Add("domain", domain);
        result.Add("addedCount", added.Count);
        result.Add("removedCount", removed.Count);
        result.Add("added", added);
        result.Add("removed", removed);
        result.Add("singleAdded", (JsonValue)single ?? JsonValue.Null);

        TestPlanException Failed(string reason) => new(TestPlanErrorKind.AssertionFailed, "AssertCorpseDelta: " + reason, result);
        if (added.Count != expectedCount)
            throw Failed($"预期新增 {expectedCount} 具尸体，实际新增 {added.Count} 具。");
        var knownPawns = new HashSet<string>(first.Values.Select(row => GetString(row, "innerPawnId")), StringComparer.Ordinal);
        for (int i = 0; i < added.Count; ++i)
        {
            var row = (JsonObject)added[i];
            if (knownPawns.Contains(GetString(row, "innerPawnId")))
                throw Failed("新增尸体复用了基线中的 Pawn 身份：" + GetString(row, "corpseId"));
            if ((kind != null && GetString(row, "kind") != kind) || (dead.HasValue && GetBool(row, "dead") != dead) ||
                (forbidden.HasValue && GetBool(row, "forbiddenToPlayer") != forbidden))
                throw Failed("新增尸体的机型、死亡状态或对玩家禁用状态与期望不同：" + GetString(row, "corpseId"));
        }
        if ((addedCorpseId != null && GetString(single, "corpseId") != addedCorpseId) ||
            (addedPawnId != null && GetString(single, "innerPawnId") != addedPawnId))
            throw Failed("新增尸体或内部 Pawn 的稳定 ID 与期望不同。");
        if (retainedCorpseId != null)
        {
            if (!first.TryGetValue(retainedCorpseId, out var old) || !last.TryGetValue(retainedCorpseId, out var retained) ||
                (retainedPawnId != null && GetString(old, "innerPawnId") != retainedPawnId) ||
                GetBool(old, "dead") != GetBool(retained, "dead") ||
                GetBool(old, "forbiddenToPlayer") != GetBool(retained, "forbiddenToPlayer") ||
                GetInt(old, "x") != GetInt(retained, "x") || GetInt(old, "z") != GetInt(retained, "z"))
                throw Failed("指定旧尸体未在两次采样中保留预期的身份、状态和位置：" + retainedCorpseId);
            result.Add("retained", retained);
        }
        result.Add("passed", true);
        return Task.FromResult<object>(result);
    }

    private static JsonArray Difference(Dictionary<string, JsonObject> source, Dictionary<string, JsonObject> reference)
    {
        var difference = new JsonArray();
        foreach (var pair in source.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            if (!reference.ContainsKey(pair.Key)) difference.Add(pair.Value);
        return difference;
    }

    private static string TextAttribute(TestPlanContext ctx, TestStepModel step, string name)
    {
        if (!step.Attributes.TryGetValue(name, out string raw)) return null;
        string value = raw.StartsWith("$", StringComparison.Ordinal) ? ctx.ResolveValue(raw) as string : raw;
        return ExactText(value) ? value : throw InvalidInput("<" + step.ElementName + " " + name + "> 需要非空文本。");
    }

    private static TestPlanException InvalidInput(string detail) => new(TestPlanErrorKind.StepError, detail);
}
