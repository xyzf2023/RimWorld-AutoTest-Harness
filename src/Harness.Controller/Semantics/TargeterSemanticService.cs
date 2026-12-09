using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class TargeterSemanticService
    {
        internal static async Task<JsonObject> SnapshotAsync(
            IGameRuntime runtime,
            CancellationToken cancellationToken)
        {
            ITargeterInteractionRuntime targeter =
                AgentTargeterInteractionRuntime.Resolve(runtime);
            JsonObject state = SemanticJson.ResultObject(
                await targeter.GetTargeterStateAsync(cancellationToken),
                "get_targeter_state returned a non-object payload.");
            RequireSuccess(state, "Generic targeter-state observation failed.");
            return state;
        }

        internal static async Task<JsonObject> ChooseLoadedWorldMapAsync(
            IGameRuntime runtime,
            string requestedWorldObjectId,
            string requestedMapId,
            int timeoutMs,
            CancellationToken cancellationToken)
        {
            ITargeterInteractionRuntime targeter =
                AgentTargeterInteractionRuntime.Resolve(runtime);
            JsonObject before = await SnapshotAsync(runtime, cancellationToken);
            WorldTargeterEvidence.RequireWorldSession(before, null);
            string sessionId = SemanticJson.GetString(before, "sessionId");

            JsonObject loadedMap = ResolveLoadedMap(
                before, requestedWorldObjectId, requestedMapId);
            string worldObjectId = SemanticJson.GetString(loadedMap, "worldObjectId");
            string mapId = SemanticJson.GetString(loadedMap, "mapId");
            string tile = SemanticJson.GetString(loadedMap, "tile");
            if (loadedMap.FirstDuplicateName() != null || string.IsNullOrWhiteSpace(mapId) ||
                string.IsNullOrWhiteSpace(worldObjectId) || string.IsNullOrWhiteSpace(tile))
                throw MapTargeterEvidence.Verification("The loaded map row has an incomplete or ambiguous identity.", loadedMap);
            JsonObject bridge = SemanticJson.ResultObject(
                await targeter.ChooseLoadedWorldMapAsync(
                    worldObjectId, sessionId, timeoutMs, cancellationToken),
                "choose_loaded_world_map returned a non-object payload.");
            RequireSuccess(bridge, "The vanilla WorldTargeter rejected the selected loaded map.");

            JsonObject after = await SnapshotAsync(runtime, cancellationToken);
            JsonObject worldSelection = SemanticJson.GetObject(bridge, "worldSelection");
            if (bridge.FirstDuplicateName() != null || worldSelection == null ||
                SemanticJson.GetString(bridge, "command") != "choose_loaded_world_map" ||
                SemanticJson.GetBool(bridge, "verified") != true || SemanticJson.GetString(bridge, "mapId") != mapId ||
                SemanticJson.GetString(bridge, "worldObjectId") != worldObjectId || SemanticJson.GetString(bridge, "tile") != tile ||
                SemanticJson.GetBool(bridge, "worldTargetingBefore") != true || SemanticJson.GetBool(bridge, "worldTargetingAfter") != false ||
                SemanticJson.GetBool(after, "worldTargeting") != false ||
                SemanticJson.GetBool(bridge, "mapTargetingAfter") != SemanticJson.GetBool(after, "mapTargeting"))
                throw MapTargeterEvidence.Verification("The loaded map receipt does not confirm the selected map and world transition.",
                    MapTargeterEvidence.Evidence(before, bridge, after));
            WorldTargeterEvidence.VerifyClick(before, worldSelection, after, sessionId, null, null, worldObjectId, true);

            JsonObject output = new JsonObject();
            output.Add("success", true);
            output.Add("command", "choose_loaded_world_map");
            output.Add("worldObjectId", worldObjectId);
            output.Add("mapId", mapId);
            output.Add("tile", tile);
            output.Add("beforeWorldTargeting", true);
            output.Add("afterWorldTargeting", false);
            output.Add("afterMapTargeting", SemanticJson.GetBool(after, "mapTargeting") ?? false);
            output.Add("freshResolved", true);
            output.Add("before", before);
            output.Add("bridge", bridge);
            output.Add("after", after);
            return output;
        }

        internal static async Task<JsonObject> ClickMapTargetCellAsync(
            IGameRuntime runtime, string requestedMapId, string requestedSessionId,
            int? x, int? z, string entityId, bool expectedAccepted, int timeoutMs,
            CancellationToken cancellationToken)
        {
            ITargeterInteractionRuntime targeter = AgentTargeterInteractionRuntime.Resolve(runtime);
            JsonObject before = await SnapshotAsync(runtime, cancellationToken);
            MapTargeterEvidence.RequireMapSession(before, requestedMapId, requestedSessionId);
            string mapId = SemanticJson.GetString(before, "mapId");
            string sessionId = SemanticJson.GetString(before, "sessionId");
            JsonObject bridge = SemanticJson.ResultObject(
                await targeter.ClickMapTargetCellAsync(mapId, sessionId, x, z, entityId, timeoutMs, cancellationToken),
                "click_map_target_cell returned a non-object payload.");
            RequireSuccess(bridge, "The map targeter did not establish a selection result.");
            JsonObject after = await SnapshotAsync(runtime, cancellationToken);
            return MapTargeterEvidence.VerifyClick(before, bridge, after, mapId, sessionId, x, z, entityId, expectedAccepted);
        }

        internal static async Task<JsonObject> ClickWorldTargetAsync(
            IGameRuntime runtime, string requestedSessionId, int? tileId, int? layerId,
            string worldObjectId, bool expectedAccepted, int timeoutMs, CancellationToken cancellationToken)
        {
            WorldTargeterEvidence.RequireSelector(tileId, layerId, worldObjectId);
            ITargeterInteractionRuntime targeter = AgentTargeterInteractionRuntime.Resolve(runtime);
            JsonObject before = await SnapshotAsync(runtime, cancellationToken);
            WorldTargeterEvidence.RequireWorldSession(before, requestedSessionId);
            string sessionId = SemanticJson.GetString(before, "sessionId");
            JsonObject bridge = SemanticJson.ResultObject(
                await targeter.ClickWorldTargetAsync(sessionId, tileId, layerId, worldObjectId, timeoutMs, cancellationToken),
                "click_world_target returned a non-object payload.");
            RequireSuccess(bridge, "The world targeter did not establish a selection result.");
            JsonObject after = await SnapshotAsync(runtime, cancellationToken);
            return WorldTargeterEvidence.VerifyClick(before, bridge, after, sessionId, tileId, layerId, worldObjectId, expectedAccepted);
        }

        internal static Task<JsonObject> CancelAsync(
            IGameRuntime runtime, string requestedMapId, string requestedSessionId, CancellationToken cancellationToken)
        {
            return CancelAsync(runtime, null, requestedMapId, requestedSessionId, cancellationToken);
        }

        internal static async Task<JsonObject> CancelAsync(
            IGameRuntime runtime, string requestedOwner, string requestedMapId, string requestedSessionId,
            CancellationToken cancellationToken)
        {
            ITargeterInteractionRuntime targeter = AgentTargeterInteractionRuntime.Resolve(runtime);
            JsonObject before = await SnapshotAsync(runtime, cancellationToken);
            string owner = SemanticJson.GetString(before, "owner");
            string mapId = null;
            if (requestedOwner != null && requestedOwner != owner)
                throw new SemanticException(SemanticErrorKind.TargeterVerificationFailed,
                    "The active input owner differs from the requested cancellation scope.", before);
            if (owner == "map" || requestedMapId != null)
            {
                MapTargeterEvidence.RequireMapSession(before, requestedMapId, requestedSessionId);
                mapId = SemanticJson.GetString(before, "mapId");
            }
            else WorldTargeterEvidence.RequireWorldSession(before, requestedSessionId);
            string sessionId = SemanticJson.GetString(before, "sessionId");
            JsonObject bridge = SemanticJson.ResultObject(
                await targeter.CancelCurrentTargeterAsync(owner, mapId, sessionId, cancellationToken),
                "cancel_current_targeter returned a non-object payload.");
            RequireSuccess(bridge, "The targeter did not confirm cancellation.");
            JsonObject after = await SnapshotAsync(runtime, cancellationToken);
            return MapTargeterEvidence.VerifyCancel(before, bridge, after);
        }

        private static JsonObject ResolveLoadedMap(
            JsonObject state,
            string requestedWorldObjectId,
            string requestedMapId)
        {
            JsonValue raw;
            JsonArray maps = state.TryGet("loadedMaps", out raw) && raw.IsArray
                ? raw.AsArray()
                : new JsonArray();
            JsonObject match = null;
            int matchCount = 0;
            for (int i = 0; i < maps.Count; i++)
            {
                if (!maps[i].IsObject) continue;
                JsonObject candidate = maps[i].AsObject();
                if (!string.IsNullOrWhiteSpace(requestedWorldObjectId) &&
                    !string.Equals(
                        SemanticJson.GetString(candidate, "worldObjectId"),
                        requestedWorldObjectId.Trim(),
                        StringComparison.Ordinal))
                    continue;
                if (!string.IsNullOrWhiteSpace(requestedMapId) &&
                    !string.Equals(
                        SemanticJson.GetString(candidate, "mapId"),
                        requestedMapId.Trim(),
                        StringComparison.Ordinal))
                    continue;
                match = candidate;
                matchCount++;
            }
            if (matchCount == 1) return match;

            JsonObject details = new JsonObject();
            details.Add("requestedWorldObjectId", requestedWorldObjectId);
            details.Add("requestedMapId", requestedMapId);
            details.Add("matchCount", matchCount);
            details.Add("loadedMaps", maps);
            throw new SemanticException(
                matchCount == 0
                    ? SemanticErrorKind.TargeterMapNotFound
                    : SemanticErrorKind.AmbiguousTargeterMap,
                matchCount == 0
                    ? "No loaded map matched the exact targeter selector."
                    : "Loaded-map selector was ambiguous; supply worldObjectId or mapId.",
                details);
        }

        private static void RequireSuccess(JsonObject result, string message)
        {
            if (SemanticJson.GetBool(result, "success") == true) return;
            throw new SemanticException(
                SemanticErrorKind.ActionRejected,
                message,
                result);
        }
    }
}
