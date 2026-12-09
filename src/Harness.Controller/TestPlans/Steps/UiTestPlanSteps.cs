using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class UiTestPlanSteps
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("ActivateMainButton", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Required("defName", PlanAttrType.LiteralOrRef)
                    .Required("expectedView", PlanAttrType.LiteralOrRef)
                    .Required("outcome", PlanAttrType.LiteralOrRef)
                    .Optional("operationId", PlanAttrType.LiteralOrRef)
                    .Optional("timeoutMs", PlanAttrType.IntOrRef)
                    .WithValidation(MainButtonTestPlanStep.Validate)
                    .WithSingleGameRequest().WithMutation(ArbitraryUiMutation()),
                MainButtonTestPlanStep.Activate);

            registry.RegisterExecutable(
                new PlanStepSpec("CaptureUiLayout", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Optional("surfaceId", PlanAttrType.LiteralOrRef)
                    .WithMutation(StepMutationMetadata.PureRead),
                CaptureUiLayout);

            registry.RegisterExecutable(
                WindowSpec("FindWindow", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithValidation(ValidateWindowSelector)
                    .WithMutation(StepMutationMetadata.PureRead),
                FindWindow);

            registry.RegisterExecutable(
                ControlSpec("FindUiControl", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithValidation(ValidateControlSelector)
                    .WithMutation(StepMutationMetadata.PureRead),
                FindUiControl);

            registry.RegisterExecutable(
                ControlSpec("SnapshotUiControl", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithValidation(ValidateControlSelector)
                    .WithMutation(StepMutationMetadata.PureRead),
                SnapshotUiControl);

            registry.RegisterExecutable(
                ControlSpec("ClickUiControl", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .WithValidation(ValidateControlSelector)
                    .WithMutation(ArbitraryUiMutation()),
                ClickUiControl);

            PlanStepSpec scroll = ControlSpec(
                    "ScrollUiControl", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                .Optional("deltaX", PlanAttrType.IntOrRef)
                .Optional("deltaY", PlanAttrType.IntOrRef)
                .Optional("targetX", PlanAttrType.IntOrRef)
                .Optional("targetY", PlanAttrType.IntOrRef)
                .WithValidation(ValidateScroll)
                .WithMutation(new StepMutationMetadata(
                    MutationDomain.Ui,
                    ResidueRisk.Low,
                    RecoveryCapability.NormalizeUi,
                    ResourceEffect.None));
            registry.RegisterExecutable(scroll, ScrollUiControl);

            registry.RegisterExecutable(
                ControlSpec("FocusUiControl", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .WithValidation(ValidateTextSelector)
                    .WithMutation(new StepMutationMetadata(
                        MutationDomain.Ui,
                        ResidueRisk.Low,
                        RecoveryCapability.NormalizeUi,
                        ResourceEffect.None)),
                FocusUiControl);

            registry.RegisterExecutable(
                ControlSpec("ClearText", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .WithValidation(ValidateTextSelector)
                    .WithMutation(ArbitraryUiMutation()),
                ClearText);

            registry.RegisterExecutable(
                ControlSpec("TypeText", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Required("text", PlanAttrType.LiteralOrRef)
                    .Optional("mode", PlanAttrType.LiteralOrRef)
                    .Optional("pressEnter", PlanAttrType.BoolOrRef)
                    .Optional("requireExact", PlanAttrType.BoolOrRef)
                    .WithValidation(ValidateTypeText)
                    .WithMutation(ArbitraryUiMutation()),
                TypeText);

            registry.RegisterExecutable(
                WindowSpec("PressAccept", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .WithValidation(ValidateWindowSelector)
                    .WithMutation(ArbitraryUiMutation()),
                PressAccept);

            registry.RegisterExecutable(
                WindowSpec("PressCancel", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .WithValidation(ValidateWindowSelector)
                    .WithMutation(ArbitraryUiMutation()),
                PressCancel);

            registry.RegisterExecutable(
                WindowSpec("CloseWindow", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .WithValidation(ValidateWindowSelector)
                    .WithMutation(ArbitraryUiMutation()),
                CloseWindow);

            registry.RegisterPredicate(
                WindowSpec("WindowState", TestPlanStepKind.Predicate, TestPlanResultPolicy.Forbidden)
                    .Required("exists", PlanAttrType.BoolOrRef)
                    .WithValidation(ValidateWindowSelector)
                    .WithMutation(StepMutationMetadata.PureRead),
                WindowState);

            registry.RegisterPredicate(
                ControlSpec("UiControlState", TestPlanStepKind.Predicate, TestPlanResultPolicy.Forbidden)
                    .Optional("exists", PlanAttrType.BoolOrRef)
                    .WithValidation(ValidateControlState)
                    .WithMutation(StepMutationMetadata.PureRead),
                UiControlState);
        }

        private static PlanStepSpec WindowSpec(
            string name,
            TestPlanStepKind kind,
            TestPlanResultPolicy resultPolicy)
        {
            return new PlanStepSpec(name, kind, resultPolicy)
                .Optional("surfaceId", PlanAttrType.LiteralOrRef)
                .Optional("windowType", PlanAttrType.LiteralOrRef)
                .Optional("windowLayer", PlanAttrType.LiteralOrRef)
                .Optional("windowTitle", PlanAttrType.LiteralOrRef)
                .Optional("ordinal", PlanAttrType.IntOrRef);
        }

        private static PlanStepSpec ControlSpec(
            string name,
            TestPlanStepKind kind,
            TestPlanResultPolicy resultPolicy)
        {
            return new PlanStepSpec(name, kind, resultPolicy)
                .Optional("surfaceId", PlanAttrType.LiteralOrRef)
                .Optional("windowType", PlanAttrType.LiteralOrRef)
                .Optional("windowLayer", PlanAttrType.LiteralOrRef)
                .Optional("windowTitle", PlanAttrType.LiteralOrRef)
                .Optional("surfaceKind", PlanAttrType.LiteralOrRef)
                .Optional("controlKind", PlanAttrType.LiteralOrRef)
                .Optional("source", PlanAttrType.LiteralOrRef)
                .Optional("role", PlanAttrType.LiteralOrRef)
                .Optional("label", PlanAttrType.LiteralOrRef)
                .Optional("stableText", PlanAttrType.LiteralOrRef)
                .Optional("valueText", PlanAttrType.LiteralOrRef)
                .Optional("actionable", PlanAttrType.BoolOrRef)
                .Optional("enabled", PlanAttrType.BoolOrRef)
                .Optional("isChecked", PlanAttrType.BoolOrRef)
                .Optional("atTop", PlanAttrType.BoolOrRef)
                .Optional("atBottom", PlanAttrType.BoolOrRef)
                .Optional("ordinal", PlanAttrType.IntOrRef);
        }

        private static StepMutationMetadata ArbitraryUiMutation()
        {
            return new StepMutationMetadata(
                MutationDomain.Ui | MutationDomain.Unknown,
                ResidueRisk.Unknown,
                RecoveryCapability.None,
                ResourceEffect.Unknown);
        }

        private static void ValidateWindowSelector(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            if (!HasAny(step, "surfaceId", "windowType", "windowLayer", "windowTitle"))
                context.Error("<" + step.ElementName + "> requires at least one stable window selector field in TestCase '" + context.CaseId + "'.");
            ValidateNonBlankSelectorStrings(context, step,
                "surfaceId", "windowType", "windowLayer", "windowTitle");
            TestPlanStepValidation.ValidatePositiveLiteralIndex(context, step, "ordinal");
        }

        private static void ValidateControlSelector(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            if (!HasAny(step, "surfaceId", "windowType", "windowLayer", "windowTitle",
                "surfaceKind", "controlKind", "source", "role", "label", "stableText", "valueText"))
            {
                context.Error("<" + step.ElementName + "> requires at least one stable control identity selector field in TestCase '" + context.CaseId + "'.");
            }
            ValidateNonBlankSelectorStrings(context, step,
                "surfaceId", "windowType", "windowLayer", "windowTitle", "surfaceKind",
                "controlKind", "source", "role", "label", "stableText", "valueText");
            TestPlanStepValidation.ValidatePositiveLiteralIndex(context, step, "ordinal");
        }

        private static void ValidateScroll(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            ValidateControlSelector(context, step);
            if (!HasAny(step, "deltaX", "deltaY", "targetX", "targetY"))
                context.Error("<ScrollUiControl> requires deltaX/deltaY or targetX/targetY in TestCase '" + context.CaseId + "'.");
            if (step.Attributes.ContainsKey("deltaX") && step.Attributes.ContainsKey("targetX"))
                context.Error("<ScrollUiControl> cannot combine deltaX and targetX in TestCase '" + context.CaseId + "'.");
            if (step.Attributes.ContainsKey("deltaY") && step.Attributes.ContainsKey("targetY"))
                context.Error("<ScrollUiControl> cannot combine deltaY and targetY in TestCase '" + context.CaseId + "'.");
        }

        private static void ValidateTextSelector(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            ValidateControlSelector(context, step);
            if (!HasAny(step, "surfaceId", "windowType", "windowLayer", "windowTitle",
                "surfaceKind", "controlKind", "source", "role", "label"))
            {
                context.Error("<" + step.ElementName +
                    "> requires structural identity independent of mutable stableText/valueText in TestCase '" +
                    context.CaseId + "'.");
            }
        }

        private static void ValidateTypeText(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            ValidateTextSelector(context, step);
            string mode;
            if (step.Attributes.TryGetValue("mode", out mode) &&
                !mode.StartsWith("$", StringComparison.Ordinal) &&
                !string.Equals(mode, "replace", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(mode, "append", StringComparison.OrdinalIgnoreCase))
            {
                context.Error("<TypeText mode> must be replace or append in TestCase '" +
                    context.CaseId + "'.");
            }
        }

        private static void ValidateControlState(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            ValidateControlSelector(context, step);
            if (!HasAny(step, "exists", "enabled", "isChecked", "atTop", "atBottom", "valueText"))
                context.Error("<UiControlState> requires exists or a control state field in TestCase '" + context.CaseId + "'.");
        }

        private static void ValidateNonBlankSelectorStrings(
            TestPlanStepValidationContext context,
            TestStepModel step,
            params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                string raw;
                if (step.Attributes.TryGetValue(names[i], out raw) &&
                    !raw.StartsWith("$", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(raw))
                {
                    context.Error("<" + step.ElementName + " " + names[i] + "> must be non-empty in TestCase '" + context.CaseId + "'.");
                }
            }
        }

        private static bool HasAny(TestStepModel step, params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
                if (step.Attributes.ContainsKey(names[i])) return true;
            return false;
        }

        internal static Task<object> CaptureUiLayout(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            string surfaceId = OptionalString(context, step, "surfaceId");
            return AsObject(UiSemanticService.CaptureLayoutAsync(runtime, surfaceId, ct));
        }

        internal static Task<object> FindWindow(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return AsObject(UiSemanticService.FindWindowAsync(runtime, ResolveWindowSelector(context, step), ct));
        }

        internal static Task<object> FindUiControl(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return AsObject(UiSemanticService.FindControlAsync(runtime, ResolveControlSelector(context, step), ct));
        }

        internal static Task<object> SnapshotUiControl(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return AsObject(UiSemanticService.SnapshotControlAsync(runtime, ResolveControlSelector(context, step), ct));
        }

        internal static Task<object> ClickUiControl(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return AsObject(UiSemanticService.ClickAsync(runtime, ResolveControlSelector(context, step), ct));
        }

        internal static Task<object> ScrollUiControl(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return AsObject(UiSemanticService.ScrollAsync(
                runtime,
                ResolveControlSelector(context, step),
                OptionalInt(context, step, "deltaX"),
                OptionalInt(context, step, "deltaY"),
                OptionalInt(context, step, "targetX"),
                OptionalInt(context, step, "targetY"),
                ct));
        }

        internal static Task<object> FocusUiControl(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return AsObject(UiSemanticService.FocusTextAsync(
                runtime, ResolveControlSelector(context, step), ct));
        }

        internal static Task<object> ClearText(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return AsObject(UiSemanticService.ClearTextAsync(
                runtime, ResolveControlSelector(context, step), ct));
        }

        internal static Task<object> TypeText(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            string mode = OptionalString(context, step, "mode") ?? "replace";
            bool pressEnter = OptionalBool(context, step, "pressEnter") ?? false;
            bool requireExact = OptionalBool(context, step, "requireExact") ?? true;
            return AsObject(UiSemanticService.TypeTextAsync(
                runtime,
                ResolveControlSelector(context, step),
                context.ResolveString(step.Attributes["text"]),
                mode,
                pressEnter,
                requireExact,
                ct));
        }

        internal static Task<object> PressAccept(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return AsObject(UiSemanticService.AcceptAsync(runtime, ResolveWindowSelector(context, step), ct));
        }

        internal static Task<object> PressCancel(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return AsObject(UiSemanticService.CancelAsync(runtime, ResolveWindowSelector(context, step), ct));
        }

        internal static Task<object> CloseWindow(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            return AsObject(UiSemanticService.CloseAsync(runtime, ResolveWindowSelector(context, step), ct));
        }

        internal static async Task<TestPlanPredicateObservation> WindowState(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            JsonObject result = await UiSemanticService.ObserveWindowAsync(
                runtime, ResolveWindowSelector(context, step), ct);
            bool found = SemanticJson.GetBool(result, "found") ?? false;
            bool expected = context.ResolveBool(step.Attributes["exists"], "<WindowState exists>");
            return new TestPlanPredicateObservation
            {
                Satisfied = found == expected,
                Summary = "window selector=" + ResolveWindowSelector(context, step).ToJsonObject().ToJsonString() +
                    " found=" + found + " expectedExists=" + expected +
                    " captureId=" + (SemanticJson.GetInt(result, "captureId") ?? 0)
            };
        }

        internal static async Task<TestPlanPredicateObservation> UiControlState(
            IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            UiControlSelector selector = ResolveControlSelector(context, step);
            JsonObject result = await UiSemanticService.ObserveControlAsync(runtime, selector, ct);
            bool found = SemanticJson.GetBool(result, "found") ?? false;
            bool satisfied = step.Attributes.ContainsKey("exists")
                ? found == context.ResolveBool(step.Attributes["exists"], "<UiControlState exists>")
                : found;
            return new TestPlanPredicateObservation
            {
                Satisfied = satisfied,
                Summary = "control selector=" + selector.ToJsonObject().ToJsonString() +
                    " matchedExpectedState=" + found +
                    " captureId=" + (SemanticJson.GetInt(result, "captureId") ?? 0)
            };
        }

        private static UiWindowSelector ResolveWindowSelector(TestPlanContext context, TestStepModel step)
        {
            return new UiWindowSelector
            {
                SurfaceId = OptionalString(context, step, "surfaceId"),
                WindowType = OptionalString(context, step, "windowType"),
                WindowLayer = OptionalString(context, step, "windowLayer"),
                WindowTitle = OptionalString(context, step, "windowTitle"),
                Ordinal = OptionalInt(context, step, "ordinal")
            };
        }

        private static UiControlSelector ResolveControlSelector(TestPlanContext context, TestStepModel step)
        {
            return new UiControlSelector
            {
                SurfaceId = OptionalString(context, step, "surfaceId"),
                WindowType = OptionalString(context, step, "windowType"),
                WindowLayer = OptionalString(context, step, "windowLayer"),
                WindowTitle = OptionalString(context, step, "windowTitle"),
                SurfaceKind = OptionalString(context, step, "surfaceKind"),
                ControlKind = OptionalString(context, step, "controlKind"),
                Source = OptionalString(context, step, "source"),
                Role = OptionalString(context, step, "role"),
                Label = OptionalString(context, step, "label"),
                StableText = OptionalString(context, step, "stableText"),
                ValueText = OptionalString(context, step, "valueText"),
                Actionable = OptionalBool(context, step, "actionable"),
                Enabled = OptionalBool(context, step, "enabled"),
                IsChecked = OptionalBool(context, step, "isChecked"),
                AtTop = OptionalBool(context, step, "atTop"),
                AtBottom = OptionalBool(context, step, "atBottom"),
                Ordinal = OptionalInt(context, step, "ordinal")
            };
        }

        private static string OptionalString(TestPlanContext context, TestStepModel step, string name)
        {
            return step.Attributes.ContainsKey(name) ? context.ResolveString(step.Attributes[name]) : null;
        }

        private static int? OptionalInt(TestPlanContext context, TestStepModel step, string name)
        {
            if (!step.Attributes.ContainsKey(name)) return null;
            int value = context.ResolveInt(step.Attributes[name], "<" + step.ElementName + " " + name + ">");
            if (name == "ordinal" && value <= 0)
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "<" + step.ElementName + " ordinal> must resolve to a 1-based positive integer.");
            return value;
        }

        private static bool? OptionalBool(TestPlanContext context, TestStepModel step, string name)
        {
            return step.Attributes.ContainsKey(name)
                ? (bool?)context.ResolveBool(step.Attributes[name], "<" + step.ElementName + " " + name + ">")
                : null;
        }

        private static async Task<object> AsObject(Task<JsonObject> task)
        {
            return await task;
        }
    }
}
