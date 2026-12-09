using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class PawnAbilityTestPlanStep
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("SnapshotPawnAbilities", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Required("pawn", PlanAttrType.PawnOrRef)
                    .Optional("mapId", PlanAttrType.LiteralOrRef)
                    .Optional("defName", PlanAttrType.LiteralOrRef)
                    .Optional("abilityId", PlanAttrType.LiteralOrRef)
                    .Optional("limit", PlanAttrType.IntOrRef)
                    .WithValidation((context, step) =>
                    {
                        if (step.Attributes.TryGetValue("limit", out string raw) &&
                            TestPlanValidator.TryParseInt(raw, out long n) && (n < 1 || n > 1024))
                            context.Error("<SnapshotPawnAbilities limit> must be 1..1024.");
                    })
                    .WithMutation(StepMutationMetadata.PureRead), Read);
        }

        private static async Task<object> Read(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            string pawn = context.ResolvePawnId(step.Attributes["pawn"]);
            var args = new JsonObject();
            args.Add("pawnId", pawn);
            foreach (string key in new[] { "mapId", "defName", "abilityId" })
            {
                if (!step.Attributes.TryGetValue(key, out string raw)) continue;
                string value = raw.StartsWith("$", StringComparison.Ordinal) ? context.ResolveString(raw) : raw;
                if (string.IsNullOrWhiteSpace(value))
                    throw new TestPlanException(TestPlanErrorKind.StepError, "<SnapshotPawnAbilities " + key + "> resolved to an empty selector.");
                args.Add(key, value);
            }
            int limit = step.Attributes.TryGetValue("limit", out string bound)
                ? context.ResolveInt(bound, "<SnapshotPawnAbilities limit>") : 128;
            args.Add("limit", limit);
            JsonObject result = await PlanNativeTool.CallAsync(runtime, "rimautotest/snapshot_pawn_abilities", args, ct);
            foreach (string key in new[] { "pawnId", "mapId", "defName", "abilityId" })
            {
                string expected = SemanticJson.GetString(args, key);
                if ((expected != null || key != "mapId") && SemanticJson.GetString(result, key) != expected)
                    throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                        "Ability snapshot returned a different " + key + ".", result);
            }
            if (SemanticJson.GetBool(result, "readOnly") != true || SemanticJson.GetInt(result, "limit") != limit ||
                !SemanticJson.GetInt(result, "gameTick").HasValue || !SemanticJson.GetBool(result, "complete").HasValue)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "Invalid ability snapshot header.", result);
            return result;
        }
    }
}
