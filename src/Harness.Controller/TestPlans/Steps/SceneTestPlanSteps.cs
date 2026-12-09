using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class SceneTestPlanSteps
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("FindWalkableCell", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .Required("nearPawn", PlanAttrType.PawnOrRef)
                    .Required("minDistance", PlanAttrType.Int)
                    .Required("maxDistance", PlanAttrType.Int)
                    .WithMutation(StepMutationMetadata.PureRead),
                FindWalkableCell);
            registry.RegisterExecutableWithOwnedResourceObserver(
                new PlanStepSpec("SpawnThing", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Required("defName", PlanAttrType.String)
                    .Required("x", PlanAttrType.IntOrRef)
                    .Required("z", PlanAttrType.IntOrRef)
                    .Optional("stackCount", PlanAttrType.Int)
                    .Optional("faction", PlanAttrType.String)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.Thing | MutationDomain.Map,
                        ResidueRisk.High,
                        RecoveryCapability.DestroyCreatedResource,
                        ResourceEffect.CreatesHarnessOwned)),
                SpawnThing,
                new SpawnThingOwnedResourceObserver(),
                new SpawnThingRecoveryAdapter());
            registry.RegisterExecutable(
                new PlanStepSpec("RemoveOwnedThing", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .WithSingleGameRequest()
                    .Required("thingId", PlanAttrType.LiteralOrRef)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.Thing | MutationDomain.Map,
                        ResidueRisk.High, RecoveryCapability.None, ResourceEffect.MutatesExisting)),
                RemoveOwnedThing);
            registry.RegisterExecutable(
                new PlanStepSpec("SpawnCorpse", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Required("mapId", PlanAttrType.LiteralOrRef)
                    .Required("pawnKindDefName", PlanAttrType.LiteralOrRef)
                    .Required("x", PlanAttrType.IntOrRef)
                    .Required("z", PlanAttrType.IntOrRef)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.Thing | MutationDomain.Map | MutationDomain.Pawn | MutationDomain.GameState,
                        ResidueRisk.High, RecoveryCapability.None, ResourceEffect.CreatesHarnessOwned | ResourceEffect.MutatesExisting)),
                SpawnCorpse);
            registry.RegisterExecutable(
                new PlanStepSpec("SaveScenario", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Required("name", PlanAttrType.String)
                    .Optional("captureReceipt", PlanAttrType.BoolOrRef)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.ExternalEnvironment,
                        ResidueRisk.Medium,
                        RecoveryCapability.None,
                        ResourceEffect.CreatesExternalArtifact)),
                SaveScenario);
            registry.RegisterExecutable(
                new PlanStepSpec("LoadScenario", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Required("name", PlanAttrType.String)
                    .Optional("expectedReceipt", PlanAttrType.ValueOrRef)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.Ui |
                        MutationDomain.Pawn |
                        MutationDomain.Thing |
                        MutationDomain.Map |
                        MutationDomain.GameTime |
                        MutationDomain.GameState |
                        MutationDomain.World,
                        ResidueRisk.None,
                        RecoveryCapability.None,
                        ResourceEffect.None,
                        IsolationBoundaryEffect.ReplacesBaseline)),
                LoadScenario);
        }

        internal static async Task<object> FindWalkableCell(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            string pawnId = context.ResolvePawnId(step.Attributes["nearPawn"]);
            int minDistance = context.ResolveInt(step.Attributes["minDistance"], "<FindWalkableCell minDistance>");
            int maxDistance = context.ResolveInt(step.Attributes["maxDistance"], "<FindWalkableCell maxDistance>");
            if (minDistance < 1 || maxDistance < minDistance || maxDistance > 50)
                throw new TestPlanException(TestPlanErrorKind.StepError, "<FindWalkableCell> requires 1 <= minDistance <= maxDistance <= 50.");

            PawnSnapshot pawn = await PawnSemanticService.SnapshotAsync(runtime, pawnId, ct);
            int attempts = 0;
            for (int distance = minDistance; distance <= maxDistance; distance++)
                for (int dx = -distance; dx <= distance && attempts < 500; dx++)
                    for (int dz = -distance; dz <= distance && attempts < 500; dz++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != distance) continue;
                        attempts++;
                        int x = pawn.X + dx;
                        int z = pawn.Z + dz;
                        if (x < 0 || z < 0 || x > 249 || z > 249) continue;
                        JsonObject result = SemanticJson.ResultObject(await runtime.GetCellInfoAsync(x, z, ct), "get_cell_info returned a non-object result.");
                        JsonObject cell = SemanticJson.GetObject(result, "cell");
                        bool? walkable = SemanticJson.GetBool(cell, "walkable");
                        int? count = SemanticJson.GetInt(cell, "thingCount");
                        if ((walkable ?? false) && (!count.HasValue || count.Value == 0))
                        {
                            JsonObject target = SemanticJson.PositionObject(x, z);
                            target.Add("distance", distance);
                            return target;
                        }
                    }

            throw new TestPlanException(TestPlanErrorKind.StepError,
                "No walkable empty cell found within " + minDistance + ".." + maxDistance + " cells of pawn '" + pawnId + "'.");
        }

        internal static async Task<object> SpawnThing(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            int? stack = step.Attributes.ContainsKey("stackCount")
                ? (int?)context.ResolveInt(step.Attributes["stackCount"], "<SpawnThing stackCount>") : null;
            string defName = context.ResolveString(step.Attributes["defName"]);
            string faction = step.Attributes.TryGetValue("faction", out string rawFaction)
                ? context.ResolveString(rawFaction) : null;
            if (rawFaction != null && faction != "none" && faction != "player")
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "<SpawnThing faction> accepts only 'none' or 'player'.");

            JsonObject spawned = await ThingSemanticService.SpawnAsync(
                runtime,
                defName,
                context.ResolveInt(step.Attributes["x"], "<SpawnThing x>"),
                context.ResolveInt(step.Attributes["z"], "<SpawnThing z>"),
                stack,
                ct, factionless: faction == "none");

            if (faction != "player") return spawned;

            string thingId = SemanticJson.GetString(spawned, "thingId");
            if (string.IsNullOrWhiteSpace(thingId))
            {
                throw new SemanticException(
                    SemanticErrorKind.SpawnVerificationFailed,
                    "SpawnThing faction setup requires a stable thingId from the created resource.",
                    spawned);
            }

            IOwnedThingFixtureRuntime fixture = AgentOwnedThingFixtureRuntime.Resolve(runtime);
            JsonObject prepared = SemanticJson.ResultObject(
                await fixture.SetOwnedThingPlayerFactionAsync(thingId, defName, ct),
                "set_owned_thing_player_faction returned a non-object result.");
            if (SemanticJson.GetBool(prepared, "success") != true ||
                SemanticJson.GetBool(prepared, "playerFaction") != true ||
                !string.Equals(SemanticJson.GetString(prepared, "thingId"), thingId, StringComparison.Ordinal) ||
                !string.Equals(SemanticJson.GetString(prepared, "resolvedDefName"), defName, StringComparison.Ordinal))
            {
                JsonObject error = SemanticJson.GetObject(prepared, "error");
                throw new SemanticException(
                    SemanticErrorKind.SpawnVerificationFailed,
                    "Harness-owned Thing player-faction fixture failed: " +
                    (SemanticJson.GetString(error, "code") ?? "Unknown") + " - " +
                    (SemanticJson.GetString(error, "message") ?? "no message"),
                    prepared);
            }

            spawned.Add("faction", "player");
            spawned.Add("factionDefName", SemanticJson.GetString(prepared, "factionDefName"));
            spawned.Add("factionVerified", true);
            spawned.Add("fixtureChangedFaction", SemanticJson.GetBool(prepared, "changed") ?? false);
            return spawned;
        }

        private static async Task<object> RemoveOwnedThing(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
            => await SpawnThingRecoveryAdapter.RemoveOwnedAsync(runtime, context, context.ResolveString(step.Attributes["thingId"]), ct);

        private static async Task<object> SpawnCorpse(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            string mapId = context.ResolveString(step.Attributes["mapId"]);
            string kind = context.ResolveString(step.Attributes["pawnKindDefName"]);
            int x = context.ResolveInt(step.Attributes["x"], "<SpawnCorpse x>");
            int z = context.ResolveInt(step.Attributes["z"], "<SpawnCorpse z>");
            var args = new JsonObject();
            args.Add("mapId", mapId);
            args.Add("pawnKindDefName", kind);
            args.Add("x", x);
            args.Add("z", z);
            JsonObject result = await PlanNativeTool.CallAsync(runtime, "rimautotest/spawn_corpse", args, ct);
            JsonObject position = SemanticJson.GetObject(result, "position");
            if (result.FirstDuplicateName() != null || position?.FirstDuplicateName() != null ||
                SemanticJson.GetString(result, "mapId") != mapId || SemanticJson.GetString(result, "pawnKindDefName") != kind ||
                SemanticJson.GetInt(position, "x") != x || SemanticJson.GetInt(position, "z") != z ||
                string.IsNullOrWhiteSpace(SemanticJson.GetString(result, "thingId")) ||
                string.IsNullOrWhiteSpace(SemanticJson.GetString(result, "pawnId")) ||
                string.IsNullOrWhiteSpace(SemanticJson.GetString(result, "defName")) ||
                SemanticJson.GetBool(result, "dead") != true || SemanticJson.GetBool(result, "forbidden") != true)
                throw new SemanticException(SemanticErrorKind.SpawnVerificationFailed,
                    "SpawnCorpse did not return the requested map, cell and dead forbidden pawn identity.", result);
            return result;
        }

        internal static async Task<object> SaveScenario(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            bool captureReceipt = step.Attributes.TryGetValue("captureReceipt", out string raw) &&
                context.ResolveBool(raw, "<SaveScenario captureReceipt>");
            JsonObject output = await ScenarioSemanticService.SaveAsync(runtime, context.ResolveString(step.Attributes["name"]), ct, captureReceipt);
            if (captureReceipt) context.SnapshotDomain.RecordSave(output);
            return output;
        }

        internal static async Task<object> LoadScenario(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            JsonObject expectedReceipt = null;
            if (step.Attributes.TryGetValue("expectedReceipt", out string raw))
            {
                expectedReceipt = context.ResolveValue(raw) as JsonObject ??
                    throw new TestPlanException(TestPlanErrorKind.StepError,
                        "<LoadScenario expectedReceipt> requires a save receipt object such as $saved.receipt.");
            }

            string saveName = context.ResolveString(step.Attributes["name"]);
            context.SnapshotDomain.BeginLoad();
            JsonObject output = await ScenarioSemanticService.LoadAsync(runtime, saveName, ct, expectedReceipt);
            context.SnapshotDomain.RecordLoad(expectedReceipt, output);
            return output;
        }
    }
}
