using HarmonyLib;
using Verse;

namespace RimWorldAutoTestHarness.Presets
{
    // 与原版关闭伤害时相同，将伤害归零并交给 TakeDamage 的零伤害分支处理。
    [HarmonyPatch(typeof(Thing), nameof(Thing.TakeDamage))]
    internal static class PresetDamageProtectionPatch
    {
        public static void Prefix(Thing __instance, ref DamageInfo dinfo)
        {
            if (__instance is Pawn pawn && PresetNeedsLockComponent.ShouldPreventDamage(pawn))
                dinfo.SetAmount(0f);
        }
    }
}
