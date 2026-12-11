using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimWorldAutoTestHarness.Tools;

internal static class MainButtonHooks
{
    private const string Category = "Harness.MainButtonInput";
    private static bool installed, drawSite, clickSite, actionSite;
    [ThreadStatic] private static MainButtonInput.Attempt drawing;
    [ThreadStatic] private static MainButtonInput.Attempt invoking;

    internal static bool Install()
    {
        if (!installed)
        {
            new Harmony("xyzf.rimworldautotestharness.main-button-input").PatchCategory(typeof(MainButtonHooks).Assembly, Category);
            installed = true;
        }
        return drawSite && clickSite && actionSite &&
            HasTranspiler(typeof(MainButtonsRoot), "DoButtons", typeof(DrawPatch)) &&
            HasTranspiler(typeof(MainButtonWorker), nameof(MainButtonWorker.DoButton), typeof(ButtonPatch)) &&
            HasTranspiler(typeof(MainButtonWorker), nameof(MainButtonWorker.InterfaceTryActivate), typeof(ActionPatch));
    }

    private static bool HasTranspiler(Type type, string name, Type patch) =>
        Harmony.GetPatchInfo(AccessTools.Method(type, name))?.Transpilers.Any(p => p.PatchMethod.DeclaringType == patch) == true;

    private static void Draw(MainButtonWorker worker, Rect rect, MainButtonsRoot root)
    {
        var previous = drawing;
        var attempt = MainButtonInput.MatchDraw(root, worker);
        drawing = attempt;
        try { worker.DoButton(rect); }
        finally
        {
            drawing = previous;
            if (attempt is { Claimed: true, InterfaceReturned: false })
                attempt.Fail("MainButtonEvidenceIncomplete", "The native button did not return through the expected interface path.");
        }
    }

    private static bool Clicked(bool pressed, MainButtonWorker worker, Rect rect)
    {
        if (drawing == null) return pressed;
        try { return MainButtonInput.Claim(drawing, worker, rect, pressed) || pressed; }
        catch (Exception ex) { drawing.Fail("MainButtonEvidenceUnavailable", ex.Message); return pressed; }
    }

    private static void TryActivate(MainButtonWorker worker)
    {
        var a = drawing;
        if (a?.Claimed != true || !a.Matches(worker)) { worker.InterfaceTryActivate(); return; }
        if (a.InterfaceReturned || a.Completion.Task.IsCompleted)
        {
            a.Fail("DuplicateMainButtonInput", "Repeated native interface dispatch in the target draw.");
            return;
        }
        var previous = invoking;
        invoking = a;
        try
        {
            worker.InterfaceTryActivate();
            a.ReturnedViewRequest = MainButtonInput.RequestedView(a.Game);
            // 先保留原生动作返回瞬间的页面，再由后续帧确认仍是同一目标状态。
            if (!ReferenceEquals(Current.Game, a.Game))
            {
                a.Fail("MainButtonWrongContext", "The game changed during the worker call.");
                return;
            }
            if (a.Game != null) a.ReturnedOpenTabDefName = Find.MainTabsRoot?.OpenTab?.defName;
            a.InterfaceReturned = true;
            if (a.ActivationCount != 1 || !a.WorkerReturned)
                a.Fail("MainButtonActivationUnconfirmed", "The interface declined or did not return through the target worker.");
        }
        catch (Exception ex) { a.Fail("MainButtonWorkerError", ex.Message); }
        finally { invoking = previous; }
    }

    internal static void InvokeWorker(MainButtonWorker worker)
    {
        if (invoking != null && invoking.Matches(worker)) invoking.Dispatch(worker);
        else worker.Activate();
    }

    private static CodeInstruction Hook(string name) => new(OpCodes.Call, AccessTools.Method(typeof(MainButtonHooks), name));

    // 只识别唯一的虚调用与点击分支。没有待处理请求时保持原始的虚分派和按钮返回值。
    [HarmonyPatchCategory(Category), HarmonyPatch(typeof(MainButtonsRoot), "DoButtons")]
    internal static class DrawPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var draw = AccessTools.Method(typeof(MainButtonWorker), nameof(MainButtonWorker.DoButton));
            drawSite = code.Count(i => i.Calls(draw)) == 1;
            foreach (var i in code)
            {
                if (!drawSite || !i.Calls(draw)) { yield return i; continue; }
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(i);
                yield return Hook(nameof(Draw)).MoveBlocksFrom(i);
            }
        }
    }

    [HarmonyPatchCategory(Category), HarmonyPatch(typeof(MainButtonWorker), nameof(MainButtonWorker.DoButton))]
    internal static class ButtonPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var button = AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonTextSubtle));
            var activate = AccessTools.Method(typeof(MainButtonWorker), nameof(MainButtonWorker.InterfaceTryActivate));
            clickSite = code.Count(i => i.Calls(button)) == 1 && code.Count(i => i.Calls(activate)) == 1 &&
                code.FindIndex(i => i.Calls(button)) < code.FindIndex(i => i.Calls(activate));
            foreach (var i in code)
            {
                if (clickSite && i.Calls(activate)) { yield return Hook(nameof(TryActivate)).MoveLabelsFrom(i).MoveBlocksFrom(i); continue; }
                yield return i;
                if (!clickSite || !i.Calls(button)) continue;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return Hook(nameof(Clicked));
            }
        }
    }

    [HarmonyPatchCategory(Category), HarmonyPatch(typeof(MainButtonWorker), nameof(MainButtonWorker.InterfaceTryActivate))]
    internal static class ActionPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var action = AccessTools.Method(typeof(MainButtonWorker), nameof(MainButtonWorker.Activate));
            actionSite = code.Count(i => i.Calls(action)) == 1;
            foreach (var i in code)
                yield return actionSite && i.Calls(action) ? Hook(nameof(InvokeWorker)).MoveLabelsFrom(i).MoveBlocksFrom(i) : i;
        }
    }
}
