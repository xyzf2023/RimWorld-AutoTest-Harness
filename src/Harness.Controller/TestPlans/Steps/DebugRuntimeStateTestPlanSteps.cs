using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class DebugRuntimeStateTestPlanSteps
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("ObserveDebugState", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .WithMutation(StepMutationMetadata.PureRead),
                Observe);

            registry.RegisterExecutable(
                new PlanStepSpec("EnsureDebugState", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Optional("devMode", PlanAttrType.BoolOrRef)
                    .Optional("godMode", PlanAttrType.BoolOrRef)
                    .Optional("unlimitedPower", PlanAttrType.BoolOrRef)
                    .WithValidation(ValidateEnsure)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.GameState |
                        MutationDomain.Ui |
                        MutationDomain.ExternalEnvironment,
                        ResidueRisk.Medium,
                        RecoveryCapability.RestoreCapturedState,
                        ResourceEffect.MutatesExisting)),
                Ensure,
                new DebugRuntimeStateRecoveryAdapter());
        }

        private static void ValidateEnsure(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            bool hasDev = step.Attributes.ContainsKey("devMode");
            bool hasGod = step.Attributes.ContainsKey("godMode");
            bool hasUnlimited = step.Attributes.ContainsKey("unlimitedPower");
            if (!hasDev && !hasGod && !hasUnlimited)
            {
                context.Error(
                    "<EnsureDebugState> requires devMode, godMode and/or unlimitedPower in TestCase '" +
                    context.CaseId + "'.");
                return;
            }

            string devRaw;
            string godRaw;
            if (step.Attributes.TryGetValue("devMode", out devRaw) &&
                step.Attributes.TryGetValue("godMode", out godRaw) &&
                !devRaw.StartsWith("$", System.StringComparison.Ordinal) &&
                !godRaw.StartsWith("$", System.StringComparison.Ordinal))
            {
                bool dev;
                bool god;
                if (TestPlanValidator.TryParseBool(devRaw, out dev) &&
                    TestPlanValidator.TryParseBool(godRaw, out god) &&
                    !dev && god)
                {
                    context.Error(
                        "<EnsureDebugState> cannot combine devMode=false with godMode=true in TestCase '" +
                        context.CaseId + "'.");
                }
            }
        }

        private static async Task<object> Observe(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            return await DebugRuntimeStateSemanticService.ObserveAsync(
                runtime,
                cancellationToken);
        }

        private static async Task<object> Ensure(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            bool? devMode = step.Attributes.ContainsKey("devMode")
                ? (bool?)context.ResolveBool(step.Attributes["devMode"], "<EnsureDebugState devMode>")
                : null;
            bool? godMode = step.Attributes.ContainsKey("godMode")
                ? (bool?)context.ResolveBool(step.Attributes["godMode"], "<EnsureDebugState godMode>")
                : null;
            bool? unlimitedPower = step.Attributes.ContainsKey("unlimitedPower")
                ? (bool?)context.ResolveBool(step.Attributes["unlimitedPower"], "<EnsureDebugState unlimitedPower>")
                : null;

            return await DebugRuntimeStateSemanticService.EnsureAsync(
                runtime,
                devMode,
                godMode,
                unlimitedPower,
                cancellationToken);
        }
    }
}
