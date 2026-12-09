using System;
using System.Collections.Generic;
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
                    .WithSingleGameRequest()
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
            JsonObject logs = await EvidenceSemanticService.LogsAsync(runtime, 500, null, null, ct);
            List<string> errors = new List<string>();
            JsonValue entries;
            if (logs.TryGet("logs", out entries) && entries.IsArray)
            {
                JsonArray array = entries.AsArray();
                for (int i = 0; i < array.Count; i++)
                {
                    if (!array[i].IsObject) continue;
                    JsonObject entry = array[i].AsObject();
                    long? sequence = SemanticJson.GetLong(entry, "sequence");
                    string level = SemanticJson.GetString(entry, "level");
                    if (sequence.HasValue && sequence.Value > context.LogBaselineSequence && string.Equals(level, "error", StringComparison.OrdinalIgnoreCase))
                        errors.Add(SemanticJson.GetString(entry, "message") ?? "(no message)");
                }
            }

            if (errors.Count > 0)
            {
                string[] sample = errors.Count <= 10 ? errors.ToArray() : errors.GetRange(0, 10).ToArray();
                throw Failed("AssertNoErrorLog failed: " + errors.Count + " new error log(s) after baseline " + context.LogBaselineSequence + "." + Environment.NewLine + string.Join(Environment.NewLine, sample));
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("newErrorCount", 0);
            output.Add("checkedFromSequence", context.LogBaselineSequence);
            return output;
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
