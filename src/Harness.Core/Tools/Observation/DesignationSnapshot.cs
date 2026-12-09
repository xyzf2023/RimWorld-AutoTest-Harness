using System;
using System.Collections.Generic;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class DesignationSnapshot
{
    [NativeTool("rimautotest/read_designations", ReadOnly = true)]
    public static object ReadDesignations(string mapId, int x, int z, int width, int height,
        string defName = null, int limit = 128)
    {
        if (string.IsNullOrWhiteSpace(mapId)) throw new ArgumentException("mapId is required.");
        if (defName != null && string.IsNullOrWhiteSpace(defName)) throw new ArgumentException("defName must not be blank.");
        if (limit < 1 || limit > 1024) throw new ArgumentOutOfRangeException(nameof(limit), "limit must be 1..1024.");
        var moment = new SnapshotMoment(Current.Game);
        var map = SceneIdentity.FindLoadedMap(mapId, out bool ambiguous)
            ?? throw new InvalidOperationException(ambiguous ? "Ambiguous mapId: " + mapId : "Map is not loaded: " + mapId);
        var rect = MapTools.Area(x, z, width, height, map);
        var manager = map.designationManager ?? throw new InvalidOperationException("Map has no designation manager.");
        int totalCount = 0;
        var entries = new List<object>();
        foreach (var cell in rect)
        {
            // 原版按占地格返回 Thing 标记；按目标锚点归格，避免多格物体被重复计入。
            foreach (var designation in manager.AllDesignationsAt(cell))
            {
                string name = designation?.def?.defName;
                if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Designation has no Def.");
                if (defName != null && name != defName) continue;
                var target = designation.target;
                var thing = target.Thing;
                if (thing != null && (!thing.Spawned || thing.Map != map))
                    throw new InvalidOperationException("Designation targets a Thing outside its map.");
                if (target.Cell != cell)
                {
                    if (thing != null) continue;
                    throw new InvalidOperationException("Designation cell disagrees with the map index.");
                }
                ++totalCount;
                if (entries.Count == limit) continue;
                string thingId = thing?.GetUniqueLoadID();
                if (thing != null && string.IsNullOrWhiteSpace(thingId))
                    throw new InvalidOperationException("Designated Thing has no stable ID.");
                entries.Add(new { defName = name, targetKind = thing == null ? "cell" : "thing", cell.x, cell.z, thingId });
            }
        }
        return new { success = true, readOnly = true, mapId = map.GetUniqueLoadID(), rect = new { x, z, width, height },
            gameId = moment.VerifiedGameId(), gameTick = moment.Tick, defName, limit, totalCount, complete = entries.Count == totalCount,
            truncated = entries.Count != totalCount, entries };
    }
}
