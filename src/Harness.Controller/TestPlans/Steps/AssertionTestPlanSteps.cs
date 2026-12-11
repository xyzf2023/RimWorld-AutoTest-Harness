using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class AssertionTestPlanSteps
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("AssertTrue", TestPlanStepKind.Executable, TestPlanResultPolicy.Forbidden)
                    .Required("value", PlanAttrType.BoolOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                AssertTrue);
            registry.RegisterExecutable(
                new PlanStepSpec("AssertFalse", TestPlanStepKind.Executable, TestPlanResultPolicy.Forbidden)
                    .Required("value", PlanAttrType.BoolOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                AssertFalse);
            registry.RegisterExecutable(
                new PlanStepSpec("AssertEquals", TestPlanStepKind.Executable, TestPlanResultPolicy.Forbidden)
                    .Required("actual", PlanAttrType.ValueOrRef)
                    .Required("expected", PlanAttrType.ValueOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                AssertEquals);
            registry.RegisterExecutable(
                new PlanStepSpec("AssertNumberInRange", TestPlanStepKind.Executable, TestPlanResultPolicy.Forbidden)
                    .Required("actual", PlanAttrType.ValueOrRef)
                    .Required("min", PlanAttrType.ValueOrRef)
                    .Required("max", PlanAttrType.ValueOrRef)
                    .WithValidation(ValidateNumberRange)
                    .WithMutation(StepMutationMetadata.PureRead),
                AssertNumberInRange);
            registry.RegisterExecutable(
                new PlanStepSpec("AssertPawnPosition", TestPlanStepKind.Executable, TestPlanResultPolicy.Forbidden)
                    .WithSingleGameRequest()
                    .Required("pawn", PlanAttrType.PawnOrRef)
                    .Required("x", PlanAttrType.IntOrRef)
                    .Required("z", PlanAttrType.IntOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                AssertPawnPosition);
            registry.RegisterExecutable(
                new PlanStepSpec("AssertThingAbsent", TestPlanStepKind.Executable, TestPlanResultPolicy.Forbidden)
                    .Required("thing", PlanAttrType.LiteralOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                AssertThingAbsent);
            registry.RegisterExecutable(
                new PlanStepSpec("AssertNoErrorLog", TestPlanStepKind.Executable, TestPlanResultPolicy.Forbidden)
                    .WithMutation(StepMutationMetadata.PureRead),
                AssertNoErrorLog);
        }

        internal static Task<object> AssertTrue(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            bool value = context.ResolveBool(step.Attributes["value"], "<AssertTrue value>");
            if (!value) throw Failed("AssertTrue failed: expected true, got false.");
            return Task.FromResult<object>(Result(true));
        }

        internal static Task<object> AssertFalse(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            bool value = context.ResolveBool(step.Attributes["value"], "<AssertFalse value>");
            if (value) throw Failed("AssertFalse failed: expected false, got true.");
            return Task.FromResult<object>(Result(false));
        }

        internal static Task<object> AssertEquals(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            object actual = context.ResolveValue(step.Attributes["actual"]);
            object expected = context.ResolveValue(step.Attributes["expected"]);
            if (!TestPlanValue.Equal(actual, expected))
                throw Failed("AssertEquals failed. Expected: " + TestPlanValue.Describe(expected) + " Actual: " + TestPlanValue.Describe(actual));
            return Task.FromResult<object>(Result(true));
        }

        private static void ValidateNumberRange(TestPlanStepValidationContext context, TestStepModel step)
        {
            TestPlanNumber? Literal(string name)
            {
                if (!step.Attributes.TryGetValue(name, out string raw) || raw.StartsWith("$", StringComparison.Ordinal))
                    return null;
                if (TestPlanNumber.TryParse(raw, out TestPlanNumber number)) return number;
                context.Error($"<AssertNumberInRange {name}> in TestCase '{context.CaseId}' requires an Int64, a finite floating-point number or a variable reference.");
                return null;
            }

            Literal("actual");
            var min = Literal("min");
            var max = Literal("max");
            if (min.HasValue && max.HasValue && min.Value.CompareTo(max.Value) > 0)
                context.Error($"<AssertNumberInRange> in TestCase '{context.CaseId}' requires min <= max.");
        }

        private static Task<object> AssertNumberInRange(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            TestPlanNumber actual = TestPlanNumber.Resolve(context, step.Attributes["actual"], "actual");
            TestPlanNumber min = TestPlanNumber.Resolve(context, step.Attributes["min"], "min");
            TestPlanNumber max = TestPlanNumber.Resolve(context, step.Attributes["max"], "max");
            var evidence = new JsonObject();
            evidence.Add("actual", actual.ToJson());
            evidence.Add("min", min.ToJson());
            evidence.Add("max", max.ToJson());
            if (min.CompareTo(max) > 0)
                throw new TestPlanException(TestPlanErrorKind.StepError, "<AssertNumberInRange> requires min <= max.", evidence);
            bool passed = actual.CompareTo(min) >= 0 && actual.CompareTo(max) <= 0;
            evidence.Add("passed", passed);
            if (!passed)
                throw new TestPlanException(TestPlanErrorKind.AssertionFailed,
                    "AssertNumberInRange failed. Value outside the closed interval: " + evidence.ToJsonString(), evidence);
            return Task.FromResult<object>(evidence);
        }

        internal static async Task<object> AssertPawnPosition(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            string pawnId = context.ResolvePawnId(step.Attributes["pawn"]);
            int x = context.ResolveInt(step.Attributes["x"], "<AssertPawnPosition x>");
            int z = context.ResolveInt(step.Attributes["z"], "<AssertPawnPosition z>");
            PawnSnapshot snapshot = await PawnSemanticService.SnapshotAsync(runtime, pawnId, ct);
            if (snapshot.X != x || snapshot.Z != z)
                throw Failed("AssertPawnPosition failed for pawn '" + pawnId + "'. Expected: (" + x + "," + z + ") Actual: (" + snapshot.X + "," + snapshot.Z + ").");
            return Result(true);
        }

        internal static async Task<object> AssertThingAbsent(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            string thingId = context.ResolveThingId(step.Attributes["thing"]);
            JsonObject observation = await ProbeSemanticService.ObserveThingAbsenceAsync(runtime, thingId, ct);
            if (SemanticJson.GetBool(observation, "absent") != true)
                throw Failed("AssertThingAbsent failed: Thing '" + thingId + "' still resolves from a fresh stable-id read.");
            observation.Add("command", "assert.thing_absent");
            return observation;
        }

        internal static async Task<object> AssertNoErrorLog(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            const int pageSize = 500;
            long cursor = context.LogBaselineSequence;
            var page = await ReadLogPageAsync(runtime, pageSize, cursor, ct);
            long? latest = page.LatestSequence;
            if (!latest.HasValue)
            {
                // 旧日志端点未提供尾序号时，通过无游标的尾页确定本次断言上界。
                var tail = await ReadLogPageAsync(runtime, 1, null, ct);
                JsonArray tailEntries = tail.Entries;
                EvidenceLogEntry tailEntry = tailEntries.Count > 0 && tailEntries[tailEntries.Count - 1].IsObject
                    ? EvidenceLogEntry.Parse(tailEntries[tailEntries.Count - 1].AsObject())
                    : null;
                latest = tailEntries.Count == 0 ? 0 : tailEntry?.Sequence;
                if (tailEntries.Count > 0 && (!latest.HasValue || latest.Value <= 0))
                    throw IncompleteLogRange("the latest log entry has no valid sequence");
            }
            if (!latest.HasValue || latest.Value < cursor)
                throw IncompleteLogRange("the latest sequence precedes the case baseline");
            if (latest.Value == cursor && page.Entries.Count != 0)
                throw IncompleteLogRange("the log page contradicts the reported end of the range");

            long end = latest.Value;
            int errorCount = 0;
            List<string> sample = new List<string>();
            while (cursor < end)
            {
                long before = cursor;
                JsonArray entries = page.Entries;
                for (int i = 0; i < entries.Count && cursor < end; i++)
                {
                    EvidenceLogEntry entry = entries[i].IsObject ? EvidenceLogEntry.Parse(entries[i].AsObject()) : null;
                    if (entry == null || entry.Sequence != cursor + 1 || string.IsNullOrWhiteSpace(entry.Level))
                        throw IncompleteLogRange("missing or invalid log entry at sequence " + (cursor + 1));
                    cursor = entry.Sequence;
                    if (string.Equals(entry.Level, "Error", StringComparison.OrdinalIgnoreCase))
                    {
                        errorCount++;
                        if (sample.Count < 10) sample.Add(entry.Message ?? "(no message)");
                    }
                }
                if (cursor == before)
                    throw IncompleteLogRange("the log page ended before sequence " + end);
                if (cursor < end) page = await ReadLogPageAsync(runtime, pageSize, cursor, ct);
            }

            if (errorCount > 0)
                throw Failed("AssertNoErrorLog failed: " + errorCount + " new error log(s) after baseline " + context.LogBaselineSequence + "." + Environment.NewLine + string.Join(Environment.NewLine, sample));

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("newErrorCount", 0);
            output.Add("checkedFromSequence", context.LogBaselineSequence);
            output.Add("checkedThroughSequence", end);
            return output;
        }

        private static async Task<(long? LatestSequence, JsonArray Entries)> ReadLogPageAsync(
            IGameRuntime runtime, int limit, long? cursor, CancellationToken ct)
        {
            JsonValue response = await runtime.ListLogsAsync(limit, cursor?.ToString(CultureInfo.InvariantCulture), ct);
            JsonObject page = SemanticJson.ResultObject(response, "list_logs returned a non-object result.");
            if (!page.TryGet("logs", out JsonValue logs) || !logs.IsArray)
                throw IncompleteLogRange("list_logs did not return a log array");
            return (SemanticJson.GetLong(page, "latestSequence"), logs.AsArray());
        }

        private static TestPlanException IncompleteLogRange(string reason)
        {
            return new TestPlanException(TestPlanErrorKind.StepError, "AssertNoErrorLog could not verify the complete log range: " + reason + ".");
        }

        private static TestPlanException Failed(string message)
        {
            return new TestPlanException(TestPlanErrorKind.AssertionFailed, message);
        }

        private static JsonObject Result(bool value)
        {
            JsonObject result = new JsonObject();
            result.Add("ok", true);
            result.Add("value", value);
            return result;
        }
    }
}
