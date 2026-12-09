using System;
using System.Linq;
using RimWorld;
using RimWorldAutoTestHarness.Runtime.Environment;
using Verse;

namespace RimWorldAutoTestHarness.Tools.OwnedResources;

internal static class CorpseFixture
{
    [NativeTool("rimautotest/spawn_corpse")]
    public static object Spawn(string mapId, string pawnKindDefName, int x, int z)
    {
        var map = Current.ProgramState == ProgramState.Playing && Current.Game != null ? Find.CurrentMap : null;
        var ticks = map == null ? null : Find.TickManager;
        if (map == null || mapId != map.GetUniqueLoadID() || ticks?.Paused != true)
            throw new InvalidOperationException("Spawning a corpse fixture requires the specified map to be current and paused.");

        PawnKindDef kind = PawnFixture.ResolveKind(pawnKindDefName);
        ThingDef def = kind.RaceProps.corpseDef;
        if (def?.thingClass == null || !typeof(Corpse).IsAssignableFrom(def.thingClass) || !def.destroyable)
            throw new ArgumentException($"PawnKindDef '{pawnKindDefName}' has no destroyable corpse Def.");

        var cell = new IntVec3(x, 0, z);
        if (!GenAdj.CellsOccupiedBy(cell, def.defaultPlacingRot, def.Size).All(pos =>
            pos.InBounds(map) && pos.Standable(map) && !pos.Fogged(map) && pos.GetThingList(map).Count == 0))
            throw new InvalidOperationException($"Corpse placement ({x}, {z}) requires an in-bounds, visible, empty footprint.");

        Faction player = Faction.OfPlayer ?? throw new InvalidOperationException("The player faction is unavailable.");
        Faction faction = kind.RaceProps.IsMechanoid
            ? Faction.OfMechanoids ?? throw new InvalidOperationException("The mechanoid faction is unavailable.")
            : null;
        int tick = ticks.TicksGame;
        Pawn pawn = null;
        Corpse corpse = null;
        try
        {
            // 生成时死亡，避免先让活体入图触发岗位、袭击或现场死亡效果。
            pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction, tile: map.Tile,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false, forceDead: true));
            corpse = pawn?.Corpse;
            if (pawn?.Dead != true || pawn.kindDef != kind || corpse?.def != def || corpse.InnerPawn != pawn ||
                corpse.Destroyed || corpse.Spawned || corpse.holdingOwner != null || corpse.GetComp<CompForbiddable>() == null)
                throw new InvalidOperationException($"PawnKindDef '{pawnKindDefName}' did not generate a usable corpse.");

            if (!GenPlace.TryPlaceThing(corpse, cell, map, ThingPlaceMode.Direct, out Thing placed) || placed != corpse)
                throw new InvalidOperationException("The generated corpse was not placed as a distinct Thing.");

            corpse.SetForbidden(true);
            string thingId = corpse.GetUniqueLoadID();
            string pawnId = pawn.GetUniqueLoadID();
            if (!corpse.Spawned || corpse.Destroyed || corpse.Map != map || corpse.Position != cell ||
                !map.listerThings.AllThings.Contains(corpse) || !corpse.IsForbidden(player) ||
                string.IsNullOrWhiteSpace(thingId) || string.IsNullOrWhiteSpace(pawnId) ||
                ticks.TicksGame != tick || Find.CurrentMap != map)
                throw new InvalidOperationException("The corpse could not be verified at the requested cell and tick.");

            return new { success = true, mapId, pawnKindDefName, thingId, pawnId, defName = def.defName,
                dead = pawn.Dead, forbidden = true, position = new { x, z }, gameTick = tick };
        }
        catch (Exception failure)
        {
            try
            {
                if (corpse != null && !corpse.Destroyed)
                {
                    corpse.Destroy(DestroyMode.Vanish);
                    if (!corpse.Destroyed || corpse.Spawned)
                        throw new InvalidOperationException("Could not remove the failed corpse fixture.");
                }
                else if (pawn != null && !pawn.Destroyed)
                {
                    pawn.Destroy(DestroyMode.Vanish);
                    if (!pawn.Destroyed)
                        throw new InvalidOperationException("Could not remove the failed corpse fixture's pawn.");
                }
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("Corpse setup failed and could not remove its fixture.", failure, cleanupFailure);
            }
            throw;
        }
        finally
        {
            // 原版的死亡通知可能改变速度，离开前恢复进入时的暂停状态。
            if (Current.Game?.tickManager == ticks && !ticks.Paused) ticks.CurTimeSpeed = TimeSpeed.Paused;
        }
    }
}
