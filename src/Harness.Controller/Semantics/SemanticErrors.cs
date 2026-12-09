using System;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    /// <summary>
    /// Harness semantic error kinds. These are application-level failures
    /// (game not ready, pawn missing, verification failed, ...) and are
    /// intentionally separate from transport/protocol bridge errors.
    /// </summary>
    internal enum SemanticErrorKind
    {
        GameNotReady,
        PawnNotFound,
        AmbiguousPawn,
        PawnSelectorRequired,
        InvalidTarget,
        ActionRejected,
        SemanticTimeout,
        SemanticVerificationFailed,
        DefNotFound,
        InvalidCell,
        SpawnVerificationFailed,
        OwnedResourceRemovalFailed,
        DesignationRejected,
        DesignationVerificationFailed,
        SettingNotFound,
        SettingVerificationFailed,
        SaveNotFound,
        SaveVerificationFailed,
        LoadVerificationFailed,
        GizmoNotFound,
        AmbiguousGizmo,
        GizmoDisabled,
        FloatMenuNotOpen,
        FloatMenuOptionNotFound,
        AmbiguousFloatMenuOption,
        FloatMenuOptionDisabled,
        DebugRuntimeStateUnavailable,
        DebugRuntimeStateVerificationFailed,
        DeveloperActionNotFound,
        AmbiguousDeveloperAction,
        DeveloperActionUnavailable,
        DeveloperActionDenied,
        UiLayoutUnavailable,
        UiWindowSelectorRequired,
        UiWindowNotFound,
        AmbiguousUiWindow,
        UiControlSelectorRequired,
        UiControlNotFound,
        AmbiguousUiControl,
        UiControlNotActionable,
        UiControlDisabled,
        UiControlNotScrollable,
        UiControlNotTextInput,
        UiTextVerificationFailed,
        UiWindowNotCurrent,
        UiTargetStale,
        TargeterNotActive,
        TargeterMapNotFound,
        AmbiguousTargeterMap,
        TargeterVerificationFailed
    }

    internal sealed class SemanticException : Exception
    {
        public SemanticErrorKind Kind { get; }

        public JsonValue Details { get; }

        public SemanticException(SemanticErrorKind kind, string message, JsonValue details = null)
            : base(message)
        {
            Kind = kind;
            Details = details;
        }
    }
}
