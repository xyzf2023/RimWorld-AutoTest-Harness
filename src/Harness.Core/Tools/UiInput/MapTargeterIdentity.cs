using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimWorldAutoTestHarness.Tools.UiInput;

internal static class MapTargeterIdentity
{
    // Targeter 实例会跨多次选择复用。只有亲眼观察到的 BeginTargeting 才能签发阶段标识。
    private sealed class Stage
    {
        internal readonly Game Game = Current.Game;
        internal readonly Map Map = Find.CurrentMap;
        internal ITargetingSource Source;
        internal string Id = Guid.NewGuid().ToString("N");
    }

    private static readonly ConditionalWeakTable<Targeter, Stage> Stages = new();
    internal static readonly MethodInfo[] BeginMethods = AccessTools.GetDeclaredMethods(typeof(Targeter))
        .Where(method => method.Name == nameof(Targeter.BeginTargeting)).ToArray();

    internal static bool HooksInstalled
    {
        get
        {
            foreach (var begin in BeginMethods)
            {
                var patches = Harmony.GetPatchInfo(begin);
                if (patches == null || !patches.Prefixes.Any(p => p.PatchMethod.DeclaringType == typeof(MapTargeterBeginPatch)) ||
                    !patches.Postfixes.Any(p => p.PatchMethod.DeclaringType == typeof(MapTargeterBeginPatch))) return false;
            }
            return BeginMethods.Length > 0 &&
                Harmony.GetPatchInfo(AccessTools.Method(typeof(Targeter), nameof(Targeter.StopTargeting)))?.Postfixes.Any(
                    p => p.PatchMethod.DeclaringType == typeof(MapTargeterStopPatch)) == true &&
                Harmony.GetPatchInfo(AccessTools.Method(typeof(Targeter), "UpdateTargetingSource"))?.Postfixes.Any(
                    p => p.PatchMethod.DeclaringType == typeof(MapTargeterSourcePatch)) == true;
        }
    }

    internal static Targeter MapTargeter => (Find.UIRoot as UIRoot_Play)?.mapUI?.targeter;
    internal static WorldTargeter WorldTargeter => Current.Game?.World?.UI?.targeter;
    internal static string CurrentMapId => Find.CurrentMap == null ? null : "Map_" + Find.CurrentMap.uniqueID;

    internal static string Owner
    {
        get
        {
            bool world = WorldTargeter?.IsTargeting == true;
            Targeter targeter = MapTargeter;
            bool map = targeter?.IsTargeting == true;
            if (world && map) return "ambiguous";
            if (world) return WorldTargeterIdentity.OwnsInput(WorldTargeter) ? "world" : "blocked";
            if (!map) return "none";
            var mapUi = (Find.UIRoot as UIRoot_Play)?.mapUI;
            var windows = Find.WindowStack;
            return Current.ProgramState == ProgramState.Playing && Current.Game?.World?.renderer != null &&
                Find.CurrentMap?.generatorDef != null && WorldRendererUtility.DrawingMap &&
                windows != null && !windows.Windows.Any(window => window.absorbInputAroundWindow) &&
                mapUi?.designatorManager?.SelectedDesignator == null && mapUi?.selector?.dragBox?.active != true &&
                SessionId(targeter) != null && HooksInstalled
                ? "map" : "blocked";
        }
    }

    internal static string SessionId(Targeter targeter)
    {
        if (targeter?.IsTargeting != true || !Stages.TryGetValue(targeter, out Stage stage) ||
            Current.Game == null || !ReferenceEquals(stage.Game, Current.Game) ||
            stage.Map == null || !ReferenceEquals(stage.Map, Find.CurrentMap) ||
            !ReferenceEquals(stage.Source, targeter.targetingSource)) return null;
        return stage.Id;
    }

    internal static void Forget(Targeter targeter) => Stages.Remove(targeter);

    internal static void Began(Targeter targeter)
    {
        Forget(targeter);
        if (targeter.IsTargeting && Current.Game != null && Find.CurrentMap != null)
            Stages.Add(targeter, new Stage { Source = targeter.targetingSource });
    }

    internal static void ObserveSource(Targeter targeter)
    {
        // 原版可在一次 Begin 之内通过 targetingSourceGetter 更换施法来源。
        if (!Stages.TryGetValue(targeter, out Stage stage) ||
            ReferenceEquals(stage.Source, targeter.targetingSource)) return;
        stage.Source = targeter.targetingSource;
        stage.Id = Guid.NewGuid().ToString("N");
    }
}

[HarmonyPatch]
internal static class MapTargeterBeginPatch
{
    private static IEnumerable<MethodBase> TargetMethods() => MapTargeterIdentity.BeginMethods;

    private static void Prefix(Targeter __instance) => MapTargeterIdentity.Forget(__instance);

    private static void Postfix(Targeter __instance, bool __runOriginal)
    {
        if (__runOriginal) MapTargeterIdentity.Began(__instance);
    }
}

[HarmonyPatch(typeof(Targeter), nameof(Targeter.StopTargeting))]
internal static class MapTargeterStopPatch
{
    private static void Postfix(Targeter __instance)
    {
        if (!__instance.IsTargeting) MapTargeterIdentity.Forget(__instance);
    }
}

[HarmonyPatch(typeof(Targeter), "UpdateTargetingSource")]
internal static class MapTargeterSourcePatch
{
    private static void Postfix(Targeter __instance) => MapTargeterIdentity.ObserveSource(__instance);
}
