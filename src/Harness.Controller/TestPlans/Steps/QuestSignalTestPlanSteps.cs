using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class QuestSignalTestPlanSteps
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(new PlanStepSpec("BeginQuestSignals", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("questId", PlanAttrType.IntOrRef).Required("tag", PlanAttrType.LiteralOrRef)
            .WithValidation((v, step) =>
            {
                if (step.Attributes.TryGetValue("questId", out var raw) && TestPlanValidator.TryParseInt(raw, out long id) &&
                    (id < 0 || id > int.MaxValue)) v.Error("<BeginQuestSignals questId> requires a nonnegative 32-bit integer.");
                if (step.Attributes.TryGetValue("tag", out var tag) && !tag.StartsWith("$", StringComparison.Ordinal) && !ValidTag(tag))
                    v.Error("<BeginQuestSignals tag> requires a nonblank exact tag of at most 256 characters.");
            }).WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Begin);
        RegisterInterval(registry, "ReadQuestSignals", "rimautotest/read_quest_signals", false);
        RegisterInterval(registry, "EndQuestSignals", "rimautotest/end_quest_signals", true);
        registry.RegisterExecutable(new PlanStepSpec("SelectQuestSignal", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("interval", PlanAttrType.ValueOrRef).Required("sequence", PlanAttrType.IntOrRef)
            .WithValidation((v, step) =>
            {
                RequireReference(v, step, "interval");
                TestPlanStepValidation.ValidatePositiveLiteralIndex(v, step, "sequence");
            }).WithMutation(StepMutationMetadata.PureRead), SelectEvent);
        registry.RegisterExecutable(new PlanStepSpec("SelectQuestSignalPart", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("event", PlanAttrType.ValueOrRef).Required("ordinal", PlanAttrType.IntOrRef)
            .WithValidation((v, step) =>
            {
                RequireReference(v, step, "event");
                if (step.Attributes.TryGetValue("ordinal", out var raw) && TestPlanValidator.TryParseInt(raw, out long ordinal) &&
                    (ordinal < 0 || ordinal >= 256)) v.Error("<SelectQuestSignalPart ordinal> requires 0..255.");
            }).WithMutation(StepMutationMetadata.PureRead), SelectPart);
    }

    private static bool ValidTag(string tag) => !string.IsNullOrWhiteSpace(tag) && tag.Length <= 256;

    private static void RequireReference(TestPlanStepValidationContext v, TestStepModel step, string key)
    {
        if (step.Attributes.TryGetValue(key, out var raw) && !raw.StartsWith("$", StringComparison.Ordinal))
            v.Error("<" + step.ElementName + " " + key + "> requires a result reference.");
    }

    private static async Task<object> Begin(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        string idRef = step.Attributes["questId"];
        int id = context.ResolveInt(idRef, "questId");
        string tagRef = step.Attributes["tag"];
        string tag = tagRef.StartsWith("$", StringComparison.Ordinal) ? context.ResolveValue(tagRef) as string : tagRef;
        if (id < 0 || !ValidTag(tag))
            throw new TestPlanException(TestPlanErrorKind.StepError, "Expected a nonnegative quest ID and exact tag of 1..256 characters.");
        var args = new JsonObject();
        args.Add("questId", id);
        args.Add("tag", tag);
        string game = null;
        if (idRef.StartsWith("$", StringComparison.Ordinal))
        {
            game = context.SnapshotDomain.RequireObservedFilterGame(context, idRef, "questId");
            args.Add("expectedGameId", game);
        }
        var result = await PlanNativeTool.CallAsync(runtime, "rimautotest/begin_quest_signals", args, ct);
        context.QuestSignals.AcceptBegin(result, id, tag, game, context.SnapshotDomain.LoadGeneration);
        return result;
    }

    private static void RegisterInterval(TestPlanStepRegistry registry, string name, string tool, bool close)
    {
        registry.RegisterExecutable(new PlanStepSpec(name, TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("cursor", PlanAttrType.ValueOrRef).WithValidation((v, step) => RequireReference(v, step, "cursor"))
            .WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead),
            async (runtime, context, step, ct) =>
            {
                var cursor = context.ResolveValue(step.Attributes["cursor"]) as JsonObject;
                var sub = context.QuestSignals.RequireSubscription(cursor, context.SnapshotDomain.LoadGeneration);
                var args = new JsonObject();
                args.Add("cursor", cursor);
                var result = await PlanNativeTool.CallAsync(runtime, tool, args, ct);
                context.QuestSignals.AcceptInterval(result, cursor, sub, close);
                return result;
            });
    }

    private static Task<object> SelectEvent(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        var interval = context.ResolveValue(step.Attributes["interval"]) as JsonObject;
        if (!TestPlanValidator.TryParseInt(context.ResolveString(step.Attributes["sequence"]), out long sequence) || sequence < 1)
            throw new TestPlanException(TestPlanErrorKind.StepError, "sequence must resolve to a positive integer.");
        return Task.FromResult<object>(context.QuestSignals.SelectEvent(interval, sequence));
    }

    private static Task<object> SelectPart(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        var row = context.ResolveValue(step.Attributes["event"]) as JsonObject;
        int ordinal = context.ResolveInt(step.Attributes["ordinal"], "ordinal");
        if (ordinal < 0 || ordinal >= 256)
            throw new TestPlanException(TestPlanErrorKind.StepError, "ordinal must resolve to 0..255.");
        return Task.FromResult<object>(context.QuestSignals.SelectPart(row, ordinal));
    }
}
