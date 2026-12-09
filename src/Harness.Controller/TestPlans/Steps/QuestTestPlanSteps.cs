using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class QuestTestPlanSteps
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(
            new PlanStepSpec("SnapshotQuests", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .WithSingleGameRequest()
                .Optional("questId", PlanAttrType.IntOrRef).Optional("rootDef", PlanAttrType.LiteralOrRef)
                .Optional("limit", PlanAttrType.IntOrRef).WithMutation(StepMutationMetadata.PureRead), Read);
        registry.RegisterExecutable(
            new PlanStepSpec("AssertQuests", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                .Required("actual", PlanAttrType.ValueOrRef).Required("expected", PlanAttrType.ValueOrRef)
                .WithMutation(StepMutationMetadata.PureRead), AssertSet);
        registry.RegisterExecutable(
            new PlanStepSpec("AssertQuestDelta", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                .Required("before", PlanAttrType.ValueOrRef).Required("after", PlanAttrType.ValueOrRef)
                .Required("addedCount", PlanAttrType.IntOrRef).Required("removedCount", PlanAttrType.IntOrRef)
                .Required("changedCount", PlanAttrType.IntOrRef).WithMutation(StepMutationMetadata.PureRead), AssertDelta);
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var args = new JsonObject();
        var attributes = step.Attributes;
        int? questId = null;
        string rootDef = null;
        if (attributes.TryGetValue("questId", out var rawId))
        {
            questId = ctx.ResolveInt(rawId, "questId");
            if (questId < 0) throw new TestPlanException(TestPlanErrorKind.StepError, "questId must be nonnegative.");
            args.Add("questId", questId.Value);
        }
        if (attributes.TryGetValue("rootDef", out var rawDef))
        {
            rootDef = rawDef.StartsWith("$", StringComparison.Ordinal) ? ctx.ResolveValue(rawDef) as string : rawDef;
            if (string.IsNullOrWhiteSpace(rootDef)) throw new TestPlanException(TestPlanErrorKind.StepError, "Expected a Quest rootDef.");
            args.Add("rootDef", rootDef);
        }
        int limit = attributes.TryGetValue("limit", out var rawLimit) ? ctx.ResolveInt(rawLimit, "limit") : QuestEvidence.DefaultLimit;
        if (limit < 1 || limit > QuestEvidence.MaxLimit) throw new TestPlanException(TestPlanErrorKind.StepError, "Invalid Quest snapshot limit.");
        args.Add("limit", limit);
        var result = await PlanNativeTool.CallAsync(runtime, "rimautotest/snapshot_quests", args, ct);
        try
        {
            var sample = new QuestEvidence(result);
            if (sample.QuestId != questId || sample.RootDef != rootDef || sample.Limit != limit)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "SnapshotQuests returned a different filter or limit.", result);
        }
        catch (TestPlanException ex)
        {
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, ex.Message, result);
        }
        return result;
    }

    private static Task<object> AssertSet(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var actual = new QuestEvidence(ctx.ResolveValue(step.Attributes["actual"]) as JsonObject);
        string raw = step.Attributes["expected"];
        JsonArray expected;
        if (raw.StartsWith("$", StringComparison.Ordinal))
        {
            expected = ctx.ResolveValue(raw) as JsonArray;
        }
        else
        {
            try { expected = JsonValue.Parse(raw, 4) as JsonArray; }
            catch (FormatException ex) { throw new TestPlanException(TestPlanErrorKind.StepError, ex.Message); }
            if (expected == null || expected.Count > QuestEvidence.MaxLimit)
                throw new TestPlanException(TestPlanErrorKind.StepError, "Expected a bounded Quest array.");
            // 仅解析计划作者在期望行中填写的引用，便于跟踪运行时分配的 ID。
            for (int i = 0; i < expected.Count; i++)
            {
                if (!(expected[i] is JsonObject row)) continue;
                foreach (var field in row.Members.ToArray())
                {
                    if (!field.Value.IsString || !field.Value.AsString().StartsWith("$", StringComparison.Ordinal)) continue;
                    row.Remove(field.Key);
                    row.Add(field.Key, JsonValue.FromObject(ctx.ResolveValue(field.Value.AsString())));
                }
            }
        }
        return Task.FromResult<object>(actual.AssertSet(expected));
    }

    private static Task<object> AssertDelta(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var first = ctx.ResolveValue(step.Attributes["before"]) as JsonObject;
        var last = ctx.ResolveValue(step.Attributes["after"]) as JsonObject;
        var before = new QuestEvidence(first);
        var after = new QuestEvidence(last);
        var result = before.Delta(after);
        foreach (string field in new[] { "addedCount", "removedCount", "changedCount" })
        {
            int expected = ctx.ResolveInt(step.Attributes[field], field);
            if (SemanticJson.GetInt(result, field) != expected)
                throw new TestPlanException(TestPlanErrorKind.AssertionFailed,
                    "Quest " + field + " expected " + expected + ", observed " + SemanticJson.GetInt(result, field) + ".");
        }
        result.Add("passed", true);
        ctx.SnapshotDomain.RecordQuestDelta(first, last, result);
        return Task.FromResult<object>(result);
    }
}
