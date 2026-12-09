using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimWorldAutoTestHarness.Tools.UiInput
{
    /// <summary>
    /// 观察目标器归属，在当前世界目标器的原版输入处理中投递一次鼠标事件。
    /// 地块、世界对象和已加载父地图共用同一命中检查与原版回调回执。
    /// </summary>
    internal static class GenericTargeterInput
    {
        private const int DefaultTimeoutMs = 10000;
        private static readonly object Sync = new object();
        private static WorldClickRequest pending;

        [ThreadStatic]
        private static WorldClickRequest activePointerOverride;

        internal static bool TargeterStateReadable =>
            MapTargeterIdentity.WorldTargeter != null && MapTargeterIdentity.MapTargeter != null;

        internal static object State()
        {
            bool world = MapTargeterIdentity.WorldTargeter?.IsTargeting ?? false;
            bool map = MapTargeterIdentity.MapTargeter?.IsTargeting ?? false;
            string owner = MapTargeterIdentity.Owner;
            List<object> loadedMaps = new List<object>();
            foreach (Map candidate in Find.Maps ?? new List<Map>())
            {
                if (candidate == null || candidate.Parent == null) continue;
                loadedMaps.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["mapId"] = "Map_" + candidate.uniqueID,
                    ["worldObjectId"] = candidate.Parent.GetUniqueLoadID(),
                    ["worldObjectDefName"] = candidate.Parent.def?.defName,
                    ["worldObjectLabel"] = candidate.Parent.LabelCap,
                    ["tile"] = candidate.Parent.Tile.ToString(),
                    ["isCurrentMap"] = ReferenceEquals(candidate, Find.CurrentMap)
                });
            }
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["success"] = true,
                ["worldTargeting"] = world,
                ["targeterStateReadable"] = TargeterStateReadable,
                ["mapTargeting"] = map,
                ["anyTargeting"] = world || map,
                ["owner"] = owner,
                ["gameId"] = ScenarioIdentity.GameId(Current.Game),
                ["gameTick"] = Current.Game?.tickManager?.TicksGame,
                ["mapId"] = MapTargeterIdentity.CurrentMapId,
                ["sessionId"] = WorldTargeterIdentity.ForOwner(owner),
                ["loadedMapCount"] = loadedMaps.Count,
                ["loadedMaps"] = loadedMaps,
                ["readOnly"] = true
            };
        }

        internal static Task<object> ChooseLoadedMapAsync(
            CancellationToken cancellationToken,
            string worldObjectId,
            int timeoutMs, string sessionId = null)
        {
            timeoutMs = timeoutMs <= 0 ? DefaultTimeoutMs : Math.Min(timeoutMs, 60000);
            Map map = ResolveLoadedMap(worldObjectId, out string error);
            if (map == null) return Task.FromResult(Failure("WorldTargetNotFound", error, worldObjectId));
            sessionId ??= WorldTargeterIdentity.SessionId(MapTargeterIdentity.WorldTargeter);
            return BeginClick(cancellationToken, null, null, map.Parent.GetUniqueLoadID(), sessionId, timeoutMs, map);
        }

        internal static Task<object> ClickWorldTargetAsync(CancellationToken token, int? tileId, int? layerId,
            string worldObjectId, string sessionId, int timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            if (timeoutMs is < 250 or > 60000)
                return Task.FromResult(Failure("InvalidWorldTarget", "Expected timeoutMs from 250 through 60000.", worldObjectId));
            return BeginClick(token, tileId, layerId, worldObjectId, sessionId, timeoutMs, null);
        }

        private static Task<object> BeginClick(CancellationToken token, int? tileId, int? layerId,
            string worldObjectId, string sessionId, int timeoutMs, Map loadedMap)
        {
            try
            {
                var selection = WorldTargetSelection.Resolve(tileId, layerId, worldObjectId, sessionId, loadedMap);
                GenericUiTextInput.EnsurePatchesInstalled();
                if (!WorldTargeterEvidence.Ready || !WorldTargetPointerHooks.Installed)
                    return Task.FromResult(Failure("WorldInputUnsupported", "World input evidence hooks are unavailable.", worldObjectId));
                return QueueClickAsync(new WorldClickRequest
                {
                    Selection = selection, WorldObjectId = worldObjectId, TargetTile = selection.Tile, TimeoutMs = timeoutMs,
                    StartFrame = Time.frameCount
                }, token);
            }
            catch (Exception ex)
            {
                return Task.FromResult(Failure((ex as WorldTargeterRefused)?.Code ?? "WorldTargetUnavailable", ex.Message, worldObjectId));
            }
        }

        private static async Task<object> QueueClickAsync(WorldClickRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string worldObjectId = request.WorldObjectId;
            int timeoutMs = request.TimeoutMs;
            request.Token = cancellationToken;
            request.Deadline = Environment.TickCount64 + timeoutMs;
            lock (Sync)
            {
                if (pending != null)
                    return Failure("WorldInputBusy", "Another generic world click is pending.", worldObjectId);
                pending = request;
            }
            try
            {
                Find.WorldCameraDriver.JumpTo(request.TargetTile);
                var remaining = TimeSpan.FromMilliseconds(Math.Max(1, request.Deadline - Environment.TickCount64));
                return await request.Completion.Task.WaitAsync(remaining, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                lock (Sync)
                {
                    if (request.Completion.Task.IsCompletedSuccessfully) return request.Completion.Task.Result;
                    if (request.Dispatched)
                        return Failure("WorldInputInFlight", "The input was delivered; its final result is unknown.", worldObjectId);
                    Cancel(request);
                    return Failure("WorldInputTimeout", "No eligible world targeter pass before the input deadline.", worldObjectId);
                }
            }
            catch (OperationCanceledException)
            {
                Cancel(request);
                throw;
            }
            catch (Exception ex)
            {
                Cancel(request);
                return Failure("WorldInputError", ex.GetType().Name + ": " + ex.Message, worldObjectId);
            }
        }

        internal static object CancelCurrent(string mapId = null, string sessionId = null, string expectedOwner = null)
        {
            Game game = Current.Game;
            Map map = Find.CurrentMap;
            bool beforeWorld = MapTargeterIdentity.WorldTargeter?.IsTargeting ?? false;
            bool beforeMap = MapTargeterIdentity.MapTargeter?.IsTargeting ?? false;
            string owner = MapTargeterIdentity.Owner;
            string currentMapId = MapTargeterIdentity.CurrentMapId;
            var world = game?.World;
            string currentSessionId = WorldTargeterIdentity.ForOwner(owner);
            bool stopObserved = false;
            bool matches = (owner == "map" || owner == "world") &&
                (expectedOwner == null || expectedOwner == owner) &&
                (mapId == null || owner == "map") &&
                (owner != "world" || currentSessionId != null && TargeterStateReadable) &&
                (mapId == null || mapId == currentMapId) &&
                (sessionId == null || sessionId == currentSessionId);
            if (matches)
            {
                if (owner == "map") Find.Targeter.StopTargeting();
                else stopObserved = WorldTargeterIdentity.StopAndVerify(MapTargeterIdentity.WorldTargeter, currentSessionId);
            }
            bool afterWorld = MapTargeterIdentity.WorldTargeter?.IsTargeting ?? false;
            bool afterMap = MapTargeterIdentity.MapTargeter?.IsTargeting ?? false;
            string afterOwner = MapTargeterIdentity.Owner;
            bool changed = matches && (beforeWorld != afterWorld || beforeMap != afterMap);
            bool success = changed && !afterWorld && !afterMap && ReferenceEquals(game, Current.Game) &&
                (owner == "map" ? ReferenceEquals(map, Find.CurrentMap) :
                    stopObserved && TargeterStateReadable && ReferenceEquals(world, game?.World));
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["success"] = success,
                ["command"] = "cancel_current_targeter",
                ["gameId"] = ScenarioIdentity.GameId(game),
                ["owner"] = owner,
                ["mapId"] = currentMapId,
                ["sessionId"] = currentSessionId,
                ["afterOwner"] = afterOwner,
                ["afterSessionId"] = WorldTargeterIdentity.ForOwner(afterOwner),
                ["stopObserved"] = stopObserved,
                ["targeterStateReadable"] = TargeterStateReadable,
                ["beforeWorldTargeting"] = beforeWorld,
                ["beforeMapTargeting"] = beforeMap,
                ["afterWorldTargeting"] = afterWorld,
                ["afterMapTargeting"] = afterMap,
                ["changed"] = changed,
                ["verification"] = success
                    ? "Verified the observed owner and the inactive state after vanilla StopTargeting."
                    : null,
                ["error"] = success ? null : new
                {
                    code = matches ? "TargeterStillActive" : "TargeterOwnerOrSessionMismatch",
                    message = matches ? "A targeter remained active after StopTargeting." :
                        "Cancellation requires the same active owner, map and targeter stage."
                }
            };
        }

        internal static void PrefixProcessInputEvents(WorldTargeter targeter, ref InjectionState state)
        {
            state = null;
            if (WorldTargeterEvidence.Active != null)
                throw new WorldTargeterRefused("NestedWorldTargetInput", "World targeter input re-entered during delivery.");
            lock (Sync)
            {
                WorldClickRequest request = pending;
                if (request == null) return;
                try { PrepareInput(request, targeter, ref state); }
                catch (Exception ex)
                {
                    if (state != null)
                    {
                        WorldTargeterEvidence.Active = null;
                        activePointerOverride = null;
                        Event.current = state.PreviousEvent;
                        state = null;
                    }
                    CompleteFailure(request, "WorldTargetUnavailable", ex.Message);
                }
            }
        }

        private static void PrepareInput(WorldClickRequest request, WorldTargeter targeter, ref InjectionState state)
        {
            if (Event.current?.type != EventType.Repaint || Time.frameCount <= request.StartFrame) return;
            if (request.Token.IsCancellationRequested || Environment.TickCount64 >= request.Deadline)
            {
                CompleteFailure(request, "WorldInputTimeout", "The queued input expired before dispatch.");
                return;
            }
            WorldObject target = request.Selection.Target;
            if (!ReferenceEquals(targeter, request.Selection.Targeter) ||
                !request.Selection.StillOwnsTarget() || !WorldTargeterEvidence.Ready || !WorldTargetPointerHooks.Installed)
            {
                CompleteFailure(request, "StaleWorldTargeter", "World, stage, layer, or registered target changed before dispatch.");
                return;
            }
            Vector3 position = target?.DrawPos ?? Find.WorldGrid.GetTileCenter(request.TargetTile);
            Vector3 rawScreenPosition = Find.WorldCamera.WorldToScreenPoint(position);
            float uiScale = Prefs.UIScale;
            Vector2 mousePositionOnUi = new Vector2(
                rawScreenPosition.x / uiScale,
                rawScreenPosition.y / uiScale);
            Vector2 eventPosition = GenWorldUI.WorldToUIPosition(position);
            if (rawScreenPosition.z <= 0 || WorldTargetSelection.PointerBlocked(eventPosition))
            {
                CompleteFailure(request, "WorldTargetOccluded", "World target position is outside the viewport or covered by UI.");
                return;
            }
            List<WorldObject> hitObjects = GenWorldUI.WorldObjectsUnderMouse(mousePositionOnUi);
            WorldObject vanillaTarget = hitObjects.FirstOrDefault();
            if (!ReferenceEquals(vanillaTarget, target) || target == null &&
                !request.Selection.ExactTile(GenWorld.TileAt(mousePositionOnUi)))
            {
                CompleteFailure(
                    request,
                    "WorldTargetOccluded",
                    vanillaTarget == null
                        ? "Vanilla hit testing did not resolve the requested world target at its rendered position."
                        : "Vanilla hit testing would select a different world object first: WorldObject_" +
                          vanillaTarget.ID + ".");
                return;
            }
            if (request.Token.IsCancellationRequested || Environment.TickCount64 >= request.Deadline)
            {
                CompleteFailure(request, "WorldInputTimeout", "The input expired during hit testing.");
                return;
            }
            Event previous = Event.current;
            Event injected = previous == null ? new Event() : new Event(previous);
            injected.button = 0;
            injected.clickCount = 1;
            injected.modifiers = EventModifiers.None;
            injected.mousePosition = eventPosition;
            injected.type = EventType.MouseDown;
            state = new InjectionState
            {
                Request = request,
                PreviousEvent = previous,
                ScreenPosition = eventPosition
            };
            request.MousePositionOnUi = mousePositionOnUi;
            request.Dispatched = true;
            activePointerOverride = request;
            WorldTargeterEvidence.Active = request.Selection.Trace;
            Event.current = injected;
        }

        internal static void PostfixProcessInputEvents(InjectionState state, bool ranOriginal)
        {
            if (state != null) state.RanOriginal = ranOriginal;
        }

        internal static bool PrefixMousePositionOnUi(ref Vector2 result)
        {
            WorldClickRequest request = activePointerOverride;
            if (request == null) return true;
            result = request.MousePositionOnUi;
            return false;
        }

        internal static Exception FinalizeProcessInputEvents(
            Exception exception,
            InjectionState state)
        {
            if (state == null) return exception;
            var request = state.Request;
            lock (Sync)
            {
                try
                {
                    if (exception != null)
                        CompleteFailure(request, (exception as WorldTargeterRefused)?.Code ?? "WorldTargeterException", exception.Message);
                    else if (ReferenceEquals(pending, request))
                    {
                        var receipt = request.Selection.Receipt(state.RanOriginal, Event.current?.type == EventType.Used,
                            state.ScreenPosition, request.MousePositionOnUi);
                        request.Completion.TrySetResult(receipt);
                        pending = null;
                    }
                }
                catch (Exception ex) { CompleteFailure(request, "WorldTargetEvidenceIncomplete", ex.Message); }
                finally
                {
                    WorldTargeterEvidence.Active = null;
                    activePointerOverride = null;
                    Event.current = state.PreviousEvent;
                }
            }
            return exception is WorldTargeterRefused ? null : exception;
        }

        private static Map ResolveLoadedMap(string requestedId, out string error)
        {
            error = null;
            string normalized = requestedId?.Trim();
            List<Map> matches = new List<Map>();
            foreach (Map map in Find.Maps ?? new List<Map>())
            {
                WorldObject parent = map?.Parent;
                if (parent == null || parent.Destroyed) continue;
                string id = parent.GetUniqueLoadID();
                if (string.IsNullOrWhiteSpace(normalized) || string.Equals(id, normalized, StringComparison.Ordinal))
                    matches.Add(map);
            }
            if (matches.Count == 1) return matches[0];
            error = matches.Count == 0
                ? "No loaded-map world object matched the exact stable id."
                : "World target selector was ambiguous across loaded maps; supply worldObjectId.";
            return null;
        }

        private static void Cancel(WorldClickRequest request)
        {
            lock (Sync)
            {
                if (!request.Dispatched && ReferenceEquals(pending, request)) pending = null;
            }
        }

        private static void CompleteFailure(WorldClickRequest request, string code, string message)
        {
            if (!ReferenceEquals(pending, request)) return;
            pending = null;
            request.Completion.TrySetResult(Failure(code, message, request.WorldObjectId));
        }

        private static object Failure(string code, string message, string worldObjectId)
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["success"] = false,
                ["worldObjectId"] = worldObjectId,
                ["error"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["code"] = code,
                    ["message"] = message
                }
            };
        }

        internal sealed class InjectionState
        {
            public bool RanOriginal;
            public WorldClickRequest Request;
            public Event PreviousEvent;
            public Vector2 ScreenPosition;
        }

        internal sealed class WorldClickRequest
        {
            public WorldTargetSelection Selection;
            public CancellationToken Token;
            public long Deadline;
            public bool Dispatched;
            public string WorldObjectId;
            public PlanetTile TargetTile;
            public int TimeoutMs;
            public int StartFrame;
            public Vector2 MousePositionOnUi;
            public readonly TaskCompletionSource<object> Completion =
                new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory)]
    [HarmonyPatch(typeof(WorldTargeter), nameof(WorldTargeter.ProcessInputEvents))]
    internal static class WorldTargeterProcessInputEventsGenericPatch
    {
        [HarmonyPriority(Priority.First)]
        public static void Prefix(WorldTargeter __instance, ref GenericTargeterInput.InjectionState __state)
        {
            GenericTargeterInput.PrefixProcessInputEvents(__instance, ref __state);
        }

        [HarmonyPriority(Priority.Last)]
        public static void Postfix(GenericTargeterInput.InjectionState __state, bool __runOriginal)
        {
            GenericTargeterInput.PostfixProcessInputEvents(__state, __runOriginal);
        }

        [HarmonyPriority(Priority.Last)]
        public static Exception Finalizer(
            Exception __exception,
            GenericTargeterInput.InjectionState __state)
        {
            return GenericTargeterInput.FinalizeProcessInputEvents(__exception, __state);
        }
    }

    [HarmonyPatchCategory(GenericUiTextInput.PatchCategory)]
    [HarmonyPatch(typeof(UI), nameof(UI.MousePositionOnUI), MethodType.Getter)]
    internal static class UiMousePositionOnUiGenericWorldTargetPatch
    {
        [HarmonyPriority(Priority.First)]
        public static bool Prefix(ref Vector2 __result)
        {
            return GenericTargeterInput.PrefixMousePositionOnUi(ref __result);
        }
    }
}
