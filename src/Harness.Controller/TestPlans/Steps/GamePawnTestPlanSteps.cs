using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class GamePawnTestPlanSteps
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("EnsureGameReady", TestPlanStepKind.Executable, TestPlanResultPolicy.Forbidden)
                    .WithMutation(new StepMutationMetadata(MutationDomain.None, ResidueRisk.None, RecoveryCapability.None, ResourceEffect.None, IsolationBoundaryEffect.MayEstablishBaseline)),
                EnsureGameReady);
            registry.RegisterExecutable(
                new PlanStepSpec("Pause", TestPlanStepKind.Executable, TestPlanResultPolicy.Forbidden)
                    .WithSingleGameRequest()
                    .Required("value", PlanAttrType.Bool)
                    .WithMutation(new StepMutationMetadata(MutationDomain.GameState, ResidueRisk.Low, RecoveryCapability.RestoreCapturedState, ResourceEffect.MutatesExisting)),
                Pause,
                new PauseRecoveryAdapter());
            registry.RegisterExecutable(
                new PlanStepSpec("StepTicks", TestPlanStepKind.Executable, TestPlanResultPolicy.Forbidden)
                    .Required("ticks", PlanAttrType.Int)
                    .WithMutation(new StepMutationMetadata(MutationDomain.GameTime | MutationDomain.GameState, ResidueRisk.High, RecoveryCapability.None, ResourceEffect.MutatesExisting)),
                StepTicks);
            registry.RegisterExecutable(
                new PlanStepSpec("WaitTicks", TestPlanStepKind.Executable, TestPlanResultPolicy.Forbidden)
                    .Required("ticks", PlanAttrType.Int)
                    .WithMutation(new StepMutationMetadata(MutationDomain.GameTime | MutationDomain.GameState, ResidueRisk.High, RecoveryCapability.None, ResourceEffect.MutatesExisting)),
                WaitTicks);
            registry.RegisterExecutable(
                new PlanStepSpec("FindPawn", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Optional("pawnId", PlanAttrType.String)
                    .Optional("name", PlanAttrType.String)
                    .Optional("first", PlanAttrType.Bool)
                    .Optional("pawnKindDefName", PlanAttrType.String)
                    .WithValidation(TestPlanStepValidation.ValidateFindPawn)
                    .WithMutation(StepMutationMetadata.PureRead),
                FindPawn);
            registry.RegisterExecutable(
                new PlanStepSpec("SnapshotPawn", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Required("pawn", PlanAttrType.PawnOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                SnapshotPawn);
            registry.RegisterExecutable(
                new PlanStepSpec("ObservePawnJob", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Required("pawn", PlanAttrType.PawnOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                ObservePawnJob);
            registry.RegisterExecutable(
                new PlanStepSpec("ObservePawnReachability", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Required("pawn", PlanAttrType.PawnOrRef)
                    .Required("x", PlanAttrType.IntOrRef)
                    .Required("z", PlanAttrType.IntOrRef)
                    .Optional("pathEndMode", PlanAttrType.String)
                    .Optional("danger", PlanAttrType.String)
                    .WithMutation(StepMutationMetadata.PureRead),
                ObservePawnReachability);
            registry.RegisterPredicate(
                new PlanStepSpec("PawnJobState", TestPlanStepKind.Predicate, TestPlanResultPolicy.Forbidden)
                    .Required("pawn", PlanAttrType.PawnOrRef)
                    .Required("jobDef", PlanAttrType.LiteralOrRef)
                    .Optional("negate", PlanAttrType.Bool)
                    .WithMutation(StepMutationMetadata.PureRead),
                PawnJobState);
            registry.RegisterExecutable(
                new PlanStepSpec("Draft", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Required("pawn", PlanAttrType.PawnOrRef)
                    .Required("value", PlanAttrType.Bool)
                    .WithMutation(new StepMutationMetadata(MutationDomain.Pawn, ResidueRisk.Low, RecoveryCapability.RestoreCapturedState, ResourceEffect.MutatesExisting)),
                Draft,
                new DraftRecoveryAdapter());
            registry.RegisterExecutable(
                new PlanStepSpec("MovePawn", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Required("pawn", PlanAttrType.PawnOrRef)
                    .Optional("x", PlanAttrType.IntOrRef)
                    .Optional("z", PlanAttrType.IntOrRef)
                    .Optional("offsetX", PlanAttrType.Int)
                    .Optional("offsetZ", PlanAttrType.Int)
                    .WithValidation(TestPlanStepValidation.ValidateMovePawn)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.Pawn | MutationDomain.Map | MutationDomain.GameTime | MutationDomain.Ui,
                        ResidueRisk.High, RecoveryCapability.None, ResourceEffect.MutatesExisting)),
                MovePawn);
        }

        internal static async Task<object> EnsureGameReady(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return await GameSemanticService.EnsureReadyAsync(runtime, ct);
        }

        internal static async Task<object> Pause(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            bool paused = context.ResolveBool(step.Attributes["value"], "<Pause value>");
            return await GameSemanticService.PauseAsync(runtime, paused, ct);
        }

        internal static async Task<object> StepTicks(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            int ticks = context.ResolveInt(step.Attributes["ticks"], "<StepTicks ticks>");
            return await GameSemanticService.StepAsync(runtime, ticks, ct);
        }

        internal static async Task<object> WaitTicks(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            int ticks = context.ResolveInt(step.Attributes["ticks"], "<WaitTicks ticks>");
            return await GameSemanticService.StepAsync(runtime, ticks, ct);
        }

        internal static async Task<object> FindPawn(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            if (step.Attributes.ContainsKey("pawnKindDefName"))
            {
                return await PawnSemanticService.FindByPawnKindAsync(
                    runtime,
                    context.ResolveString(step.Attributes["pawnKindDefName"]),
                    ct);
            }

            if (step.Attributes.ContainsKey("first") && context.ResolveBool(step.Attributes["first"], "<FindPawn first>"))
            {
                System.Collections.Generic.List<PawnSnapshot> pawns = await PawnSemanticService.ListColonistsAsync(runtime, true, ct);
                if (pawns.Count == 0)
                    throw new TestPlanException(TestPlanErrorKind.StepError, "<FindPawn first> found no colonists on the current map.");
                return pawns[0];
            }

            string pawnId = step.Attributes.ContainsKey("pawnId") ? context.ResolveString(step.Attributes["pawnId"]) : null;
            string name = step.Attributes.ContainsKey("name") ? context.ResolveString(step.Attributes["name"]) : null;
            return await PawnSemanticService.FindAsync(runtime, pawnId, name, ct);
        }

        internal static async Task<object> SnapshotPawn(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return await PawnSemanticService.SnapshotAsync(runtime, context.ResolvePawnId(step.Attributes["pawn"]), ct);
        }

        internal static async Task<object> ObservePawnJob(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken ct)
        {
            PawnSnapshot snapshot = await PawnSemanticService.SnapshotAsync(
                runtime, context.ResolvePawnId(step.Attributes["pawn"]), ct);
            JsonObject result = new JsonObject();
            result.Add("pawnId", snapshot.PawnId);
            result.Add("jobDef", snapshot.Job);
            result.Add("spawned", snapshot.Spawned);
            result.Add("dead", snapshot.Dead);
            result.Add("downed", snapshot.Downed);
            result.Add("position", SemanticJson.PositionObject(snapshot.X, snapshot.Z));
            result.Add("freshObservation", true);
            return result;
        }

        internal static async Task<object> ObservePawnReachability(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken ct)
        {
            string pawnId = context.ResolvePawnId(step.Attributes["pawn"]);
            int x = context.ResolveInt(step.Attributes["x"], "<ObservePawnReachability x>");
            int z = context.ResolveInt(step.Attributes["z"], "<ObservePawnReachability z>");
            string pathEndMode = step.Attributes.ContainsKey("pathEndMode")
                ? context.ResolveString(step.Attributes["pathEndMode"])
                : "Touch";
            string danger = step.Attributes.ContainsKey("danger")
                ? context.ResolveString(step.Attributes["danger"])
                : "Some";
            return await PawnReachabilitySemanticService.CheckAsync(
                runtime, pawnId, x, z, pathEndMode, danger, ct);
        }

        internal static async Task<TestPlanPredicateObservation> PawnJobState(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken ct)
        {
            string pawnId = context.ResolvePawnId(step.Attributes["pawn"]);
            string expectedJob = context.ResolveString(step.Attributes["jobDef"]);
            bool negate = step.Attributes.ContainsKey("negate") &&
                context.ResolveBool(step.Attributes["negate"], "<PawnJobState negate>");
            PawnSnapshot snapshot = await PawnSemanticService.SnapshotAsync(runtime, pawnId, ct);
            bool matches = string.Equals(snapshot.Job, expectedJob, StringComparison.Ordinal);
            bool satisfied = negate ? !matches : matches;
            return new TestPlanPredicateObservation
            {
                Satisfied = satisfied,
                Summary = "pawnId=" + pawnId + " jobDef=" + (snapshot.Job ?? "<none>") +
                    (negate ? " rejected=" : " expected=") + expectedJob
            };
        }

        internal static async Task<object> Draft(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            string pawnId = context.ResolvePawnId(step.Attributes["pawn"]);
            bool drafted = context.ResolveBool(step.Attributes["value"], "<Draft value>");
            return await ActionSemanticService.DraftAsync(runtime, pawnId, drafted, ct);
        }

        internal static async Task<object> MovePawn(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            string pawnId = context.ResolvePawnId(step.Attributes["pawn"]);
            int x;
            int z;
            if (step.Attributes.ContainsKey("x"))
            {
                x = context.ResolveInt(step.Attributes["x"], "<MovePawn x>");
                z = context.ResolveInt(step.Attributes["z"], "<MovePawn z>");
            }
            else
            {
                PawnSnapshot before = await PawnSemanticService.SnapshotAsync(runtime, pawnId, ct);
                x = before.X + context.ResolveInt(step.Attributes["offsetX"], "<MovePawn offsetX>");
                z = before.Z + context.ResolveInt(step.Attributes["offsetZ"], "<MovePawn offsetZ>");
            }

            return await ActionSemanticService.MoveAsync(runtime, pawnId, x, z, TimeSpan.FromSeconds(30), ct);
        }
    }
}
