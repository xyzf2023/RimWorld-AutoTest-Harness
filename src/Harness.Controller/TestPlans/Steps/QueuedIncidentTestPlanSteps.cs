using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class QueuedIncidentTestPlanSteps
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(new PlanStepSpec("ReadQueuedIncidents", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("target", PlanAttrType.LiteralOrRef).Optional("incidentDef", PlanAttrType.LiteralOrRef)
            .Optional("limit", PlanAttrType.IntOrRef).WithValidation(ValidateRead)
            .WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Read);
        registry.RegisterExecutable(new PlanStepSpec("AssertQueuedIncidents", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
            .Required("actual", PlanAttrType.ValueOrRef).Required("expectedCount", PlanAttrType.IntOrRef)
            .Optional("fireTick", PlanAttrType.IntOrRef).Optional("retryDurationTicks", PlanAttrType.IntOrRef)
            .Optional("triedToFire", PlanAttrType.BoolOrRef).Optional("due", PlanAttrType.BoolOrRef)
            .WithValidation(ValidateAssertion).WithMutation(StepMutationMetadata.PureRead), Count);
        registry.RegisterExecutable(new PlanStepSpec("AssertQueuedIncidentsEqual", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
            .Required("before", PlanAttrType.ValueOrRef).Required("after", PlanAttrType.ValueOrRef)
            .Optional("mode", PlanAttrType.LiteralOrRef).Optional("load", PlanAttrType.ValueOrRef)
            .WithValidation(ValidateAssertion).WithMutation(StepMutationMetadata.PureRead), Compare);
        registry.RegisterExecutable(new PlanStepSpec("AssertQueuedIncidentOutcome", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
            .Required("before", PlanAttrType.ValueOrRef).Required("after", PlanAttrType.ValueOrRef)
            .Required("outcome", PlanAttrType.String).Required("expectedCount", PlanAttrType.IntOrRef)
            .Optional("instanceId", PlanAttrType.Int).Optional("instanceFrom", PlanAttrType.ValueOrRef)
            .Optional("wasRetry", PlanAttrType.BoolOrRef)
            .WithValidation(ValidateAssertion).WithMutation(StepMutationMetadata.PureRead), CountOutcomes);
    }

    private static bool ValidTarget(string value) => value == "world" ||
        (value != null && value.StartsWith("Map_", StringComparison.Ordinal) &&
         int.TryParse(value.Substring(4), NumberStyles.None, CultureInfo.InvariantCulture, out int id) &&
         value == "Map_" + id.ToString(CultureInfo.InvariantCulture));

    private static void ValidateRead(TestPlanStepValidationContext validation, TestStepModel step)
    {
        if (step.Attributes.TryGetValue("target", out var target) && !target.StartsWith("$", StringComparison.Ordinal) &&
            !ValidTarget(target)) validation.Error("队列目标需要 world 或规范的 Map_N 标识。");
        if (step.Attributes.TryGetValue("limit", out var raw) && TestPlanValidator.TryParseInt(raw, out long limit) &&
            (limit < 1 || limit > 1024)) validation.Error("队列读取上限应为 1..1024。");
    }

    private static void ValidateAssertion(TestPlanStepValidationContext validation, TestStepModel step)
    {
        foreach (var key in new[] { "actual", "before", "after", "load", "instanceFrom" })
            if (step.Attributes.TryGetValue(key, out var raw) && !raw.StartsWith("$", StringComparison.Ordinal))
                validation.Error("<" + step.ElementName + " " + key + "> 需要完整的步骤结果引用。");
        if (step.Attributes.TryGetValue("outcome", out var outcome) && !QueuedIncidentEvidence.ValidOutcome(outcome))
            validation.Error("未识别的队列执行结果：" + outcome);
        if (step.Attributes.TryGetValue("expectedCount", out var count) && TestPlanValidator.TryParseInt(count, out long n) && n < 0)
            validation.Error("预期条数不能为负数。");
        if (step.Attributes.TryGetValue("instanceId", out var id) && (!TestPlanValidator.TryParseInt(id, out long instance) || instance < 1))
            validation.Error("运行时队列实例标识需要正整数字面量。");
        if (step.Attributes.ContainsKey("instanceId") && step.Attributes.ContainsKey("instanceFrom"))
            validation.Error("instanceId 与 instanceFrom 不能同时使用。");
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var a = step.Attributes;
        string Selector(string raw) => raw.StartsWith("$", StringComparison.Ordinal) ? ctx.ResolveValue(raw) as string : raw;
        string target = Selector(a["target"]);
        string def = a.TryGetValue("incidentDef", out var filter) ? Selector(filter) : null;
        int limit = Number(ctx, step, "limit") ?? 128;
        if (!ValidTarget(target) || (filter != null && string.IsNullOrWhiteSpace(def)) || limit < 1 || limit > 1024)
            throw new TestPlanException(TestPlanErrorKind.StepError, "事件队列目标、Def 或读取上限无效。");
        var args = new JsonObject();
        args.Add("target", target);
        if (def != null) args.Add("incidentDef", def);
        args.Add("limit", limit);
        var sample = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_queued_incidents", args, ct);
        QueuedIncidentEvidence.ValidateRead(sample, target, def, limit);
        return sample;
    }

    private static JsonObject Sample(TestPlanContext ctx, TestStepModel step, string key)
    {
        var sample = ctx.ResolveValue(step.Attributes[key]) as JsonObject;
        ctx.SnapshotDomain.RequireQueuedIncidents(sample);
        return sample;
    }

    private static int? Number(TestPlanContext ctx, TestStepModel step, string key) =>
        step.Attributes.TryGetValue(key, out var raw) ? ctx.ResolveInt(raw, key) : (int?)null;

    private static bool? Flag(TestPlanContext ctx, TestStepModel step, string key) =>
        step.Attributes.TryGetValue(key, out var raw) ? ctx.ResolveBool(raw, key) : (bool?)null;

    private static JsonObject CountResult(TestPlanContext ctx, TestStepModel step, int count)
    {
        int expected = ctx.ResolveInt(step.Attributes["expectedCount"], "expectedCount");
        if (expected < 0) throw new TestPlanException(TestPlanErrorKind.StepError, "预期条数不能为负数。");
        if (expected != count)
            throw new TestPlanException(TestPlanErrorKind.AssertionFailed,
                step.ElementName + "：预期 " + expected + " 条，观测到 " + count + " 条。");
        var result = new JsonObject();
        result.Add("passed", true);
        result.Add("matchedCount", count);
        return result;
    }

    private static Task<object> Count(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var sample = Sample(ctx, step, "actual");
        int count = QueuedIncidentEvidence.CountMatching(sample, Number(ctx, step, "fireTick"), Number(ctx, step, "retryDurationTicks"),
            Flag(ctx, step, "triedToFire"), Flag(ctx, step, "due"));
        return Task.FromResult<object>(CountResult(ctx, step, count));
    }

    private static Task<object> Compare(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var before = Sample(ctx, step, "before");
        var after = Sample(ctx, step, "after");
        var domain = SnapshotDomainTestPlanStep.Check(ctx, step, before, after);
        QueuedIncidentEvidence.AssertEqual(before, after);
        var result = new JsonObject();
        result.Add("passed", true);
        result.Add("matchedCount", GetInt(after, "totalCount").Value);
        result.Add("domain", domain);
        return Task.FromResult<object>(result);
    }

    private static Task<object> CountOutcomes(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var before = Sample(ctx, step, "before");
        var after = Sample(ctx, step, "after");
        var domain = ctx.SnapshotDomain.Verify(before, after);
        string outcome = step.Attributes["outcome"];
        long? instanceId = null;
        if (step.Attributes.TryGetValue("instanceId", out string raw))
        {
            if (!TestPlanValidator.TryParseInt(raw, out long id) || id < 1)
                throw new TestPlanException(TestPlanErrorKind.StepError, "运行时队列实例标识需要正整数字面量。");
            instanceId = id;
        }
        string instanceDef = null;
        if (step.Attributes.TryGetValue("instanceFrom", out string source))
        {
            if (instanceId.HasValue) throw new TestPlanException(TestPlanErrorKind.StepError, "instanceId 与 instanceFrom 不能同时使用。");
            var match = ctx.ResolveValue(source) as JsonObject;
            instanceId = ctx.SnapshotDomain.ResolveQueuedIncidentMatch(match, before);
            instanceDef = GetString(GetObject(match, "event"), "incidentDef");
        }
        int count = QueuedIncidentEvidence.MatchOutcomes(before, after, outcome, instanceId, Flag(ctx, step, "wasRetry"),
            instanceDef, out var single);
        var result = CountResult(ctx, step, count);
        result.Add("outcome", outcome);
        result.Add("domain", domain);
        result.Add("event", (JsonValue)single ?? JsonValue.Null);
        if (single != null) ctx.SnapshotDomain.RecordQueuedIncidentMatch(result, after);
        return Task.FromResult<object>(result);
    }
}
