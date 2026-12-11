using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using UnityStubs.Rendering;
using Verse;

namespace RimWorldAutoTestHarness.Tools
{
    internal static class WindowUi
    {
        internal static readonly string[] Names =
        {
            "rimworld/get_ui_state", "rimworld/get_ui_layout", "rimworld/click_ui_target", "rimworld/scroll_ui_target",
            "rimworld/close_window", "rimworld/open_window_by_type", "rimworld/open_main_tab", MainButtonInput.Name,
            "rimworld/press_accept", "rimworld/press_cancel", "rimworld/take_screenshot"
        };

        internal static Task<object> InvokeAsync(string name, JsonElement args, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (name == MainButtonInput.Name) return MainButtonInput.Request(args, token);
            var stack = Find.WindowStack ?? throw new InvalidOperationException("No game window stack is available.");
            var windows = stack.Windows;
            string typeName = VanillaToolCatalog.Text(args, "windowType");
            object result;
            switch (name)
            {
                case "rimworld/get_ui_state":
                    var focused = AccessTools.Field(typeof(WindowStack), "focusedWindow")?.GetValue(stack) as Window;
                    result = new
                    {
                        success = true, programState = Current.ProgramState.ToString(),
                        windowCount = windows.Count, focusedWindowType = focused?.GetType().FullName,
                        topWindowType = windows.LastOrDefault()?.GetType().FullName,
                        windows = windows.Select((w, index) => new
                        {
                            index, id = w.ID, type = w.GetType().FullName, title = Title(w),
                            layer = w.layer.ToString(), isOpen = w.IsOpen, getsInput = stack.GetsInput(w),
                            w.closeOnAccept, w.closeOnCancel, w.forcePause, w.absorbInputAroundWindow,
                            w.preventCameraMotion, rect = RectData(w.windowRect)
                        }).ToArray()
                    };
                    break;
                case "rimworld/get_ui_layout":
                case "rimworld/click_ui_target":
                case "rimworld/scroll_ui_target":
                    return WindowUiLayout.Request(name, args, token);
                case "rimworld/take_screenshot":
                    return Screenshot(args, token);
                case "rimworld/close_window":
                    var window = typeName == null ? windows.LastOrDefault() :
                        windows.SingleOrDefault(w => w.GetType().FullName == typeName || w.GetType().Name == typeName);
                    if (window == null) throw new InvalidOperationException("The requested open window was not found.");
                    window.Close();
                    result = new { success = !window.IsOpen, windowType = window.GetType().FullName };
                    break;
                case "rimworld/open_window_by_type":
                    var type = GenTypes.GetTypeInAnyAssembly(typeName) ?? throw new ArgumentException("Unknown window type.");
                    if (!typeof(Window).IsAssignableFrom(type) || type.IsAbstract || type.GetConstructor(Type.EmptyTypes) == null)
                        throw new ArgumentException("A concrete Window with a public parameterless constructor is required.");
                    var existing = windows.SingleOrDefault(w => w.GetType() == type);
                    if (existing != null && VanillaToolCatalog.Flag(args, "replaceExisting"))
                    {
                        existing.Close();
                        if (existing.IsOpen) throw new InvalidOperationException("Existing window declined the close request.");
                        existing = null;
                    }
                    var opened = existing ?? (Window)Activator.CreateInstance(type);
                    if (existing == null) stack.Add(opened);
                    result = new { success = opened.IsOpen, windowType = type.FullName, windowId = opened.ID };
                    break;
                case "rimworld/open_main_tab":
                    var id = VanillaToolCatalog.Text(args, "mainTabId") ?? throw new ArgumentException("mainTabId is required.");
                    var def = DefDatabase<MainButtonDef>.GetNamedSilentFail(id.StartsWith("main-tab:", StringComparison.Ordinal) ? id.Substring(9) : id);
                    if (Current.ProgramState != ProgramState.Playing || def?.TabWindow == null)
                        throw new InvalidOperationException("The requested main tab is unavailable.");
                    Find.MainTabsRoot.SetCurrentTab(def);
                    result = new { success = Find.MainTabsRoot.OpenTab == def, mainTabId = "main-tab:" + def.defName };
                    break;
                case "rimworld/press_accept":
                case "rimworld/press_cancel":
                    bool accept = name == "rimworld/press_accept";
                    var recipient = windows.LastOrDefault(w => stack.GetsInput(w) &&
                        (w.forceCatchAcceptAndCancelEventEvenIfUnfocused || (accept ? w.closeOnAccept : w.closeOnCancel)));
                    if (recipient == null) throw new InvalidOperationException("No open window accepts this key.");
                    if (accept) stack.Notify_PressedAccept();
                    else stack.Notify_PressedCancel();
                    result = new { success = true, windowType = recipient.GetType().FullName };
                    break;
                default:
                    throw new ArgumentException("Unknown window tool: " + name);
            }
            return Task.FromResult(result);
        }

        internal static void Update()
        {
            WindowUiLayout.Update();
            MainButtonInput.Update();
        }
        internal static string Title(Window w) => w.optionalTitle ?? (w as MainTabWindow)?.def?.LabelCap.ToString();
        internal static object RectData(Rect r) => new { r.x, r.y, r.width, r.height };

        private static Task<object> Screenshot(JsonElement args, CancellationToken token)
        {
            string file = VanillaToolCatalog.Text(args, "fileName") ?? throw new ArgumentException("fileName is required.");
            if (file.Length == 0 || file.Length > 128 || file.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
                throw new ArgumentException("Use a simple screenshot file name containing letters, digits, '-' or '_'.");
            string clip = VanillaToolCatalog.Text(args, "clipTargetId");
            int padding = Convert.ToInt32(VanillaToolCatalog.Number(args, "clipPadding"));
            if (padding < 0 || padding > 4096) throw new ArgumentOutOfRangeException("clipPadding");
            var bounds = clip == null ? null : WindowUiLayout.Request("rimworld/take_screenshot", args, token);
            var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            // 优先使用进程级 DontDestroyOnLoad 宿主启动协程，避免切场景销毁 Current.Root 导致任务永不完成。
            MonoBehaviour host = RimWorldAutoTestHarness.Runtime.RuntimeAgent.RuntimeAgentProcessHost.EnsureProcessBehaviour() ?? (MonoBehaviour)Current.Root;
            if (host == null) throw new InvalidOperationException("No active Unity MonoBehaviour host is available for screenshot capture.");
            host.StartCoroutine(Capture(completion, token, file, clip, bounds, padding));
            return completion.Task;
        }

        private static IEnumerator Capture(TaskCompletionSource<object> result, CancellationToken token, string file, string clip,
            Task<object> bounds, int padding)
        {
            // 1.7 exposes rendered pixels to the screen-capture backend at end of frame.
            // CaptureScreenshotAsTexture returns a blank texture on backend failure.
            var backend = ScreenCaptureBackend.Current;
            if (backend == null || !backend.RequestCapture())
            {
                result.TrySetException(new InvalidOperationException("Screen capture backend is unavailable."));
                yield break;
            }
            long deadline = Environment.TickCount64 + 10000;
            while (!token.IsCancellationRequested && Environment.TickCount64 < deadline)
            {
                yield return new WaitForEndOfFrame();
                Texture2D texture = null;
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (bounds != null && !bounds.IsCompleted) { backend.RequestCapture(); continue; }
                    Rect area = bounds == null ? new Rect(0, 0, UI.screenWidth, UI.screenHeight) : (Rect)bounds.GetAwaiter().GetResult();
                    if (!backend.TryReadScreen(out byte[] pixels, out int width, out int height))
                    {
                        backend.RequestCapture();
                        continue;
                    }
                    if (UI.screenWidth <= 0 || UI.screenHeight <= 0 || width <= 0 || height <= 0)
                        throw new InvalidOperationException("Screen dimensions are unavailable (window may be minimized).");
                    if (pixels == null || pixels.Length < checked(width * height * 4))
                        throw new InvalidOperationException("Rendered pixel buffer is smaller than expected screen dimensions.");
                    float sx = (float)width / UI.screenWidth;
                    float sy = (float)height / UI.screenHeight;
                    int left = Math.Clamp((int)Math.Floor(area.xMin * sx) - padding, 0, width);
                    int top = Math.Clamp((int)Math.Floor(area.yMin * sy) - padding, 0, height);
                    int right = Math.Clamp((int)Math.Ceiling(area.xMax * sx) + padding, 0, width);
                    int bottom = Math.Clamp((int)Math.Ceiling(area.yMax * sy) + padding, 0, height);
                    int w = right - left, h = bottom - top;
                    if (w <= 0 || h <= 0) throw new InvalidOperationException("Clip target is outside the rendered frame.");
                    var colors = new Color32[checked(w * h)];
                    for (int y = 0; y < h; y++)
                    {
                        int src = ((top + y) * width + left) * 4, dst = (h - 1 - y) * w;
                        for (int x = 0; x < w; x++, src += 4)
                            colors[dst + x] = new Color32(pixels[src], pixels[src + 1], pixels[src + 2], pixels[src + 3]);
                    }
                    texture = new Texture2D(w, h, TextureFormat.RGBA32, false);
                    texture.SetPixels32(colors);
                    var path = Path.Combine(Path.GetTempPath(), file + ".png");
                    var png = texture.EncodeToPNG();
                    using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        stream.Write(png, 0, png.Length);
                    result.TrySetResult(new { success = true, path, width = w, height = h, clipped = clip != null, clipTargetId = clip });
                }
                catch (Exception ex) { result.TrySetException(ex); }
                finally { if (texture != null) UnityEngine.Object.Destroy(texture); }
                yield break;
            }
            if (token.IsCancellationRequested) result.TrySetCanceled(token);
            else result.TrySetException(new TimeoutException("Timed out waiting for rendered pixels."));
        }
    }
}
