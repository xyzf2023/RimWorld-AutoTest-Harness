using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class PawnJobTestPlanSteps
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(
            new PlanStepSpec("BeginPawnJobs", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .WithSingleGameRequest().Required("pawnId", PlanAttrType.PawnOrRef).Optional("mapId", PlanAttrType.LiteralOrRef)
                .WithMutation(StepMutationMetadata.PureRead), Begin);
        RegisterInterval(registry, "ReadPawnJobs", "rimautotest/read_pawn_jobs");
        RegisterInterval(registry, "EndPawnJobs", "rimautotest/end_pawn_jobs");
        registry.RegisterExecutable(
            new PlanStepSpec("AssertPawnJobEvent", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                .Required("interval", PlanAttrType.ValueOrRef).Required("kind", PlanAttrType.String)
                .Required("jobDef", PlanAttrType.LiteralOrRef).Optional("jobId", PlanAttrType.IntOrRef)
                .Optional("sequence", PlanAttrType.IntOrRef)
                .Optional("outcome", PlanAttrType.String).Optional("condition", PlanAttrType.LiteralOrRef)
                .Optional("target", PlanAttrType.String).Optional("thingId", PlanAttrType.LiteralOrRef)
                .Optional("mapId", PlanAttrType.LiteralOrRef).Optional("x", PlanAttrType.IntOrRef).Optional("z", PlanAttrType.IntOrRef)
                .WithValidation(ValidateMatch).WithMutation(StepMutationMetadata.PureRead), Match);
    }

    private static async Task<object> Begin(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        string pawn = context.ResolvePawnId(step.Attributes["pawnId"]);
        string map = OptionalString(context, step, "mapId");
        var args = new JsonObject();
        args.Add("pawnId", pawn);
        if (map != null) args.Add("mapId", map);
        var result = await PlanNativeTool.CallAsync(runtime, "rimautotest/begin_pawn_jobs", args, ct);
        var cursor = GetObject(result, "cursor");
        PawnJobEvidence.Verify(result, cursor);
        var baseline = GetObject(result, "baseline");
        if (GetLong(cursor, "sequence") != 0 || GetInt(cursor, "ticksGame") != GetInt(baseline, "gameTick") ||
            GetString(baseline, "pawnId") != pawn || (map != null && GetString(baseline, "mapId") != map))
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "Unexpected pawn job baseline or cursor.", result);
        context.PawnJobs.RecordInterval(result);
        return result;
    }

    private static void RegisterInterval(TestPlanStepRegistry registry, string element, string tool)
    {
        registry.RegisterExecutable(new PlanStepSpec(element, TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .WithSingleGameRequest().Required("cursor", PlanAttrType.ValueOrRef)
            .WithValidation((v, step) => RequireReference(v, step, "cursor")).WithMutation(StepMutationMetadata.PureRead),
            async (runtime, context, step, ct) =>
            {
                var cursor = context.ResolveValue(step.Attributes["cursor"]) as JsonObject;
                var previous = context.PawnJobs.FromCursor(cursor);
                if (previous == null)
                    throw new TestPlanException(TestPlanErrorKind.StepError, element + " requires an issued pawn job cursor.");
                var args = new JsonObject();
                args.Add("cursor", cursor);
                var result = await PlanNativeTool.CallAsync(runtime, tool, args, ct);
                PawnJobEvidence.Verify(result, cursor, previous);
                context.PawnJobs.RecordInterval(result);
                return result;
            });
    }

    private static void RequireReference(TestPlanStepValidationContext v, TestStepModel step, string field)
    {
        if (step.Attributes.TryGetValue(field, out string raw) && !raw.StartsWith("$", StringComparison.Ordinal))
            v.Error("<" + step.ElementName + " " + field + "> requires a result reference.");
    }

    private static void ValidateMatch(TestPlanStepValidationContext v, TestStepModel step)
    {
        var a = step.Attributes;
        RequireReference(v, step, "interval");
        if (a.TryGetValue("sequence", out string raw) && TestPlanValidator.TryParseInt(raw, out long n) && n < 1)
            v.Error("<AssertPawnJobEvent sequence> requires a positive event sequence.");
        a.TryGetValue("kind", out var kind);
        if (kind != "started" && kind != "ended")
            v.Error("<AssertPawnJobEvent kind> must be started or ended.");
        if (kind == "ended" && (!a.ContainsKey("jobId") || !a.ContainsKey("outcome")))
            v.Error("An ended job assertion requires the exact jobId and expected outcome.");
        if (kind == "started" && (a.ContainsKey("outcome") || a.ContainsKey("condition")))
            v.Error("A started job assertion cannot specify an outcome or condition.");
        if (a.TryGetValue("outcome", out var outcome) && !PawnJobEvidence.ValidOutcome(outcome))
            v.Error("Unknown pawn job outcome: " + outcome);
        bool hasTarget = a.TryGetValue("target", out var slot);
        bool thing = a.ContainsKey("thingId");
        bool cell = a.ContainsKey("mapId") || a.ContainsKey("x") || a.ContainsKey("z");
        if (hasTarget && slot != "A" && slot != "B" && slot != "C")
            v.Error("<AssertPawnJobEvent target> must be A, B or C.");
        if (hasTarget != (thing || cell) || (thing && cell) || (cell && !(a.ContainsKey("mapId") && a.ContainsKey("x") && a.ContainsKey("z"))))
            v.Error("Select a target slot with either thingId or all of mapId, x and z.");
    }

    private static string OptionalString(TestPlanContext context, TestStepModel step, string key)
    {
        if (!step.Attributes.TryGetValue(key, out string raw)) return null;
        string value = raw.StartsWith("$", StringComparison.Ordinal) ? context.ResolveValue(raw) as string : raw;
        if (string.IsNullOrWhiteSpace(value))
            throw new TestPlanException(TestPlanErrorKind.StepError, key + " must resolve to a non-empty string.");
        return value;
    }

    private static Task<object> Match(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        var a = step.Attributes;
        var interval = context.ResolveValue(a["interval"]) as JsonObject;
        var cursor = GetObject(interval, "cursor");
        if (interval == null || !ReferenceEquals(context.PawnJobs.FromCursor(cursor), interval))
            throw new TestPlanException(TestPlanErrorKind.StepError, "AssertPawnJobEvent requires a verified pawn job interval.");
        interval.TryGet("events", out var rawEvents);
        var events = (JsonArray)rawEvents;
        string kind = a["kind"], def = OptionalString(context, step, "jobDef");
        int? Number(string key) => a.TryGetValue(key, out var raw) ? context.ResolveInt(raw, key) : (int?)null;
        var scope = GetObject(interval, "baseline");
        a.TryGetValue("jobId", out var idRef);
        long? anchoredEnd = context.PawnJobs.ResolveEndSequence(context, idRef, interval, kind);
        int? jobId = Number("jobId"), x = Number("x"), z = Number("z");
        long? sequence = null;
        if (a.TryGetValue("sequence", out var rawSequence))
        {
            if (!TestPlanValidator.TryParseInt(context.ResolveString(rawSequence), out long n) || n < 1)
                throw new TestPlanException(TestPlanErrorKind.StepError, "sequence must resolve to a positive event sequence.");
            sequence = n;
        }
        string outcome = OptionalString(context, step, "outcome"), condition = OptionalString(context, step, "condition");
        string target = OptionalString(context, step, "target"), thing = OptionalString(context, step, "thingId"), map = OptionalString(context, step, "mapId");
        bool Matches(JsonObject row)
        {
            var job = GetObject(row, "job");
            long? actualSequence = GetLong(row, "sequence");
            if ((sequence.HasValue && actualSequence != sequence) || (anchoredEnd.HasValue && actualSequence != anchoredEnd) ||
                GetString(row, "kind") != kind || GetString(job, "jobDef") != def || (jobId.HasValue && GetInt(job, "jobId") != jobId) ||
                (outcome != null && GetString(row, "outcome") != outcome) || (condition != null && GetString(row, "condition") != condition))
                return false;
            if (target == null) return true;
            var actual = GetObject(job, "target" + target);
            if (thing != null) return GetString(actual, "kind") == "thing" && GetString(actual, "thingId") == thing;
            return GetString(actual, "kind") == "cell" && GetString(actual, "mapId") == map && GetInt(actual, "x") == x && GetInt(actual, "z") == z;
        }

        int count = 0;
        JsonObject matched = null;
        for (int i = 0; i < events.Count; i++)
        {
            var row = (JsonObject)events[i];
            if (!Matches(row)) continue;
            matched = row;
            count++;
        }
        if (count != 1)
            throw new TestPlanException(TestPlanErrorKind.AssertionFailed, "Expected one " + kind + " event for " + def +
                " (sequence=" + (sequence?.ToString() ?? "*") + ", anchoredEnd=" + (anchoredEnd?.ToString() ?? "*") + ", jobId=" + (jobId?.ToString() ?? "*") +
                ", outcome=" + (outcome ?? "*") + ", condition=" + (condition ?? "*") +
                ", target=" + (target == null ? "*" : target + "=" + (thing ?? map + "/" + x + "/" + z)) + "), found " + count + ".");
        var result = new JsonObject();
        result.Add("passed", true);
        result.Add("gameId", GetString(scope, "gameId"));
        result.Add("pawnId", GetString(scope, "pawnId"));
        result.Add("jobId", GetInt(GetObject(matched, "job"), "jobId").Value);
        result.Add("event", matched);
        context.PawnJobs.RecordMatch(result, matched, interval);
        return Task.FromResult<object>(result);
    }
}
