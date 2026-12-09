using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimWorldAutoTestHarness.Presets
{
    [HarmonyPatch(typeof(GenStep_MutatorPostElevationFertility), nameof(GenStep_MutatorPostElevationFertility.Generate))]
    internal static class PresetMapElevationPatch
    {
        public static void Postfix(Map map) => PresetMapLayout.ForGeneratingMap(map)?.AfterElevation(map);
    }

    [HarmonyPatch(typeof(GenStep_MutatorPostTerrain), nameof(GenStep_MutatorPostTerrain.Generate))]
    internal static class PresetMapWaterPatch
    {
        public static void Prefix(Map map) => PresetMapLayout.ForGeneratingMap(map)?.BeforeNaturalWater(map);

        public static void Postfix(Map map) => PresetMapLayout.ForGeneratingMap(map)?.AfterNaturalWater(map);
    }

    [HarmonyPatch(typeof(GenStep_MutatorFinal), nameof(GenStep_MutatorFinal.Generate))]
    internal static class PresetMapFlowPatch
    {
        public static void Postfix(Map map) => PresetMapLayout.ForGeneratingMap(map)?.FinishWater(map);
    }

    [HarmonyPatch(typeof(GenStep_Roads), "CalculateNeededRoads")]
    internal static class PresetMapRoadGenerationPatch
    {
        public static void Prefix(Map map, out PresetMapLayout __state)
        {
            __state = PresetMapLayout.ForGeneratingMap(map);
            __state?.BeginRoad(map);
        }

        public static void Finalizer(PresetMapLayout __state) => __state?.EndRoad();
    }

    [HarmonyPatch(typeof(WorldGrid), nameof(WorldGrid.GetRoadDef))]
    internal static class PresetMapRoadLinkPatch
    {
        public static void Postfix(PlanetTile fromTile, PlanetTile toTile, bool visibleOnly, ref RoadDef __result)
        {
            if (__result == null && visibleOnly)
                __result = PresetMapLayout.GetLocalRoad(fromTile, toTile);
        }
    }
}
