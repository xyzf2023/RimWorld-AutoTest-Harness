using System;
using System.Collections.Generic;
using System.Linq;
using RimWorldAutoTestHarness.Runtime.RuntimeAgent;
using Verse;

namespace RimWorldAutoTestHarness.Runtime.Environment
{
    internal enum HarnessMapContextState
    {
        Activating,
        Active,
        Restored,
        InvalidatedByGameDiscard,
        RestoreFailed
    }

    /// <summary>
    /// Single active map-context lease. Carries the full ownership provenance
    /// used to verify every later restore. SessionId is the internal ownership
    /// identity and must never be exposed raw in responses or evidence.
    /// </summary>
    internal sealed class HarnessMapContextLease
    {
        public string ContextLeaseId;
        public string EnvironmentId;
        public string ActivatedMapId;
        public string PreviousMapId;
        public string SessionId;
        public string GameEpochId;
        public string RunId;
        public string CaseId;
        public string AttemptId;
        public HarnessMapContextState State;
        public bool RestoreVerified;
        public DateTime ActivatedAtUtc;
        public DateTime RestoredAtUtc;
        public string FailureReason;

        public string Describe()
        {
            return "contextLeaseId=" + ContextLeaseId +
                   " environmentId=" + EnvironmentId +
                   " activatedMapId=" + ActivatedMapId +
                   " previousMapId=" + PreviousMapId +
                   " sessionHash=" + RuntimeAgentProcessHost.TokenHash(SessionId) +
                   " gameEpochId=" + GameEpochId +
                   " runId=" + RunId +
                   " caseId=" + CaseId +
                   " attemptId=" + AttemptId +
                   " state=" + State +
                   " restoreVerified=" + RestoreVerified;
        }
    }

    internal sealed class MapContextActivationResult
    {
        public bool Success;
        public string ErrorCode;
        public string Message;
        public HarnessMapContextLease Lease;
        public bool Tainted;
    }

    internal sealed class MapContextRestoreResult
    {
        public bool Success;
        public string ErrorCode;
        public string Message;
        public HarnessMapContextLease Lease;
        public bool Tainted;
        public bool RestoreVerified;
    }

    internal sealed class MapContextReconcileResult
    {
        public bool Safe;
        public int RestoredCount;
        public int InvalidatedCount;
        public int RemainingCount;
        public bool Tainted;
        public string FailureReason;
    }

    /// <summary>
    /// Thrown when a Harness-owned pocket map currently in use by an active map
    /// context lease is about to be destroyed through an unauthorized path.
    /// </summary>
    internal sealed class HarnessMapContextActiveException : Exception
    {
        public HarnessMapContextActiveException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// Process-internal, main-thread Map Context ownership service. Owns the
    /// current-map switch for Harness-owned pocket maps: activating a lease
    /// switches CurrentMap to the pocket map through the real vanilla
    /// <c>Current.Game.CurrentMap</c> setter, and restoring returns to the exact
    /// recorded previous map with independent verification. First version
    /// supports exactly one active lease and explicitly rejects nested
    /// activation. No stack semantics.
    ///
    /// The service never resolves a lease across Game epochs, never switches to
    /// an arbitrary map, and never reads or writes currentMapIndex directly.
    /// </summary>
    internal static class HarnessMapContextService
    {
        private static readonly object Sync = new object();
        private static readonly List<HarnessMapContextLease> Leases =
            new List<HarnessMapContextLease>();
        private const int MaxRetainedLeases = 32;

        public static IReadOnlyList<HarnessMapContextLease> LeaseSnapshot()
        {
            lock (Sync)
            {
                return Leases.ToArray();
            }
        }

        public static HarnessMapContextLease CurrentActiveLease()
        {
            lock (Sync)
            {
                return Leases.FirstOrDefault(l => l.State == HarnessMapContextState.Active);
            }
        }

        public static HarnessMapContextLease FindLease(string contextLeaseId)
        {
            if (string.IsNullOrWhiteSpace(contextLeaseId))
            {
                return null;
            }

            lock (Sync)
            {
                return Leases.FirstOrDefault(l =>
                    string.Equals(l.ContextLeaseId, contextLeaseId, StringComparison.Ordinal));
            }
        }

        public static bool HasActiveLeaseForEnvironment(string environmentId)
        {
            if (string.IsNullOrWhiteSpace(environmentId))
            {
                return false;
            }

            lock (Sync)
            {
                return Leases.Any(l =>
                    l.State == HarnessMapContextState.Active &&
                    string.Equals(l.EnvironmentId, environmentId, StringComparison.Ordinal));
            }
        }

        public static bool HasActiveLeaseForMap(string mapId)
        {
            if (string.IsNullOrWhiteSpace(mapId))
            {
                return false;
            }

            lock (Sync)
            {
                return Leases.Any(l =>
                    l.State == HarnessMapContextState.Active &&
                    string.Equals(l.ActivatedMapId, mapId, StringComparison.Ordinal));
            }
        }

        /// <summary>
        /// Activates the map context of a Harness-owned pocket map. Main thread
        /// only. Fails closed before any mutation on: tainted runtime, existing
        /// active lease, missing/invalid previous map, non-Harness / wrong-epoch
        /// / wrong-identity target, or a target that is already the CurrentMap.
        /// The environment's run/case/attempt provenance is taken from the
        /// registered pocket map record, never from re-submitted caller metadata
        /// (conflicting metadata fails closed).
        /// </summary>
        public static MapContextActivationResult Activate(
            string sessionId,
            string environmentId,
            string expectedMapId,
            string runId,
            string caseId,
            string attemptId)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                return new MapContextActivationResult
                {
                    Success = false,
                    ErrorCode = "MapContextInvalidSession",
                    Message = "A valid session identity is required to activate a map context."
                };
            }

            if (Current.Game == null)
            {
                return new MapContextActivationResult
                {
                    Success = false,
                    ErrorCode = "MapContextNoGame",
                    Message = "Current.Game is null; no map context can be activated."
                };
            }

            if (HarnessGameEpochService.IsTainted)
            {
                return new MapContextActivationResult
                {
                    Success = false,
                    ErrorCode = "RuntimeTainted",
                    Message = "Runtime is tainted; map context activation is a mutation and fails closed."
                };
            }

            lock (Sync)
            {
                HarnessMapContextLease existing =
                    Leases.FirstOrDefault(l => l.State == HarnessMapContextState.Active);
                if (existing != null)
                {
                    return new MapContextActivationResult
                    {
                        Success = false,
                        ErrorCode = "MapContextAlreadyActive",
                        Message = "A map context lease is already active; nested activation is rejected: " +
                                  existing.Describe()
                    };
                }
            }

            Map previous = Current.Game.CurrentMap;
            if (previous == null)
            {
                return new MapContextActivationResult
                {
                    Success = false,
                    ErrorCode = "MapContextNoPreviousMap",
                    Message = "Current.Game.CurrentMap is null; a map context needs a real previous map to restore to."
                };
            }

            if (!Find.Maps.Contains(previous))
            {
                return new MapContextActivationResult
                {
                    Success = false,
                    ErrorCode = "MapContextNoPreviousMap",
                    Message = "Current.Game.CurrentMap does not belong to the current Game; refusing to activate."
                };
            }

            HarnessOwnedPocketMap record;
            Map target;
            try
            {
                record = HarnessPocketMapService.Resolve(environmentId);
                target = HarnessPocketMapService.ResolveMapOrFail(environmentId, expectedMapId);
            }
            catch (Exception ex)
            {
                return new MapContextActivationResult
                {
                    Success = false,
                    ErrorCode = "MapContextInvalidEnvironment",
                    Message = "Target environment/map could not be resolved as a Harness-owned active map: " + ex.Message
                };
            }

            if (record == null)
            {
                return new MapContextActivationResult
                {
                    Success = false,
                    ErrorCode = "MapContextInvalidEnvironment",
                    Message = "No registered Harness environment '" + environmentId + "'."
                };
            }

            if (!string.IsNullOrWhiteSpace(record.SessionId) &&
                !string.Equals(record.SessionId, sessionId, StringComparison.Ordinal))
            {
                return new MapContextActivationResult
                {
                    Success = false,
                    ErrorCode = "MapContextOwnershipMismatch",
                    Message = "Environment '" + environmentId + "' belongs to another session; refusing to activate."
                };
            }

            // Provenance comes from the registered environment record.
            if ((!string.IsNullOrWhiteSpace(runId) && !string.Equals(runId, record.RunId, StringComparison.Ordinal)) ||
                (!string.IsNullOrWhiteSpace(caseId) && !string.Equals(caseId, record.CaseId, StringComparison.Ordinal)) ||
                (!string.IsNullOrWhiteSpace(attemptId) && !string.Equals(attemptId, record.AttemptId, StringComparison.Ordinal)))
            {
                return new MapContextActivationResult
                {
                    Success = false,
                    ErrorCode = "MapContextConflictingMetadata",
                    Message = "Re-submitted run/case/attempt metadata conflicts with the environment record; fail closed on provenance."
                };
            }

            if (ReferenceEquals(target, previous))
            {
                return new MapContextActivationResult
                {
                    Success = false,
                    ErrorCode = "MapContextAlreadyTarget",
                    Message = "Target map is already the CurrentMap; no meaningful lease would be established."
                };
            }

            // Record the lease BEFORE any mutation (Activating).
            HarnessMapContextLease lease = new HarnessMapContextLease
            {
                ContextLeaseId = Guid.NewGuid().ToString("N"),
                EnvironmentId = record.EnvironmentId,
                ActivatedMapId = record.MapId,
                PreviousMapId = "Map_" + previous.uniqueID,
                SessionId = sessionId,
                GameEpochId = record.GameEpochId,
                RunId = record.RunId,
                CaseId = record.CaseId,
                AttemptId = record.AttemptId,
                State = HarnessMapContextState.Activating,
                RestoreVerified = false,
                ActivatedAtUtc = DateTime.UtcNow
            };
            lock (Sync)
            {
                Leases.Add(lease);
                PruneLocked();
            }

            Log.Message(
                "[RimWorldAutoTestHarness] Map context activating: " + lease.Describe() +
                " targetExists=" + (target != null));

            try
            {
                Current.Game.CurrentMap = target;
            }
            catch (Exception ex)
            {
                return HandleActivationMutationFailure(lease, previous, "exception", ex.Message);
            }

            Map after = Current.Game.CurrentMap;
            bool epochOk = string.Equals(
                HarnessPocketMapService.CurrentGameEpochId(), lease.GameEpochId, StringComparison.Ordinal);
            bool exact = after != null &&
                ReferenceEquals(after, target) &&
                string.Equals("Map_" + after.uniqueID, lease.ActivatedMapId, StringComparison.Ordinal) &&
                epochOk;

            if (!exact)
            {
                return HandleActivationMutationFailure(
                    lease,
                    previous,
                    "verification",
                    "post-set CurrentMap verification failed (exact reference/mapId/epoch expected).");
            }

            lease.State = HarnessMapContextState.Active;
            Log.Message(
                "[RimWorldAutoTestHarness] Map context activated: " + lease.Describe());

            return new MapContextActivationResult { Success = true, Lease = lease };
        }

        /// <summary>
        /// Restores a map context lease. Re-verifies lease ownership through the
        /// stored provenance (session, environment, map, epoch). Deterministic
        /// fail-closed outcomes: unknown lease, ownership mismatch, conflicting
        /// re-submitted metadata, double restore, old-epoch invalidated lease.
        /// Any recovery-invariant break (unknown CurrentMap, activated map no
        /// longer a current Harness environment, missing previous map, restore
        /// mutation/verification failure) taints the runtime and fails closed.
        /// </summary>
        public static MapContextRestoreResult Restore(
            string sessionId,
            string contextLeaseId,
            string expectedEnvironmentId,
            string expectedMapId,
            bool injectRestoreFailure)
        {
            HarnessMapContextLease lease = FindLease(contextLeaseId);
            if (lease == null)
            {
                return new MapContextRestoreResult
                {
                    Success = false,
                    ErrorCode = "MapContextUnknownLease",
                    Message = "No map context lease '" + contextLeaseId + "'. Nothing to restore."
                };
            }

            if (!string.Equals(lease.SessionId, sessionId, StringComparison.Ordinal))
            {
                return new MapContextRestoreResult
                {
                    Success = false,
                    ErrorCode = "MapContextOwnershipMismatch",
                    Message = "Lease '" + contextLeaseId + "' belongs to another session; refusing to restore."
                };
            }

            if (!string.IsNullOrWhiteSpace(expectedEnvironmentId) &&
                !string.Equals(expectedEnvironmentId, lease.EnvironmentId, StringComparison.Ordinal))
            {
                return new MapContextRestoreResult
                {
                    Success = false,
                    ErrorCode = "MapContextConflictingMetadata",
                    Message = "Re-submitted environmentId conflicts with the lease provenance."
                };
            }

            if (!string.IsNullOrWhiteSpace(expectedMapId) &&
                !string.Equals(expectedMapId, lease.ActivatedMapId, StringComparison.Ordinal))
            {
                return new MapContextRestoreResult
                {
                    Success = false,
                    ErrorCode = "MapContextConflictingMetadata",
                    Message = "Re-submitted mapId conflicts with the lease provenance."
                };
            }

            return RestoreCore(lease, injectRestoreFailure);
        }

        private static MapContextRestoreResult RestoreCore(
            HarnessMapContextLease lease,
            bool injectRestoreFailure)
        {
            if (Current.Game == null)
            {
                return Fail(lease, "MapContextNoGame",
                    "Current.Game is null; the map context cannot be restored.");
            }

            if (lease.State == HarnessMapContextState.Restored)
            {
                return new MapContextRestoreResult
                {
                    Success = false,
                    ErrorCode = "MapContextAlreadyRestored",
                    Message = "Lease '" + lease.ContextLeaseId + "' is already restored; double restore rejected. " +
                              "No mutation performed.",
                    Lease = lease,
                    RestoreVerified = lease.RestoreVerified
                };
            }

            if (lease.State == HarnessMapContextState.InvalidatedByGameDiscard)
            {
                return new MapContextRestoreResult
                {
                    Success = false,
                    ErrorCode = "MapContextOldEpochInvalidated",
                    Message = "Lease '" + lease.ContextLeaseId + "' was invalidated by a Game epoch replacement; " +
                              "it must never resolve across epochs. No mutation performed.",
                    Lease = lease,
                    RestoreVerified = lease.RestoreVerified
                };
            }

            if (lease.State == HarnessMapContextState.RestoreFailed)
            {
                return new MapContextRestoreResult
                {
                    Success = false,
                    ErrorCode = "MapContextRestoreFailed",
                    Message = "Lease '" + lease.ContextLeaseId + "' already failed to restore; it is terminal. " +
                              "The runtime requires a fresh process.",
                    Lease = lease,
                    RestoreVerified = false,
                    Tainted = HarnessGameEpochService.IsTainted
                };
            }

            if (lease.State != HarnessMapContextState.Active)
            {
                return new MapContextRestoreResult
                {
                    Success = false,
                    ErrorCode = "MapContextNotActive",
                    Message = "Lease '" + lease.ContextLeaseId + "' is not Active (state=" + lease.State + ").",
                    Lease = lease,
                    RestoreVerified = lease.RestoreVerified
                };
            }

            // Old-epoch leases must never resolve into the current Game.
            string currentEpoch = HarnessPocketMapService.CurrentGameEpochId();
            if (!string.Equals(lease.GameEpochId, currentEpoch, StringComparison.Ordinal))
            {
                lease.State = HarnessMapContextState.InvalidatedByGameDiscard;
                lease.FailureReason = "Lease belongs to Game epoch '" + lease.GameEpochId +
                    "' which is not the current epoch '" + currentEpoch + "'; invalidated without cross-epoch restore.";
                Log.Warning(
                    "[RimWorldAutoTestHarness] Map context lease invalidated by old Game epoch: " + lease.Describe());
                return new MapContextRestoreResult
                {
                    Success = false,
                    ErrorCode = "MapContextOldEpochInvalidated",
                    Message = "Lease '" + lease.ContextLeaseId + "' belongs to an old Game epoch and is invalidated; " +
                              "it must never resolve into the current Game. No mutation performed.",
                    Lease = lease,
                    RestoreVerified = false
                };
            }

            // The activated pocket map must still be the corresponding current
            // Harness environment.
            HarnessOwnedPocketMap record = HarnessPocketMapService.Resolve(lease.EnvironmentId);
            if (record == null ||
                record.State != HarnessPocketMapState.Active ||
                !HarnessPocketMapService.BelongsToCurrentEpoch(record) ||
                !string.Equals(record.MapId, lease.ActivatedMapId, StringComparison.Ordinal))
            {
                return Fail(lease, "MapContextActivatedMapGone",
                    "The activated pocket map is no longer a current Harness environment (record=" +
                    (record == null ? "null" : record.Describe()) + "). Recovery cannot be proven; tainting.");
            }

            Map current = Current.Game.CurrentMap;
            bool isActivated = IsSameMapId(current, lease.ActivatedMapId);
            bool isPrevious = IsSameMapId(current, lease.PreviousMapId);
            if (!isActivated && !isPrevious)
            {
                return Fail(lease, "MapContextInvariantBroken",
                    "CurrentMap is neither the activated map nor the recorded previous map; refusing to overwrite an " +
                    "unknown CurrentMap. Recovery invariant broken; tainting.");
            }

            Map previous = FindMapById(lease.PreviousMapId);
            if (previous == null)
            {
                return Fail(lease, "MapContextRestoreFailed",
                    "Previous map '" + lease.PreviousMapId + "' could not be resolved in the current Game; " +
                    "exact restore is impossible. Tainting.");
            }

            if (injectRestoreFailure)
            {
                // Harness-owned deterministic DEV failure injection: simulates an
                // active lease whose exact restore cannot be completed / proven.
                // Default off; never read from any target mod; only affects the
                // Harness map context recovery test.
                lease.State = HarnessMapContextState.RestoreFailed;
                lease.RestoreVerified = false;
                lease.FailureReason = "Injected map context restore failure (test-only): exact restore not performed.";
                HarnessGameEpochService.MarkTainted(
                    "Injected map context restore failure for lease " + lease.Describe() +
                    "; the exact previous map restore could not be proven. RequiresFreshProcess=true.");
                Log.Error(
                    "[RimWorldAutoTestHarness] Injected map context restore failure: " + lease.Describe());
                return new MapContextRestoreResult
                {
                    Success = false,
                    ErrorCode = "InjectedMapContextRestoreFailure",
                    Message = "Injected map context restore failure: lease " + lease.ContextLeaseId +
                              " is RestoreFailed, RestoreVerified=false, runtime tainted. RequiresFreshProcess.",
                    Lease = lease,
                    RestoreVerified = false,
                    Tainted = true
                };
            }

            try
            {
                Current.Game.CurrentMap = previous;
            }
            catch (Exception ex)
            {
                return Fail(lease, "MapContextRestoreFailed",
                    "CurrentMap restore threw: " + ex.Message + "; exact restore could not be proven. Tainting.");
            }

            Map after = Current.Game.CurrentMap;
            bool epochOk = string.Equals(
                HarnessPocketMapService.CurrentGameEpochId(), lease.GameEpochId, StringComparison.Ordinal);
            bool exact = after != null &&
                ReferenceEquals(after, previous) &&
                string.Equals("Map_" + after.uniqueID, lease.PreviousMapId, StringComparison.Ordinal) &&
                epochOk;

            if (!exact)
            {
                return Fail(lease, "MapContextRestoreFailed",
                    "Post-restore CurrentMap verification failed; exact previous map could not be proven restored. Tainting.");
            }

            lease.State = HarnessMapContextState.Restored;
            lease.RestoreVerified = true;
            lease.RestoredAtUtc = DateTime.UtcNow;
            lease.FailureReason = null;
            Log.Message(
                "[RimWorldAutoTestHarness] Map context restored: " + lease.Describe());

            return new MapContextRestoreResult
            {
                Success = true,
                Lease = lease,
                RestoreVerified = true
            };
        }

        /// <summary>
        /// Recovery-path reconcile aligned with the B6 stale run/case/attempt
        /// semantics. Active leases not owned by the current run/case/attempt
        /// lease are stale: current-epoch stale leases are exact-restored when
        /// safe, old-epoch leases are invalidated without cross-epoch restore.
        /// Any lease that cannot be proven safely recovered taints the runtime
        /// and makes the result unsafe: the caller must fail closed and must
        /// NOT continue destroying pocket maps that depend on such a context.
        /// </summary>
        public static MapContextReconcileResult ReconcileStale(
            string sessionId,
            string runId,
            string caseId,
            string attemptId)
        {
            MapContextReconcileResult result = new MapContextReconcileResult { Safe = true };
            string currentEpoch = HarnessPocketMapService.CurrentGameEpochId();

            foreach (HarnessMapContextLease lease in LeaseSnapshot())
            {
                if (lease.State != HarnessMapContextState.Active)
                {
                    continue;
                }

                bool currentEpochOwned = string.Equals(lease.GameEpochId, currentEpoch, StringComparison.Ordinal);
                bool sameSession = string.Equals(lease.SessionId, sessionId, StringComparison.Ordinal);
                bool sameRun = string.Equals(lease.RunId, runId, StringComparison.Ordinal);
                bool sameCase = string.Equals(lease.CaseId, caseId, StringComparison.Ordinal);
                bool sameAttempt = string.Equals(lease.AttemptId, attemptId, StringComparison.Ordinal);
                bool ownedByCurrentLease =
                    currentEpochOwned && sameSession && sameRun && sameCase && sameAttempt;

                if (ownedByCurrentLease)
                {
                    continue;
                }

                if (!currentEpochOwned)
                {
                    lease.State = HarnessMapContextState.InvalidatedByGameDiscard;
                    lease.FailureReason = "Stale lease belongs to an older Game epoch; invalidated without cross-epoch restore.";
                    result.InvalidatedCount++;
                    Log.Message(
                        "[RimWorldAutoTestHarness] Stale map context invalidated by Game epoch: " + lease.Describe());
                    continue;
                }

                // Current-epoch stale lease: attempt a safe exact restore. The
                // recovery authority may operate on a lease regardless of the
                // current caller's session, but every safety verification still
                // applies and any failure taints the runtime.
                MapContextRestoreResult restore = RestoreCore(lease, false);
                if (restore.Success)
                {
                    result.RestoredCount++;
                    Log.Message(
                        "[RimWorldAutoTestHarness] Stale map context exact-restored by reconcile: " + lease.Describe());
                }
                else
                {
                    result.RemainingCount++;
                    result.FailureReason = restore.Message;
                    if (restore.Tainted)
                    {
                        result.Safe = false;
                        result.Tainted = true;
                    }
                }
            }

            if (!result.Safe)
            {
                Log.Error(
                    "[RimWorldAutoTestHarness] Stale map context reconcile failed closed: " + result.FailureReason);
            }

            return result;
        }

        /// <summary>
        /// Fresh Game interaction hook. Called at the START of a Game epoch
        /// replacement, before the old Current.Game is dropped: every active
        /// (or activating) lease is invalidated and must never attempt a
        /// cross-epoch restore. The old previous map dies with the old Game.
        /// </summary>
        public static int MarkAllActiveInvalidatedByGameEpoch()
        {
            int marked = 0;
            lock (Sync)
            {
                foreach (HarnessMapContextLease lease in Leases)
                {
                    if (lease.State == HarnessMapContextState.Active ||
                        lease.State == HarnessMapContextState.Activating)
                    {
                        lease.State = HarnessMapContextState.InvalidatedByGameDiscard;
                        lease.FailureReason =
                            "Game epoch replaced; the old lease cannot restore across epochs.";
                        marked++;
                    }
                }
            }

            if (marked > 0)
            {
                Log.Message(
                    "[RimWorldAutoTestHarness] Game epoch replaced; marked " + marked +
                    " active map context lease(s) InvalidatedByGameDiscard.");
            }

            return marked;
        }

        private static MapContextActivationResult HandleActivationMutationFailure(
            HarnessMapContextLease lease,
            Map previous,
            string phase,
            string reason)
        {
            bool restoredExact = false;
            try
            {
                if (Current.Game != null)
                {
                    Current.Game.CurrentMap = previous;
                    Map after = Current.Game.CurrentMap;
                    restoredExact = after != null && ReferenceEquals(after, previous);
                }
            }
            catch (Exception ex)
            {
                Log.Error(
                    "[RimWorldAutoTestHarness] Map context activation failure cleanup error: " + ex.Message);
            }

            if (restoredExact)
            {
                lease.State = HarnessMapContextState.Restored;
                lease.RestoreVerified = true;
                lease.RestoredAtUtc = DateTime.UtcNow;
                lease.FailureReason = "activation " + phase + ": " + reason +
                    " (exact previous map restored; no taint).";
                Log.Warning(
                    "[RimWorldAutoTestHarness] Map context activation failed after mutation; exact previous map restored: " +
                    lease.Describe());
                return new MapContextActivationResult
                {
                    Success = false,
                    ErrorCode = "MapContextActivationFailed",
                    Message = "Map context activation failed after mutation (" + reason +
                              "); the exact previous map was independently verified as restored. No taint.",
                    Lease = lease,
                    Tainted = false
                };
            }

            lease.State = HarnessMapContextState.RestoreFailed;
            lease.RestoreVerified = false;
            lease.FailureReason = "activation " + phase + ": " + reason +
                "; exact previous map restore NOT verified.";
            HarnessGameEpochService.MarkTainted(
                "Map context activation failed and the exact previous map could not be proven restored: " +
                lease.Describe() + ". RequiresFreshProcess=true.");
            return new MapContextActivationResult
            {
                Success = false,
                ErrorCode = "MapContextRestoreFailed",
                Message = "Map context activation failed and the exact previous map could not be proven restored; " +
                          "runtime tainted. RequiresFreshProcess=true.",
                Lease = lease,
                Tainted = true
            };
        }

        private static MapContextRestoreResult Fail(
            HarnessMapContextLease lease,
            string code,
            string message)
        {
            lease.State = HarnessMapContextState.RestoreFailed;
            lease.RestoreVerified = false;
            lease.FailureReason = message;
            HarnessGameEpochService.MarkTainted("Map context restore failed closed: " + message +
                " lease=" + lease.Describe() + ". RequiresFreshProcess=true.");
            Log.Error(
                "[RimWorldAutoTestHarness] Map context restore failed closed: " + lease.Describe());
            return new MapContextRestoreResult
            {
                Success = false,
                ErrorCode = code,
                Message = message,
                Lease = lease,
                RestoreVerified = false,
                Tainted = true
            };
        }

        private static Map FindMapById(string mapId)
        {
            if (string.IsNullOrWhiteSpace(mapId) || Current.Game == null)
            {
                return null;
            }

            string suffix = MapIdSuffix(mapId);
            if (string.IsNullOrWhiteSpace(suffix))
            {
                return null;
            }

            return Find.Maps.FirstOrDefault(
                m => m != null && m.uniqueID.ToString() == suffix);
        }

        private static bool IsSameMapId(Map map, string mapId)
        {
            return map != null &&
                !string.IsNullOrWhiteSpace(mapId) &&
                string.Equals("Map_" + map.uniqueID, mapId, StringComparison.Ordinal);
        }

        private static string MapIdSuffix(string mapId)
        {
            if (string.IsNullOrEmpty(mapId))
            {
                return null;
            }

            int idx = mapId.LastIndexOf("Map_", StringComparison.Ordinal);
            return idx >= 0 ? mapId.Substring(idx + 4) : mapId;
        }

        private static void PruneLocked()
        {
            if (Leases.Count <= MaxRetainedLeases)
            {
                return;
            }

            int over = Leases.Count - MaxRetainedLeases;
            List<HarnessMapContextLease> terminal = Leases
                .Where(l => l.State == HarnessMapContextState.Restored ||
                            l.State == HarnessMapContextState.InvalidatedByGameDiscard ||
                            l.State == HarnessMapContextState.RestoreFailed)
                .OrderBy(l => l.ActivatedAtUtc)
                .Take(over)
                .ToList();
            foreach (HarnessMapContextLease lease in terminal)
            {
                Leases.Remove(lease);
            }
        }
    }
}