using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimWorldAutoTestHarness.Presets
{
    [HarmonyPatch(typeof(MapGenerator), nameof(MapGenerator.GenerateMap))]
    internal static class UniformMapGeneratorArgumentsPatch
    {
        public static void Prefix(MapParent parent, ref MapGeneratorDef mapGenerator,
            ref IEnumerable<GenStepWithParams> extraGenStepDefs)
        {
            if (UniformMapSetup.Active != null &&
                parent != null && parent.Tile == Find.GameInitData.startingTile)
            {
                // 在最终入口再次选定生成器，防止剧本 PreMapGenerate 覆盖本次空白地图配置。
                mapGenerator = DefDatabase<MapGeneratorDef>.GetNamed(UniformMapSetup.GeneratorDefName);
                extraGenStepDefs = Array.Empty<GenStepWithParams>();
            }
        }
    }

    [HarmonyPatch(typeof(MapGenerator), nameof(MapGenerator.GenerateContentsIntoMap))]
    internal static class UniformMapContentsPatch
    {
        public static bool Prefix(Map map)
        {
            var setup = UniformMapSetup.Active;
            if (setup == null || !setup.IsTarget(map)) return true;
            // 直接替换内容生成阶段，避开原版逐 GenStep 捕获异常后继续开局的行为。
            setup.Generate(map);
            return false;
        }
    }

    [HarmonyPatch(typeof(MapGenerator), nameof(MapGenerator.MapGeneratorPostInit))]
    internal static class UniformMapPostInitPatch
    {
        public static bool Prefix(Map map) => UniformMapSetup.Active?.IsTarget(map) != true;
    }

    [HarmonyPatch(typeof(Tile), nameof(Tile.Mutators), MethodType.Getter)]
    internal static class UniformMapMutatorsPatch
    {
        public static bool Prefix(Tile __instance, ref IList<TileMutatorDef> __result)
        {
            var map = MapGenerator.mapBeingGenerated;
            if (UniformMapSetup.Active?.IsTarget(map) != true || !ReferenceEquals(map.TileInfo, __instance)) return true;
            // 在地图构造/生成期间忽略地标的初始化及附加步骤，不修改世界格的持久数据。
            __result = Array.Empty<TileMutatorDef>();
            return false;
        }
    }

    [HarmonyPatch(typeof(Scenario), nameof(Scenario.PostMapGenerate))]
    internal static class UniformMapScenarioGeneratedPatch
    {
        public static bool Prefix(Scenario __instance, Map map)
        {
            if (UniformMapSetup.Active?.IsTarget(map) != true) return true;
            // 保留人物属性修正，但不生成巨石、追击部队或第三方剧本地图内容。
            foreach (var part in __instance.AllParts)
                if (part is ScenPart_PawnModifier) part.PostMapGenerate(map);
            return false;
        }
    }

    [HarmonyPatch(typeof(Scenario), nameof(Scenario.PostGameStart))]
    internal static class UniformMapScenarioStartPatch
    {
        // 原版事件剧本部件是 internal，只能从原版程序集按全名解析，不能直接作类型引用。
        private static readonly Type CreateIncidentType = typeof(ScenPart).Assembly.GetType("RimWorld.ScenPart_CreateIncident");

        public static bool Prefix(Scenario __instance)
        {
            if (UniformMapSetup.Active?.IsTarget(Current.Game.CurrentMap) != true) return true;
            // 空白开局只执行这些不直接创建地图内容的原版回调；不启动生成物品/建筑的开局任务。
            foreach (var part in __instance.AllParts)
            {
                if (part is ScenPart_PlayerFaction || part is ScenPart_StartingResearch ||
                    part is ScenPart_Rule || part is ScenPart_GameStartDialog || CreateIncidentType?.IsInstanceOfType(part) == true)
                    part.PostGameStart();
            }
            return false;
        }
    }
}
