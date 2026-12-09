using System;
using System.Collections.Generic;
using System.Diagnostics;
using RimWorldAutoTestHarness.Runtime.RuntimeAgent;
using Verse;

namespace RimWorldAutoTestHarness.Runtime.Environment
{
    /// <summary>
    /// Agent command implementations for Harness-owned disposable test
    /// environments (pocket maps) and the fresh game epoch. All entry points
    /// run on the RimWorld main thread through the Runtime Agent dispatcher.
    /// </summary>
    internal static class HarnessPocketMapCommand
    {
        public static AgentResponse CreatePocketMap(AgentRequest request)
        {
            try
            {
                if (request.Args == null)
                {
                    return Error(request, "MissingArgs", "environment.create_pocket_map requires args.", "args");
                }

                int sizeX = request.Args.MapSizeX > 0 ? request.Args.MapSizeX : HarnessPocketMapService.DefaultMapSize;
                int sizeZ = request.Args.MapSizeZ > 0 ? request.Args.MapSizeZ : sizeX;
                string gameEpochId = null;
                HarnessGameEpochState epoch = HarnessGameEpochState.CurrentEpoch();
                if (epoch != null)
                {
                    gameEpochId = epoch.EpochId;
                }

                Stopwatch watch = Stopwatch.StartNew();
                HarnessOwnedPocketMap record =
                    HarnessPocketMapService.CreatePocketMap(
                        request.SessionId,
                        gameEpochId,
                        request.Args.RunId,
                        request.Args.CaseId,
                        request.Args.AttemptId,
                        new IntVec3(sizeX, 1, sizeZ));
                watch.Stop();

                AgentResult result = new AgentResult
                {
                    Created = true,
                    EnvironmentId = record.EnvironmentId,
                    MapId = record.MapId,
                    GameEpochId = record.GameEpochId,
                    RunId = record.RunId,
                    CaseId = record.CaseId,
                    AttemptId = record.AttemptId,
                    State = record.State.ToString(),
                    CleanupAuthority = record.CleanupAuthority.ToString(),
                    MapExists = true,
                    PocketMapCreateMs = watch.ElapsedMilliseconds
                };
                return Ok(request, result);
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] environment.create_pocket_map failed:\n" + ex);
                return Error(request, "PocketMapCreateFailed", ex.ToString(), "environment");
            }
        }

        public static AgentResponse DestroyPocketMap(AgentRequest request)
        {
            try
            {
                if (request.Args == null || string.IsNullOrWhiteSpace(request.Args.EnvironmentId))
                {
                    return Error(request, "MissingEnvironmentId", "environment.destroy_pocket_map requires environmentId.", "args");
                }

                Stopwatch watch = Stopwatch.StartNew();
                bool verifiedAbsent;
                bool alreadyGoneByGameDiscard;
                bool injectCleanupFailure = request.Args != null && request.Args.InjectCleanupFailure;
                HarnessPocketMapService.DestroyPocketMap(
                    request.Args.EnvironmentId,
                    injectCleanupFailure,
                    out verifiedAbsent,
                    out alreadyGoneByGameDiscard);
                watch.Stop();

                HarnessOwnedPocketMap record = HarnessPocketMapService.Resolve(request.Args.EnvironmentId);
                AgentResult result = new AgentResult
                {
                    Destroyed = true,
                    VerifiedAbsent = verifiedAbsent,
                    AlreadyGoneByGameDiscard = alreadyGoneByGameDiscard,
                    EnvironmentId = request.Args.EnvironmentId,
                    MapId = record == null ? null : record.MapId,
                    State = record == null ? null : record.State.ToString(),
                    CleanupAuthority = record == null ? null : record.CleanupAuthority.ToString(),
                    PocketMapDestroyMs = watch.ElapsedMilliseconds
                };
                return Ok(request, result);
            }
            catch (HarnessMapContextActiveException ex)
            {
                return Error(request, "MapContextActive",
                    "environment.destroy_pocket_map rejected: " + ex.Message +
                    " The correct order is restore_map_context -> exact restore verified -> destroy_pocket_map.",
                    "map-context");
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] environment.destroy_pocket_map failed:\n" + ex);
                return Error(request, "PocketMapDestroyFailed", ex.ToString(), "environment");
            }
        }

        /// <summary>
        /// PURE READ-ONLY observation. Never mutates game state: no stale
        /// discard happens here. Use environment.discard_stale for cleanup.
        /// </summary>
        public static AgentResponse Status(AgentRequest request)
        {
            try
            {
                List<PocketMapDescriptor> descriptors = new List<PocketMapDescriptor>();
                string currentEpochId = HarnessPocketMapService.CurrentGameEpochId();
                foreach (HarnessOwnedPocketMap record in HarnessPocketMapService.RegistrySnapshot())
                {
                    bool belongsToCurrentEpoch = HarnessPocketMapService.BelongsToCurrentEpoch(record);
                    descriptors.Add(new PocketMapDescriptor
                    {
                        EnvironmentId = record.EnvironmentId,
                        MapId = record.MapId,
                        SessionId = RuntimeAgentProcessHost.TokenHash(record.SessionId),
                        GameEpochId = record.GameEpochId,
                        CaseId = record.CaseId,
                        RunId = record.RunId,
                        AttemptId = record.AttemptId,
                        State = record.State.ToString(),
                        CleanupAuthority = record.CleanupAuthority.ToString(),
                        MapExists = belongsToCurrentEpoch &&
                            record.State == HarnessPocketMapState.Active &&
                            Find.Maps.Any(m => m.uniqueID.ToString() == MapSuffix(record.MapId)),
                        CreatedAt = record.CreatedAtUtc.ToString("o"),
                        MapSize = record.MapSize.x + "x" + record.MapSize.z
                    });
                }

                HarnessGameEpochState epoch = HarnessGameEpochState.CurrentEpoch();
                GameEpochDescriptor epochDescriptor = null;
                if (epoch != null)
                {
                    epochDescriptor = new GameEpochDescriptor
                    {
                        GameEpochId = epoch.EpochId,
                        CreatedAt = epoch.CreatedAtUtc.ToString("o"),
                        SessionId = RuntimeAgentProcessHost.TokenHash(request.SessionId),
                        State = "Active",
                        WorldId = Current.Game != null && Current.Game.World != null && Current.Game.World.info != null
                            ? Current.Game.World.info.name
                            : null,
                        CurrentMapId = Find.CurrentMap != null ? "Map_" + Find.CurrentMap.uniqueID : null,
                        SentinelValue = epoch.SentinelValue
                    };
                }

                AgentResult result = new AgentResult
                {
                    PocketMaps = descriptors.ToArray(),
                    CurrentEpoch = epochDescriptor,
                    RuntimeTainted = HarnessGameEpochService.IsTainted,
                    State = "ReadOnly"
                };
                return Ok(request, result);
            }
            catch (Exception ex)
            {
                return Error(request, "EnvironmentStatusFailed", ex.Message, "environment");
            }
        }

        /// <summary>
        /// Explicit mutation: discards stale/abandoned Harness environments for
        /// the current session/run/case/attempt lease. FAILS CLOSED whenever any
        /// environment that should be cleaned up still exists after the
        /// reconcile (VerifiedAbsent is only ever true when every candidate was
        /// authoritatively confirmed gone).
        /// </summary>
        public static AgentResponse DiscardStale(AgentRequest request)
        {
            try
            {
                string runId = request.Args == null ? null : request.Args.RunId;
                string caseId = request.Args == null ? null : request.Args.CaseId;
                string attemptId = request.Args == null ? null : request.Args.AttemptId;
                bool injectCleanupFailure = request.Args != null && request.Args.InjectCleanupFailure;

                // Stale Map Context recovery MUST run before PocketMap cleanup:
                // a pocket map currently used by a Map Context lease must never
                // be destroyed by a second recovery authority. When a stale
                // lease cannot be proven safely recovered the runtime is
                // tainted and cleanup fails closed.
                MapContextReconcileResult mapContextReconcile =
                    HarnessMapContextService.ReconcileStale(
                        request.SessionId,
                        runId,
                        caseId,
                        attemptId);
                if (!mapContextReconcile.Safe)
                {
                    return Error(request, "MapContextRecoveryFailed",
                        "A stale Map Context lease could not be proven safely recovered; " +
                        "fail closed BEFORE PocketMap cleanup. Runtime tainted: " +
                        mapContextReconcile.FailureReason,
                        "map-context");
                }

                List<HarnessOwnedPocketMap> discardedRecords;
                List<HarnessOwnedPocketMap> remainingRecords;
                int discarded = HarnessPocketMapService.ReconcileStale(
                    request.SessionId,
                    runId,
                    caseId,
                    attemptId,
                    injectCleanupFailure,
                    out discardedRecords,
                    out remainingRecords);

                List<PocketMapDescriptor> descriptors = new List<PocketMapDescriptor>();
                foreach (HarnessOwnedPocketMap record in discardedRecords)
                {
                    descriptors.Add(new PocketMapDescriptor
                    {
                        EnvironmentId = record.EnvironmentId,
                        MapId = record.MapId,
                        SessionId = RuntimeAgentProcessHost.TokenHash(record.SessionId),
                        GameEpochId = record.GameEpochId,
                        CaseId = record.CaseId,
                        RunId = record.RunId,
                        AttemptId = record.AttemptId,
                        State = record.State.ToString(),
                        CleanupAuthority = record.CleanupAuthority.ToString(),
                        MapExists = false,
                        CreatedAt = record.CreatedAtUtc.ToString("o"),
                        MapSize = record.MapSize.x + "x" + record.MapSize.z
                    });
                }

                List<PocketMapDescriptor> remainingDescriptors = new List<PocketMapDescriptor>();
                foreach (HarnessOwnedPocketMap record in remainingRecords)
                {
                    if (record == null)
                    {
                        continue;
                    }

                    remainingDescriptors.Add(new PocketMapDescriptor
                    {
                        EnvironmentId = record.EnvironmentId,
                        MapId = record.MapId,
                        SessionId = RuntimeAgentProcessHost.TokenHash(record.SessionId),
                        GameEpochId = record.GameEpochId,
                        CaseId = record.CaseId,
                        RunId = record.RunId,
                        AttemptId = record.AttemptId,
                        State = record.State.ToString(),
                        CleanupAuthority = record.CleanupAuthority.ToString(),
                        MapExists = true,
                        CreatedAt = record.CreatedAtUtc.ToString("o"),
                        MapSize = record.MapSize.x + "x" + record.MapSize.z
                    });
                }

                bool allVerifiedAbsent = remainingRecords.Count == 0;
                AgentResult result = new AgentResult
                {
                    DiscardedStaleCount = discarded,
                    VerifiedAbsent = allVerifiedAbsent,
                    State = allVerifiedAbsent ? "Reconciled" : "PartialFailure",
                    PocketMaps = descriptors.ToArray()
                };

                if (!allVerifiedAbsent)
                {
                    // Fail closed: never pretend cleanup succeeded when a
                    // candidate environment still exists.
                    return Error(request, "StaleCleanupFailed",
                        remainingRecords.Count + " stale environment(s) still exist after reconcile " +
                        "(cleanup failed or incomplete). VerifiedAbsent=false. Restart or retry cleanly.",
                        "environment");
                }

                return Ok(request, result);
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] environment.discard_stale failed:\n" + ex);
                return Error(request, "DiscardStaleFailed", ex.ToString(), "environment");
            }
        }

        private static string MapSuffix(string mapId)
        {
            if (string.IsNullOrEmpty(mapId))
            {
                return null;
            }

            int idx = mapId.LastIndexOf("Map_", StringComparison.Ordinal);
            return idx >= 0 ? mapId.Substring(idx + 4) : mapId;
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
                RequestId = request == null ? null : request.RequestId,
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

    internal static class HarnessGameEpochCommand
    {
        public static AgentResponse CreateFreshGameEpoch(AgentRequest request)
        {
            try
            {
                bool injectDestructiveFailure = request.Args != null && request.Args.InjectDestructiveFailure;
                HarnessGameEpochService.FreshEpochResult result =
                    HarnessGameEpochService.CreateFreshGameEpoch(injectDestructiveFailure);

                HarnessGameEpochState epoch = HarnessGameEpochState.CurrentEpoch();
                AgentResponse response = new AgentResponse
                {
                    ProtocolVersion = AgentProtocol.CurrentProtocolVersion,
                    RequestId = request.RequestId,
                    Success = true,
                    Result = new AgentResult
                    {
                        GameEpochId = result.NewEpochId,
                        WorldId = result.NewWorldId,
                        MapId = result.NewMapId,
                        State = "Active",
                        SentinelValue = epoch == null ? null : epoch.SentinelValue,
                        FreshGameCreateMs = result.TotalMs,
                        WorldGenerateMs = result.WorldGenerateMs,
                        GameReadyMs = result.GameReadyMs,
                        TotalIsolationMs = result.TotalMs,
                        PidUnchanged = result.PidUnchanged,
                        RuntimeTainted = HarnessGameEpochService.IsTainted
                    }
                };
                return response;
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] game.fresh_epoch failed:\n" + ex);
                return new AgentResponse
                {
                    ProtocolVersion = AgentProtocol.CurrentProtocolVersion,
                    RequestId = request == null ? null : request.RequestId,
                    Success = false,
                    Error = new AgentError
                    {
                        ErrorCode = "FreshGameEpochFailed",
                        Message = ex.ToString(),
                        Stage = "game"
                    }
                };
            }
        }
    }

    /// <summary>
    /// Agent command implementations for the Harness-owned Map Context lease
    /// (Harness pocket maps only). activation and restore are mutations and are
    /// gated by the central taint fail-closed rule; map_context_status is a
    /// pure read-only diagnostic that stays available while tainted.
    /// </summary>
    internal static class HarnessMapContextCommand
    {
        public static AgentResponse ActivateMapContext(AgentRequest request)
        {
            try
            {
                if (request.Args == null || string.IsNullOrWhiteSpace(request.Args.EnvironmentId))
                {
                    return Error(request, "MissingEnvironmentId",
                        "environment.activate_map_context requires environmentId.", "args");
                }

                if (string.IsNullOrWhiteSpace(request.Args.MapId))
                {
                    return Error(request, "MissingMapId",
                        "environment.activate_map_context requires mapId.", "args");
                }

                Stopwatch watch = Stopwatch.StartNew();
                MapContextActivationResult activation = HarnessMapContextService.Activate(
                    request.SessionId,
                    request.Args.EnvironmentId,
                    request.Args.MapId,
                    request.Args.RunId,
                    request.Args.CaseId,
                    request.Args.AttemptId);
                watch.Stop();

                if (!activation.Success)
                {
                    return Error(request, activation.ErrorCode, activation.Message, "map-context");
                }

                HarnessMapContextLease lease = activation.Lease;
                AgentResult result = new AgentResult
                {
                    Created = true,
                    State = lease.State.ToString(),
                    ContextLeaseId = lease.ContextLeaseId,
                    EnvironmentId = lease.EnvironmentId,
                    MapId = lease.ActivatedMapId,
                    PreviousMapId = lease.PreviousMapId,
                    GameEpochId = lease.GameEpochId,
                    RunId = lease.RunId,
                    CaseId = lease.CaseId,
                    AttemptId = lease.AttemptId,
                    RestoreVerified = lease.RestoreVerified,
                    MapContext = BuildDescriptor(lease),
                    RuntimeTainted = HarnessGameEpochService.IsTainted
                };
                return Ok(request, result);
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] environment.activate_map_context failed:\n" + ex);
                return Error(request, "MapContextActivateCommandFailed", ex.ToString(), "map-context");
            }
        }

        public static AgentResponse RestoreMapContext(AgentRequest request)
        {
            try
            {
                if (request.Args == null || string.IsNullOrWhiteSpace(request.Args.ContextLeaseId))
                {
                    return Error(request, "MissingContextLeaseId",
                        "environment.restore_map_context requires contextLeaseId.", "args");
                }

                bool injectRestoreFailure =
                    request.Args != null && request.Args.InjectMapContextRestoreFailure;

                Stopwatch watch = Stopwatch.StartNew();
                MapContextRestoreResult restore = HarnessMapContextService.Restore(
                    request.SessionId,
                    request.Args.ContextLeaseId,
                    request.Args.EnvironmentId,
                    request.Args.MapId,
                    injectRestoreFailure);
                watch.Stop();

                if (!restore.Success)
                {
                    return Error(request, restore.ErrorCode, restore.Message, "map-context");
                }

                HarnessMapContextLease lease = restore.Lease;
                AgentResult result = new AgentResult
                {
                    State = lease.State.ToString(),
                    ContextLeaseId = lease.ContextLeaseId,
                    EnvironmentId = lease.EnvironmentId,
                    MapId = lease.ActivatedMapId,
                    PreviousMapId = lease.PreviousMapId,
                    GameEpochId = lease.GameEpochId,
                    RestoreVerified = lease.RestoreVerified,
                    MapContext = BuildDescriptor(lease),
                    RuntimeTainted = HarnessGameEpochService.IsTainted
                };
                return Ok(request, result);
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] environment.restore_map_context failed:\n" + ex);
                return Error(request, "MapContextRestoreCommandFailed", ex.ToString(), "map-context");
            }
        }

        /// <summary>
        /// PURE READ-ONLY diagnostic. Never restores, reconciles or destroys.
        /// Bounded response: the current active context descriptor (or null) and
        /// optionally one queried lease's terminal descriptor. Always available,
        /// including after the runtime has been tainted.
        /// </summary>
        public static AgentResponse MapContextStatus(AgentRequest request)
        {
            try
            {
                HarnessMapContextLease active = HarnessMapContextService.CurrentActiveLease();
                MapContextDescriptor activeDescriptor =
                    active == null ? null : BuildDescriptor(active);

                MapContextDescriptor queriedDescriptor = null;
                if (request.Args != null && !string.IsNullOrWhiteSpace(request.Args.ContextLeaseId))
                {
                    HarnessMapContextLease queried =
                        HarnessMapContextService.FindLease(request.Args.ContextLeaseId);
                    if (queried != null)
                    {
                        queriedDescriptor = BuildDescriptor(queried);
                    }
                }

                AgentResult result = new AgentResult
                {
                    State = "ReadOnly",
                    CurrentMapId = Find.CurrentMap != null ? "Map_" + Find.CurrentMap.uniqueID : null,
                    GameEpochId = HarnessPocketMapService.CurrentGameEpochId(),
                    RuntimeTainted = HarnessGameEpochService.IsTainted,
                    RequiresFreshProcess = HarnessGameEpochService.IsTainted,
                    ActiveMapContext = activeDescriptor,
                    MapContext = queriedDescriptor
                };
                return Ok(request, result);
            }
            catch (Exception ex)
            {
                return Error(request, "MapContextStatusFailed", ex.Message, "map-context");
            }
        }

        private static MapContextDescriptor BuildDescriptor(HarnessMapContextLease lease)
        {
            if (lease == null)
            {
                return null;
            }

            return new MapContextDescriptor
            {
                ContextLeaseId = lease.ContextLeaseId,
                EnvironmentId = lease.EnvironmentId,
                ActivatedMapId = lease.ActivatedMapId,
                PreviousMapId = lease.PreviousMapId,
                SessionId = RuntimeAgentProcessHost.TokenHash(lease.SessionId),
                GameEpochId = lease.GameEpochId,
                RunId = lease.RunId,
                CaseId = lease.CaseId,
                AttemptId = lease.AttemptId,
                State = lease.State.ToString(),
                RestoreVerified = lease.RestoreVerified,
                ActivatedAtUtc = lease.ActivatedAtUtc.ToString("o"),
                RestoredAtUtc = lease.RestoredAtUtc == default(DateTime)
                    ? null
                    : lease.RestoredAtUtc.ToString("o"),
                FailureReason = lease.FailureReason
            };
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
                RequestId = request == null ? null : request.RequestId,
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
