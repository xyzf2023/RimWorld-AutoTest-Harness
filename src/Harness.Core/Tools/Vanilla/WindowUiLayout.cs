using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using RimWorldAutoTestHarness.Tools.UiInput;
using UnityEngine;
using Verse;

namespace RimWorldAutoTestHarness.Tools
{
    // A layout is collected during one completed repaint. Controller target IDs
    // expire on the next capture. Actions are applied only during a matching draw.
    internal static class WindowUiLayout
    {
        private sealed class Element
        {
            public string Id, Source, Kind, Label;
            public Rect Screen;
            public bool? Checked;
            public bool Disabled;
            public object Payload;
        }

        private sealed class Surface
        {
            public Window Window;
            public Rect Rect;
            public string Id;
            public readonly List<Element> Elements = new();
            public readonly Stack<Element> Scrolls = new();
        }

        private sealed class RequestState
        {
            public string Name, Filter, TargetId;
            public JsonElement Args;
            public CancellationToken Token;
            public long Deadline;
            public Element Target;
            public Window TargetWindow;
            public Surface PressedDraw;
            public readonly TaskCompletionSource<object> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly Dictionary<string, Surface> Surfaces = new(StringComparer.Ordinal);
        }

        private static RequestState pending;
        private static Dictionary<string, Surface> last = new(StringComparer.Ordinal);
        private static System.WeakReference<Game> lastGame;
        private static readonly Stack<Surface> Drawing = new();
        private static int captureId;

        // 切档或进入新游戏纪元时清空旧窗口强引用，避免内存泄漏与旧目标误匹配。
        private static void ClearIfGameChanged()
        {
            Game current = Current.Game;
            Game recorded = null;
            if (lastGame != null) lastGame.TryGetTarget(out recorded);
            if (!ReferenceEquals(recorded, current))
            {
                last.Clear();
                lastGame = current != null ? new System.WeakReference<Game>(current) : null;
            }
        }

        internal static Task<object> Request(string name, JsonElement args, CancellationToken token)
        {
            ClearIfGameChanged();
            Update();
            if (pending != null) throw new InvalidOperationException("A UI draw request is already pending.");
            GenericUiTextInput.EnsurePatchesInstalled();
            int timeout = VanillaToolCatalog.Number(args, "timeoutMs", 2000);
            if (timeout <= 0 || timeout > 60000) throw new ArgumentOutOfRangeException("timeoutMs");
            var req = new RequestState { Name = name, Filter = VanillaToolCatalog.Text(args, "surfaceId"),
                Token = token, Deadline = Environment.TickCount64 + timeout, Args = args.Clone() };
            if (name != "rimworld/get_ui_layout")
            {
                req.Filter = null;
                bool clip = name == "rimworld/take_screenshot";
                req.TargetId = VanillaToolCatalog.Text(args, clip ? "clipTargetId" : "targetId");
                var openWindows = Find.WindowStack?.Windows;
                foreach (var surface in last.Values)
                {
                    if (surface.Window == null || (openWindows != null && !openWindows.Contains(surface.Window))) continue;
                    if (clip && req.TargetId == surface.Id) { req.Filter = surface.Id; break; }
                    req.Target = surface.Elements.Find(e => e.Id == req.TargetId);
                    if (req.Target != null)
                    {
                        if (surface.Elements.Count(e => SameWidget(e, req.Target)) != 1)
                            throw new ArgumentException("The selected widget overlaps an indistinguishable widget in the captured layout.");
                        req.Filter = surface.Id;
                        req.TargetWindow = surface.Window;
                        break;
                    }
                }
                if (req.Filter == null || !clip && (req.Target == null || req.Target.Disabled))
                    throw new ArgumentException("The selected UI target is stale or disabled.");
                if (name == "rimworld/scroll_ui_target" && req.Target.Kind != "scroll_view")
                    throw new ArgumentException("Selected control is not a scroll view.");
                if (name == "rimworld/scroll_ui_target")
                {
                    if (!new[] { "deltaX", "deltaY", "targetX", "targetY" }.Any(key => args.TryGetProperty(key, out _)))
                        throw new ArgumentException("A scroll delta or target offset is required.");
                    foreach (var axis in new[] { "X", "Y" })
                    {
                        bool target = args.TryGetProperty("target" + axis, out var absolute);
                        bool delta = args.TryGetProperty("delta" + axis, out var relative);
                        if (target && delta || target && !float.IsFinite(absolute.GetSingle()) ||
                            delta && !float.IsFinite(relative.GetSingle()))
                            throw new ArgumentException("Specify one finite target or delta per axis.");
                    }
                }
            }
            else { captureId = checked(captureId + 1); last.Clear(); }
            pending = req;
            return req.Completion.Task;
        }

        internal static void Update()
        {
            if (pending == null) return;
            if (pending.Token.IsCancellationRequested) pending.Completion.TrySetCanceled(pending.Token);
            else if (Environment.TickCount64 >= pending.Deadline)
                pending.Completion.TrySetException(new TimeoutException("Timed out waiting for the requested UI draw."));
            else return;
            pending = null;
        }

        internal static void Begin(Window window)
        {
            Surface surface = null;
            Event ev = Event.current;
            if (pending != null && ((ev != null && ev.type == EventType.Repaint) || pending.PressedDraw != null))
            {
                var id = GenericUiTextInput.BuildSurfaceTargetId(window);
                if (pending.Filter == null || pending.Filter == id)
                {
                    surface = new Surface { Window = window, Rect = window.windowRect, Id = id };
                    pending.Surfaces[id] = surface;
                }
            }
            Drawing.Push(surface);
        }

        internal static void End()
        {
            if (Drawing.Count == 0) return;
            var drawn = Drawing.Pop();
            // Waylith can defer GUI.Window bodies beyond WindowStackOnGUI. The
            // selected window's own finalizer is the barrier for a complete draw.
            if (drawn == null || pending == null || pending.Filter != drawn.Id) return;
            Event ev = Event.current;
            if (pending.PressedDraw == drawn || ev == null || ev.type != EventType.Repaint) return;
            CompleteDraw();
        }

        internal static void FinishRepaint()
        {
            ClearIfGameChanged();
            Update();
            Event ev = Event.current;
            if (pending == null || pending.Filter != null || ev == null || ev.type != EventType.Repaint) return;
            // At the start of a new window-stack pass all deferred window
            // bodies from the preceding repaint have finished.
            int windowCount = Find.WindowStack?.Windows?.Count ?? 0;
            if (pending.Surfaces.Count != 0 || windowCount == 0) CompleteDraw();
        }

        private static void CompleteDraw()
        {
            var req = pending;
            pending = null;
            if (req.Name == "rimworld/take_screenshot" && req.Target == null && req.Filter == req.TargetId)
            {
                req.Completion.TrySetResult(req.Surfaces[req.Filter].Rect);
                return;
            }
            if (req.Name != "rimworld/get_ui_layout")
            {
                var target = req.Target;
                var candidates = req.Surfaces[req.Filter].Elements.Where(e => e.Source == target.Source && e.Label == target.Label);
                string seen = string.Join(", ", candidates.Take(4).Select(e => $"{e.Id} rect={e.Screen} checked={e.Checked} disabled={e.Disabled}"));
                req.Completion.TrySetException(new InvalidOperationException(
                    $"Could not resolve the captured {target.Kind} '{target.Label}' for {(req.PressedDraw != null ? "release" : "dispatch")}. " +
                    $"Expected {target.Id} rect={target.Screen} checked={target.Checked}; drawn matches: [{seen}]."));
                return;
            }
            last = req.Surfaces;
            Game currentGame = Current.Game;
            lastGame = currentGame != null ? new System.WeakReference<Game>(currentGame) : null;
            var surfaces = last.Values.Select(s => new
            {
                surfaceTargetId = s.Id, captureTargetId = s.Id, surfaceKind = s.Window is MainTabWindow ? "main_tab" : "window",
                type = s.Window.GetType().FullName, title = WindowUi.Title(s.Window),
                rect = WindowUi.RectData(s.Rect), screenRect = WindowUi.RectData(s.Rect),
                elements = s.Elements.Select(e => e.Payload).ToArray()
            }).ToArray();
            req.Completion.TrySetResult(new { success = true, captureId, capturedFrame = Time.frameCount,
                capturedAtUtc = DateTime.UtcNow.ToString("O"), surfaces });
        }

        // IDs only address items in the last snapshot. Unrelated labels and buttons
        // may appear or disappear before dispatch, shifting later capture indices.
        private static bool SameWidget(Element a, Element b) =>
            a.Kind == b.Kind && a.Source == b.Source && a.Label == b.Label &&
            Math.Abs(a.Screen.x - b.Screen.x) < 0.5f && Math.Abs(a.Screen.y - b.Screen.y) < 0.5f &&
            Math.Abs(a.Screen.width - b.Screen.width) < 0.5f && Math.Abs(a.Screen.height - b.Screen.height) < 0.5f;

        // Return true exactly once, in the widget invocation that matches the fresh capture.
        private static bool Observe(string source, string kind, Rect rect, string label = null,
            bool actionable = false, bool disabled = false, bool? check = null, string value = null, object scroll = null)
        {
            if (pending == null || Drawing.Count == 0 || Drawing.Peek() == null) return false;
            var surface = Drawing.Peek();
            Rect screen = GenericUiTextInput.ToScreenRect(rect);
            string id = "ui:" + captureId + ":" + surface.Id + ":" + surface.Elements.Count;
            disabled |= !GUI.enabled || !Find.WindowStack.GetsInput(surface.Window);
            if (actionable && kind != "scroll_view")
            {
                var point = screen.center;
                disabled |= !surface.Window.windowRect.Contains(point) ||
                    surface.Scrolls.Any(s => !s.Screen.Contains(point)) ||
                    Find.WindowStack.Windows.LastOrDefault(w => w.windowRect.Contains(point)) != surface.Window;
            }
            var el = new Element { Id = id, Screen = screen, Label = label, Source = source, Kind = kind, Checked = check, Disabled = disabled };
            el.Payload = new { targetId = id, source, kind, label, valueText = value, actionable, disabled,
                clipCapable = screen.width > 0 && screen.height > 0, isChecked = check, depth = surface.Scrolls.Count,
                parentTargetId = surface.Scrolls.Count == 0 ? null : surface.Scrolls.Peek().Id,
                rect = WindowUi.RectData(rect), screenRect = WindowUi.RectData(screen), scroll };
            surface.Elements.Add(el);
            if (kind == "scroll_view") surface.Scrolls.Push(el);
            var req = pending;
            var expected = req.Target;
            if (expected == null || surface.Window != req.TargetWindow || !SameWidget(expected, el) || expected.Checked != check)
                return false;
            Update();
            if (pending == null) return false;
            if (req.Name == "rimworld/take_screenshot")
            {
                req.Completion.TrySetResult(screen);
                pending = null;
                return false;
            }
            if (!actionable || disabled || (kind == "scroll_view") != (req.Name == "rimworld/scroll_ui_target")) return false;
            return true;
        }

        internal sealed class Click
        {
            internal Event Original;
            internal bool IsUp;
            internal bool RestoreScrollHover;
        }

        [ThreadStatic] private static Click pointer;

        internal static Click BeginClick(string source, string kind, Rect rect, string label, bool disabled, bool? before = null)
        {
            if (!Observe(source, kind, rect, label, true, disabled, before,
                before.HasValue ? (before.Value ? "On" : "Off") : null)) return null;
            var drawn = Drawing.Peek();
            if (pointer != null || pending.PressedDraw == drawn) return null;
            // 可拖动复选框每次绘制都会读取按键状态，在下一次绘制时派发抬起。
            var click = new Click { Original = Event.current, IsUp = pending.PressedDraw != null };
            var phase = click.IsUp ? EventType.MouseUp : EventType.MouseDown;
            Event.current = new Event(click.Original) { type = phase, rawType = phase, button = 0, clickCount = 1, mousePosition = rect.center };
            // BeginScrollView 在绘制子控件前已按物理鼠标缓存了命中结果。Observe 已确认
            // 目标点位于每层视口内，只在处理这个复选框期间替换完整视口链的栈顶结果。
            var hover = Widgets.mouseOverScrollViewStack;
            if (before.HasValue && drawn.Scrolls.Count > 0 && drawn.Scrolls.Count == hover.Count && !hover.Peek())
            {
                hover.Pop();
                hover.Push(true);
                click.RestoreScrollHover = true;
            }
            if (!click.IsUp) pending.PressedDraw = drawn;
            return pointer = click;
        }

        internal static void EndClick(Click click, bool accepted, Exception error)
        {
            if (click == null) return;
            if (click.RestoreScrollHover)
            {
                Widgets.mouseOverScrollViewStack.Pop();
                Widgets.mouseOverScrollViewStack.Push(false);
            }
            Event.current = click.Original;
            pointer = null;
            if (pending == null) return;
            if (error != null) pending.Completion.TrySetException(error);
            else if (accepted) pending.Completion.TrySetResult(new { success = true, targetId = pending.TargetId });
            else if (!click.IsUp) return;
            else pending.Completion.TrySetException(new InvalidOperationException("The drawn widget rejected the targeted mouse press."));
            pending = null;
        }

        internal static bool CheckboxAccepted(bool observed) => pending?.Target?.Checked is bool previous && previous != observed;

        internal static bool MouseButton(int button, bool onRelease, ref bool result)
        {
            if (pointer == null || button != 0) return true;
            result = pointer.IsUp == onRelease;
            return false;
        }

        internal static void Label(Rect rect, string label) => Observe("widgets.label", "label", rect, label);
        internal static void Text(string source, Rect rect, string value)
        {
            if (pending == null || Drawing.Count == 0 || Drawing.Peek() == null) return;
            var screen = GenericUiTextInput.ToScreenRect(rect);
            // Widgets.TextField wraps GUI.TextField. Record the outermost control once.
            if (!Drawing.Peek().Elements.Any(e => e.Kind == "text_field" && e.Screen == screen))
                Observe(source, "text_field", rect, value: value);
        }

        internal static void Scroll(Rect rect, ref Vector2 offset, Rect content)
        {
            if (pending == null || Drawing.Count == 0 || Drawing.Peek() == null) return;
            var args = pending.Args;
            float maxX = Math.Max(0, content.width - rect.width), maxY = Math.Max(0, content.height - rect.height);
            var scroll = new { offsetX = offset.x, offsetY = offset.y, maxOffsetX = maxX, maxOffsetY = maxY,
                canScrollX = maxX > 0, canScrollY = maxY > 0, atLeft = offset.x <= 0, atRight = offset.x >= maxX,
                atTop = offset.y <= 0, atBottom = offset.y >= maxY, contentRect = WindowUi.RectData(content),
                viewportScreenRect = WindowUi.RectData(GenericUiTextInput.ToScreenRect(rect)) };
            if (!Observe("widgets.begin_scroll_view", "scroll_view", rect, actionable: true, scroll: scroll)) return;
            offset.x = ScrollPosition(args, "targetX", "deltaX", offset.x, maxX);
            offset.y = ScrollPosition(args, "targetY", "deltaY", offset.y, maxY);
            pending.Completion.TrySetResult(new { success = true, targetId = pending.TargetId, offsetX = offset.x, offsetY = offset.y });
            pending = null;
        }

        private static float ScrollPosition(JsonElement args, string target, string delta, float original, float max) =>
            Math.Clamp(args.TryGetProperty(target, out var absolute) ? absolute.GetSingle() :
                original + (args.TryGetProperty(delta, out var relative) ? relative.GetSingle() : 0), 0, max);

        internal static void EndScroll()
        {
            if (Drawing.Count != 0 && Drawing.Peek()?.Scrolls.Count > 0) Drawing.Peek().Scrolls.Pop();
        }
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(WindowStack), nameof(WindowStack.WindowStackOnGUI))]
    internal static class LayoutRepaintPatch { private static void Prefix() => WindowUiLayout.FinishRepaint(); }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(Widgets), nameof(Widgets.ButtonInvisible))]
    internal static class LayoutInvisiblePatch
    {
        private static void Prefix(Rect butRect, out WindowUiLayout.Click __state) =>
            __state = WindowUiLayout.BeginClick("widgets.button_invisible", "button", butRect, null, false);
        private static void Finalizer(WindowUiLayout.Click __state, bool __result, Exception __exception) =>
            WindowUiLayout.EndClick(__state, __result, __exception);
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(Widgets), nameof(Widgets.ButtonText),
        new[] { typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(Color), typeof(bool), typeof(TextAnchor?) })]
    internal static class LayoutButtonPatch
    {
        private static void Prefix(Rect rect, string label, bool active, out WindowUiLayout.Click __state) =>
            __state = WindowUiLayout.BeginClick("widgets.button_text", "button", rect, label, !active);
        private static void Finalizer(WindowUiLayout.Click __state, bool __result, Exception __exception) =>
            WindowUiLayout.EndClick(__state, __result, __exception);
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(Widgets), nameof(Widgets.CheckboxLabeled))]
    internal static class LayoutCheckboxPatch
    {
        private static void Prefix(Rect rect, string label, bool disabled, bool checkOn, out WindowUiLayout.Click __state) =>
            __state = WindowUiLayout.BeginClick("widgets.checkbox_labeled", "checkbox", rect, label, disabled, checkOn);
        private static void Finalizer(WindowUiLayout.Click __state, bool checkOn, Exception __exception) =>
            WindowUiLayout.EndClick(__state, WindowUiLayout.CheckboxAccepted(checkOn), __exception);
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(Input), nameof(Input.GetMouseButtonDown), new[] { typeof(int) })]
    internal static class LayoutMouseDownPatch
    {
        private static bool Prefix(int __0, ref bool __result) => WindowUiLayout.MouseButton(__0, false, ref __result);
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(Input), nameof(Input.GetMouseButton), new[] { typeof(int) })]
    internal static class LayoutMouseHeldPatch
    {
        private static bool Prefix(int __0, ref bool __result) => WindowUiLayout.MouseButton(__0, false, ref __result);
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(Input), nameof(Input.GetMouseButtonUp), new[] { typeof(int) })]
    internal static class LayoutMouseUpPatch
    {
        private static bool Prefix(int __0, ref bool __result) => WindowUiLayout.MouseButton(__0, true, ref __result);
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(Widgets), nameof(Widgets.Label), new[] { typeof(Rect), typeof(string) })]
    internal static class LayoutLabelPatch { private static void Prefix(Rect rect, string label) => WindowUiLayout.Label(rect, label); }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(Widgets), nameof(Widgets.BeginScrollView))]
    internal static class LayoutScrollPatch
    {
        private static void Prefix(Rect outRect, ref Vector2 scrollPosition, Rect viewRect) =>
            WindowUiLayout.Scroll(outRect, ref scrollPosition, viewRect);
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(Widgets), nameof(Widgets.EndScrollView))]
    internal static class LayoutScrollEndPatch { private static void Postfix() => WindowUiLayout.EndScroll(); }
}
