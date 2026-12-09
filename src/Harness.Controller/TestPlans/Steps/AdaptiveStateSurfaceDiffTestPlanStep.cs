using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class AdaptiveStateSurfaceDiffTestPlanStep
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("DiffStateSurface", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .Required("before", PlanAttrType.LiteralOrRef)
                    .Required("after", PlanAttrType.LiteralOrRef)
                    .Optional("maxChanges", PlanAttrType.IntOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                Execute);
        }

        private static Task<object> Execute(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            JsonObject before = context.ResolveValue(step.Attributes["before"]) as JsonObject;
            JsonObject after = context.ResolveValue(step.Attributes["after"]) as JsonObject;
            int maxChanges = step.Attributes.ContainsKey("maxChanges")
                ? context.ResolveInt(step.Attributes["maxChanges"], "<DiffStateSurface maxChanges>")
                : 512;
            JsonObject result = AdaptiveStateSurfaceDiff.Build(before, after, null, maxChanges);
            if (SemanticJson.GetBool(result, "success") != true || SemanticJson.GetBool(result, "readOnly") != true)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "Adaptive state-surface diff failed.", result);
            if (SemanticJson.GetBool(result, "truncated") == true)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "Adaptive state-surface diff truncated; raise maxChanges.", result);
            return Task.FromResult<object>(result);
        }
    }
}
