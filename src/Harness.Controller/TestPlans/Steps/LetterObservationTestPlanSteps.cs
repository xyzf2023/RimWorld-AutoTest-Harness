using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class LetterObservationTestPlanSteps
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(
            new PlanStepSpec("CaptureLetterCursor", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .WithSingleGameRequest()
                .WithMutation(StepMutationMetadata.PureRead),
            async (runtime, context, step, ct) =>
                await PlanNativeTool.CallAsync(runtime, "rimautotest/capture_letter_cursor", new JsonObject(), ct));
        registry.RegisterExecutable(
            new PlanStepSpec("ReadReceivedLetters", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .WithSingleGameRequest()
                .Required("after", PlanAttrType.LiteralOrRef)
                .Optional("through", PlanAttrType.LiteralOrRef)
                .Optional("letterDef", PlanAttrType.LiteralOrRef)
                .Optional("title", PlanAttrType.LiteralOrRef)
                .Optional("body", PlanAttrType.LiteralOrRef)
                .Optional("questId", PlanAttrType.IntOrRef)
                .Optional("factionId", PlanAttrType.LiteralOrRef)
                .WithValidation((context, step) =>
                {
                    foreach (var key in new[] { "after", "through" })
                        if (step.Attributes.TryGetValue(key, out var raw) && !raw.StartsWith("$", StringComparison.Ordinal))
                            context.Error("<ReadReceivedLetters " + key + "> requires a letter cursor reference.");
                    if (step.Attributes.TryGetValue("questId", out var quest) && TestPlanValidator.TryParseInt(quest, out var id) &&
                        (id < 0 || id > int.MaxValue))
                        context.Error("<ReadReceivedLetters questId> requires a nonnegative 32-bit integer.");
                    if (step.Attributes.TryGetValue("factionId", out var faction) && !faction.StartsWith("$", StringComparison.Ordinal) &&
                        !LetterIntervalEvidence.IsFactionId(faction))
                        context.Error("<ReadReceivedLetters factionId> requires a canonical faction load ID (e.g. Faction_1).");
                })
                .WithMutation(StepMutationMetadata.PureRead), Read);
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        var args = new JsonObject();
        foreach (string key in new[] { "after", "through" })
        {
            if (!step.Attributes.TryGetValue(key, out var raw)) continue;
            if (!(context.ResolveValue(raw) is JsonObject cursor) || !LetterIntervalEvidence.IsCursor(cursor))
                throw new TestPlanException(TestPlanErrorKind.StepError, key + " must resolve to a letter cursor.");
            args.Add(key, cursor);
        }
        foreach (string key in new[] { "letterDef", "title", "body", "factionId" })
        {
            if (!step.Attributes.TryGetValue(key, out var raw)) continue;
            if (key == "factionId")
                LetterIntervalEvidence.RequireFilterSource(context, raw, key, SemanticJson.GetObject(args, "after"));
            var text = raw.StartsWith("$", StringComparison.Ordinal) ? context.ResolveValue(raw) as string : raw;
            if (text == null)
                throw new TestPlanException(TestPlanErrorKind.StepError, key + " must resolve to text.");
            if (key == "factionId" && !LetterIntervalEvidence.IsFactionId(text))
                throw new TestPlanException(TestPlanErrorKind.StepError, "factionId must resolve to a canonical faction load ID.");
            args.Add(key, text);
        }
        if (step.Attributes.TryGetValue("questId", out var rawQuest))
        {
            LetterIntervalEvidence.RequireFilterSource(context, rawQuest, "questId", SemanticJson.GetObject(args, "after"));
            int id = context.ResolveInt(rawQuest, "questId");
            if (id < 0) throw new TestPlanException(TestPlanErrorKind.StepError, "questId must be nonnegative.");
            args.Add("questId", id);
        }
        var result = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_received_letters", args, ct);
        if (step.Attributes.ContainsKey("questId") || step.Attributes.ContainsKey("factionId") ||
            result.TryGet("questId", out _) || result.TryGet("factionId", out _))
            LetterIntervalEvidence.Verify(result, args);
        return result;
    }
}
