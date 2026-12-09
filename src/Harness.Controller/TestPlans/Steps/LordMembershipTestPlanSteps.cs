using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class LordMembershipTestPlanSteps
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(
            new PlanStepSpec("BeginLordMembership", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .WithSingleGameRequest()
                .Required("mapId", PlanAttrType.LiteralOrRef)
                .Optional("lordId", PlanAttrType.LiteralOrRef)
                .Optional("pawnId", PlanAttrType.LiteralOrRef)
                .WithValidation((context, step) => TestPlanStepValidation.RequireExactlyOne(context, step, "lordId", "pawnId"))
                // 订阅仅保存在 Harness 中，游戏状态没有变化。
                .WithMutation(StepMutationMetadata.PureRead), Begin);
        RegisterInterval(registry, "ReadLordMembership", "rimautotest/read_lord_membership");
        RegisterInterval(registry, "EndLordMembership", "rimautotest/end_lord_membership");
    }

    private static async Task<object> Begin(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        var args = new JsonObject();
        foreach (string key in new[] { "mapId", "lordId", "pawnId" })
        {
            if (!step.Attributes.TryGetValue(key, out var raw)) continue;
            string id = raw.StartsWith("$", StringComparison.Ordinal) ? context.ResolveValue(raw) as string : raw;
            if (string.IsNullOrWhiteSpace(id))
                throw new TestPlanException(TestPlanErrorKind.StepError, key + " must resolve to a stable ID.");
            args.Add(key, id);
        }
        var result = await PlanNativeTool.CallAsync(runtime, "rimautotest/begin_lord_membership", args, ct);
        var baseline = SemanticJson.GetObject(result, "baseline");
        var cursor = SemanticJson.GetObject(result, "cursor");
        if (!ValidCursor(cursor) || SemanticJson.GetLong(cursor, "sequence") != 0 ||
            !SameScope(baseline, args))
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                "BeginLordMembership returned an invalid cursor or baseline.", result);
        VerifyInterval(result, cursor);
        return result;
    }

    private static bool ValidCursor(JsonObject cursor) =>
        !string.IsNullOrWhiteSpace(SemanticJson.GetString(cursor, "epoch")) &&
        SemanticJson.GetLong(cursor, "sequence") >= 0 && SemanticJson.GetInt(cursor, "ticksGame").HasValue;

    private static bool SameScope(JsonObject boundary, JsonObject selector) =>
        SemanticJson.GetString(boundary, "mapId") == SemanticJson.GetString(selector, "mapId") &&
        SemanticJson.GetString(boundary, "lordId") == SemanticJson.GetString(selector, "lordId") &&
        SemanticJson.GetString(boundary, "pawnId") == SemanticJson.GetString(selector, "pawnId");

    private static void VerifyInterval(JsonObject result, JsonObject cursor)
    {
        SemanticException Invalid(string message) =>
            new SemanticException(SemanticErrorKind.SemanticVerificationFailed, message, result);
        if (SemanticJson.GetBool(result, "complete") != true)
            throw Invalid("Insufficient Lord membership evidence: " + SemanticJson.GetString(result, "issue"));

        var after = SemanticJson.GetObject(result, "after");
        var next = SemanticJson.GetObject(result, "cursor");
        string epoch = SemanticJson.GetString(cursor, "epoch");
        long sequence = SemanticJson.GetLong(cursor, "sequence").Value;
        int tick = SemanticJson.GetInt(cursor, "ticksGame").Value;
        if (!ValidCursor(next) || SemanticJson.GetString(next, "epoch") != epoch ||
            SemanticJson.GetString(after, "epoch") != epoch || SemanticJson.GetLong(after, "sequence") != sequence ||
            SemanticJson.GetInt(after, "ticksGame") != tick || SemanticJson.GetBool(result, "beforeBaselineKnown") != false ||
            SemanticJson.GetBool(result, "samplingGap") != false || SemanticJson.GetBool(result, "truncated") != false)
            throw Invalid("Inconsistent Lord membership cursors or coverage flags.");

        var baseline = SemanticJson.GetObject(result, "baseline");
        var endpoint = SemanticJson.GetObject(result, "endpoint");
        string gameId = SemanticJson.GetString(baseline, "gameId");
        string mapId = SemanticJson.GetString(baseline, "mapId");
        string lordId = SemanticJson.GetString(baseline, "lordId");
        string pawnId = SemanticJson.GetString(baseline, "pawnId");
        int endTick = SemanticJson.GetInt(next, "ticksGame").Value;
        if (string.IsNullOrWhiteSpace(gameId) || SemanticJson.GetString(endpoint, "gameId") != gameId ||
            string.IsNullOrWhiteSpace(mapId) || (lordId == null) == (pawnId == null) ||
            string.IsNullOrWhiteSpace(lordId ?? pawnId) || !SameScope(endpoint, baseline) ||
            !(SemanticJson.GetInt(baseline, "gameTick") <= tick) || SemanticJson.GetInt(endpoint, "gameTick") != endTick ||
            endTick < tick)
            throw Invalid("Inconsistent Lord membership scope or boundary tick.");

        if (!result.TryGet("events", out var rawEvents) || !(rawEvents is JsonArray events) ||
            SemanticJson.GetInt(result, "count") != events.Count ||
            SemanticJson.GetLong(next, "sequence") - sequence != events.Count)
            throw Invalid("Lord membership event count does not cover the requested sequence range.");

        for (int i = 0; i < events.Count; ++i)
        {
            var row = events[i] as JsonObject;
            int? eventTick = SemanticJson.GetInt(row, "gameTick");
            string kind = SemanticJson.GetString(row, "kind");
            string eventLord = SemanticJson.GetString(row, "lordId");
            string eventPawn = SemanticJson.GetString(row, "pawnId");
            if (SemanticJson.GetLong(row, "sequence") != ++sequence || !eventTick.HasValue ||
                eventTick < tick || eventTick > endTick || (kind != "joined" && kind != "left") ||
                SemanticJson.GetString(row, "mapId") != mapId ||
                string.IsNullOrWhiteSpace(eventLord) || string.IsNullOrWhiteSpace(eventPawn) ||
                (lordId != null && eventLord != lordId) || (pawnId != null && eventPawn != pawnId))
                throw Invalid("Invalid identity, kind, tick or order at Lord membership event " + i + ".");
            tick = eventTick.Value;
        }
    }

    private static void RegisterInterval(TestPlanStepRegistry registry, string element, string tool)
    {
        registry.RegisterExecutable(
            new PlanStepSpec(element, TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .WithSingleGameRequest()
                .Required("cursor", PlanAttrType.LiteralOrRef)
                .WithValidation((context, step) =>
                {
                    if (step.Attributes.TryGetValue("cursor", out var raw) && !raw.StartsWith("$", StringComparison.Ordinal))
                        context.Error("<" + element + " cursor> requires a membership cursor reference.");
                })
                .WithMutation(StepMutationMetadata.PureRead),
            async (runtime, context, step, ct) =>
            {
                if (!(context.ResolveValue(step.Attributes["cursor"]) is JsonObject cursor) || !ValidCursor(cursor))
                    throw new TestPlanException(TestPlanErrorKind.StepError, "cursor must resolve to a membership cursor.");
                var args = new JsonObject();
                args.Add("cursor", cursor);
                var result = await PlanNativeTool.CallAsync(runtime, tool, args, ct);
                VerifyInterval(result, cursor);
                return result;
            });
    }
}
