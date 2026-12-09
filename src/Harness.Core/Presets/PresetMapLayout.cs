using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Noise;
using RimWorldAutoTestHarness.Presets.Data;

namespace RimWorldAutoTestHarness.Presets
{
    internal sealed class PresetMapLayout
    {
        // 与原版 RocksFromGrid 的薄岩顶阈值一致。
        private const float NaturalRoofElevation = 0.7f * 1.04f;
        [ThreadStatic] private static PresetMapLayout generatingRoad;

        private readonly MapElement elements;
        private readonly PlanetTile startingTile;
        private Map targetMap;
        private TileMutatorWorker_Coast coast;
        private LocalRiver river;
        private List<IntVec3> caveCells;
        private PlanetTile roadNeighbor = PlanetTile.Invalid;
        private RoadDef road;

        public PresetMapLayout(MapElement elements, PlanetTile startingTile)
        {
            this.elements = elements;
            this.startingTile = startingTile;
        }

        public static PresetMapLayout ForGeneratingMap(Map map)
        {
            if (map == null || !ReferenceEquals(map, MapGenerator.mapBeingGenerated) || Find.GameInitData == null)
                return null;

            var layout = Current.Game?.GetComponent<PresetResourcesComponent>()?.MapLayout;
            if (layout == null || map.Tile != layout.startingTile ||
                (layout.targetMap != null && map != layout.targetMap) ||
                map.generatorDef?.isUnderground != false || map.IsPocketMap ||
                map.Parent is not Settlement settlement || settlement.Faction != Faction.OfPlayer ||
                map.TileInfo is not SurfaceTile { WaterCovered: false })
                return null;

            layout.targetMap = map;
            return layout;
        }

        public void AfterElevation(Map map)
        {
            Rand.PushState();
            try
            {
                if (Includes(MapElement.Coast) &&
                    (TileSelectionUtility.GetNaturalElements((SurfaceTile)map.TileInfo, MapElement.Coast) & MapElement.Coast) == 0)
                {
                    coast = new TileMutatorWorker_Coast(TileMutatorDefOf.Coast);
                    coast.Init(map);
                    coast.GeneratePostElevationFertility(map);
                }

                if (!Includes(MapElement.Caves)) return;

                caveCells = FindCaveCells(map);
                if (caveCells.Count > 0) return;

                // 先尝试用已有山体。平地上洞穴缺少岩层时，再在边侧加一处供原版开凿的岩体。
                var parms = MapGenCavesUtility.CaveGenParms.Default;
                parms.openTunnelsPer10k = 10000f / (parms.minRocksToGenerateAnyTunnel * 0.9f);
                parms.maxOpenTunnelsPerRockGroup = 1;
                parms.branchChance = 0.02f;
                var directionNoise = new Perlin(TileMutatorWorker_Caves.DirectionNoiseFrequency,
                    2.0, 0.5, 4, Rand.Int, QualityMode.Medium);
                var elevation = MapGenerator.Elevation;

                CarveCaves();
                caveCells = FindCaveCells(map);
                if (caveCells.Count > 0) return;

                RaiseCaveRock(map, elevation);
                CarveCaves();
                caveCells = FindCaveCells(map);

                void CarveCaves() => MapGenCavesUtility.GenerateCaves(map, new BoolGrid(map), new List<IntVec3>(),
                    directionNoise, parms, cell => TileMutatorWorker_Caves.IsRock(cell, elevation, map));
            }
            finally { Rand.PopState(); }
        }

        public void BeforeNaturalWater(Map map)
        {
            // 原版河流会避开海水，使现有河道在遇到新海岸时形成入海口。
            coast?.GeneratePostTerrain(map);
        }

        public void AfterNaturalWater(Map map)
        {
            if (!Includes(MapElement.River) || map.waterInfo.riverGraph.Count != 0 || HasRiver(map)) return;

            Rand.PushState();
            try
            {
                river = new LocalRiver(TileMutatorDefOf.River);
                river.Init(map);
                river.GeneratePostTerrain(map);
            }
            finally { Rand.PopState(); }
        }

        public void FinishWater(Map map) => river?.GeneratePostFog(map);

        public void BeginRoad(Map map)
        {
            if (!Includes(MapElement.Road) || ((SurfaceTile)map.TileInfo).Roads?.Count > 0) return;

            var dirtRoad = DefDatabase<RoadDef>.GetNamedSilentFail("DirtRoad");
            if (dirtRoad == null) return;

            var neighbors = new List<PlanetTile>();
            Find.WorldGrid.GetTileNeighbors(startingTile, neighbors);
            if (neighbors.Count == 0) return;

            var edge = CellRect.WholeMap(map).EdgeCells
                .OrderBy(cell => (cell - map.Center).LengthHorizontalSquared)
                .FirstOrDefault(cell => cell.Standable(map) &&
                    !GenRadial.RadialCellsAround(cell, 8f, useCenter: true)
                        .Any(nearby => nearby.InBounds(map) && nearby.GetTerrain(map).IsWater), IntVec3.Invalid);
            if (!edge.IsValid) return;

            var heading = (edge - map.Center).AngleFlat;
            roadNeighbor = GenCollection.MinBy(neighbors, neighbor =>
                GenGeo.AngleDifferenceBetween(heading, Find.WorldGrid.GetHeadingFromTo(startingTile, neighbor)));
            road = dirtRoad;
            generatingRoad = this;
        }

        public static RoadDef GetLocalRoad(PlanetTile from, PlanetTile to)
        {
            var layout = generatingRoad;
            return layout != null && ReferenceEquals(layout.targetMap, MapGenerator.mapBeingGenerated) &&
                from == layout.startingTile && to == layout.roadNeighbor ? layout.road : null;
        }

        public void EndRoad()
        {
            if (ReferenceEquals(generatingRoad, this)) generatingRoad = null;
            road = null;
            roadNeighbor = PlanetTile.Invalid;
        }

        public MapElement Observe(Map map, PresetStartReport report)
        {
            var missing = elements;
            if (map != null && map.Tile == startingTile && map.TileInfo is SurfaceTile { WaterCovered: false } &&
                map.generatorDef?.isUnderground == false && !map.IsPocketMap)
            {
                if (Includes(MapElement.Coast) && HasCoast(map)) missing &= ~MapElement.Coast;
                if (Includes(MapElement.River) && HasRiver(map)) missing &= ~MapElement.River;
                if (Includes(MapElement.Road) && HasRoad(map)) missing &= ~MapElement.Road;
                if (Includes(MapElement.Caves) && map == targetMap && caveCells?.Any(cell =>
                    map.roofGrid.RoofAt(cell)?.isNatural == true && cell.Walkable(map)) == true)
                    missing &= ~MapElement.Caves;
            }

            if (missing != MapElement.None) report.Fail("map_elements_missing", missing.ToString());
            return elements & ~missing;
        }

        private bool Includes(MapElement element) => (elements & element) != 0;

        private static bool HasCoast(Map map) =>
            CellRect.WholeMap(map).EdgeCells.Any(cell => IsSea(cell, map)) &&
            map.AllCells.Any(cell => !map.terrainGrid.BaseTerrainAt(cell).IsWater && !IsSea(cell, map));

        private static bool IsSea(IntVec3 cell, Map map)
        {
            var terrain = map.terrainGrid.BaseTerrainAt(cell);
            return terrain == MapGenUtility.DeepOceanWaterTerrainAt(cell, map) ||
                terrain == MapGenUtility.ShallowOceanWaterTerrainAt(cell, map);
        }

        private static bool HasRiver(Map map) => map.AllCells.Any(cell => map.terrainGrid.BaseTerrainAt(cell).IsRiver);

        private static bool HasRoad(Map map) => map.roadInfo.roadEdgeTiles.Any(edge =>
            GenRadial.RadialCellsAround(edge, 3f, useCenter: true).Any(cell =>
            {
                if (!cell.InBounds(map)) return false;
                var terrain = map.terrainGrid.TopTerrainAt(cell);
                // 原版石路在没有合适的石材时使用混凝土。
                return terrain?.HasTag("Road") == true || terrain == TerrainDefOf.Concrete;
            }));

        private static List<IntVec3> FindCaveCells(Map map)
        {
            var caves = MapGenerator.Caves;
            var elevation = MapGenerator.Elevation;
            return map.AllCells.Where(cell => caves[cell] > 0f && elevation[cell] > NaturalRoofElevation).ToList();
        }

        private static void RaiseCaveRock(Map map, MapGenFloatGrid elevation)
        {
            var first = new IntVec3(map.Size.x * 3 / 4, 0, map.Size.z / 4);
            var second = new IntVec3(map.Size.x / 4, 0, map.Size.z / 4);
            var center = elevation[first] > 0f ? first : second;
            float radius = Math.Clamp(Math.Min(map.Size.x, map.Size.z) / 7f, 20f, 38f);
            var outline = new Perlin(0.055, 2.0, 0.5, 2, Rand.Int, QualityMode.Medium);
            foreach (var cell in CellRect.CenteredOn(center, (int)(radius * 1.2f)).ClipInsideMap(map))
            {
                if (elevation[cell] <= 0f) continue;
                float localRadius = radius * (1f + 0.18f * outline.GetValue(cell));
                if ((cell - center).LengthHorizontalSquared < localRadius * localRadius)
                    elevation[cell] = Math.Max(0.85f, elevation[cell]);
            }
        }

        private sealed class LocalRiver : TileMutatorWorker_River
        {
            public LocalRiver(TileMutatorDef def) : base(def) { }

            protected override void GenerateRiverGraph(Map map)
            {
                // 与缺少世界河流连接的格子无关，河道及流场仍交给原版工人生成。
                float z = map.Size.z * 0.64f;
                map.waterInfo.riverGraph.Add(new RiverNode
                {
                    start = new Vector3(map.Size.x + 25f, 0f, z),
                    end = new Vector3(-25f, 0f, z - map.Size.z * 0.14f),
                    width = 9f
                });
            }
        }
    }
}
