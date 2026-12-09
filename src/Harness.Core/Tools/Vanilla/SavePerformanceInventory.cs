using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimWorldAutoTestHarness.Tools;

internal static class SavePerformanceInventory
{
    private static readonly FieldInfo TickBuckets = AccessTools.Field(typeof(TickList), "thingLists");
    private static readonly FieldInfo Register = AccessTools.Field(typeof(TickList), "thingsToRegister");
    private static readonly FieldInfo Deregister = AccessTools.Field(typeof(TickList), "thingsToDeregister");

    internal static object Inspect()
    {
        var game = Current.Game;
        if (game?.CurrentMap == null || game.tickManager == null || LongEventHandler.AnyEventNowOrWaiting)
            throw new InvalidOperationException("A save with a ready map is required for the inventory.");
        return new
        {
            tick = game.tickManager.TicksGame, currentMapId = game.CurrentMap.uniqueID,
            maps = game.Maps.Select(map =>
            {
                var things = map.listerThings.AllThings;
                return new
                {
                    id = map.uniqueID, width = map.Size.x, height = map.Size.z, things = things.Count,
                    byCategory = things.GroupBy(thing => thing.def.category.ToString()).Select(group => new { category = group.Key, count = group.Count() })
                        .OrderByDescending(row => row.count).ThenBy(row => row.category, StringComparer.Ordinal).ToArray(),
                    topDefs = things.GroupBy(thing => thing.def.defName).Select(group => new { def = group.Key, count = group.Count() })
                        .OrderByDescending(row => row.count).ThenBy(row => row.def, StringComparer.Ordinal).Take(20).ToArray(),
                    components = ComponentTypes(map.components)
                };
            }).ToArray(),
            gameComponents = ComponentTypes(game.components),
            tickLists = new[] { "Normal", "Rare", "Long" }.Select(kind => CountTicks(game.tickManager, kind)).ToArray(),
            harmony = InspectHarmony()
        };
    }

    private static string[] ComponentTypes<T>(IEnumerable<T> components) => components
        .Select(component => component.GetType().AssemblyQualifiedName).Order(StringComparer.Ordinal).ToArray();

    private static object CountTicks(TickManager manager, string kind)
    {
        var list = AccessTools.Field(typeof(TickManager), "tickList" + kind)?.GetValue(manager) as TickList;
        return new
        {
            kind,
            registered = list != null && TickBuckets?.GetValue(list) is List<List<Thing>> buckets ? buckets.Sum(bucket => (long)bucket.Count) : (long?)null,
            pendingRegistration = list != null ? (Register?.GetValue(list) as List<Thing>)?.Count : null,
            pendingDeregistration = list != null ? (Deregister?.GetValue(list) as List<Thing>)?.Count : null
        };
    }

    private static object InspectHarmony()
    {
        var tracked = new List<(MethodBase Method, int Patches, int Transpilers, string[] Owners)>();
        var counts = new Dictionary<string, int[]>(StringComparer.Ordinal);
        foreach (var method in Harmony.GetAllPatchedMethods())
        {
            var patches = Harmony.GetPatchInfo(method);
            if (patches == null) continue;
            var kinds = new[] { patches.Prefixes, patches.Postfixes, patches.Transpilers, patches.Finalizers };
            int total = 0;
            var owners = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < kinds.Length; i++)
            {
                foreach (var patch in kinds[i])
                {
                    string owner = patch.owner ?? "<unknown>";
                    if (!counts.TryGetValue(owner, out var row)) counts[owner] = row = new int[4];
                    row[i]++;
                    total++;
                    owners.Add(owner);
                }
            }
            tracked.Add((method, total, patches.Transpilers.Count, owners.Order(StringComparer.Ordinal).ToArray()));
        }

        var byOwner = counts.Select(entry => new
        {
            owner = entry.Key, prefixes = entry.Value[0], postfixes = entry.Value[1], transpilers = entry.Value[2],
            finalizers = entry.Value[3], total = entry.Value.Sum()
        }).OrderByDescending(row => row.total).ThenBy(row => row.owner, StringComparer.Ordinal).ToArray();
        var vanilla = tracked.Where(entry => entry.Method.DeclaringType?.Assembly == typeof(TickManager).Assembly).ToArray();
        var patchedVanillaMethods = vanilla.OrderByDescending(entry => entry.Transpilers).ThenByDescending(entry => entry.Patches)
            .ThenBy(entry => entry.Method.DeclaringType?.FullName, StringComparer.Ordinal).ThenBy(entry => entry.Method.ToString(), StringComparer.Ordinal)
            .Take(80).Select(entry => new
            {
                id = SaveMethodProfiling.MethodId(entry.Method), type = entry.Method.DeclaringType?.FullName, method = entry.Method.ToString(),
                patches = entry.Patches, transpilers = entry.Transpilers, owners = entry.Owners
            }).ToArray();
        return new { patchedMethods = tracked.Count, vanillaPatchedMethods = vanilla.Length, byOwner, patchedVanillaMethods };
    }
}
