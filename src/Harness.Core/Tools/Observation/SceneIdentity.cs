using System;
using System.Collections.Generic;
using System.Globalization;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    internal static class SceneIdentity
    {
        internal static Map FindLoadedMap(string mapId, out bool ambiguous)
        {
            ambiguous = false;
            if (Current.Game == null || string.IsNullOrWhiteSpace(mapId))
                return null;

            const string prefix = "Map_";
            string suffix = mapId.Trim();
            if (suffix.StartsWith(prefix, StringComparison.Ordinal))
                suffix = suffix.Substring(prefix.Length);
            if (!int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out int uniqueId))
                return null;

            Map match = null;
            foreach (Map map in Current.Game.Maps)
            {
                if (map == null || map.Disposed || map.uniqueID != uniqueId) continue;
                if (match != null && !ReferenceEquals(match, map))
                {
                    ambiguous = true;
                    return null;
                }
                match = map;
            }
            return match;
        }

        internal static IEnumerable<WorldObject> LiveWorldObjects()
        {
            if (Current.Game == null || Find.World == null) yield break;

            // 口袋图的父对象由 World 单独持久化，普通世界对象在 WorldObjectsHolder 中。
            HashSet<WorldObject> seen = new HashSet<WorldObject>(ReferenceEqualityComparer.Instance);
            foreach (WorldObject item in Find.WorldObjects.AllWorldObjects)
            {
                if (item != null && !item.Destroyed && seen.Add(item)) yield return item;
            }
            foreach (WorldObject item in Find.World.pocketMaps)
            {
                if (item != null && !item.Destroyed && seen.Add(item)) yield return item;
            }
        }

        internal static IEnumerable<Thing> LiveMapThings(Map map)
        {
            foreach (Thing thing in map.listerThings.AllThings)
                if (thing != null && thing.Spawned && !thing.Destroyed) yield return thing;
        }

        internal static Pawn TrackerPawn(IThingHolder holder) => holder switch
        {
            Pawn_InventoryTracker inventory => inventory.pawn,
            Pawn_EquipmentTracker equipment => equipment.pawn,
            Pawn_CarryTracker carry => carry.pawn,
            Pawn_ApparelTracker apparel => apparel.pawn,
            _ => null
        };

        internal static string OwnerId(IThingHolder holder) => holder is ThingComp comp
            ? comp.parent?.GetUniqueLoadID()
            : (TrackerPawn(holder) as ILoadReferenceable ?? holder as ILoadReferenceable)?.GetUniqueLoadID();
    }
}
