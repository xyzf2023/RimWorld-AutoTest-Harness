using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class DeveloperActionTestPlanSteps
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("FindDeveloperAction", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .Optional("category", PlanAttrType.String)
                    .Optional("label", PlanAttrType.String)
                    .Optional("path", PlanAttrType.String)
                    .Optional("maxEntries", PlanAttrType.IntOrRef)
                    .WithValidation(ValidateFind)
                    .WithMutation(StepMutationMetadata.PureRead),
                Find);

            registry.RegisterExecutable(
                new PlanStepSpec("InvokeDeveloperAction", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Required("path", PlanAttrType.String)
                    .Required("policy", PlanAttrType.PolicyLiteral)
                    .WithValidation(ValidateInvoke)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.GameState |
                        MutationDomain.World |
                        MutationDomain.Map |
                        MutationDomain.Pawn |
                        MutationDomain.Thing |
                        MutationDomain.Ui |
                        MutationDomain.Unknown,
                        ResidueRisk.Unknown,
                        RecoveryCapability.None,
                        ResourceEffect.Unknown)),
                Invoke);
        }

        private static void ValidateFind(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            TestPlanStepValidation.RequireExactlyOne(context, step, "label", "path");
            if (step.Attributes.ContainsKey("label") &&
                string.IsNullOrWhiteSpace(step.Attributes["label"]))
                context.Error("<FindDeveloperAction label> must be non-blank in TestCase '" + context.CaseId + "'.");
            if (step.Attributes.ContainsKey("path") &&
                string.IsNullOrWhiteSpace(step.Attributes["path"]))
                context.Error("<FindDeveloperAction path> must be non-blank in TestCase '" + context.CaseId + "'.");
            if (step.Attributes.ContainsKey("category") &&
                string.IsNullOrWhiteSpace(step.Attributes["category"]))
                context.Error("<FindDeveloperAction category> must be non-blank when present in TestCase '" + context.CaseId + "'.");
            TestPlanStepValidation.ValidatePositiveLiteralIndex(context, step, "maxEntries");
        }

        private static void ValidateInvoke(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            if (step.Attributes.ContainsKey("path") &&
                string.IsNullOrWhiteSpace(step.Attributes["path"]))
                context.Error("<InvokeDeveloperAction path> must be non-blank in TestCase '" + context.CaseId + "'.");
            if (step.Attributes.ContainsKey("policy") &&
                string.IsNullOrWhiteSpace(step.Attributes["policy"]))
                context.Error("<InvokeDeveloperAction policy> must be non-blank in TestCase '" + context.CaseId + "'.");
        }

        private static async Task<object> Find(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            string category = step.Attributes.ContainsKey("category")
                ? context.ResolveString(step.Attributes["category"])
                : null;
            string label = step.Attributes.ContainsKey("label")
                ? context.ResolveString(step.Attributes["label"])
                : null;
            string path = step.Attributes.ContainsKey("path")
                ? context.ResolveString(step.Attributes["path"])
                : null;
            int? maxEntries = step.Attributes.ContainsKey("maxEntries")
                ? (int?)context.ResolveInt(step.Attributes["maxEntries"], "<FindDeveloperAction maxEntries>")
                : null;

            return await DeveloperActionSemanticService.FindAsync(
                runtime,
                category,
                label,
                path,
                maxEntries,
                cancellationToken);
        }

        private static async Task<object> Invoke(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            return await DeveloperActionSemanticService.InvokeAsync(
                runtime,
                context.ResolveString(step.Attributes["path"]),
                step.Attributes["policy"],
                cancellationToken);
        }
    }
}
