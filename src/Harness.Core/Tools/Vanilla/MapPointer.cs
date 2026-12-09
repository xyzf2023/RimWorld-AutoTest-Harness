using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using RimWorldAutoTestHarness.Tools.UiInput;
using UnityEngine;
using Verse;

namespace RimWorldAutoTestHarness.Tools;

// A map click is consumed by the real Selector in its IMGUI input pass. Both
// phases share the same coordinates so the vanilla selector decides stacking,
// automatic orders, multi-pawn moves, and FloatMenu construction.
internal static class MapPointer
{
    private sealed record Click(Map Map, IntVec3 Cell, int Button, CancellationToken Token, long Deadline,
        TaskCompletionSource<object> Completion);
    private static Click pending;
    private static Vector2? pointer;

    internal static Task<object> Request(string command, JsonElement args, CancellationToken token)
    {
        VanillaToolCatalog.RequirePlayable();
        if (pending != null || MapTools.ActiveMenu() != null)
            throw new InvalidOperationException("Finish the active map click or close the existing FloatMenu first.");
        string button = VanillaToolCatalog.Text(args, "button", command == "rimworld/open_context_menu" ? "right" : "left");
        if (button is not ("right" or "left") || command == "rimworld/open_context_menu" && button != "right")
            throw new ArgumentException("Invalid map click button.");
        var map = Find.CurrentMap;
        var cell = MapTools.Cell(args, map);
        if (Find.Targeter.IsTargeting || Find.DesignatorManager.SelectedDesignator != null)
            throw new InvalidOperationException("A targeter or designator owns map input.");
        if (button == "right" && !Find.Selector.AnyPawnSelected)
            throw new InvalidOperationException("Select a pawn before issuing a map order.");
        GenericUiTextInput.EnsurePatchesInstalled();
        int timeout = VanillaToolCatalog.Number(args, "timeoutMs", 5000);
        if (timeout is < 1 or > 60000) throw new ArgumentOutOfRangeException("timeoutMs");
        var position = cell.ToVector3Shifted().MapToUIPosition();
        if (!new Rect(0, 0, UI.screenWidth, UI.screenHeight).Contains(position))
            CameraJumper.TryJump(cell, map, CameraJumper.MovementMode.Cut);
        pending = new Click(map, cell, button == "left" ? 0 : 1, token, Environment.TickCount64 + timeout,
            new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously));
        return pending.Completion.Task;
    }

    internal static void Update()
    {
        if (pending == null) return;
        if (pending.Token.IsCancellationRequested) pending.Completion.TrySetCanceled(pending.Token);
        else if (Environment.TickCount64 >= pending.Deadline) pending.Completion.TrySetException(new TimeoutException("No map input pass before the click deadline."));
        else return;
        pending = null;
    }

    internal static bool MousePosition(ref Vector2 result)
    {
        if (!pointer.HasValue) return true;
        result = pointer.Value;
        return false;
    }

    internal static void Dispatch(Selector selector)
    {
        Update();
        var click = pending;
        if (click == null || Event.current?.type != EventType.Repaint) return;
        pending = null;
        Event previous = Event.current;
        try
        {
            if (!VanillaToolCatalog.Playable || Find.CurrentMap != click.Map || selector.dragBox.active ||
                Find.Targeter.IsTargeting || Find.DesignatorManager.SelectedDesignator != null)
                throw new InvalidOperationException("Map input ownership changed before dispatch.");
            Vector2 screen = click.Cell.ToVector3Shifted().MapToUIPosition();
            if (!new Rect(0, 0, UI.screenWidth, UI.screenHeight).Contains(screen) ||
                Find.WindowStack.GetWindowAt(screen) != null || Find.WindowStack.Windows.Any(w => w.absorbInputAroundWindow))
                throw new InvalidOperationException("The requested map cell is obscured or off screen.");
            pointer = new Vector2(screen.x, UI.screenHeight - screen.y);
            if (UI.MouseCell() != click.Cell) throw new InvalidOperationException("The projected pointer did not hit the requested cell.");
            var jobsBefore = selector.SelectedPawns.Select(p => p.CurJob).ToArray();
            foreach (EventType phase in new[] { EventType.MouseDown, EventType.MouseUp })
            {
                // 原版 Selector 用 type 识别按下，用 rawType 识别释放。
                var evt = new Event(previous) { type = phase, rawType = phase, button = click.Button, clickCount = 1, mousePosition = screen };
                Event.current = evt;
                selector.SelectorOnGUI();
                if (Event.current.type != EventType.Used)
                    throw new InvalidOperationException("The selector did not consume " + phase + ".");
            }
            var menu = MapTools.ActiveMenu();
            if (click.Button == 1 && menu != null) click.Completion.TrySetResult(MapTools.DescribeMenu(menu));
            else
            {
                bool changedJob = !jobsBefore.SequenceEqual(selector.SelectedPawns.Select(p => p.CurJob));
                click.Completion.TrySetResult(new { success = click.Button == 0 || changedJob, clickDispatched = true, menuId = 0,
                    jobChanged = changedJob, target = click.Cell.ToString(), selectionAfter = MapTools.Selection() });
            }
        }
        catch (Exception e) { click.Completion.TrySetException(e); }
        finally
        {
            if (pointer.HasValue && click.Button == 0 && selector.dragBox.active) selector.dragBox.active = false;
            pointer = null;
            Event.current = previous;
        }
    }
}

[HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(Selector), nameof(Selector.SelectorOnGUI))]
internal static class MapClickPatch
{
    private static void Prefix(Selector __instance) => MapPointer.Dispatch(__instance);
}

[HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(UI), nameof(UI.MousePositionOnUI), MethodType.Getter)]
internal static class MapClickPositionPatch
{
    private static bool Prefix(ref Vector2 __result) => MapPointer.MousePosition(ref __result);
}
