using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldAutoTestHarness.Runtime.RuntimeAgent;
using RimWorld.Planet;
using Verse;

namespace RimWorldAutoTestHarness.Runtime.Environment
{
    internal enum HarnessPocketMapState
    {
        Active,
        Disposing,
        Disposed,
        DisposedByGameDiscard,
        Stale
    }

    internal enum HarnessCleanupAuthority
    {
        PocketMapDestroy,
        GameEpochDiscard,
        StaleReconcile
    }

    internal sealed class HarnessOwnedPocketMap
    {
        public string EnvironmentId;
        public string MapId;
        public string SessionId;
        public string GameEpochId;
        public string RunId;
        public string CaseId;
        public string AttemptId;
        public HarnessPocketMapState State;
        public HarnessCleanupAuthority CleanupAuthority;
        public DateTime CreatedAtUtc;
        public IntVec3 MapSize;

        public string Describe()
        {
            return "environmentId=" + EnvironmentId +
                   " mapId=" + MapId +
                   " sessionHash=" + RuntimeAgentProcessHost.TokenHash(SessionId) +
                   " gameEpochId=" + GameEpochId +
                   " runId=" + RunId +
                   " caseId=" + CaseId +
                   " attemptId=" + AttemptId +
                   " state=" + State +
                   " cleanupAuthority=" + CleanupAuthority;
        }
    }

    /// <summary>
    /// Harness-owned disposable pocket map registry and lifecycle. All methods
    /// must be called on the RimWorld main thread. A pocket map created here is
    /// identified by the custom WorldObjectDef/MapGeneratorDef so that stale
    /// maps left by interrupted sessions can be discovered after a process
    /// restart. Destruction of a Harness pocket map is the final cleanup
    /// authority for everything contained in it.
    /// </summary>
    internal static class HarnessPocketMapService
    {
        public const string PocketMapWorldObjectDefName = "RimWorldAutoTestHarness_PocketMap";
        public const string PocketMapGeneratorDefName = "RimWorldAutoTestHarness_PocketMapGen";
        public const int DefaultMapSize = 60;

        private static readonly object Sync = new object();
        private static readonly List<HarnessOwnedPocketMap> Registry = new List<HarnessOwnedPocketMap>();

        public static IReadOnlyList<HarnessOwnedPocketMap> RegistrySnapshot()
        {
            lock (Sync)
            {
                return Registry.ToArray();
            }
        }

        /// <summary>
        /// Explicit mutation: reconciles stale/abandoned Harness pocket maps
        /// against the current session/run/case/attempt identity. Handles:
        /// - abandoned Active records (older lease, older epoch, other
        ///   session),
        /// - records explicitly marked Stale (cleanup not yet complete: retried
        ///   here, never skipped),
        /// - unregistered Harness pocket map parents (interrupted process).
        /// Stale is a "cleanup pending" state, not a terminal success state.
        /// Every current-epoch cleanup is authoritatively re-checked before a
        /// record may become terminal; anything still alive is reported through
        /// remainingRecords so the caller can fail closed instead of faking
        /// success.
        /// </summary>
        public static int ReconcileStale(
            string sessionId,
            string runId,
            string caseId,
            string attemptId,
            bool injectCleanupFailure,
            out List<HarnessOwnedPocketMap> discardedRecords,
            out List<HarnessOwnedPocketMap> remainingRecords)
        {
            discardedRecords = new List<HarnessOwnedPocketMap>();
            remainingRecords = new List<HarnessOwnedPocketMap>();
            int discarded = 0;

            // 1. Registry records that are not owned by the current lease
            //    (Active with an older lease) or that are explicitly Stale
            //    (cleanup pending). Both must be processed.
            HarnessOwnedPocketMap[] snapshot;
            lock (Sync)
            {
                snapshot = Registry.ToArray();
            }

            foreach (HarnessOwnedPocketMap record in snapshot)
            {
                bool currentEpoch = BelongsToCurrentEpoch(record);
                bool sameSession = string.Equals(record.SessionId, sessionId, StringComparison.Ordinal);
                bool sameRun = string.Equals(record.RunId, runId, StringComparison.Ordinal);
                bool sameCase = string.Equals(record.CaseId, caseId, StringComparison.Ordinal);
                bool sameAttempt = string.Equals(record.AttemptId, attemptId, StringComparison.Ordinal);
                bool ownedByCurrentLease = currentEpoch && sameSession && sameRun && sameCase && sameAttempt;

                if (record.State == HarnessPocketMapState.Active && ownedByCurrentLease)
                {
                    continue;
                }

                if (record.State == HarnessPocketMapState.Disposed ||
                    record.State == HarnessPocketMapState.DisposedByGameDiscard)
                {
                    continue;
                }

                // Cleanup pending (Active with stale lease, or explicit Stale).
                bool verifiedAbsent = true;
                if (currentEpoch)
                {
                    // Only a current-epoch record may touch the current Game,
                    // and only through its full identity (epoch + mapId).
                    Map map = Find.Maps.FirstOrDefault(
                        m => m.uniqueID.ToString() == RecordMapIdSuffix(record.MapId));
                    if (map != null)
                    {
                        if (HarnessMapContextService.HasActiveLeaseForEnvironment(record.EnvironmentId))
                        {
                            // The stale recovery authority must never bypass an
                            // active Map Context lease: destroying the current
                            // map would auto-select a replacement instead of the
                            // recorded previous map. Report as remaining and let
                            // the caller fail closed.
                            verifiedAbsent = false;
                            remainingRecords.Add(record);
                            Log.Error(
                                "[RimWorldAutoTestHarness] PocketMap stale cleanup blocked by active Map Context lease: " +
                                record.Describe());
                        }
                        else if (injectCleanupFailure)
                        {
                            verifiedAbsent = false;
                        }
                        else
                        {
                            PocketMapUtility.DestroyPocketMap(map);
                            Map leftover = Find.Maps.FirstOrDefault(
                                m => m.uniqueID.ToString() == RecordMapIdSuffix(record.MapId));
                            verifiedAbsent = leftover == null;
                        }
                    }
                }

                if (verifiedAbsent)
                {
                    record.State = record.State == HarnessPocketMapState.Active
                        ? HarnessPocketMapState.Disposed
                        : HarnessPocketMapState.Disposed;
                    record.CleanupAuthority = HarnessCleanupAuthority.StaleReconcile;
                    discardedRecords.Add(record);
                    discarded++;
                    Log.Message(
                        "[RimWorldAutoTestHarness] Discarded stale Harness environment (" +
                        "epoch=" + (currentEpoch ? "current" : "old") +
                        " session=" + (sameSession ? "same" : "other") +
                        " run=" + (sameRun ? "same" : "other") +
                        " case=" + (sameCase ? "same" : "other") +
                        " attempt=" + (sameAttempt ? "same" : "other") + "): " +
                        record.Describe());
                }
                else
                {
                    record.State = HarnessPocketMapState.Stale;
                    record.CleanupAuthority = HarnessCleanupAuthority.StaleReconcile;
                    remainingRecords.Add(record);
                    Log.Error(
                        "[RimWorldAutoTestHarness] Stale Harness environment could NOT be cleaned up " +
                        "(map still present): " + record.Describe());
                }
            }

            // 2. Harness pocket map parents still alive in the world that are
            //    not backed by a current Active record (unregistered, or
            //    registered but not Active — a Stale record must never shield
            //    a live parent from cleanup).
            List<PocketMapParent> parents = Find.World.pocketMaps;
            if (parents != null)
            {
                for (int i = parents.Count - 1; i >= 0; i--)
                {
                    PocketMapParent parent = parents[i];
                    if (parent == null || parent.Destroyed)
                    {
                        continue;
                    }

                    bool harnessOwned = parent.def != null &&
                        string.Equals(parent.def.defName, PocketMapWorldObjectDefName, StringComparison.Ordinal);
                    if (!harnessOwned)
                    {
                        continue;
                    }

                    HarnessOwnedPocketMap registered = FindRegisteredByParent(parent);
                    if (registered != null && registered.State == HarnessPocketMapState.Active)
                    {
                        continue;
                    }

                    Log.Message(
                        "[RimWorldAutoTestHarness] Discarding unregistered/non-active Harness pocket map parent: " +
                        parent.GetUniqueLoadID());
                    Map map = parent.Map;
                    if (map != null)
                    {
                        if (HarnessMapContextService.HasActiveLeaseForMap("Map_" + map.uniqueID))
                        {
                            // Defense-in-depth: an unregistered parent that is
                            // nevertheless the activated map of a live lease must
                            // never be destroyed by the stale authority.
                            remainingRecords.Add(null);
                            Log.Error(
                                "[RimWorldAutoTestHarness] PocketMap stale parent cleanup blocked by active Map Context lease: " +
                                map.GetUniqueLoadID());
                        }
                        else if (injectCleanupFailure)
                        {
                            remainingRecords.Add(null);
                        }
                        else
                        {
                            PocketMapUtility.DestroyPocketMap(map);
                            Map leftover = Find.Maps.FirstOrDefault(m => m.Parent == parent);
                            if (leftover != null)
                            {
                                remainingRecords.Add(null);
                            }
                        }
                    }
                    else if (!parent.Destroyed)
                    {
                        parent.Destroy();
                    }

                    discarded++;
                }
            }

            return discarded;
        }

        public static HarnessOwnedPocketMap CreatePocketMap(
            string sessionId,
            string gameEpochId,
            string runId,
            string caseId,
            string attemptId,
            IntVec3 mapSize)
        {
            if (mapSize.x < 20 || mapSize.z < 20 || mapSize.x > 300 || mapSize.z > 300)
            {
                throw new InvalidOperationException(
                    "Pocket map size must be within 20..300 per axis; requested " + mapSize.x + "x" + mapSize.z + ".");
            }

            World world = Find.World;
            if (world == null)
            {
                throw new InvalidOperationException("Find.World is null; cannot create a pocket map.");
            }

            Map sourceMap = Find.CurrentMap;
            if (sourceMap == null)
            {
                throw new InvalidOperationException("Find.CurrentMap is null; cannot create a pocket map.");
            }

            MapGeneratorDef generatorDef = DefDatabase<MapGeneratorDef>.GetNamedSilentFail(PocketMapGeneratorDefName);
            if (generatorDef == null)
            {
                throw new InvalidOperationException(
                    "Harness pocket map MapGeneratorDef was not loaded: " + PocketMapGeneratorDefName + ".");
            }

            WorldObjectDef worldObjectDef = DefDatabase<WorldObjectDef>.GetNamedSilentFail(PocketMapWorldObjectDefName);
            if (worldObjectDef == null)
            {
                throw new InvalidOperationException(
                    "Harness pocket map WorldObjectDef was not loaded: " + PocketMapWorldObjectDefName + ".");
            }

            // The pocket map parent must carry a valid planet tile: map
            // finalization (plant growth rates, temperatures) indexes world
            // tile data by this tile, and an invalid tile (-1) overflows.
            PocketMapParent parent = WorldObjectMaker.MakeWorldObject(worldObjectDef) as PocketMapParent;
            if (parent == null)
            {
                throw new InvalidOperationException("Could not create a PocketMapParent for the Harness pocket map.");
            }

            parent.sourceMap = sourceMap;
            parent.mapGenerator = generatorDef;
            parent.Tile = sourceMap.Tile;

            Map map;
            try
            {
                map = MapGenerator.GenerateMap(mapSize, parent, generatorDef, null, null, isPocketMap: true);
            }
            catch (Exception)
            {
                // Fail closed: never leave a partially generated registered map
                // or parent behind.
                try
                {
                    RemovePartiallyGeneratedMap(parent);
                }
                catch (Exception cleanupEx)
                {
                    Log.Warning("[RimWorldAutoTestHarness] Pocket map failure cleanup error: " + cleanupEx.Message);
                }

                try
                {
                    if (!parent.Destroyed)
                    {
                        parent.Destroy();
                    }
                }
                catch (Exception cleanupEx)
                {
                    Log.Warning("[RimWorldAutoTestHarness] Pocket map parent cleanup error: " + cleanupEx.Message);
                }

                throw;
            }

            Find.World.pocketMaps.Add(parent);

            // A freshly generated map starts fully unexplored (fogged). The
            // pocket map is a Harness test container: clear the fog so pawns
            // and things are interactable through real UI semantics
            // (FloatMenu providers skip fogged cells).
            try
            {
                map.fogGrid.ClearAllFog();
            }
            catch (Exception ex)
            {
                Log.Warning(
                    "[RimWorldAutoTestHarness] Pocket map fog clear failed: " + ex.Message);
            }

            // The pocket map is never made the current map, so its map drawer
            // is not initialized by the camera flow; without this, the per-frame
            // Game.UpdatePlay -> Map.MapUpdate -> GlowGrid path NullReferences.
            try
            {
                map.mapDrawer.RegenerateEverythingNow();
            }
            catch (Exception ex)
            {
                Log.Warning(
                    "[RimWorldAutoTestHarness] Pocket map drawer pre-initialization failed: " + ex.Message);
            }

            PocketMapParent generatedParent = map.Parent as PocketMapParent;
            if (generatedParent == null || !string.Equals(
                generatedParent.def != null ? generatedParent.def.defName : null,
                PocketMapWorldObjectDefName,
                StringComparison.Ordinal))
            {
                Log.Warning(
                    "[RimWorldAutoTestHarness] Generated pocket map parent def mismatch: " +
                    (generatedParent == null ? "null parent" : generatedParent.def == null ? "null def" : generatedParent.def.defName));
            }

            HarnessOwnedPocketMap record = new HarnessOwnedPocketMap
            {
                EnvironmentId = Guid.NewGuid().ToString("N"),
                MapId = "Map_" + map.uniqueID,
                SessionId = sessionId,
                GameEpochId = gameEpochId,
                RunId = runId,
                CaseId = caseId,
                AttemptId = attemptId,
                State = HarnessPocketMapState.Active,
                CleanupAuthority = HarnessCleanupAuthority.PocketMapDestroy,
                CreatedAtUtc = DateTime.UtcNow,
                MapSize = mapSize
            };

            lock (Sync)
            {
                Registry.Add(record);
            }

            Log.Message(
                "[RimWorldAutoTestHarness] Pocket map created: " + record.Describe() + " size=" +
                mapSize.x + "x" + mapSize.z + ".");
            return record;
        }

        public static HarnessOwnedPocketMap Resolve(string environmentId)
        {
            if (string.IsNullOrWhiteSpace(environmentId))
            {
                return null;
            }

            lock (Sync)
            {
                return Registry.FirstOrDefault(r =>
                    string.Equals(r.EnvironmentId, environmentId, StringComparison.Ordinal));
            }
        }

        /// <summary>
        /// Current Game epoch id (HarnessGameEpochState sentinel), or null when
        /// the sentinel component has not been initialized yet.
        /// </summary>
        public static string CurrentGameEpochId()
        {
            HarnessGameEpochState epoch = HarnessGameEpochState.CurrentEpoch();
            return epoch == null ? null : epoch.EpochId;
        }

        /// <summary>
        /// True when the record belongs to the current Game epoch. A record from
        /// an older epoch refers to a map that was discarded with that Game.
        /// </summary>
        public static bool BelongsToCurrentEpoch(HarnessOwnedPocketMap record)
        {
            if (record == null || string.IsNullOrWhiteSpace(record.GameEpochId))
            {
                // Records created before sentinel initialization: treat them as
                // belonging to the current Game (they were created in it).
                return true;
            }

            return string.Equals(record.GameEpochId, CurrentGameEpochId(), StringComparison.Ordinal);
        }

        /// <summary>
        /// Marks every Active pocket map as discarded by the Game epoch
        /// replacement. Called at the START of a fresh epoch, before the old
        /// Current.Game is dropped: the maps themselves vanish with the old
        /// Game, so records must never be resolved or reused afterwards.
        /// </summary>
        public static int MarkAllActiveDiscardedByGameEpoch()
        {
            int marked = 0;
            lock (Sync)
            {
                foreach (HarnessOwnedPocketMap record in Registry)
                {
                    if (record.State == HarnessPocketMapState.Active)
                    {
                        record.State = HarnessPocketMapState.DisposedByGameDiscard;
                        record.CleanupAuthority = HarnessCleanupAuthority.GameEpochDiscard;
                        marked++;
                    }
                }
            }

            if (marked > 0)
            {
                Log.Message(
                    "[RimWorldAutoTestHarness] Game epoch replaced; marked " + marked +
                    " pocket map environment(s) DisposedByGameDiscard.");
            }

            return marked;
        }

        public static Map ResolveMapOrFail(string environmentId, string expectedMapId)
        {
            HarnessOwnedPocketMap record = Resolve(environmentId);
            if (record == null)
            {
                throw new InvalidOperationException(
                    "Unknown Harness environment '" + environmentId + "'. Create it first.");
            }

            if (record.State != HarnessPocketMapState.Active)
            {
                throw new InvalidOperationException(
                    "Harness environment '" + environmentId + "' is not Active (state=" + record.State +
                    ", cleanupAuthority=" + record.CleanupAuthority + ").");
            }

            if (!BelongsToCurrentEpoch(record))
            {
                // HARD SAFETY: an old-epoch record must never look up a map in
                // the current Game by its (reused) MapId.
                throw new InvalidOperationException(
                    "Harness environment '" + environmentId + "' belongs to Game epoch '" +
                    record.GameEpochId + "' which is not the current epoch '" + CurrentGameEpochId() +
                    "'. Its map was discarded with the old Game; refuse to touch the current Game.");
            }

            Map map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == RecordMapIdSuffix(record.MapId));
            if (map == null)
            {
                throw new InvalidOperationException(
                    "Harness environment '" + environmentId + "' map '" + record.MapId +
                    "' is no longer loaded in the game.");
            }

            if (!string.IsNullOrWhiteSpace(expectedMapId) &&
                !string.Equals(record.MapId, expectedMapId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Requested mapId '" + expectedMapId + "' does not match environment '" +
                    environmentId + "' map '" + record.MapId + "'. Fail closed on identity mismatch.");
            }

            return map;
        }

        /// <summary>
        /// Destroys the pocket map of a Harness environment. HARD SAFETY: when
        /// the record belongs to an older Game epoch, its map was discarded
        /// with that Game — the current Game must never be searched by the old
        /// (reused) MapId. In that case the record is confirmed terminal
        /// (DisposedByGameDiscard) and no map operation happens.
        /// </summary>
        public static void DestroyPocketMap(
            string environmentId,
            bool injectCleanupFailure,
            out bool verifiedAbsent,
            out bool alreadyGoneByGameDiscard)
        {
            verifiedAbsent = false;
            alreadyGoneByGameDiscard = false;
            HarnessOwnedPocketMap record = Resolve(environmentId);
            if (record == null)
            {
                throw new InvalidOperationException(
                    "Unknown Harness environment '" + environmentId + "'. Nothing to destroy.");
            }

            if (record.State == HarnessPocketMapState.Disposed)
            {
                throw new InvalidOperationException(
                    "Harness environment '" + environmentId + "' is already disposed.");
            }

            // HARD SAFETY: a pocket map currently used by an active Map Context
            // lease must never be destroyed here. Vanilla DeinitAndRemoveMap
            // would auto-select a replacement CurrentMap instead of the recorded
            // previous map, breaking the lease invariant. The correct order is:
            // restore_map_context -> exact restore verified -> destroy_pocket_map.
            if (HarnessMapContextService.HasActiveLeaseForEnvironment(environmentId))
            {
                throw new HarnessMapContextActiveException(
                    "Harness environment '" + environmentId + "' has an active Map Context lease; " +
                    "call environment.restore_map_context before destroying its pocket map.");
            }

            if (!BelongsToCurrentEpoch(record) ||
                record.State == HarnessPocketMapState.DisposedByGameDiscard)
            {
                // The map was discarded with the old Game. Never look it up in
                // the current Game by its reused MapId.
                record.State = HarnessPocketMapState.DisposedByGameDiscard;
                record.CleanupAuthority = HarnessCleanupAuthority.GameEpochDiscard;
                verifiedAbsent = true;
                alreadyGoneByGameDiscard = true;
                Log.Message(
                    "[RimWorldAutoTestHarness] Environment " + record.Describe() +
                    " was discarded with its old Game epoch; no current-Game map touched.");
                return;
            }

            record.State = HarnessPocketMapState.Disposing;
            Map map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == RecordMapIdSuffix(record.MapId));
            if (map != null && !injectCleanupFailure)
            {
                PocketMapUtility.DestroyPocketMap(map);
            }

            Map leftover = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == RecordMapIdSuffix(record.MapId));
            verifiedAbsent = leftover == null && !injectCleanupFailure;
            record.State = verifiedAbsent ? HarnessPocketMapState.Disposed : HarnessPocketMapState.Stale;
            record.CleanupAuthority = verifiedAbsent
                ? HarnessCleanupAuthority.PocketMapDestroy
                : HarnessCleanupAuthority.StaleReconcile;

            if (!verifiedAbsent)
            {
                Log.Error(
                    "[RimWorldAutoTestHarness] Pocket map " + record.Describe() +
                    " still present after destruction" +
                    (injectCleanupFailure ? " (injected cleanup failure)" : "") +
                    "; marked Stale.");
            }
            else
            {
                Log.Message(
                    "[RimWorldAutoTestHarness] Pocket map destroyed: " + record.Describe());
            }
        }

        private static void RemovePartiallyGeneratedMap(PocketMapParent parent)
        {
            if (Current.Game == null)
            {
                return;
            }

            Map match = null;
            foreach (Map candidate in Current.Game.Maps)
            {
                if (candidate != null && candidate.Parent == parent)
                {
                    match = candidate;
                    break;
                }
            }

            if (match != null)
            {
                Current.Game.DeinitAndRemoveMap(match, false);
            }
        }

        private static HarnessOwnedPocketMap FindRegisteredByParent(PocketMapParent parent)
        {
            if (parent == null || parent.Map == null)
            {
                return null;
            }

            string currentEpochId = CurrentGameEpochId();
            string mapUniqueId = "Map_" + parent.Map.uniqueID;
            lock (Sync)
            {
                foreach (HarnessOwnedPocketMap record in Registry)
                {
                    // Identity requires BOTH the map id and the Game epoch:
                    // a reused MapId from an older epoch must never match a
                    // current parent.
                    if (!string.Equals(record.MapId, mapUniqueId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (BelongsToCurrentEpoch(record) ||
                        string.IsNullOrWhiteSpace(record.GameEpochId) ||
                        string.IsNullOrWhiteSpace(currentEpochId))
                    {
                        return record;
                    }

                    Log.Warning(
                        "[RimWorldAutoTestHarness] FindRegisteredByParent rejected epoch-crossed match: record " +
                        record.Describe() + " vs current epoch " + currentEpochId + ".");
                }
            }

            return null;
        }

        private static string RecordMapIdSuffix(string mapId)
        {
            if (string.IsNullOrEmpty(mapId))
            {
                return null;
            }

            int idx = mapId.LastIndexOf("Map_", StringComparison.Ordinal);
            return idx >= 0 ? mapId.Substring(idx + 4) : mapId;
        }
    }
}
