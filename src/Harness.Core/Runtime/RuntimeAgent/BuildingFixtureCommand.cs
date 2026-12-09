using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using RimWorld;
using RimWorldAutoTestHarness.Runtime.Environment;
using Verse;
using Verse.AI;

namespace RimWorldAutoTestHarness.Runtime.RuntimeAgent
{
    /// <summary>
    /// Generic in-process building fixture placement. Given only generic RimWorld
    /// concepts (ThingDef/BuildingDef, a pawn id, a radius, faction, rotation and
    /// optional interaction-cell reachability), searches progressively outward
    /// from the pawn on the main thread, spawns a Harness-owned building, verifies
    /// its InteractionCell and pawn reachability, and cleans up rejected
    /// candidates. It knows nothing about any target mod.
    /// </summary>
    internal static class BuildingFixtureCommand
    {
        private static readonly object LedgerSync = new object();
        private static readonly List<string> OwnedThingIds = new List<string>();

        private static readonly int[] SearchRadii = { 4, 8, 12, 20, 32 };

        public static AgentResponse Ensure(AgentRequest request)
        {
            if (request.Args == null)
            {
                return Error(request, "MissingArgs", "fixture.ensure_building requires args.", "args");
            }

            if (string.IsNullOrWhiteSpace(request.Args.DefName))
            {
                return Error(request, "MissingDefName", "defName is required.", "args");
            }

            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(request.Args.DefName);
            if (def == null)
            {
                return Error(request, "UnknownDefName", "ThingDef '" + request.Args.DefName + "' was not found.", "resolve");
            }

            // Fail closed on unsafe residue: rejected spawned candidates must be
            // cleaned up immediately. Unidentified residue is not allowed.
            if (!request.Args.CleanupRejectedCandidates)
            {
                return Error(request, "UnsupportedUnsafeOption",
                    "cleanupRejectedCandidates=false is unsupported: rejected spawned candidates would remain unidentified on the map. Fail closed on residue.",
                    "args");
            }

            Map map;
            string ownershipScope;
            string environmentId = request.Args.EnvironmentId;
            if (!string.IsNullOrWhiteSpace(environmentId))
            {
                map = HarnessPocketMapService.ResolveMapOrFail(environmentId, request.Args.MapId);
                ownershipScope = "PocketMap";
            }
            else
            {
                map = Find.CurrentMap;
                if (map == null)
                {
                    return Error(request, "CurrentMapUnavailable", "Find.CurrentMap is null.", "resolve");
                }

                ownershipScope = "Game";
            }

            Pawn nearPawn = null;
            if (!string.IsNullOrWhiteSpace(request.Args.NearPawnId))
            {
                nearPawn = ResolvePawn(map, request.Args.NearPawnId);
                if (nearPawn == null)
                {
                    return Error(request, "PawnNotFound", "Pawn '" + request.Args.NearPawnId + "' was not found.", "resolve");
                }
            }

            Rot4 rotation = new Rot4(request.Args.Rotation);
            Faction faction = request.Args.UsePlayerFaction ? Faction.OfPlayer : null;
            PathEndMode endMode;
            Danger danger;
            AgentResponse enumError = ParsePathEndMode(request, request.Args.PathEndMode, PathEndMode.OnCell, out endMode);
            if (enumError != null)
            {
                return enumError;
            }

            enumError = ParseDanger(request, request.Args.Danger, Danger.Some, out danger);
            if (enumError != null)
            {
                return enumError;
            }
            bool requireReachable = request.Args.RequireReachableInteractionCell;
            bool reuseExisting = request.Args.ReuseExisting;
            bool cleanupRejected = request.Args.CleanupRejectedCandidates;
            int maxRadius = request.Args.MaxRadius > 0 ? request.Args.MaxRadius : 32;

            Stopwatch watch = Stopwatch.StartNew();

            // 1. Reuse an existing matching, reachable building near the pawn.
            if (reuseExisting)
            {
                Thing existing = FindExistingNear(map, def, nearPawn, maxRadius, endMode, danger, requireReachable, faction);
                if (existing != null)
                {
                    AgentResult result = Describe(existing, nearPawn, endMode, danger, requireReachable, true);
                    watch.Stop();
                    result.FixtureMs = watch.ElapsedMilliseconds;
                    result.SearchMs = watch.ElapsedMilliseconds;
                    return Ok(request, result);
                }
            }

            // 2. Progressive search outward from the pawn (or map center when no pawn).
            int attempts = 0;
            int rejected = 0;
            Thing lastCandidate = null;
            foreach (int radius in SearchRadii.Concat(new[] { maxRadius }))
            {
                List<IntVec3> cells = NearbyCells(map, nearPawn, radius);
                foreach (IntVec3 cell in cells)
                {
                    if (nearPawn != null)
                    {
                        int dx = cell.x - nearPawn.Position.x;
                        int dz = cell.z - nearPawn.Position.z;
                        if (dx * dx + dz * dz > maxRadius * maxRadius)
                        {
                            continue;
                        }
                    }

                    if (!CanPlace(map, def, cell, rotation))
                    {
                        continue;
                    }

                    attempts++;
                    Thing spawned;
                    try
                    {
                        // A madeFromStuff def needs a real stuff for
                        // ThingMaker.MakeThing, otherwise vanilla logs an Error
                        // ("madeFromStuff but stuff=null"). Use the canonical
                        // default stuff for the def so the fixture never emits
                        // spurious error logs.
                        ThingDef stuff = def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null;
                        spawned = GenSpawn.Spawn(ThingMaker.MakeThing(def, stuff), cell, map, rotation);
                        if (faction != null && spawned.Faction != faction)
                        {
                            spawned.SetFactionDirect(faction);
                        }
                    }
                    catch (Exception)
                    {
                        rejected++;
                        if (cleanupRejected)
                        {
                            // Nothing spawned; nothing to clean.
                        }

                        continue;
                    }

                    lastCandidate = spawned;
                    if (requireReachable && nearPawn != null && spawned is Building)
                    {
                        IntVec3 interactionCell = spawned.InteractionCell;
                        bool reachable = nearPawn.CanReach(interactionCell, endMode, danger);
                        if (!reachable)
                        {
                            rejected++;
                            if (cleanupRejected)
                            {
                                DestroyOwned(spawned);
                            }

                            continue;
                        }
                    }

                    RegisterOwned(spawned, environmentId);
                    AgentResult result = Describe(spawned, nearPawn, endMode, danger, requireReachable, false);
                    result.AttemptCount = attempts;
                    result.RejectedCount = rejected;
                    result.OwnershipScope = ownershipScope;
                    result.EnvironmentId = environmentId;
                    watch.Stop();
                    result.FixtureMs = watch.ElapsedMilliseconds;
                    result.SearchMs = watch.ElapsedMilliseconds;
                    return Ok(request, result);
                }
            }

            if (lastCandidate != null && !cleanupRejected)
            {
                // Last candidate exists but failed verification; keep it only if
                // cleanup was disabled, otherwise it was already destroyed.
            }

            return Error(request, "NoSuitableLocation",
                "No suitable placement found for '" + request.Args.DefName +
                "' within radius " + maxRadius + ".", "search");
        }

        public static AgentResponse Cleanup(AgentRequest request)
        {
            if (request.Args == null || string.IsNullOrWhiteSpace(request.Args.ThingId))
            {
                return Error(request, "MissingThingId", "thingId is required.", "args");
            }

            Thing thing = ResolveThing(request.Args.ThingId);
            if (thing == null)
            {
                return Error(request, "ThingNotFound", "Thing '" + request.Args.ThingId + "' was not found.", "resolve");
            }

            bool owned = false;
            lock (LedgerSync)
            {
                owned = OwnedThingIds.Remove(request.Args.ThingId);
            }

            if (!owned)
            {
                return Error(request, "NotHarnessOwned", "Thing is not Harness-owned.", "ownership");
            }

            DestroyOwned(thing);
            AgentResult result = new AgentResult
            {
                ThingId = request.Args.ThingId,
                DefName = thing.def != null ? thing.def.defName : null,
                Created = false,
                Reused = false
            };
            return Ok(request, result);
        }

        private static AgentResult Describe(Thing thing, Pawn nearPawn, PathEndMode endMode, Danger danger, bool requireReachable, bool reused)
        {
            AgentResult result = new AgentResult
            {
                Created = !reused,
                Reused = reused,
                ThingId = GetUniqueLoadId(thing),
                DefName = thing.def != null ? thing.def.defName : null,
                Position = new AgentCell { X = thing.Position.x, Z = thing.Position.z },
                PathEndMode = endMode.ToString(),
                Danger = danger.ToString(),
                MapId = "Map_" + thing.Map.uniqueID
            };

            if (nearPawn != null)
            {
                int dx = thing.Position.x - nearPawn.Position.x;
                int dz = thing.Position.z - nearPawn.Position.z;
                result.DistanceSquared = dx * dx + dz * dz;
            }

            if (thing is Building building)
            {
                result.InteractionCell = new AgentCell
                {
                    X = building.InteractionCell.x,
                    Z = building.InteractionCell.z
                };
                if (nearPawn != null && requireReachable)
                {
                    result.Reachable = nearPawn.CanReach(building.InteractionCell, endMode, danger);
                }
            }

            return result;
        }

        private static Thing FindExistingNear(Map map, ThingDef def, Pawn pawn, int maxRadius, PathEndMode endMode, Danger danger, bool requireReachable, Faction faction)
        {
            foreach (Thing thing in map.listerThings.ThingsOfDef(def))
            {
                if (thing is Building == false)
                {
                    continue;
                }

                if (faction != null && thing.Faction != faction)
                {
                    continue;
                }

                if (pawn != null)
                {
                    int dx = thing.Position.x - pawn.Position.x;
                    int dz = thing.Position.z - pawn.Position.z;
                    if (dx * dx + dz * dz > maxRadius * maxRadius)
                    {
                        continue;
                    }
                }

                if (requireReachable && pawn != null)
                {
                    Building building = (Building)thing;
                    if (!pawn.CanReach(building.InteractionCell, endMode, danger))
                    {
                        continue;
                    }
                }

                return thing;
            }

            return null;
        }

        private static List<IntVec3> NearbyCells(Map map, Pawn pawn, int radius)
        {
            IntVec3 center = pawn != null ? pawn.Position : map.Center;
            List<IntVec3> cells = new List<IntVec3>();
            for (int dx = -radius; dx <= radius; dx++)
            {
                for (int dz = -radius; dz <= radius; dz++)
                {
                    if (dx * dx + dz * dz > radius * radius)
                    {
                        continue;
                    }

                    IntVec3 cell = center + new IntVec3(dx, 0, dz);
                    if (cell.InBounds(map))
                    {
                        cells.Add(cell);
                    }
                }
            }

            cells.Sort(delegate(IntVec3 a, IntVec3 b)
            {
                int da = a.DistanceToSquared(center);
                int db = b.DistanceToSquared(center);
                return da.CompareTo(db);
            });
            return cells;
        }

        private static bool CanPlace(Map map, ThingDef def, IntVec3 cell, Rot4 rot)
        {
            CellRect rect = GenAdj.OccupiedRect(cell, rot, def.size);
            if (!rect.InBounds(map))
            {
                return false;
            }

            foreach (IntVec3 c in rect.Cells)
            {
                if (!c.Walkable(map))
                {
                    return false;
                }

                if (map.edificeGrid[c] != null)
                {
                    return false;
                }
            }

            return true;
        }

        private static Pawn ResolvePawn(Map map, string pawnId)
        {
            foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
            {
                if (pawn == null)
                {
                    continue;
                }

                if (string.Equals(GetUniqueLoadId(pawn), pawnId, StringComparison.Ordinal))
                {
                    return pawn;
                }
            }

            return null;
        }

        private static Thing ResolveThing(string thingId)
        {
            if (Find.CurrentMap == null)
            {
                return null;
            }

            foreach (Thing thing in Find.CurrentMap.listerThings.AllThings)
            {
                if (thing == null)
                {
                    continue;
                }

                if (string.Equals(GetUniqueLoadId(thing), thingId, StringComparison.Ordinal))
                {
                    return thing;
                }
            }

            return null;
        }

        private static string GetUniqueLoadId(Thing thing)
        {
            return thing.GetUniqueLoadID();
        }

        private static void RegisterOwned(Thing thing, string environmentId)
        {
            if (!string.IsNullOrWhiteSpace(environmentId))
            {
                // PocketMap-contained fixtures are covered by pocket map
                // containment: destruction of the pocket map is the final
                // cleanup authority. They deliberately do NOT enter the static
                // OwnedThingIds ledger, so a destroyed pocket map can never
                // leave stale owned-thing entries behind.
                return;
            }

            string id = GetUniqueLoadId(thing);
            lock (LedgerSync)
            {
                if (!OwnedThingIds.Contains(id))
                {
                    OwnedThingIds.Add(id);
                }
            }
        }

        private static void DestroyOwned(Thing thing)
        {
            string id = GetUniqueLoadId(thing);
            lock (LedgerSync)
            {
                OwnedThingIds.Remove(id);
            }

            if (thing.Spawned && !thing.Destroyed)
            {
                thing.Destroy(DestroyMode.Vanish);
            }
        }

        /// <summary>
        /// Fail-closed semantic enum parsing: empty/whitespace uses the
        /// documented default; a non-empty but invalid value is rejected
        /// instead of silently falling back.
        /// </summary>
        private static AgentResponse ParsePathEndMode(AgentRequest request, string value, PathEndMode fallback, out PathEndMode parsed)
        {
            parsed = fallback;
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            if (!Enum.TryParse<PathEndMode>(value, true, out parsed))
            {
                return Error(request, "InvalidPathEndMode",
                    "Unsupported pathEndMode '" + value + "'. Fail closed: valid values are " +
                    string.Join(", ", Enum.GetNames(typeof(PathEndMode))) + ".", "args");
            }

            return null;
        }

        private static AgentResponse ParseDanger(AgentRequest request, string value, Danger fallback, out Danger parsed)
        {
            parsed = fallback;
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            if (!Enum.TryParse<Danger>(value, true, out parsed))
            {
                return Error(request, "InvalidDanger",
                    "Unsupported danger '" + value + "'. Fail closed: valid values are " +
                    string.Join(", ", Enum.GetNames(typeof(Danger))) + ".", "args");
            }

            return null;
        }

        private static AgentResponse Ok(AgentRequest request, AgentResult result)
        {
            return new AgentResponse
            {
                ProtocolVersion = AgentProtocol.CurrentProtocolVersion,
                RequestId = request.RequestId,
                Success = true,
                Result = result
            };
        }

        private static AgentResponse Error(AgentRequest request, string code, string message, string stage)
        {
            return new AgentResponse
            {
                ProtocolVersion = AgentProtocol.CurrentProtocolVersion,
                RequestId = request.RequestId,
                Success = false,
                Error = new AgentError
                {
                    ErrorCode = code,
                    Message = message,
                    Stage = stage
                }
            };
        }
    }
}
