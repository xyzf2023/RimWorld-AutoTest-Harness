using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimWorldAutoTestHarness.Tools.UiInput
{
    /// <summary>
    /// Generic, next-draw IMGUI text interaction. A Controller first resolves one
    /// fresh text_field from the current structured layout and passes its exact
    /// surface/source/screen rectangle plus the observed value. This runtime then
    /// focuses that real GUI control and feeds ordinary keyboard events through
    /// Widgets/GUI.TextField. It never reads or writes a product backing field.
    /// </summary>
    internal static class GenericUiTextInput
    {
        internal const string PatchCategory = "Harness.UiInput";
        private const int DefaultTimeoutMs = 10000;
        private const int MinTimeoutMs = 250;
        private const int MaxTimeoutMs = 60000;
        private const int MaxTextLength = 512;
        private const float RectTolerance = 1.25f;

        private static readonly object Sync = new object();
        private static bool patched;
        private static InputRequest pending;
        private static SemanticCaptureRequest pendingCapture;

        [ThreadStatic]
        private static Stack<string> surfaceStack;

        internal static async Task<object> CaptureSemanticStateAsync(
            CancellationToken cancellationToken,
            string surfaceTargetId,
            int timeoutMs)
        {
            timeoutMs = timeoutMs <= 0 ? 2000 : timeoutMs;
            timeoutMs = Math.Max(MinTimeoutMs, Math.Min(MaxTimeoutMs, timeoutMs));
            surfaceTargetId = string.IsNullOrWhiteSpace(surfaceTargetId)
                ? null
                : surfaceTargetId.Trim();

            EnsurePatched();
            SemanticCaptureRequest request = new SemanticCaptureRequest
            {
                RequestedSurfaceTargetId = surfaceTargetId,
                TimeoutMs = timeoutMs
            };

            lock (Sync)
            {
                if (pendingCapture != null)
                    return Failure("CaptureBusy", "Another generic UI semantic capture is pending.", surfaceTargetId, null);
                pendingCapture = request;
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                while (!request.Completion.Task.IsCompleted && stopwatch.ElapsedMilliseconds < timeoutMs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await NativeToolCatalog.NextFrameAsync(cancellationToken).ConfigureAwait(false);
                }

                if (!request.Completion.Task.IsCompleted)
                {
                    CancelCapture(request);
                    return Failure(
                        "UiSemanticCaptureTimeout",
                        surfaceTargetId == null
                            ? "Timed out waiting for a completed real IMGUI Window draw."
                            : "Timed out waiting for the requested real IMGUI Window surface to draw.",
                        surfaceTargetId,
                        null);
                }

                return await request.Completion.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                CancelCapture(request);
                throw;
            }
            catch (Exception ex)
            {
                CancelCapture(request);
                return Failure(
                    "UiSemanticCaptureError",
                    ex.GetType().Name + ": " + ex.Message,
                    surfaceTargetId,
                    null);
            }
        }

        internal static async Task<object> FocusAsync(
            CancellationToken cancellationToken,
            string surfaceTargetId,
            string source,
            float screenX,
            float screenY,
            float screenWidth,
            float screenHeight,
            string expectedValue,
            int timeoutMs)
        {
            InputRequest request;
            string validation = ValidateTarget(
                surfaceTargetId,
                source,
                screenX,
                screenY,
                screenWidth,
                screenHeight,
                expectedValue,
                null,
                "focus",
                ref timeoutMs);
            if (validation != null)
            {
                return Failure("InvalidRequest", validation, surfaceTargetId, source);
            }

            EnsurePatched();
            request = new InputRequest
            {
                Operation = InputOperation.Focus,
                SurfaceTargetId = surfaceTargetId,
                Source = source,
                ScreenRect = new Rect(screenX, screenY, screenWidth, screenHeight),
                ExpectedBefore = expectedValue,
                ControlName = "rimautotest-ui-" + Guid.NewGuid().ToString("N"),
                Stage = InputStage.WaitingForFocus,
                TimeoutMs = timeoutMs
            };

            if (!TryQueue(request, out string queueError))
            {
                return Failure("InputBusy", queueError, surfaceTargetId, source);
            }

            return await WaitAsync(request, cancellationToken).ConfigureAwait(false);
        }

        internal static async Task<object> TypeAsync(
            CancellationToken cancellationToken,
            string surfaceTargetId,
            string source,
            float screenX,
            float screenY,
            float screenWidth,
            float screenHeight,
            string expectedValue,
            string text,
            string mode,
            bool pressEnter,
            int timeoutMs)
        {
            if (text == null)
            {
                return Failure(
                    "InvalidRequest",
                    "text is required; pass an empty string to clear the field.",
                    surfaceTargetId,
                    source);
            }

            if (text.Length > MaxTextLength)
            {
                return Failure(
                    "InvalidRequest",
                    "text exceeds the bounded " + MaxTextLength + " character limit.",
                    surfaceTargetId,
                    source);
            }

            mode = string.IsNullOrWhiteSpace(mode) ? "replace" : mode.Trim().ToLowerInvariant();
            if (mode != "replace" && mode != "append")
            {
                return Failure(
                    "InvalidRequest",
                    "mode must be 'replace' or 'append'.",
                    surfaceTargetId,
                    source);
            }

            string validation = ValidateTarget(
                surfaceTargetId,
                source,
                screenX,
                screenY,
                screenWidth,
                screenHeight,
                expectedValue,
                text,
                mode,
                ref timeoutMs);
            if (validation != null)
            {
                return Failure("InvalidRequest", validation, surfaceTargetId, source);
            }

            EnsurePatched();
            InputRequest request = new InputRequest
            {
                Operation = InputOperation.TypeText,
                SurfaceTargetId = surfaceTargetId,
                Source = source,
                ScreenRect = new Rect(screenX, screenY, screenWidth, screenHeight),
                ExpectedBefore = expectedValue,
                RequestedText = text,
                Mode = mode,
                PressEnter = pressEnter,
                ControlName = "rimautotest-ui-" + Guid.NewGuid().ToString("N"),
                Stage = InputStage.WaitingForFocus,
                TimeoutMs = timeoutMs
            };

            if (!TryQueue(request, out string queueError))
            {
                return Failure("InputBusy", queueError, surfaceTargetId, source);
            }

            return await WaitAsync(request, cancellationToken).ConfigureAwait(false);
        }

        private static string ValidateTarget(
            string surfaceTargetId,
            string source,
            float screenX,
            float screenY,
            float screenWidth,
            float screenHeight,
            string expectedValue,
            string text,
            string operation,
            ref int timeoutMs)
        {
            if (string.IsNullOrWhiteSpace(surfaceTargetId))
                return "surfaceTargetId is required from a fresh get_ui_layout result.";
            if (source != "widgets.text_field" &&
                source != "gui.text_field" &&
                source != "gui.text_field.style" &&
                source != "gui.text_field.limited_style")
            {
                return "source must identify a supported real IMGUI text field returned by structured UI observation.";
            }
            if (float.IsNaN(screenX) || float.IsInfinity(screenX) ||
                float.IsNaN(screenY) || float.IsInfinity(screenY) ||
                float.IsNaN(screenWidth) || float.IsInfinity(screenWidth) ||
                float.IsNaN(screenHeight) || float.IsInfinity(screenHeight) ||
                screenWidth <= 0f || screenHeight <= 0f)
            {
                return "screen rectangle must contain finite coordinates and positive dimensions.";
            }

            timeoutMs = timeoutMs <= 0 ? DefaultTimeoutMs : timeoutMs;
            timeoutMs = Math.Max(MinTimeoutMs, Math.Min(MaxTimeoutMs, timeoutMs));
            return null;
        }

        private static void EnsurePatched()
        {
            lock (Sync)
            {
                if (patched)
                    return;

                new Harmony("xyzf.rimworldautotestharness.ui-input")
                    .PatchCategory(typeof(GenericUiTextInput).Assembly, PatchCategory);
                patched = true;
            }
        }

        internal static void EnsurePatchesInstalled()
        {
            EnsurePatched();
        }

        private static bool TryQueue(InputRequest request, out string error)
        {
            lock (Sync)
            {
                if (pending != null)
                {
                    error = "Another generic UI input request is pending.";
                    return false;
                }

                pending = request;
                error = null;
                return true;
            }
        }

        private static async Task<object> WaitAsync(
            InputRequest request,
            CancellationToken cancellationToken)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                while (!request.Completion.Task.IsCompleted &&
                       stopwatch.ElapsedMilliseconds < request.TimeoutMs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await NativeToolCatalog.NextFrameAsync(cancellationToken).ConfigureAwait(false);
                }

                if (!request.Completion.Task.IsCompleted)
                {
                    Cancel(request);
                    return Failure(
                        "UiInputTimeout",
                        "Timed out waiting for the freshly resolved text field to draw and accept input.",
                        request.SurfaceTargetId,
                        request.Source,
                        request.BeforeValue,
                        request.LastObservedValue);
                }

                return await request.Completion.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Cancel(request);
                throw;
            }
            catch (Exception ex)
            {
                Cancel(request);
                return Failure(
                    "UiInputError",
                    ex.GetType().Name + ": " + ex.Message,
                    request.SurfaceTargetId,
                    request.Source,
                    request.BeforeValue,
                    request.LastObservedValue);
            }
        }

        private static void Cancel(InputRequest request)
        {
            lock (Sync)
            {
                if (ReferenceEquals(pending, request))
                    pending = null;
            }
        }

        private static void CancelCapture(SemanticCaptureRequest request)
        {
            lock (Sync)
            {
                if (ReferenceEquals(pendingCapture, request))
                    pendingCapture = null;
            }
        }

        internal static void BeginSurface(Window window)
        {
            if (surfaceStack == null)
                surfaceStack = new Stack<string>();
            string surfaceTargetId = BuildSurfaceTargetId(window);
            surfaceStack.Push(surfaceTargetId);

            lock (Sync)
            {
                SemanticCaptureRequest capture = pendingCapture;
                if (capture == null)
                    return;

                int frame = Time.frameCount;
                if (capture.CapturingFrame < 0)
                    capture.CapturingFrame = frame;
                else if (capture.RequestedSurfaceTargetId == null && frame > capture.CapturingFrame)
                    CompleteCapture(capture);

                if (ReferenceEquals(pendingCapture, capture) && frame == capture.CapturingFrame)
                    capture.BeginSurface(surfaceTargetId);
            }
        }

        internal static void EndSurface()
        {
            if (surfaceStack == null || surfaceStack.Count == 0)
                return;

            string surfaceTargetId = surfaceStack.Pop();
            lock (Sync)
            {
                SemanticCaptureRequest capture = pendingCapture;
                if (capture == null || Time.frameCount != capture.CapturingFrame)
                    return;

                capture.EndSurface(surfaceTargetId);
                if (capture.RequestedSurfaceTargetId != null &&
                    string.Equals(capture.RequestedSurfaceTargetId, surfaceTargetId, StringComparison.Ordinal))
                {
                    CompleteCapture(capture);
                }
            }
        }

        internal static string BuildSurfaceTargetId(Window window)
        {
            MainTabWindow mainTab = window as MainTabWindow;
            if (mainTab != null && mainTab.def != null &&
                !string.IsNullOrWhiteSpace(mainTab.def.defName))
            {
                return "main-tab:" + mainTab.def.defName;
            }

            string type = window.GetType().FullName ?? window.GetType().Name;
            return "window:" + window.ID + ":" + type;
        }

        internal static TextFieldPatchState PrefixTextField(
            string source,
            Rect rect,
            string currentValue)
        {
            WindowUiLayout.Text(source, rect, currentValue);
            InputRequest request;
            lock (Sync)
            {
                request = pending;
                if (request == null ||
                    surfaceStack == null || surfaceStack.Count == 0 ||
                    !string.Equals(request.SurfaceTargetId, surfaceStack.Peek(), StringComparison.Ordinal) ||
                    !string.Equals(request.Source, source, StringComparison.Ordinal))
                {
                    return null;
                }

                Rect screenRect = ToScreenRect(rect);
                if (!ApproximatelyEquals(request.ScreenRect, screenRect))
                    return null;

                if (!request.TargetLocked)
                {
                    if (request.ExpectedBefore != null &&
                        !string.Equals(request.ExpectedBefore, currentValue ?? string.Empty, StringComparison.Ordinal))
                    {
                        CompleteFailure(
                            request,
                            "StaleUiTarget",
                            "The text field value no longer matches the fresh layout observation.",
                            currentValue);
                        return null;
                    }

                    request.TargetLocked = true;
                    request.BeforeValue = currentValue ?? string.Empty;
                }

                GUI.SetNextControlName(request.ControlName);

                TextFieldPatchState state = new TextFieldPatchState
                {
                    Request = request,
                    PreviousEvent = Event.current
                };

                Event keyboardEvent = BuildEventForStage(request);
                if (keyboardEvent != null)
                {
                    state.EventOverridden = true;
                    Event.current = keyboardEvent;
                }

                return state;
            }
        }

        internal static void ObserveStyledTextField(
            string source,
            Rect rect,
            string currentValue)
        {
            lock (Sync)
            {
                SemanticCaptureRequest capture = pendingCapture;
                if (capture == null ||
                    surfaceStack == null || surfaceStack.Count == 0 ||
                    Time.frameCount != capture.CapturingFrame)
                {
                    return;
                }

                string surfaceTargetId = surfaceStack.Peek();
                if (capture.RequestedSurfaceTargetId != null &&
                    !string.Equals(capture.RequestedSurfaceTargetId, surfaceTargetId, StringComparison.Ordinal))
                {
                    return;
                }

                capture.Observe(
                    surfaceTargetId,
                    source,
                    ToScreenRect(rect),
                    currentValue ?? string.Empty);
            }
        }

        internal static void PostfixTextField(TextFieldPatchState state, string returnedValue)
        {
            if (state == null || state.Request == null)
                return;

            if (state.EventOverridden)
                Event.current = state.PreviousEvent;

            lock (Sync)
            {
                InputRequest request = state.Request;
                if (!ReferenceEquals(pending, request))
                    return;

                request.LastObservedValue = returnedValue ?? string.Empty;

                if (request.Stage == InputStage.WaitingForFocus)
                {
                    GUI.FocusControl(request.ControlName);
                    if (request.Operation == InputOperation.Focus)
                    {
                        request.Stage = InputStage.VerifyFocus;
                        return;
                    }

                    request.Focused = string.Equals(
                        GUI.GetNameOfFocusedControl(), request.ControlName, StringComparison.Ordinal);
                    request.Stage = request.Mode == "append"
                        ? InputStage.MoveToEnd
                        : InputStage.SelectAll;
                    return;
                }

                switch (request.Stage)
                {
                    case InputStage.VerifyFocus:
                        request.Focused = string.Equals(
                            GUI.GetNameOfFocusedControl(), request.ControlName, StringComparison.Ordinal);
                        if (request.Focused)
                        {
                            CompleteSuccess(request, returnedValue, true);
                        }
                        else
                        {
                            request.VerificationFrames++;
                            if (request.VerificationFrames >= 3)
                            {
                                CompleteFailure(
                                    request,
                                    "UiFocusVerificationFailed",
                                    "The real GUI control did not report itself as focused on a subsequent draw.",
                                    returnedValue);
                            }
                        }
                        break;
                    case InputStage.SelectAll:
                        request.Stage = request.RequestedText.Length == 0
                            ? InputStage.ClearSelection
                            : InputStage.Typing;
                        break;
                    case InputStage.MoveToEnd:
                        request.Stage = InputStage.Typing;
                        break;
                    case InputStage.ClearSelection:
                        request.Stage = request.PressEnter
                            ? InputStage.Submit
                            : InputStage.Verify;
                        break;
                    case InputStage.Typing:
                        request.CharacterIndex++;
                        if (request.CharacterIndex >= request.RequestedText.Length)
                        {
                            request.Stage = request.PressEnter
                                ? InputStage.Submit
                                : InputStage.Verify;
                        }
                        break;
                    case InputStage.Submit:
                        request.Stage = InputStage.Verify;
                        break;
                    case InputStage.Verify:
                        string expected = request.Mode == "append"
                            ? (request.BeforeValue ?? string.Empty) + request.RequestedText
                            : request.RequestedText;
                        if (string.Equals(returnedValue ?? string.Empty, expected, StringComparison.Ordinal))
                        {
                            CompleteSuccess(request, returnedValue, true);
                        }
                        else
                        {
                            request.VerificationFrames++;
                            if (request.VerificationFrames >= 2)
                            {
                                // The input operation itself succeeded even when the
                                // product's real field rejected or normalized the
                                // requested text. Negative tests need that observed
                                // product behavior without turning it into a bridge
                                // capability failure.
                                CompleteSuccess(request, returnedValue, false);
                            }
                        }
                        break;
                }
            }
        }

        private static Event BuildEventForStage(InputRequest request)
        {
            switch (request.Stage)
            {
                case InputStage.SelectAll:
                    return new Event { type = EventType.KeyDown, keyCode = KeyCode.A, modifiers = EventModifiers.Control };
                case InputStage.MoveToEnd:
                    return new Event { type = EventType.KeyDown, keyCode = KeyCode.End };
                case InputStage.ClearSelection:
                    return new Event { type = EventType.KeyDown, keyCode = KeyCode.Backspace };
                case InputStage.Typing:
                    if (request.CharacterIndex < 0 ||
                        request.CharacterIndex >= request.RequestedText.Length)
                    {
                        return null;
                    }

                    char character = request.RequestedText[request.CharacterIndex];
                    return new Event { type = EventType.KeyDown, character = character };
                case InputStage.Submit:
                    return new Event { type = EventType.KeyDown, keyCode = KeyCode.Return };
                default:
                    return null;
            }
        }

        internal static Rect ToScreenRect(Rect rect)
        {
            Vector2 topLeft = UI.GUIToScreenPoint(new Vector2(rect.xMin, rect.yMin));
            Vector2 bottomRight = UI.GUIToScreenPoint(new Vector2(rect.xMax, rect.yMax));
            return new Rect(
                Math.Min(topLeft.x, bottomRight.x),
                Math.Min(topLeft.y, bottomRight.y),
                Math.Abs(bottomRight.x - topLeft.x),
                Math.Abs(bottomRight.y - topLeft.y));
        }

        private static bool ApproximatelyEquals(Rect expected, Rect actual)
        {
            return Math.Abs(expected.x - actual.x) <= RectTolerance &&
                   Math.Abs(expected.y - actual.y) <= RectTolerance &&
                   Math.Abs(expected.width - actual.width) <= RectTolerance &&
                   Math.Abs(expected.height - actual.height) <= RectTolerance;
        }

        private static void CompleteSuccess(
            InputRequest request,
            string returnedValue,
            bool acceptedExactly)
        {
            if (!ReferenceEquals(pending, request))
                return;

            pending = null;
            Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
            result["success"] = true;
            result["command"] = request.Operation == InputOperation.Focus ? "focus_ui" : "type_text";
            result["surfaceTargetId"] = request.SurfaceTargetId;
            result["source"] = request.Source;
            result["focused"] = request.Focused;
            result["beforeValue"] = request.BeforeValue ?? string.Empty;
            result["afterValue"] = returnedValue ?? string.Empty;
            result["changed"] = !string.Equals(request.BeforeValue ?? string.Empty, returnedValue ?? string.Empty, StringComparison.Ordinal);
            result["mode"] = request.Mode;
            result["pressEnter"] = request.PressEnter;
            result["verified"] = true;
            result["acceptedExactly"] = acceptedExactly;
            result["verification"] = request.Operation == InputOperation.Focus
                ? "Exact surface/source/screen rectangle matched; GUI.GetNameOfFocusedControl independently confirmed focus on a subsequent draw."
                : "Exact surface/source/screen rectangle matched; keyboard events were delivered and the real IMGUI return value was observed on subsequent draws.";
            request.Completion.TrySetResult(result);
        }

        private static void CompleteCapture(SemanticCaptureRequest request)
        {
            if (!ReferenceEquals(pendingCapture, request))
                return;

            pendingCapture = null;
            request.Completion.TrySetResult(request.ToResult());
        }

        private static void CompleteFailure(
            InputRequest request,
            string code,
            string message,
            string observedValue)
        {
            if (!ReferenceEquals(pending, request))
                return;

            pending = null;
            request.Completion.TrySetResult(Failure(
                code,
                message,
                request.SurfaceTargetId,
                request.Source,
                request.BeforeValue,
                observedValue));
        }

        private static Dictionary<string, object> Failure(
            string code,
            string message,
            string surfaceTargetId,
            string source,
            string beforeValue = null,
            string afterValue = null)
        {
            Dictionary<string, object> error = new Dictionary<string, object>(StringComparer.Ordinal);
            error["code"] = code;
            error["message"] = message;
            Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
            result["success"] = false;
            result["surfaceTargetId"] = surfaceTargetId;
            result["source"] = source;
            if (beforeValue != null) result["beforeValue"] = beforeValue;
            if (afterValue != null) result["afterValue"] = afterValue;
            result["error"] = error;
            return result;
        }

        internal sealed class TextFieldPatchState
        {
            public InputRequest Request;
            public Event PreviousEvent;
            public bool EventOverridden;
        }

        internal sealed class InputRequest
        {
            public InputOperation Operation;
            public string SurfaceTargetId;
            public string Source;
            public Rect ScreenRect;
            public string ExpectedBefore;
            public string RequestedText;
            public string Mode;
            public bool PressEnter;
            public string ControlName;
            public InputStage Stage;
            public int TimeoutMs;
            public bool TargetLocked;
            public bool Focused;
            public string BeforeValue;
            public string LastObservedValue;
            public int CharacterIndex;
            public int VerificationFrames;
            public readonly TaskCompletionSource<object> Completion =
                new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        internal sealed class SemanticCaptureRequest
        {
            public string RequestedSurfaceTargetId;
            public int TimeoutMs;
            public int CapturingFrame = -1;
            public readonly Dictionary<string, SemanticSurfaceCapture> Surfaces =
                new Dictionary<string, SemanticSurfaceCapture>(StringComparer.Ordinal);
            public readonly TaskCompletionSource<object> Completion =
                new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);

            public void BeginSurface(string surfaceTargetId)
            {
                if (string.IsNullOrWhiteSpace(surfaceTargetId))
                    return;
                if (RequestedSurfaceTargetId != null &&
                    !string.Equals(RequestedSurfaceTargetId, surfaceTargetId, StringComparison.Ordinal))
                    return;
                if (!Surfaces.ContainsKey(surfaceTargetId))
                    Surfaces.Add(surfaceTargetId, new SemanticSurfaceCapture(surfaceTargetId));
            }

            public void EndSurface(string surfaceTargetId)
            {
                SemanticSurfaceCapture surface;
                if (surfaceTargetId != null && Surfaces.TryGetValue(surfaceTargetId, out surface))
                    surface.Completed = true;
            }

            public void Observe(string surfaceTargetId, string source, Rect screenRect, string value)
            {
                BeginSurface(surfaceTargetId);
                SemanticSurfaceCapture surface;
                if (surfaceTargetId != null && Surfaces.TryGetValue(surfaceTargetId, out surface))
                    surface.Observe(source, screenRect, value);
            }

            public object ToResult()
            {
                List<object> surfaces = new List<object>();
                int textFieldCount = 0;
                foreach (SemanticSurfaceCapture surface in Surfaces.Values)
                {
                    if (!surface.Completed)
                        continue;
                    surfaces.Add(surface.ToResult());
                    textFieldCount += surface.Fields.Count;
                }

                Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
                result["success"] = true;
                result["capturedFrame"] = CapturingFrame;
                result["requestedSurfaceTargetId"] = RequestedSurfaceTargetId;
                result["surfaceCount"] = surfaces.Count;
                result["textFieldCount"] = textFieldCount;
                result["surfaces"] = surfaces;
                result["readOnly"] = true;
                result["verification"] = "Captured from completed real IMGUI Window draws; values are TextField call arguments only.";
                return result;
            }
        }

        internal sealed class SemanticSurfaceCapture
        {
            public readonly string SurfaceTargetId;
            public readonly List<SemanticTextFieldCapture> Fields = new List<SemanticTextFieldCapture>();
            public bool Completed;

            public SemanticSurfaceCapture(string surfaceTargetId)
            {
                SurfaceTargetId = surfaceTargetId;
            }

            public void Observe(string source, Rect screenRect, string value)
            {
                for (int i = 0; i < Fields.Count; i++)
                {
                    SemanticTextFieldCapture existing = Fields[i];
                    if (string.Equals(existing.Source, source, StringComparison.Ordinal) &&
                        ApproximatelyEquals(existing.ScreenRect, screenRect))
                    {
                        existing.ValueText = value;
                        return;
                    }
                }
                Fields.Add(new SemanticTextFieldCapture
                {
                    Source = source,
                    ScreenRect = screenRect,
                    ValueText = value
                });
            }

            public object ToResult()
            {
                List<object> fields = new List<object>();
                for (int i = 0; i < Fields.Count; i++) fields.Add(Fields[i].ToResult(i));
                return new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["surfaceTargetId"] = SurfaceTargetId,
                    ["textFieldCount"] = fields.Count,
                    ["fields"] = fields
                };
            }
        }

        internal sealed class SemanticTextFieldCapture
        {
            public string Source;
            public Rect ScreenRect;
            public string ValueText;

            public object ToResult(int index)
            {
                return new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["targetId"] = "semantic-text:" + index,
                    ["kind"] = "text_field",
                    ["source"] = Source,
                    ["role"] = "textbox",
                    ["valueText"] = ValueText ?? string.Empty,
                    ["actionable"] = false,
                    ["clipCapable"] = false,
                    ["screenRect"] = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        ["x"] = ScreenRect.x,
                        ["y"] = ScreenRect.y,
                        ["width"] = ScreenRect.width,
                        ["height"] = ScreenRect.height
                    }
                };
            }
        }

        internal enum InputOperation
        {
            Focus,
            TypeText
        }

        internal enum InputStage
        {
            WaitingForFocus,
            VerifyFocus,
            SelectAll,
            MoveToEnd,
            ClearSelection,
            Typing,
            Submit,
            Verify
        }
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory)]
    [HarmonyPatch]
    internal static class WindowInnerWindowOnGuiGenericInputPatch
    {
        public static System.Reflection.MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(Window), "InnerWindowOnGUI");
        }

        public static void Prefix(Window __instance)
        {
            WindowUiLayout.Begin(__instance);
            GenericUiTextInput.BeginSurface(__instance);
        }

        public static Exception Finalizer(Exception __exception)
        {
            WindowUiLayout.End();
            GenericUiTextInput.EndSurface();
            return __exception;
        }
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory)]
    [HarmonyPatch(typeof(Widgets), nameof(Widgets.TextField), new[] { typeof(Rect), typeof(string) })]
    internal static class WidgetsTextFieldGenericInputPatch
    {
        [HarmonyPriority(Priority.First)]
        public static void Prefix(Rect rect, string text, ref GenericUiTextInput.TextFieldPatchState __state)
        {
            __state = GenericUiTextInput.PrefixTextField("widgets.text_field", rect, text);
        }

        [HarmonyPriority(Priority.Last)]
        public static void Postfix(ref string __result, GenericUiTextInput.TextFieldPatchState __state)
        {
            GenericUiTextInput.PostfixTextField(__state, __result);
        }
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory)]
    [HarmonyPatch(typeof(Widgets), nameof(Widgets.TextField), new[] { typeof(Rect), typeof(string), typeof(int), typeof(Regex) })]
    internal static class WidgetsValidatedTextFieldGenericInputPatch
    {
        [HarmonyPriority(Priority.First)]
        public static void Prefix(Rect rect, string text, ref GenericUiTextInput.TextFieldPatchState __state)
        {
            __state = GenericUiTextInput.PrefixTextField("widgets.text_field", rect, text);
        }

        [HarmonyPriority(Priority.Last)]
        public static void Postfix(ref string __result, GenericUiTextInput.TextFieldPatchState __state)
        {
            GenericUiTextInput.PostfixTextField(__state, __result);
        }
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory)]
    [HarmonyPatch(typeof(GUI), nameof(GUI.TextField), new[] { typeof(Rect), typeof(string) })]
    internal static class GuiTextFieldGenericInputPatch
    {
        [HarmonyPriority(Priority.First)]
        public static void Prefix(Rect position, string text, ref GenericUiTextInput.TextFieldPatchState __state)
        {
            __state = GenericUiTextInput.PrefixTextField("gui.text_field", position, text);
        }

        [HarmonyPriority(Priority.Last)]
        public static void Postfix(ref string __result, GenericUiTextInput.TextFieldPatchState __state)
        {
            GenericUiTextInput.PostfixTextField(__state, __result);
        }
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory)]
    [HarmonyPatch(typeof(GUI), nameof(GUI.TextField), new[] { typeof(Rect), typeof(string), typeof(int) })]
    internal static class GuiLimitedTextFieldGenericInputPatch
    {
        [HarmonyPriority(Priority.First)]
        public static void Prefix(Rect position, string text, ref GenericUiTextInput.TextFieldPatchState __state)
        {
            __state = GenericUiTextInput.PrefixTextField("gui.text_field", position, text);
        }

        [HarmonyPriority(Priority.Last)]
        public static void Postfix(ref string __result, GenericUiTextInput.TextFieldPatchState __state)
        {
            GenericUiTextInput.PostfixTextField(__state, __result);
        }
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory)]
    [HarmonyPatch(typeof(GUI), nameof(GUI.TextField), new[] { typeof(Rect), typeof(string), typeof(GUIStyle) })]
    internal static class GuiStyledTextFieldGenericInputPatch
    {
        [HarmonyPriority(Priority.First)]
        public static void Prefix(Rect position, string text, ref GenericUiTextInput.TextFieldPatchState __state)
        {
            GenericUiTextInput.ObserveStyledTextField("gui.text_field.style", position, text);
            __state = GenericUiTextInput.PrefixTextField("gui.text_field.style", position, text);
        }

        [HarmonyPriority(Priority.Last)]
        public static void Postfix(ref string __result, GenericUiTextInput.TextFieldPatchState __state)
        {
            GenericUiTextInput.PostfixTextField(__state, __result);
        }
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory)]
    [HarmonyPatch(typeof(GUI), nameof(GUI.TextField), new[] { typeof(Rect), typeof(string), typeof(int), typeof(GUIStyle) })]
    internal static class GuiLimitedStyledTextFieldGenericInputPatch
    {
        [HarmonyPriority(Priority.First)]
        public static void Prefix(Rect position, string text, ref GenericUiTextInput.TextFieldPatchState __state)
        {
            GenericUiTextInput.ObserveStyledTextField("gui.text_field.limited_style", position, text);
            __state = GenericUiTextInput.PrefixTextField("gui.text_field.limited_style", position, text);
        }

        [HarmonyPriority(Priority.Last)]
        public static void Postfix(ref string __result, GenericUiTextInput.TextFieldPatchState __state)
        {
            GenericUiTextInput.PostfixTextField(__state, __result);
        }
    }
}
