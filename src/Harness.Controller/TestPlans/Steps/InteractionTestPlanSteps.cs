using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class InteractionTestPlanSteps
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("FindGizmo", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .Optional("pawn", PlanAttrType.PawnOrRef)
                    .Optional("thing", PlanAttrType.LiteralOrRef)
                    .Optional("label", PlanAttrType.String)
                    .Optional("gizmoType", PlanAttrType.String)
                    .Optional("reverseDesignator", PlanAttrType.BoolOrRef)
                    .Optional("ordinal", PlanAttrType.IntOrRef)
                    .WithValidation(ValidateFindGizmo)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.Ui,
                        ResidueRisk.Low,
                        RecoveryCapability.NormalizeUi,
                        ResourceEffect.None)),
                FindGizmo);

            registry.RegisterExecutable(
                new PlanStepSpec("InvokeGizmo", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Optional("pawn", PlanAttrType.PawnOrRef)
                    .Optional("thing", PlanAttrType.LiteralOrRef)
                    .Optional("gizmo", PlanAttrType.LiteralOrRef)
                    .Optional("label", PlanAttrType.String)
                    .WithValidation(ValidateInvokeGizmo)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.Ui | MutationDomain.Unknown,
                        ResidueRisk.Unknown,
                        RecoveryCapability.None,
                        ResourceEffect.Unknown)),
                InvokeGizmo);

            registry.RegisterExecutable(
                new PlanStepSpec("OpenFloatMenu", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Required("pawn", PlanAttrType.PawnOrRef)
                    .Required("x", PlanAttrType.IntOrRef)
                    .Required("z", PlanAttrType.IntOrRef)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.Ui,
                        ResidueRisk.Low,
                        RecoveryCapability.NormalizeUi,
                        ResourceEffect.None)),
                OpenFloatMenu);

            registry.RegisterExecutable(
                new PlanStepSpec("FindFloatMenuOption", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .Required("label", PlanAttrType.String)
                    .WithValidation(TestPlanStepValidation.RequireNonBlankLabel)
                    .WithMutation(StepMutationMetadata.PureRead),
                FindFloatMenuOption);

            registry.RegisterExecutable(
                new PlanStepSpec("ChooseFloatMenuOption", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Optional("index", PlanAttrType.IntOrRef)
                    .Optional("label", PlanAttrType.String)
                    .WithValidation(ValidateChooseFloatMenuOption)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.Ui | MutationDomain.Unknown,
                        ResidueRisk.Unknown,
                        RecoveryCapability.None,
                        ResourceEffect.Unknown)),
                ChooseFloatMenuOption);

            registry.RegisterExecutable(
                new PlanStepSpec("CloseFloatMenu", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.Ui,
                        ResidueRisk.Low,
                        RecoveryCapability.NormalizeUi,
                        ResourceEffect.None)),
                CloseFloatMenu);
        }

        private static void ValidateFindGizmo(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            ValidateActorSelector(context, step);
            TestPlanStepValidation.RequireExactlyOne(context, step, "label", "gizmoType");
            TestPlanStepValidation.RequireNonBlankLabel(context, step);
            TestPlanStepValidation.ValidatePositiveLiteralIndex(context, step, "ordinal");
        }

        private static void ValidateInvokeGizmo(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            ValidateActorSelector(context, step);
            TestPlanStepValidation.RequireExactlyOne(context, step, "gizmo", "label");
            TestPlanStepValidation.RequireNonBlankLabel(context, step);
        }

        private static void ValidateActorSelector(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            if (step.Attributes.ContainsKey("pawn") && step.Attributes.ContainsKey("thing"))
            {
                context.Error("<" + step.ElementName + "> cannot use both 'pawn' and 'thing' in TestCase '" + context.CaseId + "'.");
            }
        }

        private static void ValidateChooseFloatMenuOption(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            TestPlanStepValidation.RequireExactlyOne(context, step, "index", "label");
            TestPlanStepValidation.ValidatePositiveLiteralIndex(context, step, "index");
            TestPlanStepValidation.RequireNonBlankLabel(context, step);
        }

        internal static async Task<object> FindGizmo(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            string pawnId = step.Attributes.ContainsKey("pawn") ? context.ResolvePawnId(step.Attributes["pawn"]) : null;
            string thingId = step.Attributes.ContainsKey("thing") ? context.ResolveThingId(step.Attributes["thing"]) : null;
            string label = step.Attributes.ContainsKey("label") ? context.ResolveString(step.Attributes["label"]) : null;
            string gizmoType = step.Attributes.ContainsKey("gizmoType") ? context.ResolveString(step.Attributes["gizmoType"]) : null;
            bool? reverseDesignator = step.Attributes.ContainsKey("reverseDesignator")
                ? (bool?)context.ResolveBool(step.Attributes["reverseDesignator"], "<FindGizmo reverseDesignator>")
                : null;
            int? ordinal = step.Attributes.ContainsKey("ordinal")
                ? (int?)context.ResolveInt(step.Attributes["ordinal"], "<FindGizmo ordinal>")
                : null;
            if (ordinal.HasValue && ordinal.Value <= 0)
            {
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "<FindGizmo ordinal> must resolve to a 1-based positive integer.");
            }

            return await GizmoSemanticService.FindAsync(
                runtime,
                pawnId,
                thingId,
                label,
                gizmoType,
                reverseDesignator,
                ordinal,
                ct);
        }

        internal static async Task<object> InvokeGizmo(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            string pawnId = step.Attributes.ContainsKey("pawn") ? context.ResolvePawnId(step.Attributes["pawn"]) : null;
            string thingId = step.Attributes.ContainsKey("thing") ? context.ResolveThingId(step.Attributes["thing"]) : null;
            string gizmoId = step.Attributes.ContainsKey("gizmo") ? context.ResolveString(step.Attributes["gizmo"]) : null;
            string label = step.Attributes.ContainsKey("label") ? context.ResolveString(step.Attributes["label"]) : null;
            return await GizmoSemanticService.InvokeAsync(runtime, pawnId, thingId, gizmoId, label, ct);
        }

        internal static async Task<object> OpenFloatMenu(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return await FloatMenuSemanticService.OpenAsync(
                runtime,
                context.ResolvePawnId(step.Attributes["pawn"]),
                context.ResolveInt(step.Attributes["x"], "<OpenFloatMenu x>"),
                context.ResolveInt(step.Attributes["z"], "<OpenFloatMenu z>"),
                ct);
        }

        internal static async Task<object> FindFloatMenuOption(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return await FloatMenuSemanticService.FindOptionAsync(runtime, context.ResolveString(step.Attributes["label"]), ct);
        }

        internal static async Task<object> ChooseFloatMenuOption(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            int? index = step.Attributes.ContainsKey("index")
                ? (int?)context.ResolveInt(step.Attributes["index"], "<ChooseFloatMenuOption index>") : null;
            string label = step.Attributes.ContainsKey("label") ? context.ResolveString(step.Attributes["label"]) : null;
            return await FloatMenuSemanticService.ChooseAsync(runtime, index, label, ct);
        }

        internal static async Task<object> CloseFloatMenu(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return await FloatMenuSemanticService.CloseAsync(runtime, ct);
        }
    }
}
