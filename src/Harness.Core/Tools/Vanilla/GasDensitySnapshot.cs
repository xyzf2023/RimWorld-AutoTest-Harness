using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;

namespace RimWorldAutoTestHarness.Tools;

internal static class GasDensitySnapshot
{
    private static readonly FieldInfo GridMap = typeof(GasGrid).GetField("map", BindingFlags.Instance | BindingFlags.NonPublic);
    private sealed record CellDensity(int x, int z, byte density);

    internal static object DescribeCellsTool(string name)
    {
        var coordinate = new { type = "integer", minimum = 0 };
        var size = new { type = "integer", minimum = 1, maximum = MapTools.MaxAreaCells, @default = 1 };
        return new { name, inputSchema = new { type = "object",
            properties = new {
                x = coordinate, z = coordinate, width = size, height = size,
                mapId = new { type = "string", pattern = "^Map_(0|[1-9][0-9]*)$" },
                gasType = new { type = "string", @enum = new[] { "BlindSmoke", "RotStink", "ToxGas", "DeadlifeDust" } }
            },
            required = new[] { "x", "z" }, dependentRequired = new { gasType = new[] { "mapId" } }
        } };
    }

    internal static object Read(JsonElement args)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var arg in args.EnumerateObject())
            if (arg.Name is not ("mapId" or "gasType" or "x" or "z" or "width" or "height") || !seen.Add(arg.Name))
                throw new ArgumentException("Unexpected or duplicate gas density argument: " + arg.Name);

        string gasType = args.GetProperty("gasType").GetString();
        (GasType type, string requiredDlc, bool available) = gasType switch
        {
            "BlindSmoke" => (GasType.BlindSmoke, null, true),
            "RotStink" => (GasType.RotStink, null, true),
            "ToxGas" => (GasType.ToxGas, "Biotech", ModsConfig.BiotechActive),
            "DeadlifeDust" => (GasType.DeadlifeDust, "Anomaly", ModsConfig.AnomalyActive),
            _ => throw new ArgumentException("Unknown gasType: " + gasType)
        };
        var moment = new SnapshotMoment(Current.Game);
        string mapId = args.GetProperty("mapId").GetString();
        var map = SceneIdentity.FindLoadedMap(mapId, out _);
        if (map == null || map.uniqueID < 0 || map.GetUniqueLoadID() != mapId)
            throw new ArgumentException("Expected the exact ID of one loaded map.", "mapId");
        var area = MapTools.Area(args, map);
        CellDensity[] cells = Array.Empty<CellDensity>();
        if (available)
        {
            var grid = map.gasGrid;
            if (grid == null || !ReferenceEquals(GridMap?.GetValue(grid), map))
                throw new InvalidOperationException("The gas grid for the requested map is unavailable.");
            cells = area.Select(c => new CellDensity(c.x, c.z, grid.DensityAt(c, type))).ToArray();
        }
        return new { success = true, readOnly = true, source = "GasGrid.DensityAt", gameId = moment.VerifiedGameId(),
            gameTick = moment.Tick, mapId, gasType, x = area.minX, z = area.minZ, width = area.Width, height = area.Height,
            state = available ? "sampled" : "dlcUnavailable", requiredDlc, truncated = false,
            cells, density = cells.Length == 1 ? (byte?)cells[0].density : null };
    }
}
