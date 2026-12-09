using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimWorldAutoTestHarness.Tools.UiInput;

internal static class MapTargeterInput
{
    internal sealed class Click
    {
        internal string MapId, SessionId, EntityId, ActualEntityId;
        internal int? X, Z, ActualX, ActualZ;
        internal Game Game;
        internal Map Map;
        internal Targeter Targeter;
        internal Thing Entity;
        internal IntVec3 Cell;
        internal long Deadline;
        internal CancellationToken Token;
        internal readonly TaskCompletionSource<object> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Event Previous;
        internal Vector2 Pointer;
        internal bool Hit, Ordering, OrderStarted, OrderReturned, ActionStarted, CompletedBranch, PreviousStopFlag;
        internal bool? Validation;
        internal string AfterSession;
        internal bool AfterActive, Consumed;

        internal object Receipt(string errorCode = null, string message = null) => new
        {
            success = errorCode == null, command = "click_map_target_cell", mapId = MapId, sessionId = SessionId,
            gameId = ScenarioIdentity.GameId(Game),
            requestedX = X, requestedZ = Z, requestedEntityId = EntityId,
            actualX = ActualX, actualZ = ActualZ, actualEntityId = ActualEntityId,
            inputConsumed = Consumed, validationPassed = Validation, completedBranch = CompletedBranch,
            orderCallReturned = OrderReturned,
            accepted = errorCode == null ? (bool?)CompletedBranch : null,
            continuesTargeting = AfterActive, afterSessionId = AfterSession, actionEffectVerified = false,
            error = errorCode == null ? null : new { code = errorCode, message }
        };

        internal bool SameOwner() => ReferenceEquals(Game, Current.Game) && ReferenceEquals(Map, Find.CurrentMap) &&
            ReferenceEquals(Targeter, MapTargeterIdentity.MapTargeter) && MapTargeterIdentity.Owner == "map" &&
            MapTargeterIdentity.CurrentMapId == MapId && MapTargeterIdentity.SessionId(Targeter) == SessionId;

        internal bool EntityStillMatches() => Entity == null || Entity.Spawned && !Entity.Destroyed &&
            Entity.Map == Map && Entity.Position == Cell && Entity.GetUniqueLoadID() == EntityId;
    }

    // 仅在当前主线程的一次原版 IMGUI 调用内改变指针。取消与截止判断也在主线程完成。
    private static Click pending;
    [ThreadStatic] internal static Click Active;

    internal static Task<object> Request(string mapId, string sessionId, int? x, int? z, string entityId,
        int timeoutMs, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var click = new Click { MapId = mapId, SessionId = sessionId, X = x, Z = z, EntityId = entityId,
            Game = Current.Game, Map = Current.Game?.CurrentMap, Targeter = MapTargeterIdentity.MapTargeter, Deadline = Environment.TickCount64 + timeoutMs, Token = token };
        Task<object> Fail(string code, string message) => Task.FromResult(click.Receipt(code, message));
        if (string.IsNullOrWhiteSpace(mapId) || string.IsNullOrWhiteSpace(sessionId) || timeoutMs is < 250 or > 60000 ||
            x.HasValue != z.HasValue || x.HasValue == (entityId != null) || entityId != null && string.IsNullOrWhiteSpace(entityId))
            return Fail("InvalidMapTarget", "Supply a map, a stage and exactly one cell or entity selector.");
        if (pending != null || Active != null)
            return Fail("MapInputBusy", "A targeter input is already pending.");
        if (!VanillaToolCatalog.Playable || Waylith.EngineApplication.Instance?.Headless != false)
            return Fail("MapInputUnsupported", "Map target input requires a playable rendered map.");
        if (!click.SameOwner())
            return Fail("StaleMapTargeter", "The requested map and targeting stage do not own map input.");
        if (entityId != null)
        {
            var matches = click.Map.listerThings.AllThings.Where(t => t.Spawned && !t.Destroyed &&
                t.Map == click.Map && t.GetUniqueLoadID() == entityId).Take(2).ToArray();
            if (matches.Length != 1)
                return Fail("MapTargetEntityUnavailable", "Expected one spawned entity with that exact map and ID.");
            click.Entity = matches[0];
            click.Cell = click.Entity.Position;
        }
        else click.Cell = new IntVec3(x.Value, 0, z.Value);
        if (!click.Cell.InBounds(click.Map)) return Fail("MapTargetOutOfBounds", "Cell is outside the requested map.");
        GenericUiTextInput.EnsurePatchesInstalled();
        if (!MapTargeterEvidence.Ready)
            return Fail("MapInputUnsupported", "The targeting validation and action branches could not be instrumented.");
        if (!new Rect(0, 0, UI.screenWidth, UI.screenHeight).Contains(click.Cell.ToVector3Shifted().MapToUIPosition()))
            CameraJumper.TryJump(click.Cell, click.Map, CameraJumper.MovementMode.Cut);
        pending = click;
        return click.Completion.Task;
    }

    internal static void Update()
    {
        var click = pending;
        if (click == null) return;
        if (click.Token.IsCancellationRequested) click.Completion.TrySetCanceled(click.Token);
        else if (Environment.TickCount64 >= click.Deadline)
            click.Completion.TrySetResult(click.Receipt("MapTargetInputTimeout", "No eligible rendered targeter pass before deadline."));
        else if (!click.SameOwner())
            click.Completion.TrySetResult(click.Receipt("StaleMapTargeter", "Map input ownership or stage changed before dispatch."));
        else return;
        pending = null;
    }

    internal sealed class Refused : Exception
    {
        internal readonly string Code;
        internal Refused(string code, string message) : base(message) { Code = code; }
    }

    internal static void Begin(Targeter targeter, ref Click state)
    {
        if (pending == null || Event.current?.type != EventType.Repaint) return;
        Update();
        var click = pending;
        if (click == null || !ReferenceEquals(targeter, click.Targeter)) return;
        pending = null;
        try
        {
            if (!MapTargeterEvidence.Ready || !VanillaToolCatalog.Playable || !click.SameOwner())
                throw new Refused("StaleMapTargeter", "The observed map and targeting stage must still own the pointer.");
            if (!click.EntityStillMatches())
                throw new Refused("MapTargetEntityStale", "The original spawned entity moved, disappeared, or changed map.");
            if (Find.DesignatorManager.SelectedDesignator != null || Find.Selector.dragBox.active ||
                targeter.targetingSourceAdditionalPawns?.Count > 0 || targeter.targetingSource?.CasterIsPawn == false)
                throw new Refused("MapInputUnsupported", "A conflicting input owner, multiple sources or non-pawn order cannot be verified.");
            Vector2 screen = click.Cell.ToVector3Shifted().MapToUIPosition();
            if (MapHudMayCover(screen))
                throw new Refused("MapHudOverlap", "The projected position overlaps the map HUD or its reserved input area.");
            if (!new Rect(0, 0, UI.screenWidth, UI.screenHeight).Contains(screen) || click.Cell.Fogged(click.Map) ||
                Find.WindowStack.GetWindowAt(screen) != null || Find.WindowStack.Windows.Any(w => w.absorbInputAroundWindow) ||
                Find.ColonistBar.TryGetEntryAt(screen, out _))
                throw new Refused("MapTargetOccluded", "The requested map position is off-screen, obscured, or fogged.");
            click.Previous = Event.current;
            click.Pointer = new Vector2(screen.x, UI.screenHeight - screen.y);
            var injected = new Event(click.Previous) { type = EventType.MouseDown, button = 0, clickCount = 1,
                modifiers = EventModifiers.None, mousePosition = screen };
            state = Active = click;
            Event.current = injected;
            if (UI.MouseCell() != click.Cell) throw new Refused("MapPointerMismatch", "Projected pointer missed the requested cell.");
        }
        catch (Exception ex)
        {
            if (state != null) { Event.current = click.Previous; Active = state = null; }
            click.Completion.TrySetResult(click.Receipt((ex as Refused)?.Code ?? "MapTargetInputError", ex.Message));
        }
    }

    private static bool MapHudMayCover(Vector2 screen)
    {
        if (Messages.CollidesWithAnyMessage(new Rect(screen.x, screen.y, 1f, 1f), out _)) return true;
        if (Find.UIRoot.screenshotMode.FiltersCurrentEvent) return false;
        // HandleMapClicks 在 HUD 之后执行。按原版布局保守排除左右栏及本帧绘制的底部命令区。
        const float resourceReadoutRight = 126f;
        const float controlsAndAlertsWidth = GlobalControls.Width + 100f;
        return screen.x <= resourceReadoutRight || screen.x >= UI.screenWidth - controlsAndAlertsWidth ||
            screen.y >= UI.screenHeight - Mathf.Max(35f, GizmoGridDrawer.HeightDrawnRecently);
    }

    internal static void CheckHit(LocalTargetInfo hit)
    {
        var click = Active;
        if (click == null) return;
        click.ActualEntityId = hit.Thing?.GetUniqueLoadID();
        click.ActualX = hit.IsValid ? hit.Cell.x : null;
        click.ActualZ = hit.IsValid ? hit.Cell.z : null;
        if (!click.SameOwner())
            throw new Refused("StaleMapTargeter", "Vanilla changed the map or targeting source during input processing.");
        if (!hit.IsValid || hit.Cell != click.Cell || !ReferenceEquals(hit.Thing, click.Entity) ||
            hit.HasThing && (!hit.Thing.Spawned || hit.Thing.Map != click.Map))
            throw new Refused("MapTargetHitMismatch", "Vanilla would consume a different target or no valid target.");
        click.Hit = true;
    }

    internal static Exception Finish(Click click, Exception exception)
    {
        if (click == null || !ReferenceEquals(click, Active)) return exception;
        try
        {
            click.Consumed = Event.current?.type == EventType.Used;
            var after = MapTargeterIdentity.MapTargeter;
            click.AfterActive = after?.IsTargeting == true;
            click.AfterSession = MapTargeterIdentity.SessionId(after);
            bool sameMap = ReferenceEquals(click.Game, Current.Game) && ReferenceEquals(click.Map, Find.CurrentMap);
            bool stageTransition = click.AfterActive
                ? MapTargeterIdentity.Owner == "map" && click.AfterSession != null && click.AfterSession != click.SessionId
                : MapTargeterIdentity.Owner == "none";
            bool accepted = click.Validation == true && click.CompletedBranch && stageTransition;
            bool rejected = click.Validation == false && !click.CompletedBranch && click.SameOwner();
            object receipt = exception != null
                ? click.Receipt((exception as Refused)?.Code ?? "MapTargetInputError", exception.Message)
                : sameMap && click.Hit && click.Consumed && (accepted || rejected) ? click.Receipt()
                : click.Receipt("MapTargetEvidenceIncomplete", "Exact hit, validation, consumed input and stage transition did not agree.");
            click.Completion.TrySetResult(receipt);
        }
        catch (Exception ex) { click.Completion.TrySetResult(click.Receipt("MapTargetEvidenceIncomplete", ex.Message)); }
        finally { Active = null; Event.current = click.Previous; }
        return exception is Refused ? null : exception;
    }
}

[HarmonyPatchCategory(GenericUiTextInput.PatchCategory), HarmonyPatch(typeof(UI), nameof(UI.MousePositionOnUI), MethodType.Getter)]
internal static class MapTargeterPointerPatch
{
    internal static bool Installed =>
        Harmony.GetPatchInfo(AccessTools.PropertyGetter(typeof(UI), nameof(UI.MousePositionOnUI)))?.Prefixes.Any(
            p => p.PatchMethod == AccessTools.Method(typeof(MapTargeterPointerPatch), nameof(Prefix))) == true;

    private static bool Prefix(ref Vector2 __result)
    {
        if (MapTargeterInput.Active is not { } click) return true;
        __result = click.Pointer;
        return false;
    }
}
