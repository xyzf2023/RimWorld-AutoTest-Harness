using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class PawnHealthTestPlanSteps
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("SnapshotPawnHealth", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Required("pawn", PlanAttrType.PawnOrRef)
                    .Optional("mapId", PlanAttrType.LiteralOrRef)
                    .Optional("maxEntries", PlanAttrType.IntOrRef)
                    .Optional("includeInstances", PlanAttrType.BoolOrRef)
                    .WithValidation((context, step) => ValidateBound(context, step, "maxEntries", 1, 1024))
                    .WithMutation(StepMutationMetadata.PureRead),
                Snapshot);
            registry.RegisterExecutable(
                new PlanStepSpec("ReadHediffInstances", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Required("evidence", PlanAttrType.LiteralOrRef)
                    .Optional("defName", PlanAttrType.LiteralOrRef)
                    .Optional("part", PlanAttrType.LiteralOrRef)
                    .Optional("hediffId", PlanAttrType.LiteralOrRef)
                    .Optional("requireUnique", PlanAttrType.BoolOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                ReadInstances);
            registry.RegisterExecutable(
                new PlanStepSpec("AssertHediffRemainingTicks", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Required("selection", PlanAttrType.LiteralOrRef)
                    .Required("min", PlanAttrType.IntOrRef)
                    .Required("max", PlanAttrType.IntOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                AssertRemainingTicks);
            registry.RegisterExecutable(
                new PlanStepSpec("DiffPawnHealth", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Required("before", PlanAttrType.LiteralOrRef)
                    .Required("after", PlanAttrType.LiteralOrRef)
                    .Optional("mode", PlanAttrType.LiteralOrRef)
                    .Optional("load", PlanAttrType.ValueOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                Diff);
            registry.RegisterExecutable(
                new PlanStepSpec("AssertPawnHealth", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .WithSingleGameRequest()
                    .Required("evidence", PlanAttrType.LiteralOrRef)
                    .Optional("scope", PlanAttrType.LiteralOrRef)
                    .Optional("defNames", PlanAttrType.LiteralOrRef)
                    .Optional("part", PlanAttrType.LiteralOrRef)
                    .Optional("include", PlanAttrType.LiteralOrRef)
                    .Optional("exclude", PlanAttrType.LiteralOrRef)
                    .Optional("uniqueBy", PlanAttrType.LiteralOrRef)
                    .Optional("minCount", PlanAttrType.IntOrRef)
                    .Optional("maxCount", PlanAttrType.IntOrRef)
                    .WithValidation(ValidateAssertion)
                    .WithMutation(StepMutationMetadata.PureRead),
                AssertHealth);
            registry.RegisterExecutable(
                new PlanStepSpec("CountLordHealth", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Required("lordId", PlanAttrType.LiteralOrRef)
                    .Required("defNames", PlanAttrType.LiteralOrRef)
                    .Optional("part", PlanAttrType.LiteralOrRef)
                    .Optional("mapId", PlanAttrType.LiteralOrRef)
                    .Optional("maxMembers", PlanAttrType.IntOrRef)
                    .WithValidation((context, step) => ValidateBound(context, step, "maxMembers", 1, 1024))
                    .WithMutation(StepMutationMetadata.PureRead),
                CountLord);
        }

        private static async Task<object> Snapshot(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            var arguments = new JsonObject();
            arguments.Add("pawnId", context.ResolvePawnId(step.Attributes["pawn"]));
            AddString(arguments, context, step, "mapId");
            AddInt(arguments, context, step, "maxEntries");
            bool instances = step.Attributes.TryGetValue("includeInstances", out string raw) &&
                context.ResolveBool(raw, "<SnapshotPawnHealth includeInstances>");
            if (instances) arguments.Add("includeInstances", true);
            JsonObject result = await PlanNativeTool.CallAsync(runtime, "rimautotest/snapshot_pawn_health", arguments, ct);
            string mapId = SemanticJson.GetString(arguments, "mapId");
            if (result.FirstDuplicateName() != null || SemanticJson.GetBool(result, "readOnly") != true ||
                SemanticJson.GetString(result, "pawnId") != SemanticJson.GetString(arguments, "pawnId") ||
                (mapId != null && SemanticJson.GetString(result, "mapId") != mapId))
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "Pawn health response does not match the requested observation.", result);
            if (SemanticJson.GetBool(result, "truncated") != false)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "Pawn health snapshot is incomplete. Observed occurrences: " + SemanticJson.GetInt(result, "totalCount") +
                    ". Returned occurrences: " + SemanticJson.GetInt(result, "returnedCount") + ".", result);
            if (instances && SemanticJson.GetBool(result, "instancesTruncated") != false)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "Complete Hediff instance details were requested but are unavailable.", result);
            return result;
        }

        private static async Task<object> ReadInstances(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            var arguments = new JsonObject();
            arguments.Add("evidence", Evidence(context, step, "evidence"));
            foreach (string name in new[] { "defName", "part", "hediffId" })
            {
                if (!step.Attributes.TryGetValue(name, out string raw)) continue;
                string value = ResolveLiteralOrRef(context, raw);
                if (string.IsNullOrWhiteSpace(value))
                    throw new TestPlanException(TestPlanErrorKind.StepError, "<ReadHediffInstances " + name + "> resolved to an empty selector.");
                arguments.Add(name, value);
            }
            if (step.Attributes.TryGetValue("requireUnique", out string unique))
                arguments.Add("requireUnique", context.ResolveBool(unique, "<ReadHediffInstances requireUnique>"));
            return await PlanNativeTool.CallAsync(runtime, "rimautotest/read_hediff_instances", arguments, ct);
        }

        private static Task<object> AssertRemainingTicks(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            JsonObject selection = Evidence(context, step, "selection");
            int min = context.ResolveInt(step.Attributes["min"], "<AssertHediffRemainingTicks min>");
            int max = context.ResolveInt(step.Attributes["max"], "<AssertHediffRemainingTicks max>");
            if (min > max)
                throw new TestPlanException(TestPlanErrorKind.StepError, "Minimum remaining ticks exceeds maximum.");
            JsonObject row = selection.TryGet("single", out JsonValue value) ? value as JsonObject : null;
            int? ticks = row == null ? null : SemanticJson.GetInt(row, "remainingTicks");
            if (SemanticJson.GetString(selection, "state") != "unique" || row == null ||
                SemanticJson.GetBool(row, "hasDisappearTimer") != true || !ticks.HasValue || ticks < min || ticks > max)
                throw new TestPlanException(TestPlanErrorKind.AssertionFailed,
                    "Expected a unique Hediff with remaining ticks in [" + min + ", " + max + "]. " + selection.ToJsonString());
            return Task.FromResult<object>(selection);
        }

        private static async Task<object> Diff(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            JsonObject before = Evidence(context, step, "before");
            JsonObject after = Evidence(context, step, "after");
            string mode = step.Attributes.TryGetValue("mode", out string rawMode)
                ? ResolveLiteralOrRef(context, rawMode) : "strictSameGame";
            JsonObject domain;
            if (mode == "recordedValues")
            {
                if (step.Attributes.ContainsKey("load"))
                    throw new TestPlanException(TestPlanErrorKind.StepError, "A load receipt requires verifiedReload mode.");
                domain = new JsonObject();
                domain.Add("mode", mode);
                domain.Add("verdict", "unverified");
                domain.Add("identityVerified", false);
            }
            else
                domain = SnapshotDomainTestPlanStep.Check(context, step, before, after);

            var arguments = new JsonObject();
            arguments.Add("before", before);
            arguments.Add("after", after);
            arguments.Add("mode", mode == "strictSameGame" ? "strictSameGame" : "recordedValues");
            JsonObject result = await PlanNativeTool.CallAsync(runtime, "rimautotest/diff_pawn_health", arguments, ct);
            VerifyDiff(before, after, result, mode);
            result.Add("domain", domain);
            return result;
        }

        internal static void VerifyDiff(JsonObject before, JsonObject after, JsonObject result, string mode)
        {
            string pawnId = SemanticJson.GetString(before, "pawnId");
            int? firstTick = SemanticJson.GetInt(before, "gameTick");
            int? lastTick = SemanticJson.GetInt(after, "gameTick");
            string basis = mode == "strictSameGame" ? "matchingGameFields" : "recordedValues";
            if (result.FirstDuplicateName() != null || result.TryGet("domain", out _) ||
                SemanticJson.GetBool(result, "success") != true || SemanticJson.GetBool(result, "readOnly") != true ||
                SemanticJson.GetBool(result, "truncated") != false || SemanticJson.GetString(result, "comparisonBasis") != basis ||
                string.IsNullOrWhiteSpace(pawnId) || SemanticJson.GetString(after, "pawnId") != pawnId ||
                SemanticJson.GetString(result, "pawnId") != pawnId ||
                !firstTick.HasValue || !lastTick.HasValue || SemanticJson.GetInt(result, "beforeGameTick") != firstTick ||
                SemanticJson.GetInt(result, "afterGameTick") != lastTick ||
                SemanticJson.GetString(result, "beforeGameId") != SemanticJson.GetString(before, "gameId") ||
                SemanticJson.GetString(result, "afterGameId") != SemanticJson.GetString(after, "gameId"))
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "Pawn health diff response does not match its input samples and comparison basis.", result);
        }

        private static async Task<object> AssertHealth(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            var arguments = new JsonObject();
            arguments.Add("evidence", Evidence(context, step, "evidence"));
            AddString(arguments, context, step, "scope");
            AddString(arguments, context, step, "part");
            AddString(arguments, context, step, "uniqueBy");
            AddDefNames(arguments, context, step, "defNames");
            AddDefNames(arguments, context, step, "include");
            AddDefNames(arguments, context, step, "exclude");
            AddInt(arguments, context, step, "minCount");
            AddInt(arguments, context, step, "maxCount");

            JsonObject result = await PlanNativeTool.CallAsync(runtime, "rimautotest/check_pawn_health", arguments, ct);
            bool? passed = SemanticJson.GetBool(result, "passed");
            if (!passed.HasValue)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "Pawn health check returned no pass/fail result.", result);
            if (!passed.Value)
                throw new TestPlanException(TestPlanErrorKind.AssertionFailed,
                    "AssertPawnHealth failed. " + result.ToJsonString());
            return result;
        }

        private static async Task<object> CountLord(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            var arguments = new JsonObject();
            AddString(arguments, context, step, "lordId");
            AddString(arguments, context, step, "part");
            AddString(arguments, context, step, "mapId");
            AddDefNames(arguments, context, step, "defNames");
            AddInt(arguments, context, step, "maxMembers");
            return await PlanNativeTool.CallAsync(runtime, "rimautotest/count_lord_health", arguments, ct);
        }

        private static JsonObject Evidence(TestPlanContext context, TestStepModel step, string name)
        {
            return context.ResolveValue(step.Attributes[name]) as JsonObject
                ?? throw new TestPlanException(TestPlanErrorKind.StepError, "<" + step.ElementName + " " + name +
                    "> must reference structured pawn health evidence.");
        }

        private static void AddString(JsonObject arguments, TestPlanContext context, TestStepModel step, string name)
        {
            if (step.Attributes.TryGetValue(name, out string raw))
                arguments.Add(name, ResolveLiteralOrRef(context, raw));
        }

        private static void AddInt(JsonObject arguments, TestPlanContext context, TestStepModel step, string name)
        {
            if (step.Attributes.TryGetValue(name, out string raw))
                arguments.Add(name, context.ResolveInt(raw, "<" + step.ElementName + " " + name + ">"));
        }

        private static void AddDefNames(JsonObject arguments, TestPlanContext context, TestStepModel step, string name)
        {
            if (!step.Attributes.TryGetValue(name, out string raw))
                return;
            string csv = ResolveLiteralOrRef(context, raw);
            if (csv == null)
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "<" + step.ElementName + " " + name + "> must resolve to comma-delimited Hediff Def names.");
            var names = new JsonArray();
            foreach (string item in csv.Split(','))
                names.Add(new JsonString(item.Trim()));
            arguments.Add(name, names);
        }

        private static string ResolveLiteralOrRef(TestPlanContext context, string raw)
        {
            return raw.StartsWith("$", StringComparison.Ordinal) ? context.ResolveString(raw) : raw;
        }

        private static void ValidateAssertion(TestPlanStepValidationContext context, TestStepModel step)
        {
            var attributes = step.Attributes;
            if (!attributes.ContainsKey("include") && !attributes.ContainsKey("exclude") && !attributes.ContainsKey("uniqueBy") &&
                !attributes.ContainsKey("minCount") && !attributes.ContainsKey("maxCount"))
                context.Error("<AssertPawnHealth> requires include, exclude, uniqueBy, minCount, or maxCount.");
            ValidateBound(context, step, "minCount", 0, int.MaxValue);
            ValidateBound(context, step, "maxCount", 0, int.MaxValue);
            if (attributes.TryGetValue("minCount", out string min) && TestPlanValidator.TryParseInt(min, out long minValue) &&
                attributes.TryGetValue("maxCount", out string max) && TestPlanValidator.TryParseInt(max, out long maxValue) &&
                minValue > maxValue)
                context.Error("<AssertPawnHealth minCount> must not exceed maxCount in TestCase '" + context.CaseId + "'.");
        }

        private static void ValidateBound(
            TestPlanStepValidationContext context, TestStepModel step, string name, int minimum, int maximum)
        {
            if (step.Attributes.TryGetValue(name, out string raw) && TestPlanValidator.TryParseInt(raw, out long value) &&
                (value < minimum || value > maximum))
                context.Error("<" + step.ElementName + " " + name + "> must be " + minimum + ".." + maximum +
                    " in TestCase '" + context.CaseId + "'.");
        }
    }
}
