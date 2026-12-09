using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class TargeterTestPlanSteps
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("SnapshotTargeterState", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithMutation(StepMutationMetadata.PureRead),
                SnapshotTargeterState);

            registry.RegisterExecutable(
                new PlanStepSpec("ChooseLoadedWorldMap", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Optional("worldObjectId", PlanAttrType.LiteralOrRef)
                    .Optional("mapId", PlanAttrType.LiteralOrRef)
                    .Optional("timeoutMs", PlanAttrType.IntOrRef)
                    .WithValidation(ValidateChooseLoadedWorldMap)
                    .WithMutation(ArbitraryTargetMutation()),
                ChooseLoadedWorldMap);

            registry.RegisterExecutable(
                new PlanStepSpec("ClickMapTargetCell", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Optional("mapId", PlanAttrType.LiteralOrRef)
                    .Optional("sessionId", PlanAttrType.LiteralOrRef)
                    .Optional("entityId", PlanAttrType.LiteralOrRef)
                    .Optional("x", PlanAttrType.IntOrRef)
                    .Optional("z", PlanAttrType.IntOrRef)
                    .Optional("timeoutMs", PlanAttrType.IntOrRef)
                    .Optional("expectedAccepted", PlanAttrType.BoolOrRef)
                    .WithValidation(ValidateMapClick)
                    .WithMutation(ArbitraryTargetMutation()),
                ClickMapTargetCell);

            registry.RegisterExecutable(
                new PlanStepSpec("ClickWorldTarget", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Optional("sessionId", PlanAttrType.LiteralOrRef)
                    .Optional("tileId", PlanAttrType.IntOrRef)
                    .Optional("layerId", PlanAttrType.IntOrRef)
                    .Optional("worldObjectId", PlanAttrType.LiteralOrRef)
                    .Optional("timeoutMs", PlanAttrType.IntOrRef)
                    .Optional("expectedAccepted", PlanAttrType.BoolOrRef)
                    .WithValidation(ValidateWorldClick)
                    .WithMutation(ArbitraryTargetMutation()),
                ClickWorldTarget);

            registry.RegisterExecutable(
                new PlanStepSpec("CancelCurrentTargeter", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Optional("expectedOwner", PlanAttrType.LiteralOrRef)
                    .Optional("mapId", PlanAttrType.LiteralOrRef)
                    .Optional("sessionId", PlanAttrType.LiteralOrRef)
                    .WithValidation(ValidateCancel)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.Ui | MutationDomain.Map | MutationDomain.World,
                        ResidueRisk.Low,
                        RecoveryCapability.NormalizeUi,
                        ResourceEffect.None)),
                CancelCurrentTargeter);

            registry.RegisterPredicate(
                new PlanStepSpec("TargeterState", TestPlanStepKind.Predicate, TestPlanResultPolicy.Forbidden)
                    .Optional("owner", PlanAttrType.LiteralOrRef)
                    .Optional("mapId", PlanAttrType.LiteralOrRef)
                    .Optional("sessionId", PlanAttrType.LiteralOrRef)
                    .Optional("worldTargeting", PlanAttrType.BoolOrRef)
                    .Optional("mapTargeting", PlanAttrType.BoolOrRef)
                    .Optional("anyTargeting", PlanAttrType.BoolOrRef)
                    .WithValidation(ValidateTargeterState)
                    .WithMutation(StepMutationMetadata.PureRead),
                TargeterState);
        }

        private static StepMutationMetadata ArbitraryTargetMutation()
        {
            return new StepMutationMetadata(
                MutationDomain.Ui | MutationDomain.Map | MutationDomain.World | MutationDomain.Unknown,
                ResidueRisk.Unknown,
                RecoveryCapability.None,
                ResourceEffect.Unknown);
        }

        private static void ValidateChooseLoadedWorldMap(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            if (step.Attributes.ContainsKey("worldObjectId") && step.Attributes.ContainsKey("mapId"))
            {
                context.Error("<ChooseLoadedWorldMap> accepts at most one of worldObjectId/mapId in TestCase '" +
                    context.CaseId + "'.");
            }
            ValidateNonBlankLiteral(context, step, "worldObjectId");
            ValidateNonBlankLiteral(context, step, "mapId");
            ValidateLiteralRange(context, step, "timeoutMs", 250, 60000);
        }

        private static void ValidateMapBinding(TestPlanStepValidationContext context, TestStepModel step)
        {
            ValidateNonBlankLiteral(context, step, "mapId");
            ValidateNonBlankLiteral(context, step, "sessionId");
        }

        private static void ValidateMapClick(TestPlanStepValidationContext context, TestStepModel step)
        {
            bool x = step.Attributes.ContainsKey("x");
            bool z = step.Attributes.ContainsKey("z");
            bool entity = step.Attributes.ContainsKey("entityId");
            if (x != z || entity == x)
                context.Error("<ClickMapTargetCell> requires x and z together or one entityId in TestCase '" +
                    context.CaseId + "'.");
            ValidateMapBinding(context, step);
            ValidateNonBlankLiteral(context, step, "entityId");
            ValidateLiteralRange(context, step, "timeoutMs", 250, 60000);
        }

        private static void ValidateTargeterState(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            ValidateMapBinding(context, step);
            ValidateNonBlankLiteral(context, step, "owner");
            if (!step.Attributes.ContainsKey("mapId") &&
                !step.Attributes.ContainsKey("sessionId") &&
                !step.Attributes.ContainsKey("owner") &&
                !step.Attributes.ContainsKey("worldTargeting") &&
                !step.Attributes.ContainsKey("mapTargeting") &&
                !step.Attributes.ContainsKey("anyTargeting"))
            {
                context.Error("<TargeterState> requires at least one expected state in TestCase '" +
                    context.CaseId + "'.");
            }
        }

        private static void ValidateWorldClick(TestPlanStepValidationContext context, TestStepModel step)
        {
            bool hasTile = step.Attributes.ContainsKey("tileId");
            bool hasLayer = step.Attributes.ContainsKey("layerId");
            bool hasObject = step.Attributes.ContainsKey("worldObjectId");
            if (hasTile != hasLayer || hasObject == hasTile)
                context.Error("<ClickWorldTarget> requires either tileId with layerId or worldObjectId in TestCase '" +
                    context.CaseId + "'.");
            ValidateNonBlankLiteral(context, step, "worldObjectId");
            ValidateNonBlankLiteral(context, step, "sessionId");
            ValidateLiteralRange(context, step, "tileId", 0, int.MaxValue);
            ValidateLiteralRange(context, step, "layerId", 0, int.MaxValue);
            ValidateLiteralRange(context, step, "timeoutMs", 250, 60000);
        }

        private static void ValidateCancel(TestPlanStepValidationContext context, TestStepModel step)
        {
            ValidateMapBinding(context, step);
            if (!step.Attributes.TryGetValue("expectedOwner", out string owner) ||
                owner.StartsWith("$", StringComparison.Ordinal)) return;
            if (owner != "map" && owner != "world")
                context.Error("<CancelCurrentTargeter expectedOwner> requires map or world in TestCase '" +
                    context.CaseId + "'.");
            if (owner == "world" && step.Attributes.ContainsKey("mapId"))
                context.Error("<CancelCurrentTargeter> cannot bind a world targeter to mapId in TestCase '" +
                    context.CaseId + "'.");
        }

        private static void ValidateNonBlankLiteral(
            TestPlanStepValidationContext context,
            TestStepModel step,
            string name)
        {
            string raw;
            if (step.Attributes.TryGetValue(name, out raw) &&
                !raw.StartsWith("$", StringComparison.Ordinal) &&
                string.IsNullOrWhiteSpace(raw))
            {
                context.Error("<" + step.ElementName + " " + name +
                    "> must not be blank in TestCase '" + context.CaseId + "'.");
            }
        }

        private static void ValidateLiteralRange(
            TestPlanStepValidationContext context,
            TestStepModel step,
            string name,
            int min,
            int max)
        {
            string raw;
            int value;
            if (step.Attributes.TryGetValue(name, out raw) &&
                !raw.StartsWith("$", StringComparison.Ordinal) &&
                int.TryParse(raw, out value) && (value < min || value > max))
            {
                context.Error("<" + step.ElementName + " " + name + "> must be " + min + ".." + max +
                    " in TestCase '" + context.CaseId + "'.");
            }
        }

        private static async Task<object> SnapshotTargeterState(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            return await TargeterSemanticService.SnapshotAsync(runtime, cancellationToken);
        }

        private static async Task<object> ChooseLoadedWorldMap(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            string worldObjectId = step.Attributes.ContainsKey("worldObjectId")
                ? context.ResolveString(step.Attributes["worldObjectId"])
                : null;
            string mapId = step.Attributes.ContainsKey("mapId")
                ? context.ResolveString(step.Attributes["mapId"])
                : null;
            int timeoutMs = step.Attributes.ContainsKey("timeoutMs")
                ? context.ResolveInt(step.Attributes["timeoutMs"], "<ChooseLoadedWorldMap timeoutMs>")
                : 10000;
            if (timeoutMs < 250 || timeoutMs > 60000)
            {
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "<ChooseLoadedWorldMap timeoutMs> must resolve to 250..60000.");
            }
            return await TargeterSemanticService.ChooseLoadedWorldMapAsync(
                runtime, worldObjectId, mapId, timeoutMs, cancellationToken);
        }

        private static async Task<object> ClickMapTargetCell(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            int? x = step.Attributes.ContainsKey("x")
                ? context.ResolveInt(step.Attributes["x"], "<ClickMapTargetCell x>") : (int?)null;
            int? z = step.Attributes.ContainsKey("z")
                ? context.ResolveInt(step.Attributes["z"], "<ClickMapTargetCell z>") : (int?)null;
            int timeoutMs = step.Attributes.ContainsKey("timeoutMs")
                ? context.ResolveInt(step.Attributes["timeoutMs"], "<ClickMapTargetCell timeoutMs>") : 10000;
            if (timeoutMs < 250 || timeoutMs > 60000)
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "<ClickMapTargetCell timeoutMs> must resolve to 250..60000.");
            bool expectedAccepted = !step.Attributes.ContainsKey("expectedAccepted") ||
                context.ResolveBool(step.Attributes["expectedAccepted"], "<ClickMapTargetCell expectedAccepted>");
            return await TargeterSemanticService.ClickMapTargetCellAsync(
                runtime, OptionalId(context, step, "mapId"), OptionalId(context, step, "sessionId"),
                x, z, OptionalId(context, step, "entityId"), expectedAccepted, timeoutMs, cancellationToken);
        }

        private static async Task<object> CancelCurrentTargeter(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            string owner = OptionalId(context, step, "expectedOwner");
            string mapId = OptionalId(context, step, "mapId");
            if (owner != null && owner != "map" && owner != "world")
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "<CancelCurrentTargeter expectedOwner> must resolve to map or world.");
            if (owner == "world" && mapId != null)
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "<CancelCurrentTargeter> cannot bind a world targeter to mapId.");
            return await TargeterSemanticService.CancelAsync(runtime, owner, mapId,
                OptionalId(context, step, "sessionId"), cancellationToken);
        }

        private static async Task<object> ClickWorldTarget(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step,
            CancellationToken cancellationToken)
        {
            int? tileId = step.Attributes.TryGetValue("tileId", out string tile)
                ? context.ResolveInt(tile, "<ClickWorldTarget tileId>") : (int?)null;
            int? layerId = step.Attributes.TryGetValue("layerId", out string layer)
                ? context.ResolveInt(layer, "<ClickWorldTarget layerId>") : (int?)null;
            if (tileId < 0 || layerId < 0)
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "<ClickWorldTarget> tileId and layerId must resolve to nonnegative integers.");
            int timeoutMs = step.Attributes.TryGetValue("timeoutMs", out string timeout)
                ? context.ResolveInt(timeout, "<ClickWorldTarget timeoutMs>") : 10000;
            if (timeoutMs < 250 || timeoutMs > 60000)
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "<ClickWorldTarget timeoutMs> must resolve to 250..60000.");
            bool expectedAccepted = !step.Attributes.TryGetValue("expectedAccepted", out string expected) ||
                context.ResolveBool(expected, "<ClickWorldTarget expectedAccepted>");
            return await TargeterSemanticService.ClickWorldTargetAsync(
                runtime, OptionalId(context, step, "sessionId"), tileId, layerId, OptionalId(context, step, "worldObjectId"),
                expectedAccepted, timeoutMs, cancellationToken);
        }

        private static string OptionalId(TestPlanContext context, TestStepModel step, string name)
        {
            if (!step.Attributes.TryGetValue(name, out string raw)) return null;
            string value = context.ResolveString(raw);
            if (string.IsNullOrWhiteSpace(value))
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "<" + step.ElementName + " " + name + "> resolved to a blank value.");
            return value;
        }

        private static async Task<TestPlanPredicateObservation> TargeterState(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            JsonObject state = await TargeterSemanticService.SnapshotAsync(runtime, cancellationToken);
            bool satisfied = true;
            string summary = "targeter";
            satisfied &= Match(context, step, state, "worldTargeting", ref summary);
            satisfied &= Match(context, step, state, "mapTargeting", ref summary);
            satisfied &= Match(context, step, state, "anyTargeting", ref summary);
            foreach (string name in new[] { "owner", "mapId", "sessionId" })
            {
                string expected = OptionalId(context, step, name);
                if (expected == null) continue;
                string actual = SemanticJson.GetString(state, name);
                satisfied &= expected == actual;
                if (name == "owner" && expected == "world")
                {
                    bool bound = WorldTargeterEvidence.HasWorldSession(state);
                    satisfied &= bound;
                    summary += " worldSessionBound=" + bound;
                }
                if (name == "owner" && expected == "none")
                    satisfied &= IsIdle(state, ref summary);
                summary += " " + name + "=" + actual + " expected=" + expected;
            }
            return new TestPlanPredicateObservation { Satisfied = satisfied, Summary = summary };
        }

        private static bool Match(
            TestPlanContext context,
            TestStepModel step,
            JsonObject state,
            string name,
            ref string summary)
        {
            if (!step.Attributes.ContainsKey(name)) return true;
            if (name == "worldTargeting" && SemanticJson.GetBool(state, "targeterStateReadable") != true)
            {
                summary += " world targeter state unavailable";
                return false;
            }
            bool expected = context.ResolveBool(step.Attributes[name], "<TargeterState " + name + ">");
            if (name == "anyTargeting" && !expected) return IsIdle(state, ref summary);
            bool? actual = SemanticJson.GetBool(state, name);
            summary += " " + name + "=" + actual + " expected=" + expected;
            return actual == expected;
        }

        private static bool IsIdle(JsonObject state, ref string summary)
        {
            bool idle = SemanticJson.GetBool(state, "targeterStateReadable") == true &&
                MapTargeterEvidence.HasOwner(state, "none") && MapTargeterEvidence.IsExplicitNull(state, "sessionId");
            summary += " idleVerified=" + idle;
            return idle;
        }
    }
}
