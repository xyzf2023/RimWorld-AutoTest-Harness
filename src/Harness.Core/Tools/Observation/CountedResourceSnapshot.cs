using System;
using System.Reflection;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class CountedResourceSnapshot
{
    private const string CacheSource = "ResourceCounter.AllCountedAmounts";
    private static readonly FieldInfo CounterMap = typeof(ResourceCounter).GetField("map",
        BindingFlags.Instance | BindingFlags.NonPublic);

    [NativeTool("rimautotest/read_counted_resource", ReadOnly = true)]
    public static object ReadCountedResource(string mapId, string thingDef)
    {
        if (string.IsNullOrWhiteSpace(thingDef) || thingDef.Length > 256 || thingDef != thingDef.Trim())
            throw new ArgumentException("Expected an exact ThingDef name.", nameof(thingDef));
        if (Current.ProgramState != ProgramState.Playing || !PlayDataLoader.Loaded || LongEventHandler.AnyEventNowOrWaiting)
            throw new InvalidOperationException("A loaded game and runtime Def database are required.");
        var moment = new SnapshotMoment(Current.Game);
        var map = SceneIdentity.FindLoadedMap(mapId, out _);
        if (map == null || map.uniqueID < 0 || map.GetUniqueLoadID() != mapId)
            throw new ArgumentException("Expected the exact ID of one loaded map.", nameof(mapId));

        var lookup = LoadedDefSnapshot.Lookup<ThingDef>(thingDef);
        if (lookup.status == "missing") return Sample("unknownDef", "DefDatabase<ThingDef>");
        if (lookup.status != "found" || lookup.def is not ThingDef def)
            throw new InvalidOperationException("Ambiguous ThingDef registration: " + thingDef);
        if (!def.CountAsResource) return Sample("notCounted", "ThingDef.CountAsResource");

        var counter = map.resourceCounter;
        if (counter != null && !ReferenceEquals(CounterMap?.GetValue(counter), map))
            throw new InvalidOperationException("The resource counter's map identity could not be verified.");
        // 原版 GetCount 在缺键时会写入零。只查已有记录，保留未初始化与真实零值的区别。
        var cache = counter?.AllCountedAmounts;
        if (cache == null || !cache.TryGetValue(def, out int recordedCount))
            return Sample("cacheUnknown", CacheSource);
        if (recordedCount < 0) throw new InvalidOperationException("The recorded resource count is negative.");
        return Sample("recorded", CacheSource, recordedCount);

        object Sample(string state, string source, int? count = null) =>
            new { success = true, readOnly = true, gameId = moment.VerifiedGameId(), gameTick = moment.Tick,
                mapId, thingDef, source, state, count };
    }
}
