using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class CorpseSnapshot
{
    private const int MaxEntries = 4096;
    private sealed record Row(string corpseId, string innerPawnId, string kind, bool dead, bool forbiddenToPlayer, int x, int z);

    [NativeTool("rimautotest/read_corpses", ReadOnly = true)]
    public static object ReadCorpses(string mapId, int? x = null, int? z = null, int? width = null, int? height = null)
    {
        var moment = new SnapshotMoment(Current.Game);
        var map = SceneIdentity.FindLoadedMap(mapId, out bool ambiguous)
            ?? throw new InvalidOperationException(ambiguous ? "Ambiguous mapId: " + mapId : "Map is not loaded: " + mapId);
        if (x.HasValue != z.HasValue || x.HasValue != width.HasValue || x.HasValue != height.HasValue)
            throw new ArgumentException("Corpse observation requires x, z, width and height together.");
        CellRect? area = null;
        if (x is int minX && z is int minZ && width is int w && height is int h)
        {
            if (minX < 0 || minZ < 0 || w < 1 || h < 1 || (long)minX + w > map.Size.x || (long)minZ + h > map.Size.z)
                throw new ArgumentOutOfRangeException(nameof(width), "Corpse observation rectangle is outside the map.");
            area = new CellRect(minX, minZ, w, h);
        }

        var player = Faction.OfPlayer ?? throw new InvalidOperationException("The game has no player faction.");
        var entries = new List<Row>();
        var corpseIds = new HashSet<string>(StringComparer.Ordinal);
        var pawnIds = new HashSet<string>(StringComparer.Ordinal);
        // 按运行时类型读取所有已落地尸体，涵盖模组派生类型和所有机型。
        foreach (var thing in SceneIdentity.LiveMapThings(map))
        {
            if (thing is not Corpse corpse || (area.HasValue && !area.Value.Contains(corpse.Position))) continue;
            if (entries.Count == MaxEntries)
                throw new InvalidOperationException($"Corpse observation exceeds {MaxEntries} rows; narrow the rectangle.");
            var pawn = corpse.InnerPawn;
            string corpseId = corpse.GetUniqueLoadID();
            string pawnId = pawn?.GetUniqueLoadID();
            string kind = pawn?.kindDef?.defName;
            if (corpse.Map != map || !corpse.Position.InBounds(map) || string.IsNullOrWhiteSpace(corpseId) ||
                string.IsNullOrWhiteSpace(pawnId) || string.IsNullOrWhiteSpace(kind) || corpseId == pawnId ||
                !corpseIds.Add(corpseId) || !pawnIds.Add(pawnId))
                throw new InvalidOperationException("Invalid or duplicate corpse observation identity: " + corpseId);
            entries.Add(new Row(corpseId, pawnId, kind, pawn.Dead, corpse.IsForbidden(player), corpse.Position.x, corpse.Position.z));
        }
        entries.Sort((first, last) => StringComparer.Ordinal.Compare(first.corpseId, last.corpseId));

        return new
        {
            success = true, readOnly = true, gameId = moment.VerifiedGameId(), gameTick = moment.Tick,
            mapId = map.GetUniqueLoadID(), rect = area.HasValue ? new { x, z, width, height } : null,
            complete = true, truncated = false, totalCount = entries.Count, entries
        };
    }
}
