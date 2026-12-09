using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    /// <summary>
    /// 对当前游戏的地图实体和世界对象进行有界只读枚举。
    /// </summary>
    internal static class SceneSnapshot
    {
        private const int DefaultMaxEntries = 2048;
        private const int MaximumEntries = 4096;

        internal static object Capture(
            string scope,
            string category,
            string factionDefName,
            int? centerX,
            int? centerZ,
            int? radius,
            int maxEntries,
            string mapId,
            string entityId)
        {
            scope = Normalize(scope, "map");
            category = Normalize(category, "all");
            factionDefName = string.IsNullOrWhiteSpace(factionDefName) ? null : factionDefName.Trim();
            if (scope != "map" && scope != "world" && scope != "map_and_world")
                return Failure("InvalidScope", "scope must be map, world, or map_and_world.");
            if (category != "all" && category != "pawn" && category != "building" &&
                category != "item" && category != "thing" && category != "world_object")
            {
                return Failure(
                    "InvalidCategory",
                    "category must be all, pawn, building, item, thing, or world_object.");
            }
            if (radius.HasValue && radius.Value < 0)
                return Failure("InvalidRegion", "radius must be non-negative.");
            if (radius.HasValue && (!centerX.HasValue || !centerZ.HasValue))
                return Failure("InvalidRegion", "centerX and centerZ are required when radius is supplied.");

            maxEntries = maxEntries <= 0 ? DefaultMaxEntries : Math.Min(maxEntries, MaximumEntries);
            List<Dictionary<string, object>> entries = new List<Dictionary<string, object>>();
            if (Current.Game?.tickManager == null)
                return Failure("GameUnavailable", "There is no active Game clock.");
            var moment = new SnapshotMoment(Current.Game);
            Map currentMap = Find.CurrentMap;
            bool callerRequestedMap = !string.IsNullOrWhiteSpace(mapId);
            bool ambiguousMap = false;
            Map map = callerRequestedMap ? SceneIdentity.FindLoadedMap(mapId, out ambiguousMap) : currentMap;
            if (ambiguousMap)
                return Failure("AmbiguousMatch", "Multiple loaded maps match map ID '" + mapId + "'.");
            string mapIdResolved = map?.GetUniqueLoadID();
            if (scope == "map" && !callerRequestedMap &&
                (map == null || !ReferenceEquals(SceneIdentity.FindLoadedMap(mapIdResolved, out ambiguousMap), map)))
                return Failure("MapUnavailable", "The current map is not a uniquely loaded map in this Game.");
            if (callerRequestedMap && map == null)
            {
                return Failure(
                    "MapNotFound",
                    "The requested map '" + mapId + "' does not exist in the current Game.");
            }

            if ((scope == "map" || scope == "map_and_world") && map != null && category != "world_object")
            {
                var things = SceneIdentity.LiveMapThings(map)
                    .Where(thing => MatchesCategory(thing, category) &&
                        MatchesFaction(thing.Faction, factionDefName) &&
                        MatchesRegion(thing.Position, centerX, centerZ, radius))
                    .Select(thing => (Thing: thing, Id: thing.GetUniqueLoadID()))
                    .Where(item => entityId == null || string.Equals(entityId, item.Id, StringComparison.Ordinal))
                    .OrderBy(item => item.Id, StringComparer.Ordinal);
                foreach (var item in things)
                {
                    if (!ReferenceEquals(item.Thing.Map, map))
                        return Failure("MapMismatch", "A listed entity belongs to a different map.");
                    entries.Add(DescribeThing(item.Thing, item.Id, map, entityId != null));
                }
            }

            if ((scope == "world" || scope == "map_and_world") &&
                (category == "all" || category == "world_object"))
            {
                IEnumerable<WorldObject> objects = SceneIdentity.LiveWorldObjects().OrderBy(item => item.ID);
                foreach (WorldObject item in objects)
                {
                    if (!MatchesFaction(item.Faction, factionDefName) ||
                        (entityId != null && !string.Equals(entityId, item.GetUniqueLoadID(), StringComparison.Ordinal)))
                        continue;
                    entries.Add(DescribeWorldObject(item));
                }
            }

            HashSet<string> entityIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (Dictionary<string, object> entry in entries)
            {
                string identity = (string)entry["entityId"];
                if (string.IsNullOrWhiteSpace(identity))
                    return Failure("MissingEntityId", "A listed scene entity has no stable ID.");
                if (!entityIds.Add(identity))
                    return Failure("AmbiguousMatch", "Multiple scene entities share ID '" + identity + "'.");
            }

            int totalCount = entries.Count;
            bool truncated = totalCount > maxEntries;
            if (truncated) entries = entries.Take(maxEntries).ToList();
            Dictionary<string, int> countsByDef = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < entries.Count; i++)
            {
                string defName = entries[i].TryGetValue("defName", out object value)
                    ? value as string
                    : null;
                if (string.IsNullOrEmpty(defName)) continue;
                countsByDef[defName] = countsByDef.TryGetValue(defName, out int count)
                    ? count + 1
                    : 1;
            }

            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["success"] = true,
                ["readOnly"] = true,
                ["gameTick"] = moment.Tick,
                ["scope"] = scope,
                ["category"] = category,
                ["entityId"] = entityId,
                ["factionDefName"] = factionDefName,
                ["mapId"] = mapIdResolved,
                ["currentMapId"] = currentMap?.GetUniqueLoadID(),
                ["mapParentId"] = map?.Parent?.GetUniqueLoadID(),
                ["gameId"] = moment.VerifiedGameId(),
                ["centerX"] = centerX,
                ["centerZ"] = centerZ,
                ["radius"] = radius,
                ["totalCount"] = totalCount,
                ["returnedCount"] = entries.Count,
                ["truncated"] = truncated,
                ["countsByDef"] = countsByDef,
                ["entities"] = entries,
                ["firstEntity"] = entityId != null && totalCount == 1 ? entries[0] : null,
                ["verification"] = "Fresh bounded enumeration of live map listers and/or world objects; no product fields or callbacks were accessed."
            };
        }

        private static Dictionary<string, object> DescribeThing(Thing thing, string id, Map map, bool exact)
        {
            Dictionary<string, object> item = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["entityKind"] = thing is Pawn
                    ? "pawn"
                    : thing.def.category == ThingCategory.Building ? "building" : "thing",
                ["category"] = MapThingCategory(thing),
                ["entityId"] = id,
                ["defName"] = thing.def.defName,
                ["type"] = thing.GetType().FullName,
                ["label"] = thing.LabelCap.ToString(),
                ["mapId"] = thing.Map?.GetUniqueLoadID(),
                ["x"] = thing.Position.x,
                ["z"] = thing.Position.z,
                ["stackCount"] = thing.stackCount,
                ["factionDefName"] = thing.Faction?.def?.defName,
                ["factionName"] = thing.Faction?.Name,
                ["stuffDefName"] = thing.Stuff?.defName,
                ["spawned"] = thing.Spawned,
                ["destroyed"] = thing.Destroyed
            };
            if (exact)
            {
                // 某些版本由地图容器反向持有已入图实体，落地应同时验证正向成员与反向容器实例。
                ThingOwner mapOwner = map.GetDirectlyHeldThings();
                item["hasHoldingOwner"] = thing.holdingOwner != null;
                item["holdingOwnerId"] = SceneIdentity.OwnerId(thing.holdingOwner?.Owner);
                bool heldByMap = mapOwner != null && ReferenceEquals(mapOwner, thing.holdingOwner) &&
                    ReferenceEquals(mapOwner.Owner, map) && mapOwner.Contains(thing);
                item["heldByMap"] = heldByMap;
                item["independentOnMap"] = thing.Spawned && !thing.Destroyed && ReferenceEquals(thing.Map, map) &&
                    (thing is not Pawn mapPawn || map.mapPawns.AllPawnsSpawned.Contains(mapPawn)) &&
                    (heldByMap || (mapOwner == null && thing.holdingOwner == null));
            }
            CompQuality quality = thing.TryGetComp<CompQuality>();
            if (quality != null) item["quality"] = quality.Quality.ToString();
            Pawn pawn = thing as Pawn;
            if (pawn != null)
            {
                Lord lord = pawn.GetLord();
                item["dead"] = pawn.Dead;
                item["downed"] = pawn.Downed;
                item["pawnKindDefName"] = pawn.kindDef?.defName;
                item["currentJobDefName"] = pawn.CurJobDef?.defName;
                item["lordJobType"] = lord?.LordJob?.GetType().FullName;
                item["lordFactionDefName"] = lord?.faction?.def?.defName;
            }
            return item;
        }

        private static Dictionary<string, object> DescribeWorldObject(WorldObject item)
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["entityKind"] = "world_object",
                ["entityId"] = item.GetUniqueLoadID(),
                ["mapId"] = (item as MapParent)?.Map?.GetUniqueLoadID(),
                ["defName"] = item.def?.defName,
                ["type"] = item.GetType().FullName,
                ["label"] = item.LabelCap,
                ["tile"] = item.Tile.ToString(),
                ["factionDefName"] = item.Faction?.def?.defName,
                ["factionName"] = item.Faction?.Name,
                ["destroyed"] = item.Destroyed
            };
        }

        private static bool MatchesCategory(Thing thing, string category)
        {
            return category == "all" || category == "thing" || MapThingCategory(thing) == category;
        }

        private static string MapThingCategory(Thing thing)
        {
            if (thing is Pawn) return "pawn";
            if (thing.def.category == ThingCategory.Building) return "building";
            if (thing.def.category == ThingCategory.Item) return "item";
            return "thing";
        }

        private static bool MatchesFaction(Faction faction, string expected)
        {
            return string.IsNullOrWhiteSpace(expected) ||
                string.Equals(faction?.def?.defName, expected.Trim(), StringComparison.Ordinal);
        }

        private static bool MatchesRegion(
            IntVec3 position,
            int? centerX,
            int? centerZ,
            int? radius)
        {
            if (!radius.HasValue) return true;
            long dx = Math.Abs((long)position.x - centerX.Value);
            long dz = Math.Abs((long)position.z - centerZ.Value);
            return Math.Max(dx, dz) <= radius.Value;
        }

        private static string Normalize(string value, string fallback)
        {
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim().ToLowerInvariant();
        }

        private static object Failure(string code, string message)
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["success"] = false,
                ["readOnly"] = true,
                ["error"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["code"] = code,
                    ["message"] = message
                }
            };
        }
    }
}
