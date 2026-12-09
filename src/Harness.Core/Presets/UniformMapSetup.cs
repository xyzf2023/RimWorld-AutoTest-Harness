using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using RimWorldAutoTestHarness.Presets.Data;

namespace RimWorldAutoTestHarness.Presets
{
    // 用独立生成器标记和本次 Game 的临时实例约束补丁，不依赖可被用户改动的全局设置。
    internal sealed class UniformMapSetup
    {
        public const string GeneratorDefName = "RimAutoTest_UniformMap";
        private readonly TerrainDef terrain;
        private readonly HashSet<Pawn> startingPawns;
        private Map generatedMap;

        public static UniformMapSetup Active => Current.Game?.InitData == null ? null :
            Current.Game?.GetComponent<PresetResourcesComponent>()?.UniformMap;

        public UniformMapSetup(MapPreset preset)
        {
            var selected = StartPresetResolver.FindDef<TerrainDef>(preset.terrainDefName);
            if (!IsSelectableTerrain(selected))
                throw new InvalidOperationException($"地形不适用空白地图 {preset.terrainDefName}。");
            terrain = selected;
            startingPawns = new HashSet<Pawn>(Find.GameInitData.startingAndOptionalPawns
                .Take(Find.GameInitData.startingPawnCount));
            Find.GameInitData.mapGeneratorDef = DefDatabase<MapGeneratorDef>.GetNamed(GeneratorDefName);
        }

        // 全图必须能供人物站立；基础层、临时层、水体及危险地形不作为空白测试场的地表。
        private static bool IsSelectableTerrain(TerrainDef def) => def != null && !def.temporary &&
            !def.isFoundation && !def.bridge && !def.dontRender && !def.IsWater &&
            !def.dangerous && !def.exposesToVacuum && def.passability != Traversability.Impassable;

        public bool IsTarget(Map map) => map != null && Find.GameInitData != null &&
            map.generatorDef?.defName == GeneratorDefName && map.Tile == Find.GameInitData.startingTile &&
            (generatedMap == null || generatedMap == map);

        public void Generate(Map map)
        {
            if (generatedMap != null) throw new InvalidOperationException("空白开局地图已生成。");
            generatedMap = map;
            FillTerrain(map);
            MapGenerator.PlayerStartSpot = map.Center;
            map.regionAndRoomUpdater.Enabled = true;
            map.pathing.RecalculateAllPerceivedPathCosts();
            map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();

            // 不调用剧本到达方式：空投舱会留残骸，飞船会创建建筑，且两者都会带入剧本物资。
            foreach (var pawn in Find.GameInitData.startingAndOptionalPawns.Where(startingPawns.Contains))
            {
                if (!GenPlace.TryPlaceThing(pawn, map.Center, map, ThingPlaceMode.Near))
                    throw new InvalidOperationException($"空白开局地图无法放置人物 {pawn.GetUniqueLoadID()}。");
            }
            // 气候等剧本条件仍可应用；不执行散布物品及人物到达方式等内容生成回调。
            foreach (var part in Find.Scenario.AllParts)
                if (part is ScenPart_GameCondition || part is ScenPart_PermaGameCondition)
                    part.GenerateIntoMap(map);
            new GenStep_Fog().Generate(map, default(GenStepParams));
        }

        private void FillTerrain(Map map)
        {
            // 与原版 GenStep_Terrain 一样，填完整张地形网格后才计算寻路，避免读取尚未初始化的邻格。
            using (map.pathing.DisableIncrementalScope())
            {
                foreach (var cell in map.AllCells)
                {
                    map.roofGrid.SetRoof(cell, null);
                    if (map.terrainGrid.TempTerrainAt(cell) != null)
                        map.terrainGrid.RemoveTempTerrain(cell, doLeavings: false, preventDestroyEffects: true);
                    if (map.terrainGrid.TopTerrainAt(cell) != terrain)
                        map.terrainGrid.SetTerrain(cell, terrain);
                }
            }
        }

        public void Finish()
        {
            var map = generatedMap;
            if (map == null || map != Current.Game.CurrentMap || startingPawns.Any(p => !p.Spawned || p.Map != map))
                throw new InvalidOperationException("空白开局地图生成不完整。");

            // 原版生成步骤已跳过；再清理地图组件等后置回调可能生成的内容。
            // 此时尚未应用本 MOD 明确配置的机械体和物资，也不会遍历人物装备/物品容器。
            foreach (var thing in map.listerThings.AllThings.ToList())
            {
                if (thing is Pawn pawn && startingPawns.Contains(pawn)) continue;
                if (!thing.Destroyed) thing.Destroy(DestroyMode.Vanish);
            }
            FillTerrain(map);
            map.pathing.RecalculateAllPerceivedPathCosts();
            map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();

            // 原版会把初始地图尺寸用作后续地图的默认值，不能让普通新地图继承小尺寸。
            if (Find.World.info.initialMapSize.x < 200 || Find.World.info.initialMapSize.z < 200)
                Find.World.info.initialMapSize = new IntVec3(250, 1, 250);
        }

        public object Observe(Map map, PresetStartReport report)
        {
            int matchedCells = map.AllCells.Count(cell => map.terrainGrid.TopTerrainAt(cell) == terrain);
            int totalCells = map.Size.x * map.Size.z;
            if (map != generatedMap || matchedCells != totalCells)
                report.Fail("uniform_terrain_incomplete", terrain.defName, matchedCells, totalCells);
            return new { terrainDefName = terrain.defName, matchedCells, totalCells };
        }
    }
}
