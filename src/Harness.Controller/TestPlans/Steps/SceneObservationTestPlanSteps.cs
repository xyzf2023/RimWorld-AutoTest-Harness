using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class SceneObservationTestPlanSteps
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            HeldThingsTestPlanSteps.Register(registry);
            SceneEntityDiffTestPlanStep.Register(registry);
            registry.RegisterExecutable(
                new PlanStepSpec("SnapshotScene", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Optional("scope", PlanAttrType.LiteralOrRef)
                    .Optional("category", PlanAttrType.LiteralOrRef)
                    .Optional("mapId", PlanAttrType.LiteralOrRef)
                    .Optional("entityId", PlanAttrType.LiteralOrRef)
                    .Optional("factionDefName", PlanAttrType.LiteralOrRef)
                    .Optional("centerX", PlanAttrType.IntOrRef)
                    .Optional("centerZ", PlanAttrType.IntOrRef)
                    .Optional("radius", PlanAttrType.IntOrRef)
                    .Optional("maxEntries", PlanAttrType.IntOrRef)
                    .WithValidation(ValidateSnapshotScene)
                    .WithMutation(StepMutationMetadata.PureRead),
                SnapshotScene);

            registry.RegisterExecutable(
                new PlanStepSpec("DiscoverStateSurface", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Required("assembly", PlanAttrType.LiteralOrRef)
                    .Optional("scope", PlanAttrType.LiteralOrRef)
                    .Optional("query", PlanAttrType.LiteralOrRef)
                    .Optional("maxTypes", PlanAttrType.IntOrRef)
                    .Optional("maxMembers", PlanAttrType.IntOrRef)
                    .WithValidation(ValidateDiscoverStateSurface)
                    .WithMutation(StepMutationMetadata.PureRead),
                DiscoverStateSurface);

            registry.RegisterExecutable(
                new PlanStepSpec("SnapshotStateSurface", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Required("assembly", PlanAttrType.LiteralOrRef)
                    .Optional("scope", PlanAttrType.LiteralOrRef)
                    .Optional("query", PlanAttrType.LiteralOrRef)
                    .Optional("maxEntries", PlanAttrType.IntOrRef)
                    .WithValidation(ValidateSnapshotStateSurface)
                    .WithMutation(StepMutationMetadata.PureRead),
                SnapshotStateSurface);
        }

        private static void ValidateSnapshotScene(TestPlanStepValidationContext context, TestStepModel step)
        {
            bool hasX = step.Attributes.ContainsKey("centerX");
            bool hasZ = step.Attributes.ContainsKey("centerZ");
            bool hasRadius = step.Attributes.ContainsKey("radius");
            if (hasX != hasZ || hasRadius != hasX)
            {
                context.Error("<SnapshotScene> region requires centerX, centerZ, and radius together in TestCase '" +
                    context.CaseId + "'.");
            }

            int literal;
            string raw;
            if (step.Attributes.TryGetValue("radius", out raw) &&
                !raw.StartsWith("$", StringComparison.Ordinal) &&
                int.TryParse(raw, out literal) && literal < 0)
                context.Error("<SnapshotScene radius> must be non-negative in TestCase '" + context.CaseId + "'.");
            if (step.Attributes.TryGetValue("maxEntries", out raw) &&
                !raw.StartsWith("$", StringComparison.Ordinal) &&
                int.TryParse(raw, out literal) && (literal <= 0 || literal > 4096))
                context.Error("<SnapshotScene maxEntries> must be 1..4096 in TestCase '" + context.CaseId + "'.");
        }

        private static void ValidateDiscoverStateSurface(TestPlanStepValidationContext context, TestStepModel step)
        {
            ValidateScopeLiteral(context, step, "DiscoverStateSurface", false);
            ValidateBoundedLiteral(context, step, "DiscoverStateSurface", "maxTypes", 1, 256);
            ValidateBoundedLiteral(context, step, "DiscoverStateSurface", "maxMembers", 1, 4096);
        }

        private static void ValidateSnapshotStateSurface(TestPlanStepValidationContext context, TestStepModel step)
        {
            ValidateScopeLiteral(context, step, "SnapshotStateSurface", true);
            ValidateBoundedLiteral(context, step, "SnapshotStateSurface", "maxEntries", 1, 2048);
        }

        private static void ValidateScopeLiteral(
            TestPlanStepValidationContext context,
            TestStepModel step,
            string element,
            bool sampling)
        {
            string raw;
            if (!step.Attributes.TryGetValue("scope", out raw) || raw.StartsWith("$", StringComparison.Ordinal))
                return;

            string value = raw.Trim().ToLowerInvariant();
            bool valid = sampling
                ? value == "game_component"
                : value == "all" || value == "game_component" || value == "world_component" ||
                  value == "map_component" || value == "comp";
            if (!valid)
            {
                context.Error("<" + element + " scope> is invalid in TestCase '" + context.CaseId + "'.");
            }
        }

        private static void ValidateBoundedLiteral(
            TestPlanStepValidationContext context,
            TestStepModel step,
            string element,
            string name,
            int minimum,
            int maximum)
        {
            string raw;
            int value;
            if (!step.Attributes.TryGetValue(name, out raw) || raw.StartsWith("$", StringComparison.Ordinal))
                return;
            if (int.TryParse(raw, out value) && (value < minimum || value > maximum))
            {
                context.Error("<" + element + " " + name + "> must be " + minimum + ".." + maximum +
                    " in TestCase '" + context.CaseId + "'.");
            }
        }

        private static async Task<object> SnapshotScene(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            ISceneObservationRuntime scene = AgentSceneObservationRuntime.Resolve(runtime);
            string scope = NormalizedSelector(OptionalString(context, step, "scope"), "map");
            string category = NormalizedSelector(OptionalString(context, step, "category"), "all");
            string faction = OptionalString(context, step, "factionDefName");
            faction = string.IsNullOrWhiteSpace(faction) ? null : faction.Trim();
            int? centerX = OptionalInt(context, step, "centerX", "SnapshotScene");
            int? centerZ = OptionalInt(context, step, "centerZ", "SnapshotScene");
            int? radius = OptionalInt(context, step, "radius", "SnapshotScene");
            int maxEntries = OptionalInt(context, step, "maxEntries", "SnapshotScene") ?? 2048;
            string mapId = OptionalIdentity(context, step, "mapId");
            string entityId = OptionalIdentity(context, step, "entityId");
            JsonObject result = SemanticJson.ResultObject(
                await scene.SnapshotSceneAsync(
                    scope,
                    category,
                    faction,
                    centerX,
                    centerZ,
                    radius,
                    maxEntries,
                    mapId,
                    entityId,
                    cancellationToken),
                "snapshot_scene returned a non-object payload.");
            if (SemanticJson.GetBool(result, "success") != true)
            {
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Generic scene snapshot failed.",
                    result);
            }
            if (SemanticJson.GetBool(result, "truncated") == true)
            {
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Generic scene snapshot truncated; raise maxEntries or narrow the selector.",
                    result);
            }
            // 已回显的选择条件必须属于本次请求；旧快照缺字段仍可直接读，差分时另查完整性。
            CheckSelectorEcho(result, "scope", scope);
            CheckSelectorEcho(result, "category", category);
            CheckSelectorEcho(result, "factionDefName", faction);
            CheckSelectorEcho(result, "entityId", entityId);
            CheckSelectorEcho(result, "centerX", centerX);
            CheckSelectorEcho(result, "centerZ", centerZ);
            CheckSelectorEcho(result, "radius", radius);
            if (scope == "map" && mapId == null && result.TryGet("currentMapId", out _))
                CheckSelectorEcho(result, "mapId", SemanticJson.GetString(result, "currentMapId"));
            if (maxEntries > 0 && SemanticJson.GetInt(result, "returnedCount") > maxEntries)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "Scene exceeded the requested maxEntries.", result);
            if (entityId != null)
            {
                JsonArray entities = result.TryGet("entities", out JsonValue rows) ? rows as JsonArray : null;
                JsonObject hit = entities?.Count == 1 ? entities[0] as JsonObject : null;
                result.TryGet("firstEntity", out JsonValue first);
                if (SemanticJson.GetString(result, "entityId") != entityId ||
                    SemanticJson.GetBool(result, "readOnly") != true || SemanticJson.GetBool(result, "truncated") != false ||
                    entities == null || entities.Count > 1 || SemanticJson.GetInt(result, "totalCount") != entities.Count ||
                    (entities.Count == 0 && first != null && !first.IsNull) ||
                    (entities.Count == 1 && (SemanticJson.GetString(hit, "entityId") != entityId ||
                        (mapId != null && scope.Trim().Equals("map", StringComparison.OrdinalIgnoreCase) && !MatchesMap(mapId, hit)) ||
                        first?.ToJsonString() != hit.ToJsonString())))
                    throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                        "Scene did not attest an exact, complete sample for entity '" + entityId + "'.", result);
            }
            if (mapId != null && !MatchesMap(mapId, result))
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "Scene returned a different map for '" + mapId + "'.", result);
            return result;
        }

        private static string NormalizedSelector(string value, string fallback)
        {
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim().ToLowerInvariant();
        }

        private static void CheckSelectorEcho(JsonObject result, string field, object expected)
        {
            if (result.TryGet(field, out JsonValue actual) &&
                actual.ToJsonString() != JsonValue.FromObject(expected).ToJsonString())
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "Scene returned a different " + field + " for the requested selector.", result);
        }

        private static async Task<object> DiscoverStateSurface(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            IStateSurfaceRuntime state = AgentStateSurfaceRuntime.Resolve(runtime);
            string assembly = context.ResolveString(step.Attributes["assembly"]);
            JsonObject result = SemanticJson.ResultObject(
                await state.DiscoverStateSurfaceAsync(
                    assembly,
                    OptionalString(context, step, "scope") ?? "all",
                    OptionalString(context, step, "query"),
                    OptionalInt(context, step, "maxTypes", "DiscoverStateSurface") ?? 128,
                    OptionalInt(context, step, "maxMembers", "DiscoverStateSurface") ?? 2048,
                    cancellationToken),
                "discover_state_surface returned a non-object payload.");
            RequireSuccessfulCompleteStateSurface(result, "Adaptive state-surface discovery");
            return result;
        }

        private static async Task<object> SnapshotStateSurface(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            IStateSurfaceRuntime state = AgentStateSurfaceRuntime.Resolve(runtime);
            string assembly = context.ResolveString(step.Attributes["assembly"]);
            JsonObject result = SemanticJson.ResultObject(
                await state.SnapshotStateSurfaceAsync(
                    assembly,
                    OptionalString(context, step, "scope") ?? "game_component",
                    OptionalString(context, step, "query"),
                    OptionalInt(context, step, "maxEntries", "SnapshotStateSurface") ?? 512,
                    cancellationToken),
                "snapshot_state_surface returned a non-object payload.");
            RequireSuccessfulCompleteStateSurface(result, "Adaptive state-surface snapshot");
            return result;
        }

        private static void RequireSuccessfulCompleteStateSurface(JsonObject result, string label)
        {
            if (SemanticJson.GetBool(result, "success") != true)
            {
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    label + " failed.",
                    result);
            }
            if (SemanticJson.GetBool(result, "readOnly") != true)
            {
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    label + " did not attest readOnly=true.",
                    result);
            }
            if (SemanticJson.GetBool(result, "truncated") == true)
            {
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    label + " truncated; raise the bounded limit or narrow assembly/scope/query.",
                    result);
            }
        }

        private static string OptionalString(TestPlanContext context, TestStepModel step, string name)
        {
            return step.Attributes.ContainsKey(name) ? context.ResolveString(step.Attributes[name]) : null;
        }

        internal static bool MatchesMap(string requested, JsonObject result)
        {
            string suffix = requested.Trim();
            if (suffix.StartsWith("Map_", StringComparison.Ordinal)) suffix = suffix.Substring(4);
            return int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) &&
                SemanticJson.GetString(result, "mapId") == "Map_" + id.ToString(CultureInfo.InvariantCulture);
        }

        private static string OptionalIdentity(TestPlanContext context, TestStepModel step, string name)
        {
            string value = OptionalString(context, step, name);
            if (step.Attributes.ContainsKey(name) && string.IsNullOrWhiteSpace(value))
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "<SnapshotScene " + name + "> must resolve to a non-empty stable ID.");
            return value;
        }

        private static int? OptionalInt(TestPlanContext context, TestStepModel step, string name, string element)
        {
            return step.Attributes.ContainsKey(name)
                ? (int?)context.ResolveInt(step.Attributes[name], "<" + element + " " + name + ">")
                : null;
        }
    }
}
