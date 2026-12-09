using System.Threading;
using System.Threading.Tasks;

namespace RimWorldAutoTestHarness.Tools
{
    /// <summary>
    /// Named-pipe tools for observing the running game and arranging test fixtures.
    /// </summary>
    internal static class HarnessTools
    {
        [NativeTool("rimautotest/read_probe", ReadOnly = true)]
        public static object ReadProbe(
            string root,
            string path,
            string policy,
            string objectId = null,
            string type = null)
        {
            Probe.ProbeRequest request = new Probe.ProbeRequest
            {
                Root = root,
                ObjectId = objectId,
                Type = type,
                Path = path,
                Policy = policy
            };

            return Probe.ProbeTool.Execute(request);
        }

        [NativeTool("rimautotest/list_developer_actions")]
        public static object ListDeveloperActions(
            string category = null,
            string label = null,
            string path = null,
            string pathEncoded = null,
            string labelEncoded = null,
            string categoryEncoded = null,
            int maxEntries = 256)
        {
            return DeveloperActions.DeveloperActionCatalog.ListActions(
                category,
                label,
                path,
                pathEncoded,
                labelEncoded,
                categoryEncoded,
                maxEntries);
        }

        [NativeTool("rimautotest/execute_developer_action")]
        public static object ExecuteDeveloperAction(
            string policy,
            string path = null,
            string pathEncoded = null)
        {
            return DeveloperActions.DeveloperActionCatalog.Execute(path, pathEncoded, policy);
        }

        [NativeTool("rimautotest/find_map_pawns", ReadOnly = true)]
        public static object FindMapPawns(
            string pawnKindDefName)
        {
            return Observation.MapPawnQuery.FindByPawnKind(pawnKindDefName);
        }

        [NativeTool("rimautotest/check_pawn_reachability")]
        public static object CheckPawnReachability(
            string pawnId,
            int x,
            int z,
            string pathEndMode = "Touch",
            string danger = "Some")
        {
            return Observation.PawnReachability.Check(pawnId, x, z, pathEndMode, danger);
        }

        [NativeTool("rimautotest/snapshot_scene", ReadOnly = true)]
        public static object SnapshotScene(
            string scope = "map",
            string category = "all",
            string factionDefName = null,
            int? centerX = null,
            int? centerZ = null,
            int? radius = null,
            string mapId = null,
            int maxEntries = 2048,
            string entityId = null)
        {
            return Observation.SceneSnapshot.Capture(
                scope, category, factionDefName, centerX, centerZ, radius, maxEntries, mapId, entityId);
        }

        [NativeTool("rimautotest/read_held_things", ReadOnly = true)]
        public static object ReadHeldThings(
            string anchorId, string mapId = null, string holderSlot = null, int maxDepth = 1, int maxMembers = 128)
        {
            return Observation.HeldThingsSnapshot.Capture(anchorId, mapId, holderSlot, maxDepth, maxMembers);
        }

        [NativeTool("rimautotest/get_targeter_state")]
        public static object GetTargeterState()
        {
            return UiInput.GenericTargeterInput.State();
        }

        [NativeTool("rimautotest/choose_loaded_world_map")]
        public static Task<object> ChooseLoadedWorldMap(
            CancellationToken cancellationToken,
            string worldObjectId,
            int timeoutMs = 10000, string sessionId = null)
        {
            return UiInput.GenericTargeterInput.ChooseLoadedMapAsync(
                cancellationToken, worldObjectId, timeoutMs, sessionId);
        }

        [NativeTool("rimautotest/click_world_target")]
        public static Task<object> ClickWorldTarget(
            CancellationToken cancellationToken, string sessionId, int? tileId = null,
            int? layerId = null, string worldObjectId = null, int timeoutMs = 10000)
        {
            return UiInput.GenericTargeterInput.ClickWorldTargetAsync(
                cancellationToken, tileId, layerId, worldObjectId, sessionId, timeoutMs);
        }

        [NativeTool("rimautotest/click_map_target_cell")]
        public static Task<object> ClickMapTargetCell(
            CancellationToken cancellationToken, string mapId, string sessionId,
            int? x = null, int? z = null, string entityId = null, int timeoutMs = 10000)
        {
            return UiInput.MapTargeterInput.Request(mapId, sessionId, x, z, entityId, timeoutMs, cancellationToken);
        }

        [NativeTool("rimautotest/cancel_current_targeter")]
        public static object CancelCurrentTargeter(
            string mapId = null, string sessionId = null, string expectedOwner = null)
        {
            return UiInput.GenericTargeterInput.CancelCurrent(mapId, sessionId, expectedOwner);
        }

        [NativeTool("rimautotest/set_owned_thing_player_faction")]
        public static object SetOwnedThingPlayerFaction(
            string thingId,
            string expectedDefName)
        {
            return OwnedResources.OwnedThingFixture.SetPlayerFaction(thingId, expectedDefName);
        }

        [NativeTool("rimautotest/destroy_owned_thing")]
        public static object DestroyOwnedThing(
            string thingId,
            string expectedDefName,
            string expectedGameId = null)
        {
            return OwnedResources.OwnedThingLifecycle.Destroy(thingId, expectedDefName, expectedGameId);
        }

        [NativeTool("rimautotest/read_ui_semantic_state")]
        public static Task<object> ReadUiSemanticState(
            CancellationToken cancellationToken,
            string surfaceTargetId = null,
            int timeoutMs = 2000)
        {
            return UiInput.GenericUiTextInput.CaptureSemanticStateAsync(
                cancellationToken,
                surfaceTargetId,
                timeoutMs);
        }

        [NativeTool("rimautotest/focus_ui")]
        public static Task<object> FocusUi(
            CancellationToken cancellationToken,
            string surfaceTargetId,
            string source,
            float screenX,
            float screenY,
            float screenWidth,
            float screenHeight,
            string expectedValue = null,
            int timeoutMs = 10000)
        {
            return UiInput.GenericUiTextInput.FocusAsync(
                cancellationToken,
                surfaceTargetId,
                source,
                screenX,
                screenY,
                screenWidth,
                screenHeight,
                expectedValue,
                timeoutMs);
        }

        [NativeTool("rimautotest/type_text")]
        public static Task<object> TypeText(
            CancellationToken cancellationToken,
            string surfaceTargetId,
            string source,
            float screenX,
            float screenY,
            float screenWidth,
            float screenHeight,
            string text,
            string expectedValue = null,
            string mode = "replace",
            bool pressEnter = false,
            int timeoutMs = 10000)
        {
            return UiInput.GenericUiTextInput.TypeAsync(
                cancellationToken,
                surfaceTargetId,
                source,
                screenX,
                screenY,
                screenWidth,
                screenHeight,
                expectedValue,
                text,
                mode,
                pressEnter,
                timeoutMs);
        }
    }
}
