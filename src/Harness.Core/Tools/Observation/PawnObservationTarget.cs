using System;
using System.Linq;
using RimWorld;
using RimWorldAutoTestHarness.Runtime.Environment;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    internal static class PawnObservationTarget
    {
        internal static void RequireGame()
        {
            if (Current.ProgramState != ProgramState.Playing || Current.Game?.World?.info == null || Find.TickManager == null)
                throw new InvalidOperationException("An active game is required for pawn observation.");
        }

        // 每次查询均从当前游戏重新定位；已准备但尚未入图的夹具使用相同的身份检查。
        internal static Pawn Resolve(string pawnId, string mapId)
        {
            RequireGame();
            if (string.IsNullOrWhiteSpace(pawnId))
                throw new ArgumentException("An exact pawnId is required.", nameof(pawnId));
            if (mapId != null && !Find.Maps.Any(map => map.GetUniqueLoadID() == mapId))
                throw new InvalidOperationException("Map '" + mapId + "' was not found in the current game.");

            Pawn match = PawnFixture.ResolvePreparedPawn(pawnId);
            foreach (Pawn pawn in PawnsFinder.All_AliveOrDead)
            {
                if (pawn == null || pawn.Destroyed || pawn.GetUniqueLoadID() != pawnId)
                    continue;
                match = VerifyIdentity(pawnId, match, pawn);
            }
            if (match == null)
                throw new InvalidOperationException("Pawn '" + pawnId + "' was not found in the current game.");
            if (mapId != null && match.MapHeld?.GetUniqueLoadID() != mapId)
                throw new InvalidOperationException("Pawn '" + pawnId + "' is not on map '" + mapId + "'.");
            return match;
        }

        // 同一个稳定 ID 可从多个入口读到，但这些入口必须持有同一个 Pawn 引用。
        internal static Pawn VerifyIdentity(string pawnId, Pawn previous, Pawn candidate)
        {
            if (previous != null && !ReferenceEquals(previous, candidate))
                throw new InvalidOperationException("More than one Pawn has the ID '" + pawnId + "'.");
            return candidate;
        }
    }
}
