using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    /// <summary>
    /// Compatibility facade kept during M2.7-A. The authoritative executable
    /// lookup now lives in TestPlanStepRegistry; this type no longer maintains
    /// an independent element-name dispatch table.
    /// </summary>
    internal static class StepExecutors
    {
        public static bool IsKnown(string elementName)
        {
            TestPlanStepRegistration registration;
            return TestPlanStepRegistry.Default.TryGet(elementName, out registration) &&
                   registration.Spec.Kind == TestPlanStepKind.Executable;
        }

        public static Task<object> ExecuteAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            return TestPlanStepRegistry.Default.ExecuteAsync(
                runtime,
                context,
                step,
                cancellationToken);
        }
    }
}
