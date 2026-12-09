using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    /// <summary>
    /// Strict selector-based UI semantics over Agent's built-in capture tools.
    /// Every mutating operation captures and resolves its selector immediately before
    /// dispatch. Capture-scoped target IDs are never accepted from callers.
    /// </summary>
    internal static class UiSemanticService
    {
        private const int DefaultUiTimeoutMilliseconds = 2000;

        internal static async Task<JsonObject> CaptureLayoutAsync(
            IGameRuntime runtime,
            string surfaceId,
            CancellationToken cancellationToken)
        {
            UiCapture capture = await CaptureAsync(runtime, surfaceId, true, cancellationToken);
            JsonObject result = capture.Layout.ToJsonObject();
            result.Add("freshCapture", true);
            return result;
        }

        internal static async Task<UiEvidenceTarget> ResolveEvidenceTargetAsync(
            IGameRuntime runtime,
            string targetKind,
            string surfaceId,
            UiWindowSelector windowSelector,
            UiControlSelector controlSelector,
            CancellationToken cancellationToken)
        {
            string kind = string.IsNullOrWhiteSpace(targetKind)
                ? string.Empty
                : targetKind.Trim().ToLowerInvariant();

            if (kind == "surface")
            {
                if (string.IsNullOrWhiteSpace(surfaceId))
                    throw new SemanticException(
                        SemanticErrorKind.InvalidTarget,
                        "Surface UI evidence requires an exact surfaceId from the current layout.");

                UiCapture capture = await CaptureAsync(
                    runtime, surfaceId.Trim(), false, cancellationToken);
                UiSurfaceSnapshot selected = null;
                int matches = 0;
                for (int i = 0; i < capture.Layout.Surfaces.Count; i++)
                {
                    UiSurfaceSnapshot candidate = capture.Layout.Surfaces[i];
                    if (!string.Equals(
                        candidate.SurfaceTargetId,
                        surfaceId.Trim(),
                        StringComparison.Ordinal)) continue;
                    selected = candidate;
                    matches++;
                }

                if (matches == 0)
                    throw new SemanticException(
                        SemanticErrorKind.UiWindowNotFound,
                        "Exact UI surface '" + surfaceId.Trim() +
                        "' was not present in fresh capture " + capture.Layout.CaptureId + ".");
                if (matches != 1)
                    throw new SemanticException(
                        SemanticErrorKind.AmbiguousUiWindow,
                        "Exact surfaceId matched " + matches +
                        " surfaces in fresh capture " + capture.Layout.CaptureId + ".");

                JsonObject surfaceSelector = new JsonObject();
                surfaceSelector.Add("surfaceId", surfaceId.Trim());
                return new UiEvidenceTarget
                {
                    TargetKind = "surface",
                    TargetId = selected.SurfaceTargetId,
                    Selector = surfaceSelector,
                    Target = selected.ToJsonObject(),
                    Layout = capture.Layout
                };
            }

            if (kind == "window")
            {
                RequireWindowSelector(windowSelector);
                UiCapture capture = await CaptureAsync(runtime, null, cancellationToken);
                UiWindowSnapshot selected = ResolveWindow(capture, windowSelector, true);
                return new UiEvidenceTarget
                {
                    TargetKind = "window",
                    TargetId = selected.SurfaceTargetId,
                    Selector = windowSelector.ToJsonObject(),
                    Target = selected.ToJsonObject(),
                    Layout = capture.Layout
                };
            }

            if (kind == "control")
            {
                RequireControlSelector(controlSelector);
                UiCapture capture = await CaptureAsync(
                    runtime,
                    controlSelector.SurfaceId,
                    NeedsCompanionText(controlSelector),
                    cancellationToken);
                UiControlSnapshot selected = ResolveControl(capture.Layout, controlSelector, true);
                if (!selected.ClipCapable)
                    throw new SemanticException(
                        SemanticErrorKind.InvalidTarget,
                        "The uniquely selected UI control is not screenshot-clip capable.",
                        selected.ToJsonObject());
                return new UiEvidenceTarget
                {
                    TargetKind = "control",
                    TargetId = selected.TargetId,
                    Selector = controlSelector.ToJsonObject(),
                    Target = selected.ToJsonObject(),
                    Layout = capture.Layout
                };
            }

            throw new SemanticException(
                SemanticErrorKind.InvalidTarget,
                "UI evidence target must be surface, window, or control.");
        }

        internal static async Task<JsonObject> FindWindowAsync(
            IGameRuntime runtime,
            UiWindowSelector selector,
            CancellationToken cancellationToken)
        {
            RequireWindowSelector(selector);
            UiCapture capture = await CaptureAsync(runtime, null, cancellationToken);
            UiWindowSnapshot window = ResolveWindow(capture, selector, true);
            return WindowResult(capture.Layout.CaptureId, selector, window, true);
        }

        internal static async Task<JsonObject> ObserveWindowAsync(
            IGameRuntime runtime,
            UiWindowSelector selector,
            CancellationToken cancellationToken)
        {
            RequireWindowSelector(selector);
            UiCapture capture = await CaptureAsync(runtime, null, cancellationToken);
            UiWindowSnapshot window = ResolveWindow(capture, selector, false);
            return WindowResult(capture.Layout.CaptureId, selector, window, false);
        }

        internal static async Task<JsonObject> FindControlAsync(
            IGameRuntime runtime,
            UiControlSelector selector,
            CancellationToken cancellationToken)
        {
            RequireControlSelector(selector);
            UiCapture capture = await CaptureAsync(
                runtime, selector.SurfaceId, NeedsCompanionText(selector), cancellationToken);
            UiControlSnapshot control = ResolveControl(capture.Layout, selector, true);
            return ControlResult(capture.Layout.CaptureId, selector, control, true);
        }

        internal static Task<JsonObject> SnapshotControlAsync(
            IGameRuntime runtime,
            UiControlSelector selector,
            CancellationToken cancellationToken)
        {
            return FindControlAsync(runtime, selector, cancellationToken);
        }

        internal static async Task<JsonObject> ObserveControlAsync(
            IGameRuntime runtime,
            UiControlSelector selector,
            CancellationToken cancellationToken)
        {
            RequireControlSelector(selector);
            UiCapture capture = await CaptureAsync(
                runtime, selector.SurfaceId, NeedsCompanionText(selector), cancellationToken);
            UiControlSnapshot control = ResolveControl(capture.Layout, selector, false);
            return ControlResult(capture.Layout.CaptureId, selector, control, false);
        }

        internal static async Task<JsonObject> ClickAsync(
            IGameRuntime runtime,
            UiControlSelector selector,
            CancellationToken cancellationToken)
        {
            RequireControlSelector(selector);
            IUiInteractionRuntime ui = AgentUiInteractionRuntime.Resolve(runtime);
            UiCapture before = await CaptureAsync(ui, selector.SurfaceId, cancellationToken);
            UiControlSnapshot control = ResolveControl(before.Layout, selector, true);
            RequireActionable(control);

            JsonValue bridgeResult = await ui.ClickUiTargetAsync(
                control.TargetId, DefaultUiTimeoutMilliseconds, cancellationToken);
            ValidateActionResult(bridgeResult, "click_ui_target rejected the freshly resolved UI control.");

            UiCapture after = await CaptureAsync(ui, selector.SurfaceId, cancellationToken);
            UiControlSnapshot afterControl = ResolveControl(after.Layout, selector, false);
            return ActionResult("click", selector, before, control, after, afterControl, bridgeResult);
        }

        internal static async Task<JsonObject> ScrollAsync(
            IGameRuntime runtime,
            UiControlSelector selector,
            double? deltaX,
            double? deltaY,
            double? targetX,
            double? targetY,
            CancellationToken cancellationToken)
        {
            RequireControlSelector(selector);
            if (!deltaX.HasValue && !deltaY.HasValue && !targetX.HasValue && !targetY.HasValue)
                throw new SemanticException(SemanticErrorKind.InvalidTarget,
                    "A UI scroll requires at least one delta or absolute target offset.");

            IUiInteractionRuntime ui = AgentUiInteractionRuntime.Resolve(runtime);
            UiCapture before = await CaptureAsync(ui, selector.SurfaceId, cancellationToken);
            UiControlSnapshot control = ResolveControl(before.Layout, selector, true);
            if (control.Scroll == null)
                throw new SemanticException(SemanticErrorKind.UiControlNotScrollable,
                    "The uniquely selected UI control has no scroll snapshot.", control.ToJsonObject());

            JsonValue bridgeResult = await ui.ScrollUiTargetAsync(
                control.TargetId, deltaX, deltaY, targetX, targetY,
                DefaultUiTimeoutMilliseconds, cancellationToken);
            ValidateActionResult(bridgeResult, "scroll_ui_target rejected the freshly resolved UI control.");

            UiCapture after = await CaptureAsync(ui, selector.SurfaceId, cancellationToken);
            UiControlSnapshot afterControl = ResolveControl(after.Layout, selector, false);
            return ActionResult("scroll", selector, before, control, after, afterControl, bridgeResult);
        }

        internal static async Task<JsonObject> FocusTextAsync(
            IGameRuntime runtime,
            UiControlSelector selector,
            CancellationToken cancellationToken)
        {
            RequireControlSelector(selector);
            IUiTextInteractionRuntime textRuntime = AgentUiInteractionRuntime.ResolveText(runtime);
            UiControlSelector identity = TextIdentitySelector(selector);
            UiCapture before = await CaptureAsync(runtime, selector.SurfaceId, true, cancellationToken);
            UiControlSnapshot control = ResolveControl(before.Layout, selector, true);
            RequireTextInput(control);
            RequireSameIdentity(before.Layout, identity, control);

            JsonValue bridgeResult = await textRuntime.FocusUiAsync(
                control.SurfaceId,
                control.Source,
                control.ScreenRect.X,
                control.ScreenRect.Y,
                control.ScreenRect.Width,
                control.ScreenRect.Height,
                control.ValueText ?? string.Empty,
                10000,
                cancellationToken);
            ValidateActionResult(bridgeResult, "focus_ui rejected the freshly resolved real text field.");
            if (!ReadBool(bridgeResult, "focused"))
                throw new SemanticException(
                    SemanticErrorKind.UiTextVerificationFailed,
                    "focus_ui did not independently observe the requested real text field as focused.",
                    bridgeResult);

            UiCapture after = await CaptureAsync(runtime, selector.SurfaceId, true, cancellationToken);
            UiControlSnapshot afterControl = ResolveControl(after.Layout, identity, true);
            JsonObject result = ActionResult(
                "focus_text", selector, before, control, after, afterControl, bridgeResult);
            result.Add("focusVerifiedByRealControl", ReadBool(bridgeResult, "focused"));
            return result;
        }

        internal static Task<JsonObject> ClearTextAsync(
            IGameRuntime runtime,
            UiControlSelector selector,
            CancellationToken cancellationToken)
        {
            return TypeTextAsync(
                runtime, selector, string.Empty, "replace", false, true, cancellationToken);
        }

        internal static async Task<JsonObject> TypeTextAsync(
            IGameRuntime runtime,
            UiControlSelector selector,
            string textValue,
            string mode,
            bool pressEnter,
            bool requireExact,
            CancellationToken cancellationToken)
        {
            RequireControlSelector(selector);
            if (textValue == null)
                throw new SemanticException(SemanticErrorKind.InvalidTarget,
                    "TypeText requires text; use an empty string to clear the field.");
            mode = string.IsNullOrWhiteSpace(mode) ? "replace" : mode.Trim().ToLowerInvariant();
            if (mode != "replace" && mode != "append")
                throw new SemanticException(SemanticErrorKind.InvalidTarget,
                    "TypeText mode must be replace or append.");

            IUiTextInteractionRuntime textRuntime = AgentUiInteractionRuntime.ResolveText(runtime);
            UiControlSelector identity = TextIdentitySelector(selector);
            UiCapture before = await CaptureAsync(runtime, selector.SurfaceId, true, cancellationToken);
            UiControlSnapshot control = ResolveControl(before.Layout, selector, true);
            RequireTextInput(control);
            RequireSameIdentity(before.Layout, identity, control);

            string expected = mode == "append"
                ? (control.ValueText ?? string.Empty) + textValue
                : textValue;
            JsonValue bridgeResult = await textRuntime.TypeTextAsync(
                control.SurfaceId,
                control.Source,
                control.ScreenRect.X,
                control.ScreenRect.Y,
                control.ScreenRect.Width,
                control.ScreenRect.Height,
                control.ValueText ?? string.Empty,
                textValue,
                mode,
                pressEnter,
                10000,
                cancellationToken);
            ValidateActionResult(bridgeResult, "type_text rejected the freshly resolved real text field.");

            UiCapture after = await CaptureAsync(runtime, selector.SurfaceId, true, cancellationToken);
            UiControlSnapshot afterControl = ResolveControl(after.Layout, identity, true);
            string bridgeAfter = ReadString(bridgeResult, "afterValue");
            if (bridgeAfter == null ||
                !string.Equals(afterControl.ValueText ?? string.Empty, bridgeAfter, StringComparison.Ordinal))
            {
                JsonObject details = new JsonObject();
                details.Add("selector", selector.ToJsonObject());
                details.Add("requested", textValue);
                details.Add("expected", expected);
                details.Add("bridgeAfter", bridgeAfter == null
                    ? JsonValue.Null
                    : (JsonValue)new JsonString(bridgeAfter));
                details.Add("freshAfter", afterControl.ValueText ?? string.Empty);
                details.Add("bridgeResult", bridgeResult ?? JsonValue.Null);
                throw new SemanticException(
                    SemanticErrorKind.UiTextVerificationFailed,
                    "Fresh UI observation did not confirm the real text-field value returned by the input tool.",
                    details);
            }

            bool acceptedExactly = string.Equals(bridgeAfter, expected, StringComparison.Ordinal);
            if (requireExact && !acceptedExactly)
            {
                JsonObject details = new JsonObject();
                details.Add("selector", selector.ToJsonObject());
                details.Add("expected", expected);
                details.Add("actual", bridgeAfter);
                details.Add("bridgeResult", bridgeResult ?? JsonValue.Null);
                throw new SemanticException(
                    SemanticErrorKind.UiTextVerificationFailed,
                    "The real text field did not accept the exact requested text.",
                    details);
            }

            JsonObject result = ActionResult(
                textValue.Length == 0 && mode == "replace" ? "clear_text" : "type_text",
                selector,
                before,
                control,
                after,
                afterControl,
                bridgeResult);
            result.Add("requestedText", textValue);
            result.Add("expectedText", expected);
            result.Add("observedText", bridgeAfter);
            result.Add("acceptedExactly", acceptedExactly);
            result.Add("requireExact", requireExact);
            result.Add("pressEnter", pressEnter);
            return result;
        }

        internal static Task<JsonObject> AcceptAsync(
            IGameRuntime runtime,
            UiWindowSelector selector,
            CancellationToken cancellationToken)
        {
            return WindowCommandAsync(runtime, selector, "accept", cancellationToken);
        }

        internal static Task<JsonObject> CancelAsync(
            IGameRuntime runtime,
            UiWindowSelector selector,
            CancellationToken cancellationToken)
        {
            return WindowCommandAsync(runtime, selector, "cancel", cancellationToken);
        }

        internal static Task<JsonObject> CloseAsync(
            IGameRuntime runtime,
            UiWindowSelector selector,
            CancellationToken cancellationToken)
        {
            return WindowCommandAsync(runtime, selector, "close", cancellationToken);
        }

        private static async Task<JsonObject> WindowCommandAsync(
            IGameRuntime runtime,
            UiWindowSelector selector,
            string command,
            CancellationToken cancellationToken)
        {
            RequireWindowSelector(selector);
            IUiInteractionRuntime ui = AgentUiInteractionRuntime.Resolve(runtime);
            UiCapture before = await CaptureAsync(ui, null, cancellationToken);
            UiWindowSnapshot window = ResolveWindow(before, selector, true);

            if (command == "accept" || command == "cancel")
                RequireCurrentWindow(before.State, window);
            if (command == "close")
                RequireUniqueWindowType(before.State, window);

            JsonValue bridgeResult;
            if (command == "accept") bridgeResult = await ui.PressAcceptAsync(cancellationToken);
            else if (command == "cancel") bridgeResult = await ui.PressCancelAsync(cancellationToken);
            else bridgeResult = await ui.CloseWindowAsync(window.Type, cancellationToken);
            ValidateActionResult(bridgeResult, command + " rejected the freshly selected UI window.");

            UiCapture after = await CaptureAsync(ui, null, cancellationToken);
            UiWindowSnapshot afterWindow = ResolveWindow(after, selector, false);
            JsonObject result = new JsonObject();
            result.Add("ok", true);
            result.Add("executed", true);
            result.Add("command", command);
            result.Add("freshResolved", true);
            result.Add("selector", selector.ToJsonObject());
            result.Add("beforeCaptureId", before.Layout.CaptureId);
            result.Add("beforeTargetId", window.SurfaceTargetId);
            result.Add("beforeWindow", window.ToJsonObject());
            result.Add("afterCaptureId", after.Layout.CaptureId);
            result.Add("afterTargetId", afterWindow == null ? JsonValue.Null : (JsonValue)new JsonString(afterWindow.SurfaceTargetId));
            result.Add("afterWindow", afterWindow == null ? JsonValue.Null : afterWindow.ToJsonObject());
            result.Add("changed", ReadChanged(bridgeResult));
            result.Add("bridgeResult", bridgeResult ?? JsonValue.Null);
            return result;
        }

        private static async Task<UiCapture> CaptureAsync(
            IGameRuntime runtime,
            string surfaceId,
            CancellationToken cancellationToken)
        {
            return await CaptureAsync(runtime, surfaceId, false, cancellationToken);
        }

        private static async Task<UiCapture> CaptureAsync(
            IGameRuntime runtime,
            string surfaceId,
            bool includeCompanionText,
            CancellationToken cancellationToken)
        {
            IUiInteractionRuntime ui = AgentUiInteractionRuntime.Resolve(runtime);
            IUiTextInteractionRuntime text = null;
            if (includeCompanionText)
            {
                text = runtime as IUiTextInteractionRuntime;
                if (text == null && runtime is AgentClient)
                    text = AgentUiInteractionRuntime.ResolveText(runtime);
            }
            return await CaptureAsync(ui, text, surfaceId, cancellationToken);
        }

        private static async Task<UiCapture> CaptureAsync(
            IUiInteractionRuntime ui,
            string surfaceId,
            CancellationToken cancellationToken)
        {
            return await CaptureAsync(ui, null, surfaceId, cancellationToken);
        }

        private static async Task<UiCapture> CaptureAsync(
            IUiInteractionRuntime ui,
            IUiTextInteractionRuntime text,
            string surfaceId,
            CancellationToken cancellationToken)
        {
            // Capture-scoped target IDs come from a new layout. Window state is read
            // immediately afterwards so accept/cancel/close never select a snapshot
            // that predates a potentially delayed layout capture.
            JsonValue rawLayout = await ui.GetUiLayoutAsync(
                surfaceId, DefaultUiTimeoutMilliseconds, cancellationToken);
            UiStateSnapshot state = UiSnapshotParser.ParseState(
                await ui.GetUiStateAsync(cancellationToken));
            UiLayoutSnapshot layout = UiSnapshotParser.ParseLayout(rawLayout, state);
            if (text != null)
            {
                JsonValue semantic = await text.ReadUiSemanticStateAsync(
                    surfaceId, DefaultUiTimeoutMilliseconds, cancellationToken);
                if (semantic != null)
                    UiSnapshotParser.MergeSemanticTextFields(layout, semantic);
            }
            return new UiCapture { State = state, Layout = layout };
        }

        private static UiWindowSnapshot ResolveWindow(
            UiCapture capture,
            UiWindowSelector selector,
            bool required)
        {
            List<UiWindowSnapshot> matches = new List<UiWindowSnapshot>();
            for (int i = 0; i < capture.State.Windows.Count; i++)
            {
                UiWindowSnapshot window = capture.State.Windows[i];
                if (!window.IsOpen || !MatchesWindow(window, selector, capture.Layout)) continue;
                matches.Add(window);
            }

            if (selector.Ordinal.HasValue)
            {
                int ordinal = selector.Ordinal.Value;
                if (ordinal <= 0)
                    throw new SemanticException(SemanticErrorKind.InvalidTarget,
                        "UI selector ordinal must be a 1-based positive integer.");
                if (ordinal <= matches.Count) return matches[ordinal - 1];
                if (!required) return null;
                throw NotFoundWindow(selector, matches.Count);
            }

            if (matches.Count == 1) return matches[0];
            if (matches.Count == 0)
            {
                if (!required) return null;
                throw NotFoundWindow(selector, 0);
            }
            throw new SemanticException(SemanticErrorKind.AmbiguousUiWindow,
                "UI window selector matched " + matches.Count +
                " windows. Add another selector field or an explicit ordinal.",
                WindowCandidates(selector, matches));
        }

        private static UiControlSnapshot ResolveControl(
            UiLayoutSnapshot layout,
            UiControlSelector selector,
            bool required)
        {
            List<UiControlSnapshot> matches = new List<UiControlSnapshot>();
            foreach (UiControlSnapshot control in layout.Controls)
                if (MatchesControl(control, selector)) matches.Add(control);

            if (selector.Ordinal.HasValue)
            {
                int ordinal = selector.Ordinal.Value;
                if (ordinal <= 0)
                    throw new SemanticException(SemanticErrorKind.InvalidTarget,
                        "UI selector ordinal must be a 1-based positive integer.");
                if (ordinal <= matches.Count) return matches[ordinal - 1];
                if (!required) return null;
                throw NotFoundControl(selector, matches.Count, layout.CaptureId);
            }

            if (matches.Count == 1) return matches[0];
            if (matches.Count == 0)
            {
                if (!required) return null;
                throw NotFoundControl(selector, 0, layout.CaptureId);
            }
            throw new SemanticException(SemanticErrorKind.AmbiguousUiControl,
                "UI control selector matched " + matches.Count +
                " controls in fresh capture " + layout.CaptureId +
                ". Add another selector field or an explicit ordinal.",
                ControlCandidates(selector, matches, layout.CaptureId));
        }

        private static bool MatchesWindow(
            UiWindowSnapshot window,
            UiWindowSelector selector,
            UiLayoutSnapshot layout)
        {
            return MatchWindowSurface(selector.SurfaceId, window, layout) &&
                MatchType(selector.WindowType, window.Type) &&
                MatchCategory(selector.WindowLayer, window.Layer) &&
                MatchExact(selector.WindowTitle, window.Title);
        }

        private static bool MatchWindowSurface(
            string expected,
            UiWindowSnapshot window,
            UiLayoutSnapshot layout)
        {
            if (string.IsNullOrWhiteSpace(expected)) return true;
            string query = expected.Trim();
            if (string.Equals(query, window.SurfaceTargetId, StringComparison.Ordinal)) return true;
            for (int i = 0; i < layout.Surfaces.Count; i++)
            {
                UiSurfaceSnapshot surface = layout.Surfaces[i];
                if (string.Equals(query, surface.SurfaceTargetId, StringComparison.Ordinal) &&
                    surface.WindowId == window.Id) return true;
            }
            return false;
        }

        private static bool MatchesControl(UiControlSnapshot control, UiControlSelector selector)
        {
            if (!MatchExact(selector.SurfaceId, control.SurfaceId) ||
                !MatchType(selector.WindowType, control.WindowType) ||
                !MatchCategory(selector.WindowLayer, control.WindowLayer) ||
                !MatchExact(selector.WindowTitle, control.WindowTitle) ||
                !MatchCategory(selector.SurfaceKind, control.SurfaceKind) ||
                !MatchCategory(selector.ControlKind, control.Kind) ||
                !MatchExact(selector.Source, control.Source) ||
                !MatchCategory(selector.Role, control.Role) ||
                !MatchExact(selector.Label, control.Label) ||
                !MatchExact(selector.StableText, control.StableText) ||
                !MatchExact(selector.ValueText, control.ValueText)) return false;
            if (selector.Actionable.HasValue && selector.Actionable.Value != control.Actionable) return false;
            if (selector.Enabled.HasValue && selector.Enabled.Value != control.Enabled) return false;
            if (selector.IsChecked.HasValue && selector.IsChecked.Value != control.IsChecked) return false;
            if (selector.AtTop.HasValue && (control.Scroll == null || selector.AtTop.Value != control.Scroll.AtTop)) return false;
            if (selector.AtBottom.HasValue && (control.Scroll == null || selector.AtBottom.Value != control.Scroll.AtBottom)) return false;
            return true;
        }

        private static bool MatchExact(string expected, string actual)
        {
            return string.IsNullOrWhiteSpace(expected) ||
                string.Equals(expected.Trim(), actual ?? string.Empty, StringComparison.Ordinal);
        }

        private static bool MatchCategory(string expected, string actual)
        {
            return string.IsNullOrWhiteSpace(expected) ||
                string.Equals(expected.Trim(), actual ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        private static bool MatchType(string expected, string actual)
        {
            if (string.IsNullOrWhiteSpace(expected)) return true;
            string query = expected.Trim();
            string value = actual ?? string.Empty;
            if (string.Equals(query, value, StringComparison.Ordinal)) return true;
            if (query.IndexOf('.') >= 0) return false;
            int separator = value.LastIndexOf('.');
            return separator >= 0 && string.Equals(query, value.Substring(separator + 1), StringComparison.Ordinal);
        }

        private static void RequireWindowSelector(UiWindowSelector selector)
        {
            if (selector == null || !selector.HasIdentity)
                throw new SemanticException(SemanticErrorKind.UiWindowSelectorRequired,
                    "A UI window operation requires at least one stable identity selector field.");
        }

        private static void RequireControlSelector(UiControlSelector selector)
        {
            if (selector == null || !selector.HasIdentity)
                throw new SemanticException(SemanticErrorKind.UiControlSelectorRequired,
                    "A UI control operation requires at least one stable identity selector field.");
        }

        private static void RequireActionable(UiControlSnapshot control)
        {
            if (!control.Actionable)
                throw new SemanticException(SemanticErrorKind.UiControlNotActionable,
                    "The uniquely selected UI control is not actionable.", control.ToJsonObject());
            if (!control.Enabled)
                throw new SemanticException(SemanticErrorKind.UiControlDisabled,
                    "The uniquely selected UI control is disabled.", control.ToJsonObject());
        }

        private static void RequireTextInput(UiControlSnapshot control)
        {
            if (control == null ||
                !string.Equals(control.Kind, "text_field", StringComparison.OrdinalIgnoreCase) ||
                control.ScreenRect == null ||
                control.ScreenRect.Width <= 0d ||
                control.ScreenRect.Height <= 0d ||
                !IsSupportedTextSource(control.Source))
            {
                throw new SemanticException(
                    SemanticErrorKind.UiControlNotTextInput,
                    "The uniquely selected control is not a supported observed real IMGUI text field.",
                    control == null ? JsonValue.Null : control.ToJsonObject());
            }
            if (control.Disabled == true)
                throw new SemanticException(
                    SemanticErrorKind.UiControlDisabled,
                    "The uniquely selected real text field is disabled.",
                    control.ToJsonObject());
        }

        private static bool IsSupportedTextSource(string source)
        {
            return string.Equals(source, "widgets.text_field", StringComparison.Ordinal) ||
                string.Equals(source, "gui.text_field", StringComparison.Ordinal) ||
                string.Equals(source, "gui.text_field.style", StringComparison.Ordinal) ||
                string.Equals(source, "gui.text_field.limited_style", StringComparison.Ordinal);
        }

        private static bool NeedsCompanionText(UiControlSelector selector)
        {
            if (selector == null) return false;
            return string.Equals(selector.ControlKind, "text_field", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(selector.Role, "textbox", StringComparison.OrdinalIgnoreCase) ||
                IsSupportedTextSource(selector.Source) ||
                !string.IsNullOrWhiteSpace(selector.ValueText);
        }

        private static UiControlSelector TextIdentitySelector(UiControlSelector selector)
        {
            UiControlSelector identity = new UiControlSelector
            {
                SurfaceId = selector.SurfaceId,
                WindowType = selector.WindowType,
                WindowLayer = selector.WindowLayer,
                WindowTitle = selector.WindowTitle,
                SurfaceKind = selector.SurfaceKind,
                ControlKind = selector.ControlKind,
                Source = selector.Source,
                Role = selector.Role,
                Label = selector.Label,
                Actionable = selector.Actionable,
                Enabled = selector.Enabled,
                IsChecked = selector.IsChecked,
                Ordinal = selector.Ordinal
            };
            if (!identity.HasIdentity)
                throw new SemanticException(
                    SemanticErrorKind.UiControlSelectorRequired,
                    "Text interaction requires a structural identity selector independent of mutable field text.",
                    selector.ToJsonObject());
            return identity;
        }

        private static void RequireSameIdentity(
            UiLayoutSnapshot layout,
            UiControlSelector identity,
            UiControlSnapshot selected)
        {
            UiControlSnapshot structural = ResolveControl(layout, identity, true);
            if (!string.Equals(structural.TargetId, selected.TargetId, StringComparison.Ordinal))
            {
                JsonObject details = new JsonObject();
                details.Add("identitySelector", identity.ToJsonObject());
                details.Add("selected", selected.ToJsonObject());
                details.Add("structuralMatch", structural.ToJsonObject());
                throw new SemanticException(
                    SemanticErrorKind.AmbiguousUiControl,
                    "Mutable text contributed to selecting a different control than the required structural identity.",
                    details);
            }
        }

        private static void RequireCurrentWindow(UiStateSnapshot state, UiWindowSnapshot selected)
        {
            UiWindowSnapshot top = null;
            for (int i = 0; i < state.Windows.Count; i++)
                if (state.Windows[i].IsOpen && (top == null || state.Windows[i].Index > top.Index))
                    top = state.Windows[i];
            if (top == null || top.Id != selected.Id || !selected.GetsInput)
                throw new SemanticException(SemanticErrorKind.UiWindowNotCurrent,
                    "press_accept/press_cancel can target only the uniquely selected current input window.",
                    selected.ToJsonObject());
        }

        private static void RequireUniqueWindowType(UiStateSnapshot state, UiWindowSnapshot selected)
        {
            int count = 0;
            for (int i = 0; i < state.Windows.Count; i++)
                if (state.Windows[i].IsOpen && string.Equals(state.Windows[i].Type, selected.Type, StringComparison.Ordinal))
                    count++;
            if (count != 1)
                throw new SemanticException(SemanticErrorKind.AmbiguousUiWindow,
                    "close_window addresses a window type, so the selected current type must be unique.",
                    selected.ToJsonObject());
        }

        private static void ValidateActionResult(JsonValue raw, string message)
        {
            JsonObject result = SemanticJson.ResultObject(raw, message);
            bool? success = SemanticJson.GetBool(result, "success");
            if (success.HasValue && !success.Value)
                throw new SemanticException(SemanticErrorKind.ActionRejected, message, result);
        }

        private static bool ReadChanged(JsonValue raw)
        {
            return raw != null && raw.IsObject &&
                (SemanticJson.GetBool(raw.AsObject(), "changed") ?? false);
        }

        private static bool ReadBool(JsonValue raw, string name)
        {
            return raw != null && raw.IsObject &&
                (SemanticJson.GetBool(raw.AsObject(), name) ?? false);
        }

        private static string ReadString(JsonValue raw, string name)
        {
            return raw != null && raw.IsObject
                ? SemanticJson.GetString(raw.AsObject(), name)
                : null;
        }

        private static JsonObject WindowResult(
            int captureId,
            UiWindowSelector selector,
            UiWindowSnapshot window,
            bool strictFind)
        {
            JsonObject result = new JsonObject();
            result.Add("ok", true);
            result.Add("captureId", captureId);
            result.Add("freshCapture", true);
            result.Add("selector", selector.ToJsonObject());
            result.Add("found", window != null);
            result.Add("matchCount", window == null ? 0 : 1);
            if (window == null)
            {
                result.Add("targetId", JsonValue.Null);
                return result;
            }
            result.Add("targetId", window.SurfaceTargetId);
            foreach (KeyValuePair<string, JsonValue> pair in window.ToJsonObject().Members)
                if (!string.Equals(pair.Key, "surfaceId", StringComparison.Ordinal)) result.Add(pair.Key, pair.Value);
            result.Add("strictFind", strictFind);
            return result;
        }

        private static JsonObject ControlResult(
            int captureId,
            UiControlSelector selector,
            UiControlSnapshot control,
            bool strictFind)
        {
            JsonObject result = new JsonObject();
            result.Add("ok", true);
            result.Add("captureId", captureId);
            result.Add("freshCapture", true);
            result.Add("selector", selector.ToJsonObject());
            result.Add("found", control != null);
            result.Add("matchCount", control == null ? 0 : 1);
            if (control == null)
            {
                result.Add("targetId", JsonValue.Null);
                return result;
            }
            foreach (KeyValuePair<string, JsonValue> pair in control.ToJsonObject().Members)
                result.Add(pair.Key, pair.Value);
            result.Add("strictFind", strictFind);
            return result;
        }

        private static JsonObject ActionResult(
            string command,
            UiControlSelector selector,
            UiCapture before,
            UiControlSnapshot beforeControl,
            UiCapture after,
            UiControlSnapshot afterControl,
            JsonValue bridgeResult)
        {
            JsonObject result = new JsonObject();
            result.Add("ok", true);
            result.Add("executed", true);
            result.Add("command", command);
            bool bridgeChanged = ReadChanged(bridgeResult);
            bool observedChanged = ControlChanged(beforeControl, afterControl);
            result.Add("changed", bridgeChanged || observedChanged);
            result.Add("bridgeChanged", bridgeChanged);
            result.Add("observedControlChanged", observedChanged);
            result.Add("freshResolved", true);
            result.Add("selector", selector.ToJsonObject());
            result.Add("beforeCaptureId", before.Layout.CaptureId);
            result.Add("beforeTargetId", beforeControl.TargetId);
            result.Add("beforeControl", beforeControl.ToJsonObject());
            if (beforeControl.IsChecked.HasValue) result.Add("beforeIsChecked", beforeControl.IsChecked.Value);
            else result.Add("beforeIsChecked", JsonValue.Null);
            result.Add("afterCaptureId", after.Layout.CaptureId);
            result.Add("afterTargetId", afterControl == null ? JsonValue.Null : (JsonValue)new JsonString(afterControl.TargetId));
            result.Add("afterControl", afterControl == null ? JsonValue.Null : afterControl.ToJsonObject());
            if (afterControl != null && afterControl.IsChecked.HasValue) result.Add("afterIsChecked", afterControl.IsChecked.Value);
            else result.Add("afterIsChecked", JsonValue.Null);
            result.Add("bridgeResult", bridgeResult ?? JsonValue.Null);
            return result;
        }

        private static bool ControlChanged(UiControlSnapshot before, UiControlSnapshot after)
        {
            if (before == null || after == null) return before != after;
            if (before.IsChecked != after.IsChecked || before.Disabled != after.Disabled ||
                !string.Equals(before.ValueText, after.ValueText, StringComparison.Ordinal) ||
                !string.Equals(before.Label, after.Label, StringComparison.Ordinal) ||
                !string.Equals(before.StableText, after.StableText, StringComparison.Ordinal)) return true;
            if (before.Scroll == null || after.Scroll == null) return before.Scroll != after.Scroll;
            return Math.Abs(before.Scroll.OffsetX - after.Scroll.OffsetX) > 0.001d ||
                Math.Abs(before.Scroll.OffsetY - after.Scroll.OffsetY) > 0.001d;
        }

        private static SemanticException NotFoundWindow(UiWindowSelector selector, int count)
        {
            JsonObject details = new JsonObject();
            details.Add("selector", selector.ToJsonObject());
            details.Add("matchCount", count);
            return new SemanticException(SemanticErrorKind.UiWindowNotFound,
                "No open UI window matched the strict selector.", details);
        }

        private static SemanticException NotFoundControl(UiControlSelector selector, int count, int captureId)
        {
            JsonObject details = new JsonObject();
            details.Add("selector", selector.ToJsonObject());
            details.Add("captureId", captureId);
            details.Add("matchCount", count);
            return new SemanticException(SemanticErrorKind.UiControlNotFound,
                "No UI control matched the strict selector in fresh capture " + captureId + ".", details);
        }

        private static JsonObject WindowCandidates(UiWindowSelector selector, List<UiWindowSnapshot> matches)
        {
            JsonObject details = new JsonObject();
            details.Add("selector", selector.ToJsonObject());
            details.Add("matchCount", matches.Count);
            JsonArray candidates = new JsonArray();
            for (int i = 0; i < matches.Count; i++) candidates.Add(matches[i].ToJsonObject());
            details.Add("candidates", candidates);
            return details;
        }

        private static JsonObject ControlCandidates(
            UiControlSelector selector,
            List<UiControlSnapshot> matches,
            int captureId)
        {
            JsonObject details = new JsonObject();
            details.Add("selector", selector.ToJsonObject());
            details.Add("captureId", captureId);
            details.Add("matchCount", matches.Count);
            JsonArray candidates = new JsonArray();
            for (int i = 0; i < matches.Count; i++) candidates.Add(matches[i].ToJsonObject());
            details.Add("candidates", candidates);
            return details;
        }

        private sealed class UiCapture
        {
            public UiStateSnapshot State;
            public UiLayoutSnapshot Layout;
        }
    }
}
