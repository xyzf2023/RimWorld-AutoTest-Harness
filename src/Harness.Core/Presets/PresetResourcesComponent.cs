using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using RimWorldAutoTestHarness.Presets.Data;
using Verse;

namespace RimWorldAutoTestHarness.Presets
{
    // 待发放资源只属于新开局。普通游戏、读档和后续地图均无待办。
    internal sealed class PresetResourcesComponent : GameComponent
    {
        private readonly Game game;
        private PresetStartReport report;
        private PresetRoot preset;
        private PresetSupplies supplies;
        private PresetResearch research;
        private PresetMechApplicator mechs;
        private PlanetTile startingTile;
        private Hilliness? hilliness;
        private Ideo ideology;
        private Scenario scenario;
        private string storytellerDefName;
        private string difficultyDefName;
        private string seed;
        private bool permadeath;
        private bool consumed;
        private bool applied;
        private int expectedStartTick;
        private Map startingMap;

        public PresetResourcesComponent(Game game) => this.game = game;

        internal UniformMapSetup UniformMap { get; private set; }
        internal PresetMapLayout MapLayout { get; private set; }

        internal void Arm(PresetRoot value, PresetStartReport startReport, PresetSupplies startSupplies, string worldSeed,
            Hilliness? requestedHilliness, Ideo expectedIdeology)
        {
            if (report != null) throw new InvalidOperationException("本局开局预设已准备执行。");
            preset = value;
            report = startReport;
            supplies = startSupplies;
            startingTile = game.InitData.startingTile;
            hilliness = requestedHilliness;
            ideology = expectedIdeology;
            scenario = game.Scenario;
            storytellerDefName = game.storyteller.def.defName;
            difficultyDefName = game.storyteller.difficultyDef.defName;
            seed = worldSeed;
            permadeath = game.InitData.permadeath;
            research = new PresetResearch(preset.research);
            mechs = new PresetMechApplicator(preset,
                game.InitData.startingAndOptionalPawns.Take(game.InitData.startingPawnCount).ToArray());
            if (preset.map.uniformTerrain) UniformMap = new UniformMapSetup(preset.map);
            if (preset.map.ActiveElements != MapElement.None) MapLayout = new PresetMapLayout(preset.map.ActiveElements, startingTile);
        }

        public override void LoadedGame()
        {
            ClearPending();
            report = null;
        }

        public override void StartedNewGame()
        {
            if (report == null || consumed) return;
            consumed = true;
            try
            {
                startingMap = game.CurrentMap;
                if (startingMap == null || startingMap.Tile != startingTile)
                {
                    report.Fail("starting_map_missing", startingTile.ToString(), startingMap?.Tile.ToString());
                    return;
                }
                expectedStartTick = GenTicks.ConfiguredTicksAbsAtGameStart;
                Check("startingSeason", StartPresetResolver.ResolveSeason(preset.start.season), game.InitData.startingSeason);
                UniformMap?.Finish();
                IntVec3 spot = MapGenerator.PlayerStartSpot;
                if (!spot.InBounds(startingMap)) spot = startingMap.Center;
                mechs.Apply(startingMap, spot, report);
                research.Apply(report);
                supplies.Place(startingMap, spot, report);
                applied = true;
            }
            catch (Exception ex)
            {
                report.Fail("preset_resources_failed", ex.ToString());
            }
        }

        internal PresetStartReport Collect()
        {
            if (report == null || report.Completed || game.InitData != null) return report;
            try
            {
                if (!consumed) report.Fail("preset_resources_not_started");
                else if (!applied) report.Fail("preset_resources_incomplete");
                ObserveWorld();
                ObserveStart();
                if (startingMap != null)
                {
                    ObserveMap(startingMap);
                    mechs.Observe(startingMap, report);
                    supplies.Observe(startingMap, report);
                }
                research.Observe(report);
                PawnPresetApplicator.Observe(preset, game.Info.startingAndOptionalPawns, report);
                report.Evidence["rules"] = game.GetComponent<PresetNeedsLockComponent>().Observe();
            }
            catch (Exception ex)
            {
                report.Fail("preset_readback_failed", ex.ToString());
            }
            finally
            {
                report.Completed = true;
                ClearPending();
            }
            return report;
        }

        private void ObserveWorld()
        {
            var info = game.World.info;
            var factions = Find.FactionManager.AllFactions.Where(x => !x.IsPlayer && !x.temporary)
                .GroupBy(x => x.def.defName).ToDictionary(x => x.Key, x => x.Count(), StringComparer.Ordinal);
            var world = preset.world;
            if (world.overrideFactions)
            {
                foreach (var faction in world.factions)
                {
                    int actual = factions.GetValueOrDefault(faction.factionDefName);
                    if (actual != faction.count) report.Fail("faction_count_mismatch", faction.factionDefName, faction.count, actual);
                }
            }
            Check("seedString", seed, info.seedString);
            Check("planetCoverage", world.planetCoverage, info.planetCoverage);
            Check("pollution", world.pollution, info.pollution);
            Check("overallRainfall", StartPresetResolver.ParseEnum<OverallRainfall>(world.overallRainfall), info.overallRainfall);
            Check("overallTemperature", StartPresetResolver.ParseEnum<OverallTemperature>(world.overallTemperature), info.overallTemperature);
            Check("overallPopulation", StartPresetResolver.ParseEnum<OverallPopulation>(world.overallPopulation), info.overallPopulation);
            Check("landmarkDensity", StartPresetResolver.ParseEnum<LandmarkDensity>(world.landmarkDensity), info.landmarkDensity);
            report.Evidence["world"] = new
            {
                info.seedString, info.planetCoverage, info.pollution, overrideFactions = world.overrideFactions, factionCounts = factions,
                overallTemperature = info.overallTemperature.ToString(), overallRainfall = info.overallRainfall.ToString(),
                overallPopulation = info.overallPopulation.ToString(), landmarkDensity = info.landmarkDensity.ToString()
            };
        }

        private void ObserveStart()
        {
            var actualStoryteller = game.storyteller;
            var actualIdeology = Faction.OfPlayer.ideos?.PrimaryIdeo;
            if (game.Scenario != scenario) report.Fail("scenario_changed", preset.start.scenarioId);
            Check("storytellerDefName", storytellerDefName, actualStoryteller.def.defName);
            Check("difficultyDefName", difficultyDefName, actualStoryteller.difficultyDef.defName);
            Check("permadeath", permadeath, game.Info.permadeathMode);
            if (startingMap != null) Check("gameStartAbsTick", expectedStartTick, game.tickManager.gameStartAbsTick);
            if (ideology != null && actualIdeology != ideology) report.Fail("primary_ideology_changed", ideology.name, actualIdeology?.name);
            report.Evidence["start"] = new
            {
                scenarioSource = game.Scenario.Category.ToString(), scenarioId = preset.start.scenarioId,
                scenarioName = game.Scenario.name, scenarioWorkshopId = preset.start.scenarioWorkshopId,
                storytellerDefName = actualStoryteller.def.defName, difficultyDefName = actualStoryteller.difficultyDef.defName,
                permadeath = game.Info.permadeathMode, season = preset.start.season, game.tickManager.gameStartAbsTick
            };
            report.Evidence["ideo"] = new
            {
                mode = preset.ideo.mode.ToString(), name = actualIdeology?.name, cultureDefName = actualIdeology?.culture?.defName,
                memes = actualIdeology?.memes.Select(x => x.defName).ToArray(),
                styles = actualIdeology?.thingStyleCategories.Select(x => x.category.defName).ToArray()
            };
        }

        private void ObserveMap(Map map)
        {
            Check("startingMapX", preset.map.mapSize, map.Size.x);
            Check("startingMapZ", preset.map.mapSize, map.Size.z);
            if (!TileSelectionUtility.Matches(map.TileInfo, preset.map.biomeDefName, hilliness))
                report.Fail("map_tile_constraints_mismatch", preset.map.biomeDefName, preset.map.hilliness,
                    map.TileInfo.PrimaryBiome?.defName, map.TileInfo.hilliness.ToString());
            var elements = MapLayout?.Observe(map, report) ?? MapElement.None;
            report.Evidence["map"] = new
            {
                mapId = map.GetUniqueLoadID(), tileId = map.Tile.tileId, layerDefName = map.Tile.LayerDef.defName,
                sizeX = map.Size.x, sizeZ = map.Size.z, generatorDefName = map.generatorDef?.defName,
                biomeDefName = map.Biome.defName, hilliness = map.TileInfo.hilliness.ToString(),
                elements = elements.ToString(), uniformTerrain = UniformMap?.Observe(map, report)
            };
        }

        private void Check<T>(string field, T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                report.Fail("preset_value_mismatch", field, expected.ToString(), actual.ToString());
        }

        private void ClearPending()
        {
            consumed = true;
            preset = null;
            supplies = null;
            research = null;
            mechs = null;
            ideology = null;
            scenario = null;
            startingMap = null;
            UniformMap = null;
            MapLayout = null;
        }
    }
}
