using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimWorldAutoTestHarness.Tools.UiInput;

internal sealed class WorldTargetSelection
{
    private readonly Game game;
    private readonly World world;
    private readonly PlanetLayer layer;
    private readonly Map loadedMap;
    private readonly string objectId;
    private readonly string sessionId;
    private int? actualTileId, actualLayerId;
    private string actualWorldObjectId;
    internal readonly WorldObject Target;
    internal readonly WorldTargeter Targeter;
    internal readonly PlanetTile Tile;
    internal readonly WorldTargeterTrace Trace;

    private WorldTargetSelection(Game game, WorldTargeter targeter, string sessionId, WorldObject target,
        string objectId, PlanetTile tile, PlanetLayer layer, Map loadedMap)
    {
        this.game = game;
        world = game.World;
        Targeter = targeter;
        this.sessionId = sessionId;
        Target = target;
        this.objectId = objectId;
        Tile = tile;
        this.layer = layer;
        this.loadedMap = loadedMap;
        Trace = new WorldTargeterTrace(targeter, sessionId, MatchesHit);
    }

    internal static WorldTargetSelection Resolve(int? tileId, int? layerId, string objectId, string sessionId, Map loadedMap = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || tileId.HasValue != layerId.HasValue ||
            tileId.HasValue == (objectId != null) || tileId < 0 || layerId < 0 ||
            objectId != null && string.IsNullOrWhiteSpace(objectId))
            throw new WorldTargeterRefused("InvalidWorldTarget", "Supply a stage and either an exact object ID or nonnegative layer and tile IDs.");
        Game game = Current.Game;
        var targeter = MapTargeterIdentity.WorldTargeter;
        if (game?.World == null || !GenericTargeterInput.TargeterStateReadable || targeter == null || MapTargeterIdentity.Owner != "world" ||
            WorldTargeterIdentity.SessionId(targeter) != sessionId)
            throw new WorldTargeterRefused("StaleWorldTargeter", "The specified world stage must own the input.");
        if (Waylith.EngineApplication.Instance?.Headless != false)
            throw new WorldTargeterRefused("WorldInputUnsupported", "An active rendered world is required.");
        WorldObject target = null;
        PlanetTile tile;
        if (objectId != null)
        {
            target = UniqueObject(objectId);
            if (target == null || loadedMap != null && !SameLoadedMap(loadedMap, target))
                throw new WorldTargeterRefused("WorldTargetUnavailable", "Expected one registered world object with this exact ID.");
            tile = target.Tile;
        }
        else tile = new PlanetTile(tileId.Value, layerId.Value);
        var grid = Find.WorldGrid;
        var expectedLayerId = layerId ?? (tile.Valid ? tile.Layer.LayerID : -1);
        if (!tile.Valid || !grid.PlanetLayers.TryGetValue(expectedLayerId, out var layer) || layer == null ||
            !ReferenceEquals(layer, tile.Layer) || !grid.InBounds(tile))
            throw new WorldTargeterRefused("WorldTargetOutOfBounds", "The requested layer or tile is unavailable.");
        return new WorldTargetSelection(game, targeter, sessionId, target, objectId, tile, layer, loadedMap);
    }

    private static WorldObject UniqueObject(string id)
    {
        var matches = Find.WorldObjects.AllWorldObjects.Where(o => o != null && !o.Destroyed &&
            o.GetUniqueLoadID() == id).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal bool ExactTile(PlanetTile tile) =>
        tile.Valid && tile.tileId == Tile.tileId && ReferenceEquals(tile.Layer, layer);

    private static bool SameLoadedMap(Map map, WorldObject target) =>
        ReferenceEquals(map.Parent, target) && target is MapParent parent && ReferenceEquals(parent.Map, map) && Find.Maps.Contains(map);

    internal bool StillOwnsTarget() =>
        ReferenceEquals(game, Current.Game) && ReferenceEquals(world, game.World) &&
        GenericTargeterInput.TargeterStateReadable && ReferenceEquals(Targeter, MapTargeterIdentity.WorldTargeter) && MapTargeterIdentity.Owner == "world" &&
        sessionId == WorldTargeterIdentity.SessionId(Targeter) &&
        Find.WorldGrid.PlanetLayers.TryGetValue(layer.LayerID, out var registeredLayer) &&
        ReferenceEquals(registeredLayer, layer) && ReferenceEquals(PlanetLayer.Selected, layer) && Find.WorldGrid.InBounds(Tile) &&
        (objectId == null || ReferenceEquals(UniqueObject(objectId), Target) && ExactTile(Target.Tile)) &&
        (loadedMap == null || SameLoadedMap(loadedMap, Target));

    internal static bool MatchesIdentity(int requestedTile, int requestedLayer, string requestedId,
        int actualTile, int actualLayer, string actualId) =>
        requestedTile == actualTile && requestedLayer == actualLayer &&
        string.Equals(requestedId, actualId, StringComparison.Ordinal);

    private bool MatchesHit(GlobalTargetInfo hit)
    {
        if (!hit.IsValid || !hit.IsWorldTarget || hit.IsMapTarget || !hit.Tile.Valid || !StillOwnsTarget()) return false;
        // 在实际委托执行前保存值。回调可能移动或移除对象，事后再读 Tile 会改变命中证据。
        actualTileId = hit.Tile.tileId;
        actualLayerId = hit.Tile.Layer.LayerID;
        actualWorldObjectId = hit.WorldObject?.GetUniqueLoadID();
        return ReferenceEquals(hit.WorldObject, Target) && ReferenceEquals(hit.Tile.Layer, layer) &&
            MatchesIdentity(Tile.tileId, layer.LayerID, objectId, actualTileId.Value, actualLayerId.Value, actualWorldObjectId);
    }

    internal static bool PointerBlocked(Vector2 position)
    {
        if (Mouse.IsInputBlockedNow || !new Rect(0, 0, UI.screenWidth, UI.screenHeight).Contains(position) ||
            Find.WindowStack.GetWindowAt(position) != null || Find.WindowStack.Windows.Any(w => w.absorbInputAroundWindow) ||
            Messages.CollidesWithAnyMessage(new Rect(position.x, position.y, 1f, 1f), out _)) return true;
        // TargeterOnGUI 的取消按钮可先于低优先级目标输入消费点击，保守排除它的绘制区域。
        if (new Rect(UI.screenWidth / 2f - 84f, UI.screenHeight - 100f, 168f, 60f).Contains(position)) return true;
        if (Find.UIRoot.screenshotMode.FiltersCurrentEvent) return false;
        // 世界界面的底部操作区、右侧控件和殖民者栏均能先于目标器消费点击。
        return Find.ColonistBar.TryGetEntryAt(position, out _) || position.x >= UI.screenWidth - GlobalControls.Width - 100f ||
            position.y >= UI.screenHeight - Mathf.Max(35f, GizmoGridDrawer.HeightDrawnRecently);
    }

    internal object Receipt(bool ranOriginal, bool consumed, Vector2 screen, Vector2 pointer)
    {
        var owner = MapTargeterIdentity.Owner;
        string afterSession = WorldTargeterIdentity.ForOwner(owner);
        bool accepted = Trace.Validation == true && Trace.ActionResult == true && Trace.StopObserved &&
            (owner == "none" || (owner == "map" || owner == "world") && afterSession != null && afterSession != sessionId);
        bool rejected = !Trace.StopObserved && owner == "world" && afterSession == sessionId &&
            (Trace.ValidatorPresent == true && Trace.Validation == false && Trace.ActionResult == null ||
                Trace.Validation == true && Trace.ActionResult == false);
        bool readable = GenericTargeterInput.TargeterStateReadable;
        bool verified = readable && ranOriginal && consumed && ReferenceEquals(game, Current.Game) && ReferenceEquals(world, game.World) &&
            Trace.Hit && Trace.ValidatorPresent.HasValue && actualTileId.HasValue && actualLayerId.HasValue && (accepted || rejected);
        var worldSelection = new
        {
            success = verified, command = "click_world_target", gameId = ScenarioIdentity.GameId(game), owner = "world", sessionId,
            requestedTileId = Tile.tileId, requestedLayerId = layer.LayerID, requestedWorldObjectId = objectId,
            actualTileId, actualLayerId, actualWorldObjectId, hit = Trace.Hit, consumed,
            validatorPresent = Trace.ValidatorPresent, validation = Trace.Validation, actionResult = Trace.ActionResult,
            stopObserved = Trace.StopObserved, accepted = verified ? (bool?)accepted : null,
            targeterStateReadable = readable,
            beforeWorldTargeting = true, beforeMapTargeting = false, afterOwner = owner, afterSessionId = afterSession,
            afterMapId = owner == "map" ? MapTargeterIdentity.CurrentMapId : null,
            afterWorldTargeting = MapTargeterIdentity.WorldTargeter?.IsTargeting,
            afterMapTargeting = MapTargeterIdentity.MapTargeter?.IsTargeting ?? false,
            error = verified ? null : new { code = "WorldTargetEvidenceIncomplete", message = "Hit, vanilla branches, consumed event and observed successor must agree." }
        };
        if (loadedMap == null) return worldSelection;
        bool chosen = verified && accepted && owner != "world";
        return new
        {
            success = chosen, command = "choose_loaded_world_map", mapId = loadedMap.GetUniqueLoadID(),
            worldObjectId = objectId, tile = Tile.ToString(), worldSelection,
            screenX = screen.x, screenY = screen.y, mousePositionOnUiX = pointer.x, mousePositionOnUiY = pointer.y,
            worldTargetingBefore = true, worldTargetingAfter = worldSelection.afterWorldTargeting,
            mapTargetingAfter = worldSelection.afterMapTargeting, verified = chosen,
            verification = chosen ? "Vanilla accepted the exact loaded map parent and ended the observed world targeting stage." : null,
            error = chosen ? null : new { code = "WorldTargetRejected", message = "The loaded map choice requires a verified acceptance and an ended world targeter." }
        };
    }
}

[HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(WorldTargeter), "CurrentTargetUnderMouse")]
internal static class WorldTargetPointerHooks
{
    private static bool matched;
    internal static bool Installed =>
        matched && Harmony.GetPatchInfo(AccessTools.Method(typeof(WorldTargeter), "CurrentTargetUnderMouse"))?.Transpilers.Any(
            p => p.PatchMethod.DeclaringType == typeof(WorldTargetPointerHooks)) == true &&
        Harmony.GetPatchInfo(AccessTools.PropertyGetter(typeof(UI), nameof(UI.MousePositionOnUI)))?.Prefixes.Any(
            p => p.PatchMethod.DeclaringType == typeof(UiMousePositionOnUiGenericWorldTargetPatch)) == true;

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var mouseTile = AccessTools.Method(typeof(GenWorld), nameof(GenWorld.MouseTile), new[] { typeof(bool) });
        matched = mouseTile != null && code.Count(i => i.Calls(mouseTile)) == 1;
        if (matched)
        {
            var call = code.Single(i => i.Calls(mouseTile));
            call.opcode = OpCodes.Call;
            call.operand = AccessTools.Method(typeof(WorldTargetPointerHooks), nameof(ReadTile));
        }
        return code;
    }

    // MouseTile 按帧和层缓存。仅在本次原版目标解析点按注入指针执行相同的原版射线检测。
    private static PlanetTile ReadTile(bool snapToExpandableWorldObjects) =>
        WorldTargeterEvidence.Active is { Hit: false }
            ? GenWorld.TileAt(UI.MousePositionOnUI, snapToExpandableWorldObjects)
            : GenWorld.MouseTile(snapToExpandableWorldObjects);
}
