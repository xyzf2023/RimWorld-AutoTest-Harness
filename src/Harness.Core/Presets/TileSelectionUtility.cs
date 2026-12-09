using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using RimWorldAutoTestHarness.Presets.Data;

namespace RimWorldAutoTestHarness.Presets
{
    internal static class TileSelectionUtility
    {
        internal static PlanetTile FindBestStartingTile(MapElement elements, string biomeDefName, Hilliness? hillinessConstraint)
        {
            var bestTile = PlanetTile.Invalid;
            int bestScore = -1;
            int bestTieBreaker = int.MinValue;
            bool hasBiomeConstraint = !string.IsNullOrWhiteSpace(biomeDefName);

            foreach (var tile in Find.WorldGrid.Surface.Tiles)
            {
                if (tile is not SurfaceTile surfaceTile ||
                    tile.PrimaryBiome is not { implemented: true, canBuildBase: true, canAutoChoose: true } biome ||
                    surfaceTile.hilliness == Hilliness.Impassable ||
                    (hasBiomeConstraint && !string.Equals(biome.defName, biomeDefName, StringComparison.Ordinal)) ||
                    (hillinessConstraint.HasValue && surfaceTile.hilliness != hillinessConstraint.Value))
                {
                    continue;
                }

                int score = CountElements(GetNaturalElements(surfaceTile, elements));
                if (score < bestScore)
                {
                    continue;
                }

                // 同分候选随机选取。只有可能替换当前最优项时才检查定居点占用和邻接限制。
                int tieBreaker = Rand.Int;
                if ((score == bestScore && tieBreaker <= bestTieBreaker) || !TileFinder.IsValidTileForNewSettlement(tile.tile))
                {
                    continue;
                }

                bestTile = tile.tile;
                bestScore = score;
                bestTieBreaker = tieBreaker;
            }

            return bestTile;
        }

        internal static MapElement GetNaturalElements(SurfaceTile tile, MapElement elements)
        {
            MapElement result = MapElement.None;
            if ((elements & MapElement.Coast) != 0 && tile.Mutators.Any(mutator =>
                    mutator.Worker is TileMutatorWorker_Coast and not TileMutatorWorker_Lakeshore))
            {
                result |= MapElement.Coast;
            }
            if ((elements & MapElement.River) != 0 && tile.Rivers is { Count: > 0 } &&
                tile.Mutators.Any(mutator => mutator.Worker is TileMutatorWorker_River))
            {
                result |= MapElement.River;
            }
            if ((elements & MapElement.Road) != 0 && tile.Roads is { Count: > 0 })
            {
                result |= MapElement.Road;
            }
            if ((elements & MapElement.Caves) != 0 && Find.World.HasCaves(tile.tile))
            {
                result |= MapElement.Caves;
            }
            return result;
        }

        private static int CountElements(MapElement elements)
        {
            int count = 0;
            for (uint remaining = (uint)elements; remaining != 0; remaining &= remaining - 1)
            {
                count++;
            }
            return count;
        }

        internal static bool Matches(Tile tile, string biomeDefName, Hilliness? hilliness) =>
            (string.IsNullOrWhiteSpace(biomeDefName) || tile.PrimaryBiome?.defName == biomeDefName) &&
            (!hilliness.HasValue || tile.hilliness == hilliness.Value);
    }
}
