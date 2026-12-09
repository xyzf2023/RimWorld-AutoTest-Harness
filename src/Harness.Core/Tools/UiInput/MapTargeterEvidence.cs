using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Tools.UiInput;

[HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(Targeter), nameof(Targeter.ProcessInputEvents))]
internal static class MapTargeterEvidence
{
    private static bool matched;
    internal static bool Ready
    {
        get
        {
            if (!matched || !MapTargeterOrderHitPatch.Installed || !MapTargeterPointerPatch.Installed ||
                !MapTargeterIdentity.HooksInstalled) return false;
            var patches = Harmony.GetPatchInfo(AccessTools.Method(typeof(Targeter), nameof(Targeter.ProcessInputEvents)));
            return patches != null &&
                patches.Prefixes.Any(p => p.PatchMethod == AccessTools.Method(typeof(MapTargeterEvidence), nameof(Prefix))) &&
                patches.Transpilers.Any(p => p.PatchMethod == AccessTools.Method(typeof(MapTargeterEvidence), nameof(Transpiler))) &&
                patches.Finalizers.Any(p => p.PatchMethod == AccessTools.Method(typeof(MapTargeterEvidence), nameof(Finalizer)));
        }
    }

    [HarmonyPriority(Priority.First)]
    private static void Prefix(Targeter __instance, bool ___needsStopTargetingCall, ref MapTargeterInput.Click __state)
    {
        MapTargeterInput.Begin(__instance, ref __state);
        if (__state != null) __state.PreviousStopFlag = ___needsStopTargetingCall;
    }

    [HarmonyPriority(Priority.Last)]
    private static Exception Finalizer(MapTargeterInput.Click __state, Exception __exception, ref bool ___needsStopTargetingCall)
    {
        // 如果我们在派发前中断原版校验，恢复它在本次点击内临时置位的标记。
        if (__exception is MapTargeterInput.Refused && __state is { OrderStarted: false, ActionStarted: false } &&
            MapTargeterIdentity.SessionId(__state.Targeter) == __state.SessionId)
            ___needsStopTargetingCall = __state.PreviousStopFlag;
        return MapTargeterInput.Finish(__state, __exception);
    }

    private static bool Validated(bool valid)
    {
        if (MapTargeterInput.Active is { } click)
        {
            if (!click.Hit || !click.SameOwner() || !click.EntityStillMatches())
                throw new MapTargeterInput.Refused("StaleMapTargeter", "The stage changed while validating the target.");
            click.Validation = valid;
        }
        return valid;
    }

    private static void BeginOrder()
    {
        if (MapTargeterInput.Active is not { } click) return;
        if (click.Validation != true || click.Targeter.targetingSource?.CasterIsPawn != true ||
            click.Targeter.targetingSourceAdditionalPawns?.Count > 0)
            throw new MapTargeterInput.Refused("MapInputUnsupported", "Exact ordering requires one validated pawn source.");
        click.Ordering = true;
    }

    private static void EndOrder()
    {
        if (MapTargeterInput.Active is not { } click) return;
        click.Ordering = false;
        click.CompletedBranch = click.OrderReturned && click.Validation == true;
    }

    private static void BeforeAction(LocalTargetInfo target)
    {
        if (MapTargeterInput.Active is not { } click) return;
        if (click.ActionStarted || click.OrderStarted || click.Validation == false || !click.Hit)
            throw new MapTargeterInput.Refused("MapTargetEvidenceIncomplete", "Unexpected or repeated action branch.");
        MapTargeterInput.CheckHit(target);
        click.ActionStarted = true;
    }

    private static void EndAction()
    {
        if (MapTargeterInput.Active is not { } click) return;
        // 无 targetValidator 的原版委托分支仅在 localTargetInfo.IsValid 时调用 action。
        click.Validation ??= click.Hit;
        click.CompletedBranch = click.Hit && click.Validation == true;
    }

    private static CodeInstruction Observe(string method) => new(OpCodes.Call,
        AccessTools.Method(typeof(MapTargeterEvidence), method));

    // 只观察原方法的返回值。未识别的版本保留原指令，并关闭这个工具。
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var hit = AccessTools.Method(typeof(Targeter), "CurrentTargetUnderMouse");
        var sourceValidator = AccessTools.Method(typeof(ITargetingSource), nameof(ITargetingSource.ValidateTarget));
        var validator = AccessTools.Method(typeof(Func<LocalTargetInfo, bool>), "Invoke");
        var action = AccessTools.Method(typeof(Action<LocalTargetInfo>), "Invoke");
        var order = AccessTools.Method(typeof(Targeter), "OrderVerbForceTarget");
        matched = code.Count(i => i.Calls(hit)) == 1 && code.Count(i => i.Calls(sourceValidator)) == 1 &&
            code.Count(i => i.Calls(validator)) == 1 && code.Count(i => i.Calls(order)) == 1 &&
            code.Count(i => i.Calls(action)) is 1 or 2;
        if (!matched) return code;
        var observed = new List<CodeInstruction>();
        foreach (var instruction in code)
        {
            if (instruction.Calls(order)) observed.Add(Observe(nameof(BeginOrder)).MoveLabelsFrom(instruction));
            if (instruction.Calls(action))
            {
                observed.Add(new CodeInstruction(OpCodes.Dup).MoveLabelsFrom(instruction));
                observed.Add(Observe(nameof(BeforeAction)));
            }
            observed.Add(instruction);
            if (instruction.Calls(hit))
            {
                observed.Add(new CodeInstruction(OpCodes.Dup));
                observed.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MapTargeterInput), nameof(MapTargeterInput.CheckHit))));
            }
            else if (instruction.Calls(validator) || instruction.Calls(sourceValidator)) observed.Add(Observe(nameof(Validated)));
            else if (instruction.Calls(action)) observed.Add(Observe(nameof(EndAction)));
            else if (instruction.Calls(order)) observed.Add(Observe(nameof(EndOrder)));
        }
        return observed;
    }
}

[HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(Targeter), nameof(Targeter.OrderPawnForceTarget))]
internal static class MapTargeterOrderHitPatch
{
    private static bool matched;
    private static readonly MethodInfo Order = AccessTools.Method(typeof(Targeter), nameof(Targeter.OrderPawnForceTarget));
    private static readonly MethodInfo Hook = AccessTools.Method(typeof(MapTargeterOrderHitPatch), nameof(Transpiler));
    internal static bool Installed => matched && Harmony.GetPatchInfo(Order)?.Transpilers.Any(p => p.PatchMethod == Hook) == true;

    private static void CheckResolved(LocalTargetInfo target)
    {
        if (MapTargeterInput.Active?.Ordering == true) MapTargeterInput.CheckHit(target);
    }

    private static void BeforeOrder(LocalTargetInfo target, ITargetingSource source)
    {
        if (MapTargeterInput.Active is not { Ordering: true } click) return;
        if (click.OrderStarted || !ReferenceEquals(source, click.Targeter.targetingSource))
            throw new MapTargeterInput.Refused("MapInputUnsupported", "Multiple orders or a changed order source.");
        MapTargeterInput.CheckHit(target);
        click.OrderStarted = true;
    }

    private static void AfterOrder()
    {
        if (MapTargeterInput.Active is { Ordering: true, OrderStarted: true } click) click.OrderReturned = true;
    }

    // 复核原版用可击中条件解析的目标，以及真正交给 OrderForceTarget 的参数与正常返回。
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var hit = AccessTools.Method(typeof(Targeter), "CurrentTargetUnderMouse");
        var order = AccessTools.Method(typeof(ITargetingSource), nameof(ITargetingSource.OrderForceTarget));
        matched = code.Count(i => i.Calls(hit)) == 1 && code.Count(i => i.Calls(order)) == 1 &&
            code.FindIndex(i => i.Calls(hit)) < code.FindIndex(i => i.Calls(order));
        if (!matched) return code;
        var observed = new List<CodeInstruction>();
        foreach (var instruction in code)
        {
            if (instruction.Calls(order))
            {
                observed.Add(new CodeInstruction(OpCodes.Dup).MoveLabelsFrom(instruction));
                observed.Add(new CodeInstruction(OpCodes.Ldarg_1));
                observed.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MapTargeterOrderHitPatch), nameof(BeforeOrder))));
            }
            observed.Add(instruction);
            if (instruction.Calls(hit))
            {
                observed.Add(new CodeInstruction(OpCodes.Dup));
                observed.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MapTargeterOrderHitPatch), nameof(CheckResolved))));
            }
            else if (instruction.Calls(order))
                observed.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MapTargeterOrderHitPatch), nameof(AfterOrder))));
        }
        return observed;
    }
}
