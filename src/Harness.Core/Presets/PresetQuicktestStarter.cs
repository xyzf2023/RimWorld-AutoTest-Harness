using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using RimWorldAutoTestHarness.Presets.Data;
using Verse;

namespace RimWorldAutoTestHarness.Presets
{
    internal static class PresetQuicktestStarter
    {
        internal static void SetupFromPreset(PresetRoot preset)
        {
            ArgumentNullException.ThrowIfNull(preset);
            var report = new PresetStartReport();
            var supplies = new PresetSupplies(preset.supplies, report);
            Current.ProgramState = ProgramState.Entry;
            Game.ClearCaches();
            var game = new Game { InitData = new GameInitData() };
            Current.Game = game;
            game.Scenario = StartPresetResolver.ResolveScenario(preset.start, report);
            game.Scenario.PreConfigure();
            StartPresetResolver.ApplyStoryteller(preset.start, report);

            var world = preset.world;
            string seed = string.IsNullOrWhiteSpace(world.seedString) ? GenText.RandomSeedString() : world.seedString;
            if (!float.IsFinite(world.planetCoverage) || world.planetCoverage <= 0 || world.planetCoverage > 1)
                throw new InvalidOperationException($"无效的世界覆盖率 {world.planetCoverage}。");
            if (!float.IsFinite(world.pollution) || world.pollution < 0 || world.pollution > 1)
                throw new InvalidOperationException($"无效的世界污染率 {world.pollution}。");
            if (world.pollution > 0 && !ModsConfig.BiotechActive)
                report.Fail("pollution_requires_biotech", world.pollution);
            var factions = FactionPresetResolver.Resolve(world, report);
            game.World = WorldGenerator.GenerateWorld(
                world.planetCoverage, seed,
                StartPresetResolver.ParseEnum<OverallRainfall>(world.overallRainfall),
                StartPresetResolver.ParseEnum<OverallTemperature>(world.overallTemperature),
                StartPresetResolver.ParseEnum<OverallPopulation>(world.overallPopulation),
                StartPresetResolver.ParseEnum<LandmarkDensity>(world.landmarkDensity), factions, world.pollution);

            var map = preset.map;
            if (map.mapSize < (map.uniformTerrain ? 25 : 200) || map.mapSize > 400)
                throw new InvalidOperationException($"无效的地图尺寸 {map.mapSize}。");
            var hilliness = string.IsNullOrWhiteSpace(map.hilliness)
                ? (Hilliness?)null : StartPresetResolver.ParseEnum<Hilliness>(map.hilliness);
            var init = game.InitData;
            if (!init.startingTile.Valid || map.uniformTerrain)
            {
                if (init.startingTile.Valid) report.Warn("uniform_map_overrides_scenario_tile", init.startingTile.ToString());
                init.startingTile = ChooseTile(map, hilliness, report);
            }
            else if (!TileSelectionUtility.Matches(Find.WorldGrid[init.startingTile], map.biomeDefName, hilliness))
            {
                report.Warn("scenario_tile_takes_priority", init.startingTile.ToString());
            }
            if (!init.startingTile.Valid) throw new InvalidOperationException("未选定有效开局地块。");
            init.mapSize = map.mapSize;
            init.startingSeason = StartPresetResolver.ResolveSeason(preset.start.season);

            var ideology = IdeoPresetApplicator.Apply(preset.ideo, report);
            // 未启用 Ideology 时 WorldGenerator 已经调用过此回调。
            if (ModsConfig.IdeologyActive) game.Scenario.PostIdeoChosen();
            PawnPresetApplicator.Apply(preset);
            if (init.startingPawnCount < 0 || init.startingAndOptionalPawns.Count < init.startingPawnCount)
                throw new InvalidOperationException("剧本未产生有效的开局人物列表。");

            game.GetComponent<PresetNeedsLockComponent>().Configure(preset.start, report);
            game.GetComponent<PresetResourcesComponent>().Arm(preset, report, supplies, seed, hilliness, ideology);
        }

        private static PlanetTile ChooseTile(MapPreset map, Hilliness? hilliness, PresetStartReport report)
        {
            bool constrained = !string.IsNullOrWhiteSpace(map.biomeDefName) || hilliness.HasValue;
            var elements = map.ActiveElements;
            if (elements == MapElement.None && (!constrained || !map.useCustomTileStrategy))
            {
                var random = constrained
                    ? TileFinder.RandomSettlementTileFor(Faction.OfPlayer, mustBeAutoChoosable: true,
                        extraValidator: candidate => TileSelectionUtility.Matches(Find.WorldGrid[candidate], map.biomeDefName, hilliness))
                    : TileFinder.RandomStartingTile();
                // 原版选址失败会返回 0；检查实际地块后，才可将其作为新定居点。
                if (random.Valid && random.Tile.PrimaryBiome?.canAutoChoose == true &&
                    TileSelectionUtility.Matches(random.Tile, map.biomeDefName, hilliness) &&
                    TileFinder.IsValidTileForNewSettlement(random)) return random;
            }

            var tile = TileSelectionUtility.FindBestStartingTile(elements, map.biomeDefName, hilliness);
            if (tile.Valid) return tile;
            if (constrained)
            {
                // 即使放宽群系和地势后能生成指定要素，报告仍核对原约束。
                report.Warn("no_matching_start_tile", map.biomeDefName, map.hilliness, elements.ToString());
                tile = TileSelectionUtility.FindBestStartingTile(elements, string.Empty, null);
                if (tile.Valid) return tile;
            }
            throw new InvalidOperationException("当前世界没有可建造定居点的开局地块。");
        }

        internal static PresetStartReport CollectResult(Game game) => game?.GetComponent<PresetResourcesComponent>()?.Collect();
    }
}
