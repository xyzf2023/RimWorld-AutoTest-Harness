using HarmonyLib;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Presets
{
    // 在需求读写入口锁定，覆盖新加入的殖民者、后续生成的机械体及离图人物。
    // 保留 NeedInterval 的原版执行，允许充能停机等附属状态正常更新。
    [HarmonyPatch(typeof(Need), nameof(Need.CurLevel), MethodType.Getter)]
    internal static class PresetNeedsLockGetterPatch
    {
        public static void Postfix(Need __instance, Pawn ___pawn, ref float ___curLevelInt, ref float __result)
        {
            if (!PresetNeedsLockComponent.ShouldLock(__instance, ___pawn)) return;
            // 同步底层值，兼容原版娱乐、学习需求直接修改 curLevelInt 的路径。
            ___curLevelInt = __result = __instance.MaxLevel;
        }
    }

    [HarmonyPatch(typeof(Need), nameof(Need.CurLevel), MethodType.Setter)]
    internal static class PresetNeedsLockSetterPatch
    {
        public static void Prefix(Need __instance, Pawn ___pawn, ref float value)
        {
            if (PresetNeedsLockComponent.ShouldLock(__instance, ___pawn)) value = __instance.MaxLevel;
        }
    }
}
