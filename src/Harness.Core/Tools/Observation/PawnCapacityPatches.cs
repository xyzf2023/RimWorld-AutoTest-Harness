using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

[HarmonyPatch(typeof(PawnCapacitiesHandler), nameof(PawnCapacitiesHandler.GetLevel))]
internal static class PawnCapacityPatches
{
    internal static bool Installed
    {
        get
        {
            var info = Harmony.GetPatchInfo(AccessTools.Method(typeof(PawnCapacitiesHandler), nameof(PawnCapacitiesHandler.GetLevel)));
            return info != null && info.Prefixes.Any(p => p.PatchMethod == AccessTools.Method(typeof(PawnCapacityPatches), nameof(Prefix)))
                && info.Finalizers.Any(p => p.PatchMethod == AccessTools.Method(typeof(PawnCapacityPatches), nameof(Finalizer)));
        }
    }

    [HarmonyPriority(Priority.First)]
    private static void Prefix(PawnCapacitiesHandler __instance, PawnCapacityDef __0, out int __state) =>
        __state = PawnCapacityCacheGuard.Enter(__instance, __0);

    [HarmonyPriority(Priority.First)]
    private static void Finalizer(int __state, Exception __exception) =>
        PawnCapacityCacheGuard.Exit(__state, __exception != null);
}

[HarmonyPatch]
internal static class PawnCapacityInvalidationPatches
{
    private static MethodBase[] TargetMethods() => new MethodBase[]
    {
        AccessTools.Method(typeof(PawnCapacitiesHandler), "Notify_CapacityLevelsDirty"),
        AccessTools.Method(typeof(PawnCapacitiesHandler), "Clear")
    };

    // 仅跟随游戏成功执行的缓存失效；观察过程不会自己触发刷新。
    private static void Postfix(PawnCapacitiesHandler __instance, bool __runOriginal)
    {
        if (__runOriginal) PawnCapacityCacheGuard.Clear(__instance);
    }
}
