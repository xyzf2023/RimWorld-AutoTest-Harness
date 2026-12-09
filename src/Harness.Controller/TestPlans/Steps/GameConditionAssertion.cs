using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class GameConditionAssertion
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(new PlanStepSpec("AssertGameCondition", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
            .Required("sample", PlanAttrType.ValueOrRef).Required("expectedCount", PlanAttrType.IntOrRef)
            .Optional("conditionId", PlanAttrType.String).Optional("instanceFrom", PlanAttrType.ValueOrRef)
            .Optional("load", PlanAttrType.ValueOrRef).Optional("source", PlanAttrType.LiteralOrRef)
            .Optional("permanent", PlanAttrType.BoolOrRef).Optional("appliesToMap", PlanAttrType.BoolOrRef)
            .WithValidation(Validate).WithMutation(StepMutationMetadata.PureRead), Assert);
    }

    private static void Validate(TestPlanStepValidationContext validation, TestStepModel step)
    {
        var attrs = step.Attributes;
        foreach (string key in new[] { "sample", "instanceFrom", "load" })
            if (attrs.TryGetValue(key, out var value) && !value.StartsWith("$", StringComparison.Ordinal))
                validation.Error("<AssertGameCondition " + key + "> 需要完整的步骤结果引用。");
        if (attrs.TryGetValue("source", out var source) && !source.StartsWith("$", StringComparison.Ordinal) &&
            source != "map" && source != "world")
            validation.Error("<AssertGameCondition source> 需要 map 或 world。");
        if (attrs.TryGetValue("conditionId", out var id) && !ValidLiteralId(id))
            validation.Error("<AssertGameCondition conditionId> 需要原版实例标识的字面量。");
        if (attrs.ContainsKey("conditionId") && attrs.ContainsKey("instanceFrom"))
            validation.Error("<AssertGameCondition> 不能同时使用 conditionId 与 instanceFrom。");
        if (attrs.ContainsKey("load") && !attrs.ContainsKey("instanceFrom"))
            validation.Error("<AssertGameCondition load> 需要 instanceFrom。");
        if (attrs.TryGetValue("expectedCount", out var raw) && TestPlanValidator.TryParseInt(raw, out long count) &&
            (count < 0 || count > 1024))
            validation.Error("<AssertGameCondition expectedCount> 需要 0..1024。");
    }

    private static bool ValidLiteralId(string id) =>
        GameConditionEvidence.ValidConditionId(id) && !id.StartsWith("$", StringComparison.Ordinal);

    private static Task<object> Assert(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var attrs = step.Attributes;
        var sample = ctx.ResolveValue(attrs["sample"]) as JsonObject;
        ctx.SnapshotDomain.RequireGameConditions(sample);
        if (GetBool(sample, "complete") != true || !sample.TryGet("entries", out var rawEntries) ||
            !(rawEntries is JsonArray entries))
            throw SnapshotComparisonDomain.Insufficient("complete", "精确数量需要两级管理器的完整匹配清单。");

        attrs.TryGetValue("conditionId", out var id);
        attrs.TryGetValue("instanceFrom", out var from);
        attrs.TryGetValue("load", out var rawLoad);
        if ((id != null && (!ValidLiteralId(id) || from != null)) || (rawLoad != null && from == null))
            throw new TestPlanException(TestPlanErrorKind.StepError, "实例标识需要字面量，与 instanceFrom 互斥。load 仅用于 instanceFrom。");
        JsonObject priorEntry = null;
        if (from != null)
        {
            JsonObject load = null;
            if (rawLoad != null)
                load = ctx.ResolveValue(rawLoad) as JsonObject ??
                    throw SnapshotComparisonDomain.Insufficient("load", "需要完整的 LoadScenario 结果");
            priorEntry = ctx.SnapshotDomain.ResolveGameConditionMatch(ctx.ResolveValue(from) as JsonObject, sample, load);
            id = GetString(priorEntry, "conditionId");
        }
        string source = attrs.TryGetValue("source", out var rawSource) ? ctx.ResolveValue(rawSource) as string : null;
        if (rawSource != null && source != "map" && source != "world")
            throw new TestPlanException(TestPlanErrorKind.StepError, "source 需要 map 或 world。");
        int expected = ctx.ResolveInt(attrs["expectedCount"], "expectedCount");
        if (expected < 0 || expected > 1024)
            throw new TestPlanException(TestPlanErrorKind.StepError, "expectedCount 需要 0..1024。");
        bool? Flag(string key) => attrs.TryGetValue(key, out var raw) ? ctx.ResolveBool(raw, key) : (bool?)null;
        bool? permanent = Flag("permanent"), applies = Flag("appliesToMap");

        int count = 0;
        JsonObject match = null;
        for (int i = 0; i < entries.Count; i++)
        {
            var row = (JsonObject)entries[i];
            if (id != null && id != GetString(row, "conditionId")) continue;
            if (priorEntry != null && GetString(row, "defName") != GetString(priorEntry, "defName"))
                throw SnapshotComparisonDomain.Insufficient("instanceFrom", "同号实例在两个样本中的 Def 不同。");
            if ((source != null && source != GetString(row, "source")) ||
                (permanent.HasValue && permanent != GetBool(row, "permanent")))
                continue;
            if (applies.HasValue)
            {
                // 只有其余条件均匹配的登记项才可能让作用范围计数无法确定。
                bool? observed = GetBool(row, "appliesToMap");
                if (!observed.HasValue)
                    throw SnapshotComparisonDomain.Insufficient("appliesToMap",
                        "无法判断实例 " + GetString(row, "conditionId") + " 是否适用于目标地图。");
                if (applies != observed) continue;
            }
            count++;
            match = row;
        }
        if (count != expected)
            throw new TestPlanException(TestPlanErrorKind.AssertionFailed,
                $"预期 {expected} 条匹配的游戏条件登记，实际 {count} 条。");
        var result = new JsonObject();
        result.Add("passed", true);
        result.Add("count", count);
        result.Add("entry", count == 1 ? (JsonValue)match : JsonValue.Null);
        if (count == 1) ctx.SnapshotDomain.RecordGameConditionMatch(result, sample);
        return Task.FromResult<object>(result);
    }
}
