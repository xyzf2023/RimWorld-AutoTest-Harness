using System;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimWorldAutoTestHarness.Tools.UiInput;

internal static class WorldTargeterIdentity
{
    internal sealed class Stage
    {
        internal readonly Game Game = Current.Game;
        internal readonly World World = Current.Game.World;
        internal readonly string Id = "world-" + Guid.NewGuid().ToString("N");
        internal readonly Func<GlobalTargetInfo, bool> Action, Validator;
        internal bool StopObserved;

        internal Stage(Func<GlobalTargetInfo, bool> action, Func<GlobalTargetInfo, bool> validator)
        {
            Action = action;
            Validator = validator;
        }
    }

    private static readonly ConditionalWeakTable<WorldTargeter, Stage> Stages = new();
    private static readonly AccessTools.FieldRef<WorldTargeter, Func<GlobalTargetInfo, bool>> Action =
        AccessTools.FieldRefAccess<WorldTargeter, Func<GlobalTargetInfo, bool>>("action");
    private static readonly AccessTools.FieldRef<WorldTargeter, Func<GlobalTargetInfo, bool>> Validator =
        AccessTools.FieldRefAccess<WorldTargeter, Func<GlobalTargetInfo, bool>>("canSelectTarget");

    internal static bool HooksInstalled =>
        Patched(typeof(WorldTargeterBeginPatch), nameof(WorldTargeter.BeginTargeting)) &&
        Patched(typeof(WorldTargeterStopPatch), nameof(WorldTargeter.StopTargeting));

    private static bool Patched(Type patch, string method)
    {
        var installed = Harmony.GetPatchInfo(AccessTools.Method(typeof(WorldTargeter), method));
        return installed != null && installed.Prefixes.Any(p => p.PatchMethod.DeclaringType == patch) &&
            installed.Postfixes.Any(p => p.PatchMethod.DeclaringType == patch);
    }

    internal static bool OwnsInput(WorldTargeter targeter)
    {
        var world = Current.Game?.World;
        var ui = world?.UI;
        var windows = Find.WindowStack;
        return Current.ProgramState == ProgramState.Playing && MapTargeterIdentity.MapTargeter != null &&
            world?.renderer != null && (Find.CurrentMap == null || Find.CurrentMap.generatorDef != null) &&
            WorldRendererUtility.WorldSelected && windows != null &&
            !windows.Windows.Any(w => w.absorbInputAroundWindow) &&
            ui?.tilePicker?.Active == false && ui.routePlanner?.Active == false && ui.selector?.dragBox?.active == false &&
            SessionId(targeter) != null && HooksInstalled;
    }

    internal static Stage CurrentStage(WorldTargeter targeter)
    {
        if (targeter?.IsTargeting != true || !Stages.TryGetValue(targeter, out var stage) ||
            !ReferenceEquals(Current.Game, stage.Game) || !ReferenceEquals(Current.Game?.World, stage.World) ||
            !ReferenceEquals(stage.World.UI?.targeter, targeter) || !ReferenceEquals(stage.Action, Action(targeter)) ||
            !ReferenceEquals(stage.Validator, Validator(targeter))) return null;
        return stage;
    }

    internal static string SessionId(WorldTargeter targeter) => CurrentStage(targeter)?.Id;
    internal static string ForOwner(string owner) => owner switch
    {
        "world" => SessionId(MapTargeterIdentity.WorldTargeter),
        "map" => MapTargeterIdentity.SessionId(MapTargeterIdentity.MapTargeter),
        _ => null
    };

    internal static void Forget(WorldTargeter targeter) => Stages.Remove(targeter);
    internal static void Began(WorldTargeter targeter)
    {
        Forget(targeter);
        if (targeter.IsTargeting && Current.Game?.World != null)
            Stages.Add(targeter, new Stage(Action(targeter), Validator(targeter)));
    }

    internal static void Stopped(WorldTargeter targeter, Stage previous, bool ran)
    {
        if (targeter.IsTargeting) return;
        if (previous != null && ran && Stages.TryGetValue(targeter, out var current) && ReferenceEquals(current, previous))
            previous.StopObserved = true;
        Forget(targeter);
    }

    internal static bool StopAndVerify(WorldTargeter targeter, string sessionId)
    {
        var stage = CurrentStage(targeter);
        if (stage == null || stage.Id != sessionId || MapTargeterIdentity.Owner != "world") return false;
        targeter.StopTargeting();
        return stage.StopObserved && !targeter.IsTargeting && ReferenceEquals(Current.Game, stage.Game) &&
            ReferenceEquals(Current.Game?.World, stage.World) && ReferenceEquals(stage.World.UI?.targeter, targeter);
    }
}

[HarmonyPatch(typeof(WorldTargeter), nameof(WorldTargeter.BeginTargeting))]
internal static class WorldTargeterBeginPatch
{
    private static void Prefix(WorldTargeter __instance) => WorldTargeterIdentity.Forget(__instance);
    private static void Postfix(WorldTargeter __instance, bool __runOriginal)
    {
        if (__runOriginal) WorldTargeterIdentity.Began(__instance);
    }
}

[HarmonyPatch(typeof(WorldTargeter), nameof(WorldTargeter.StopTargeting))]
internal static class WorldTargeterStopPatch
{
    private static void Prefix(WorldTargeter __instance, out WorldTargeterIdentity.Stage __state) =>
        __state = WorldTargeterIdentity.CurrentStage(__instance);

    private static void Postfix(WorldTargeter __instance, WorldTargeterIdentity.Stage __state, bool __runOriginal) =>
        WorldTargeterIdentity.Stopped(__instance, __state, __runOriginal);
}
