using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using RimWorld;
using RimWorldAutoTestHarness.Runtime.RuntimeAgent;
using Verse;
using Verse.AI;

namespace RimWorldAutoTestHarness.Runtime.Environment
{
    /// <summary>
    /// Minimal generic player-semantic probes that prove a Harness pocket map
    /// can carry real pawn/UI-facing vanilla semantics. Everything runs on the
    /// RimWorld main thread through the Runtime Agent dispatcher; only public
    /// vanilla APIs are used (GenSpawn, FloatMenuMakerMap.ChoicesAtFor,
    /// Pawn.GetGizmos, Selector). No target-MOD logic.
    /// </summary>
    internal static class HarnessPlayerSemanticCommand
    {
        /// <summary>
        /// 在夹具临时地图直接生成角色，默认机型为 Colonist，返回稳定 Pawn ID。
        /// </summary>
        public static AgentResponse EnsurePawn(AgentRequest request)
        {
            try
            {
                if (request.Args == null || string.IsNullOrWhiteSpace(request.Args.EnvironmentId))
                {
                    return Error(request, "MissingEnvironmentId", "fixture.ensure_pawn requires environmentId.", "args");
                }

                Map map = HarnessPocketMapService.ResolveMapOrFail(request.Args.EnvironmentId, request.Args.MapId);

                string pawnKindName = string.IsNullOrWhiteSpace(request.Args.DefName)
                    ? "Colonist"
                    : request.Args.DefName;
                PawnKindDef pawnKind = PawnFixture.ResolveKind(pawnKindName);

                Faction faction;
                if (request.Args.FactionDefName != null || request.Args.FactionId != null || request.Args.Factionless)
                {
                    faction = PawnFixture.ResolveFaction(request.Args.FactionDefName, request.Args.FactionId, request.Args.Factionless);
                }
                else if (request.Args.UsePlayerFaction)
                {
                    faction = Faction.OfPlayer;
                    if (faction == null)
                        return Error(request, "PlayerFactionUnavailable", "The current game has no player faction.", "resolve");
                }
                else
                {
                    faction = Find.FactionManager.AllFactionsListForReading
                        .FirstOrDefault(f => f != null && !f.IsPlayer && f.HostileTo(Faction.OfPlayer) && !f.def.hidden && !f.temporary);
                    if (faction == null)
                    {
                        return Error(request, "NoHostileFaction", "No hostile faction available for the pawn fixture.", "resolve");
                    }
                }

                if (map.mapPawns == null)
                {
                    return Error(request, "MapPawnsUnavailable", "Target map has no mapPawns.", "resolve");
                }

                Stopwatch watch = Stopwatch.StartNew();
                Pawn pawn = PawnFixture.SpawnImmediate(map, pawnKind, faction, request.Args.X, request.Args.Z);
                watch.Stop();

                AgentResult result = new AgentResult
                {
                    Created = true,
                    ThingId = pawn.GetUniqueLoadID(),
                    DefName = pawnKindName,
                    MapId = "Map_" + map.uniqueID,
                    EnvironmentId = request.Args.EnvironmentId,
                    OwnershipScope = "PocketMap",
                    FactionName = faction == null ? null : faction.def.defName,
                    Position = new AgentCell { X = pawn.Position.x, Z = pawn.Position.z },
                    FixtureMs = watch.ElapsedMilliseconds
                };
                return Ok(request, result);
            }
            catch (PawnFixtureException ex)
            {
                string stage = ex.Code switch
                {
                    "NoSpawnCell" or "SpawnPositionUnavailable" => "search",
                    "IncompleteSpawnPosition" => "args",
                    "PawnGenerationFailed" => "generate",
                    _ => "resolve"
                };
                return Error(request, ex.Code, ex.Message, stage);
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] fixture.ensure_pawn failed:\n" + ex);
                return Error(request, "PawnFixtureFailed", ex.ToString(), "environment");
            }
        }

        /// <summary>
        /// Real vanilla FloatMenu data source probe. 1.6 generates the map
        /// float menu from the CURRENT map and the click position, so the
        /// probe temporarily makes the Harness environment the current map
        /// (the same state a player would be in while interacting with it),
        /// asks the real UI generator for the right-click options of a target
        /// pawn, and restores the previous current map afterwards.
        /// </summary>
        public static AgentResponse FloatMenuProbe(AgentRequest request)
        {
            try
            {
                if (request.Args == null ||
                    string.IsNullOrWhiteSpace(request.Args.EnvironmentId) ||
                    string.IsNullOrWhiteSpace(request.Args.ThingId) ||
                    string.IsNullOrWhiteSpace(request.Args.NearPawnId))
                {
                    return Error(request, "MissingArgs",
                        "player.float_menu_probe requires environmentId, actorPawnId (nearPawnId) and targetPawnId (thingId).", "args");
                }

                Map map = HarnessPocketMapService.ResolveMapOrFail(request.Args.EnvironmentId, request.Args.MapId);
                Pawn actor = ResolvePawn(map, request.Args.NearPawnId);
                if (actor == null)
                {
                    return Error(request, "ActorPawnNotFound", "Actor pawn '" + request.Args.NearPawnId + "' not found.", "resolve");
                }

                Pawn target = ResolvePawn(map, request.Args.ThingId);
                if (target == null)
                {
                    return Error(request, "TargetPawnNotFound", "Target pawn '" + request.Args.ThingId + "' not found.", "resolve");
                }

                // The current-map switch is owned by HarnessMapContextService:
                // the exact previous map is verified on restore, and a restore
                // that cannot be proven fails closed (and taints the runtime).
                MapContextActivationResult activation = HarnessMapContextService.Activate(
                    request.SessionId,
                    request.Args.EnvironmentId,
                    request.Args.MapId,
                    request.Args.RunId,
                    request.Args.CaseId,
                    request.Args.AttemptId);
                if (!activation.Success)
                {
                    return Error(request, activation.ErrorCode, activation.Message, "map-context");
                }

                HarnessMapContextLease lease = activation.Lease;
                AgentResponse outcome = null;
                try
                {
                    Find.CameraDriver.JumpToCurrentMapLoc(target.Position);

                    FloatMenuContext context;
                    List<FloatMenuOption> options = FloatMenuMakerMap.GetOptions(
                        new List<Pawn> { actor },
                        target.Position.ToVector3Shifted(),
                        out context);
                    if (options == null)
                    {
                        options = new List<FloatMenuOption>();
                    }

                    int clickedPawnCount = context == null || context.ClickedPawns == null ? -1 : context.ClickedPawns.Count;
                    int clickedThingCount = context == null || context.ClickedThings == null ? -1 : context.ClickedThings.Count;
                    Log.Message(
                        "[HarnessDiag] float menu result: options=" + options.Count +
                        " clickedPawns=" + clickedPawnCount +
                        " clickedThings=" + clickedThingCount +
                        " selectedPawn=" + (context == null ? "?" : context.FirstSelectedPawn == null ? "null" : context.FirstSelectedPawn.GetUniqueLoadID()));

                    List<string> labels = options
                        .Where(o => o != null)
                        .Select(o => o.Label)
                        .Where(l => !string.IsNullOrWhiteSpace(l))
                        .Take(20)
                        .ToList();

                    AgentResult result = new AgentResult
                    {
                        State = "Open",
                        AttemptCount = options.Count,
                        MapId = "Map_" + map.uniqueID,
                        EnvironmentId = request.Args.EnvironmentId,
                        PathEndMode = string.Join("|", labels)
                    };
                    outcome = Ok(request, result);
                }
                catch (Exception ex)
                {
                    Log.Error("[RimWorldAutoTestHarness] player.float_menu_probe failed:\n" + ex);
                    outcome = Error(request, "FloatMenuProbeFailed", ex.ToString(), "environment");
                }
                finally
                {
                    if (lease != null)
                    {
                        MapContextRestoreResult restore = HarnessMapContextService.Restore(
                            request.SessionId,
                            lease.ContextLeaseId,
                            request.Args.EnvironmentId,
                            request.Args.MapId,
                            false);
                        if (!restore.Success)
                        {
                            Log.Error(
                                "[RimWorldAutoTestHarness] player.float_menu_probe map context restore failed: " +
                                restore.Message);
                            outcome = Error(request, restore.ErrorCode,
                                "Map context restore failed after float menu probe: " + restore.Message,
                                "map-context");
                        }
                    }
                }

                return outcome;
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] player.float_menu_probe failed:\n" + ex);
                return Error(request, "FloatMenuProbeFailed", ex.ToString(), "environment");
            }
        }

        /// <summary>
        /// Real vanilla selection + gizmo probe: selects the pawn through the
        /// real Selector and reads Pawn.GetGizmos() (the same source the UI
        /// gizmo grid renders). When environmentId is given, the pocket map
        /// becomes the current map during the probe (restored afterwards).
        /// </summary>
        public static AgentResponse PawnGizmos(AgentRequest request)
        {
            try
            {
                if (request.Args == null || string.IsNullOrWhiteSpace(request.Args.ThingId))
                {
                    return Error(request, "MissingPawnId", "player.pawn_gizmos requires pawnId (thingId).", "args");
                }

                Map map;
                HarnessMapContextLease lease = null;
                if (!string.IsNullOrWhiteSpace(request.Args.EnvironmentId))
                {
                    map = HarnessPocketMapService.ResolveMapOrFail(request.Args.EnvironmentId, request.Args.MapId);
                    MapContextActivationResult activation = HarnessMapContextService.Activate(
                        request.SessionId,
                        request.Args.EnvironmentId,
                        request.Args.MapId,
                        request.Args.RunId,
                        request.Args.CaseId,
                        request.Args.AttemptId);
                    if (!activation.Success)
                    {
                        return Error(request, activation.ErrorCode, activation.Message, "map-context");
                    }

                    lease = activation.Lease;
                }
                else
                {
                    map = Find.CurrentMap;
                    if (map == null)
                    {
                        return Error(request, "CurrentMapUnavailable", "Find.CurrentMap is null.", "resolve");
                    }
                }

                AgentResponse outcome = null;
                try
                {
                    Pawn pawn = ResolvePawn(map, request.Args.ThingId);
                    if (pawn == null)
                    {
                        outcome = Error(request, "PawnNotFound",
                            "Pawn '" + request.Args.ThingId + "' not found on the target map.", "resolve");
                    }
                    else
                    {
                        Find.Selector.Select(pawn, playSound: false, forceDesignatorDeselect: true);
                        List<Gizmo> gizmos = pawn.GetGizmos() == null
                            ? new List<Gizmo>()
                            : pawn.GetGizmos().ToList();

                        List<string> labels = gizmos
                            .Where(g => g != null)
                            .Select(g => g is Command command ? command.LabelCap : null)
                            .Where(l => !string.IsNullOrWhiteSpace(l))
                            .Take(40)
                            .ToList();

                        AgentResult result = new AgentResult
                        {
                            State = "Selected",
                            AttemptCount = gizmos.Count,
                            ThingId = pawn.GetUniqueLoadID(),
                            MapId = "Map_" + pawn.Map.uniqueID,
                            EnvironmentId = request.Args.EnvironmentId,
                            PathEndMode = string.Join("|", labels)
                        };
                        outcome = Ok(request, result);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("[RimWorldAutoTestHarness] player.pawn_gizmos failed:\n" + ex);
                    outcome = Error(request, "PawnGizmosFailed", ex.ToString(), "environment");
                }
                finally
                {
                    if (lease != null)
                    {
                        MapContextRestoreResult restore = HarnessMapContextService.Restore(
                            request.SessionId,
                            lease.ContextLeaseId,
                            request.Args.EnvironmentId,
                            request.Args.MapId,
                            false);
                        if (!restore.Success)
                        {
                            Log.Error(
                                "[RimWorldAutoTestHarness] player.pawn_gizmos map context restore failed: " +
                                restore.Message);
                            outcome = Error(request, restore.ErrorCode,
                                "Map context restore failed after pawn gizmos probe: " + restore.Message,
                                "map-context");
                        }
                    }
                }

                return outcome;
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] player.pawn_gizmos failed:\n" + ex);
                return Error(request, "PawnGizmosFailed", ex.ToString(), "environment");
            }
        }

        private static readonly List<Window> HarnessOpenedWindows = new List<Window>();

        /// <summary>
        /// Generic vanilla WindowStack probe (real WindowStack semantics, no
        /// target-MOD logic). Modes:
        /// - "list": returns the current WindowStack count and window type names.
        /// - "open_message_box": opens a vanilla Dialog_MessageBox (generic),
        ///   tracked by the Harness so it can be closed again.
        /// - "close_harness": closes every window the Harness opened.
        /// </summary>
        public static AgentResponse WindowProbe(AgentRequest request)
        {
            try
            {
                string mode = request.Args == null || string.IsNullOrWhiteSpace(request.Args.WindowMode)
                    ? "list"
                    : request.Args.WindowMode;

                switch (mode)
                {
                    case "open_message_box":
                    {
                        string text = "Harness generic window probe (vanilla Dialog_MessageBox).";
                        string title = "Harness Probe";
                        if (request.Args != null && !string.IsNullOrWhiteSpace(request.Args.MapId))
                        {
                            text = request.Args.MapId;
                        }

                        if (request.Args != null && !string.IsNullOrWhiteSpace(request.Args.ThingId))
                        {
                            title = request.Args.ThingId;
                        }

                        Dialog_MessageBox box = new Dialog_MessageBox(text, title: title);
                        Find.WindowStack.Add(box);
                        lock (HarnessOpenedWindows)
                        {
                            HarnessOpenedWindows.Add(box);
                        }

                        return Ok(request, new AgentResult
                        {
                            State = "Opened",
                            AttemptCount = Find.WindowStack.Count,
                            PathEndMode = "Dialog_MessageBox"
                        });
                    }
                    case "close_harness":
                    {
                        int closed = 0;
                        lock (HarnessOpenedWindows)
                        {
                            foreach (Window window in HarnessOpenedWindows)
                            {
                                if (window != null && Find.WindowStack != null)
                                {
                                    Find.WindowStack.TryRemove(window);
                                    closed++;
                                }
                            }

                            HarnessOpenedWindows.Clear();
                        }

                        return Ok(request, new AgentResult
                        {
                            State = "Closed",
                            AttemptCount = closed,
                            PathEndMode = "HarnessOpenedWindows"
                        });
                    }
                    default:
                    {
                        List<string> types = new List<string>();
                        if (Find.WindowStack != null)
                        {
                            foreach (Window window in Find.WindowStack.Windows)
                            {
                                if (window != null)
                                {
                                    types.Add(window.GetType().Name);
                                }
                            }
                        }

                        return Ok(request, new AgentResult
                        {
                            State = "Listed",
                            AttemptCount = Find.WindowStack == null ? 0 : Find.WindowStack.Count,
                            PathEndMode = string.Join("|", types)
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] player.window_probe failed:\n" + ex);
                return Error(request, "WindowProbeFailed", ex.ToString(), "environment");
            }
        }

        private static Pawn ResolvePawn(Map map, string pawnId)
        {
            if (string.IsNullOrWhiteSpace(pawnId) || map == null)
            {
                return null;
            }

            foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
            {
                if (string.Equals(pawn.GetUniqueLoadID(), pawnId, StringComparison.Ordinal))
                {
                    return pawn;
                }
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
