using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class WaitPredicateEvaluators
    {
        internal static async Task<TestPlanPredicateObservation> PawnAt(
            IGameRuntime runtime, TestPlanContext context, TestStepModel predicate, CancellationToken ct)
        {
            string pawnId = context.ResolvePawnId(predicate.Attributes["pawn"]);
            int x = context.ResolveInt(predicate.Attributes["x"], "<PawnAt x>");
            int z = context.ResolveInt(predicate.Attributes["z"], "<PawnAt z>");
            PawnSnapshot pawn = await PawnSemanticService.SnapshotAsync(runtime, pawnId, ct);
            return Obs(pawn.X == x && pawn.Z == z,
                "pawn=" + pawnId + " position=(" + pawn.X + "," + pawn.Z + ") target=(" + x + "," + z + ")");
        }

        internal static async Task<TestPlanPredicateObservation> PawnDrafted(
            IGameRuntime runtime, TestPlanContext context, TestStepModel predicate, CancellationToken ct)
        {
            string pawnId = context.ResolvePawnId(predicate.Attributes["pawn"]);
            bool expected = context.ResolveBool(predicate.Attributes["value"], "<PawnDrafted value>");
            PawnSnapshot pawn = await PawnSemanticService.SnapshotAsync(runtime, pawnId, ct);
            return Obs(pawn.Drafted == expected,
                "pawn=" + pawnId + " drafted=" + pawn.Drafted + " expected=" + expected);
        }

        internal static async Task<TestPlanPredicateObservation> PawnKindExists(
            IGameRuntime runtime, TestPlanContext context, TestStepModel predicate, CancellationToken ct)
        {
            string pawnKindDefName = context.ResolveString(predicate.Attributes["pawnKindDefName"]);
            bool expected = context.ResolveBool(predicate.Attributes["exists"], "<PawnKindExists exists>");
            JsonObject result = await PawnSemanticService.ObservePawnKindAsync(runtime, pawnKindDefName, ct);
            int count = SemanticJson.GetInt(result, "matchCount") ?? 0;
            bool exists = count > 0;
            return Obs(exists == expected,
                "pawnKindDefName=" + pawnKindDefName + " matchCount=" + count + " expectedExists=" + expected);
        }

        internal static async Task<TestPlanPredicateObservation> ProbeEquals(
            IGameRuntime runtime, TestPlanContext context, TestStepModel predicate, CancellationToken ct)
        {
            string objectId = ProbeTestPlanSteps.ResolveObjectId(context, predicate);
            string type = predicate.Attributes.ContainsKey("type")
                ? context.ResolveString(predicate.Attributes["type"])
                : null;
            JsonObject result = await ProbeSemanticService.ReadAsync(
                runtime,
                predicate.Attributes["root"],
                objectId,
                type,
                predicate.Attributes["path"],
                predicate.Attributes["policy"],
                ct);
            JsonValue value;
            if (!result.TryGet("value", out value))
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "ProbeEquals result did not contain value.");
            object actual = TestPlanValue.FromJson(value);
            object expected = context.ResolveValue(predicate.Attributes["expected"]);
            return Obs(TestPlanValue.Equal(actual, expected),
                "probe=" + predicate.Attributes["path"] +
                " actual=" + TestPlanValue.Describe(actual) +
                " expected=" + TestPlanValue.Describe(expected));
        }

        internal static async Task<TestPlanPredicateObservation> GizmoState(
            IGameRuntime runtime, TestPlanContext context, TestStepModel predicate, CancellationToken ct)
        {
            string pawnId = predicate.Attributes.ContainsKey("pawn")
                ? context.ResolvePawnId(predicate.Attributes["pawn"])
                : null;
            JsonObject gizmo = await GizmoSemanticService.FindAsync(
                runtime,
                pawnId,
                null,
                context.ResolveString(predicate.Attributes["label"]),
                null,
                null,
                null,
                ct);
            bool found = SemanticJson.GetBool(gizmo, "found") ?? false;
            bool enabled = SemanticJson.GetBool(gizmo, "enabled") ?? false;
            return Obs(MatchState(context, predicate, found, enabled),
                "gizmo=" + predicate.Attributes["label"] + " found=" + found + " enabled=" + enabled);
        }

        internal static async Task<TestPlanPredicateObservation> FloatMenuOptionState(
            IGameRuntime runtime, TestPlanContext context, TestStepModel predicate, CancellationToken ct)
        {
            JsonObject option = await FloatMenuSemanticService.FindOptionAsync(
                runtime, context.ResolveString(predicate.Attributes["label"]), ct);
            bool found = SemanticJson.GetBool(option, "found") ?? false;
            bool enabled = SemanticJson.GetBool(option, "enabled") ?? false;
            return Obs(MatchState(context, predicate, found, enabled),
                "floatMenuOption=" + predicate.Attributes["label"] + " found=" + found + " enabled=" + enabled);
        }

        internal static async Task<TestPlanPredicateObservation> GameTicksAtLeast(
            IGameRuntime runtime, TestPlanContext context, TestStepModel predicate, CancellationToken ct)
        {
            long target = ResolveLong(context, predicate.Attributes["ticks"], "<GameTicksAtLeast ticks>");
            long ticks = await GameSemanticService.ReadTicksAsync(runtime, ct);
            return new TestPlanPredicateObservation
            {
                Satisfied = ticks >= target,
                Summary = "ticksGame=" + ticks + " target=" + target,
                ObservedTicksGame = ticks
            };
        }

        private static bool MatchState(TestPlanContext context, TestStepModel predicate, bool found, bool enabled)
        {
            if (predicate.Attributes.ContainsKey("exists"))
            {
                bool expectedExists = context.ResolveBool(predicate.Attributes["exists"],
                    "<" + predicate.ElementName + " exists>");
                if (found != expectedExists) return false;
            }
            if (predicate.Attributes.ContainsKey("enabled"))
            {
                if (!found) return false;
                bool expectedEnabled = context.ResolveBool(predicate.Attributes["enabled"],
                    "<" + predicate.ElementName + " enabled>");
                if (enabled != expectedEnabled) return false;
            }
            return true;
        }

        private static long ResolveLong(TestPlanContext context, string raw, string description)
        {
            object value = context.ResolveValue(raw);
            if (value is long) return (long)value;
            if (value is int) return (int)value;
            throw new TestPlanException(TestPlanErrorKind.StepError,
                description + " must resolve to an integer.");
        }

        private static TestPlanPredicateObservation Obs(bool satisfied, string summary)
        {
            return new TestPlanPredicateObservation { Satisfied = satisfied, Summary = summary };
        }
    }
}
