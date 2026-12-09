using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimWorldAutoTestHarness.Tools.UiInput;

internal sealed class WorldTargeterRefused : Exception
{
    internal string Code { get; }
    internal WorldTargeterRefused(string code, string message) : base(message) => Code = code;
}

internal sealed class WorldTargeterTrace
{
    private readonly WorldTargeter targeter;
    private readonly string sessionId;
    private readonly Func<GlobalTargetInfo, bool> matchesHit;
    private bool validatorStarted, actionStarted;
    private WorldTargeterIdentity.Stage stopping;
    internal bool Hit { get; private set; }
    internal bool? ValidatorPresent { get; private set; }
    internal bool? Validation { get; private set; }
    internal bool? ActionResult { get; private set; }
    internal bool StopObserved { get; private set; }

    internal WorldTargeterTrace(WorldTargeter targeter, string sessionId, Func<GlobalTargetInfo, bool> matchesHit)
    {
        this.targeter = targeter;
        this.sessionId = sessionId;
        this.matchesHit = matchesHit;
    }

    private void RequireStage()
    {
        if (sessionId == null || WorldTargeterIdentity.SessionId(targeter) != sessionId || MapTargeterIdentity.Owner != "world")
            throw new WorldTargeterRefused("StaleWorldTargeter", "The observed world targeting stage no longer owns the input.");
    }

    private void RequireHit(GlobalTargetInfo target)
    {
        RequireStage();
        if (!target.IsValid || !matchesHit(target))
            throw new WorldTargeterRefused("WorldTargetHitMismatch", "Vanilla resolved a different or invalid world target.");
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new WorldTargeterRefused("WorldTargetEvidenceIncomplete", "Unexpected or repeated world input branch.");
    }

    internal void ObserveHit(GlobalTargetInfo target)
    {
        Require(!Hit);
        RequireHit(target);
        Hit = true;
    }

    internal void ValidatorLoaded(Func<GlobalTargetInfo, bool> validator)
    {
        Require(Hit && !ValidatorPresent.HasValue);
        RequireStage();
        ValidatorPresent = validator != null;
    }

    internal void BeforeValidator(GlobalTargetInfo target)
    {
        Require(Hit && ValidatorPresent == true && !validatorStarted && !actionStarted);
        RequireHit(target);
        validatorStarted = true;
    }

    internal void AfterValidator(bool result)
    {
        Require(validatorStarted && !Validation.HasValue);
        Validation = result;
    }

    internal void BeforeAction(GlobalTargetInfo target)
    {
        Require(Hit && ValidatorPresent.HasValue && (ValidatorPresent == false || Validation == true) && !actionStarted);
        RequireHit(target);
        if (ValidatorPresent == false) Validation = true;
        actionStarted = true;
    }

    internal void AfterAction(bool result)
    {
        Require(actionStarted && !ActionResult.HasValue);
        ActionResult = result;
    }

    internal void BeforeStop(WorldTargeter receiver)
    {
        var stage = WorldTargeterIdentity.CurrentStage(receiver);
        if (ActionResult == true && ReferenceEquals(targeter, receiver) && stage?.Id == sessionId)
            stopping = stage;
    }

    internal void AfterStop()
    {
        StopObserved = stopping?.StopObserved == true && !targeter.IsTargeting;
        stopping = null;
    }
}

[HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(WorldTargeter), nameof(WorldTargeter.ProcessInputEvents))]
internal static class WorldTargeterEvidence
{
    [ThreadStatic] internal static WorldTargeterTrace Active;
    private static bool matched;
    internal static bool Ready
    {
        get
        {
            if (!matched || !WorldTargeterIdentity.HooksInstalled) return false;
            var input = Harmony.GetPatchInfo(AccessTools.Method(typeof(WorldTargeter), nameof(WorldTargeter.ProcessInputEvents)));
            var pointer = Harmony.GetPatchInfo(AccessTools.PropertyGetter(typeof(UI), nameof(UI.MousePositionOnUI)));
            var dispatch = typeof(WorldTargeterProcessInputEventsGenericPatch);
            return input != null && input.Prefixes.Any(p => p.PatchMethod.DeclaringType == dispatch) &&
                input.Postfixes.Any(p => p.PatchMethod.DeclaringType == dispatch) &&
                input.Finalizers.Any(p => p.PatchMethod.DeclaringType == dispatch) &&
                input.Transpilers.Any(p => p.PatchMethod.DeclaringType == typeof(WorldTargeterEvidence)) &&
                pointer?.Prefixes.Any(p => p.PatchMethod.DeclaringType == typeof(UiMousePositionOnUiGenericWorldTargetPatch)) == true;
        }
    }

    private static void ObserveHit(GlobalTargetInfo target) => Active?.ObserveHit(target);
    private static void ValidatorLoaded(Func<GlobalTargetInfo, bool> validator) => Active?.ValidatorLoaded(validator);
    private static void BeforeValidator(GlobalTargetInfo target) => Active?.BeforeValidator(target);
    private static void AfterValidator(bool result) => Active?.AfterValidator(result);
    private static void BeforeAction(GlobalTargetInfo target) => Active?.BeforeAction(target);
    private static void AfterAction(bool result) => Active?.AfterAction(result);
    private static void BeforeStop(WorldTargeter receiver) => Active?.BeforeStop(receiver);
    private static void AfterStop() => Active?.AfterStop();

    // 两个业务委托的 Invoke 签名相同，用取字段、装载实参和调用的连续指令区分。
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var targeter = typeof(WorldTargeter);
        var hit = AccessTools.Method(targeter, "CurrentTargetUnderMouse");
        var validator = AccessTools.Field(targeter, "canSelectTarget");
        var action = AccessTools.Field(targeter, "action");
        var invoke = AccessTools.Method(typeof(Func<GlobalTargetInfo, bool>), "Invoke");
        var stop = AccessTools.Method(targeter, nameof(WorldTargeter.StopTargeting));
        var use = AccessTools.Method(typeof(Event), nameof(Event.Use));
        var hits = code.FindAll(i => i.Calls(hit));
        var validators = code.FindAll(i => i.LoadsField(validator));
        var actions = code.FindAll(i => i.LoadsField(action));
        int Invocation(CodeInstruction field)
        {
            int index = code.IndexOf(field) + 2;
            return index < code.Count && code[index - 1].IsLdloc() && code[index].Calls(invoke) ? index : -1;
        }
        int validationCall = validators.Count == 2 ? Invocation(validators[1]) : -1;
        int actionCall = actions.Count == 1 ? Invocation(actions[0]) : -1;
        int firstUse = code.FindIndex(i => i.Calls(use));
        int stopCall = code.FindIndex(i => i.Calls(stop));
        matched = hits.Count == 1 && validators.Count == 2 && code.IndexOf(hits[0]) < code.IndexOf(validators[0]) &&
            validationCall > 0 && actionCall > validationCall && code.Count(i => i.Calls(invoke)) == 2 &&
            actionCall < stopCall && stopCall < firstUse && code.Take(firstUse).Count(i => i.Calls(stop)) == 1;
        if (!matched) return code;

        var result = new List<CodeInstruction>();
        void Observe(string name, CodeInstruction branchTarget = null)
        {
            var dup = new CodeInstruction(OpCodes.Dup);
            if (branchTarget != null) dup.MoveLabelsFrom(branchTarget);
            result.Add(dup);
            result.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(WorldTargeterEvidence), name)));
        }
        for (int i = 0; i < code.Count; i++)
        {
            var instruction = code[i];
            if (i == validationCall) Observe(nameof(BeforeValidator), instruction);
            else if (i == actionCall) Observe(nameof(BeforeAction), instruction);
            else if (i == stopCall) Observe(nameof(BeforeStop), instruction);
            result.Add(instruction);
            if (instruction == hits[0]) Observe(nameof(ObserveHit));
            else if (instruction == validators[0]) Observe(nameof(ValidatorLoaded));
            else if (i == validationCall) Observe(nameof(AfterValidator));
            else if (i == actionCall) Observe(nameof(AfterAction));
            else if (i == stopCall)
                result.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(WorldTargeterEvidence), nameof(AfterStop))));
        }
        return result;
    }
}
