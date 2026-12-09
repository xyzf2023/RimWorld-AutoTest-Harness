using System;
using System.Collections.Generic;
using RimWorldAutoTestHarness.Tools.Probe;
using Verse;
using Verse.AI;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    /// <summary>
    /// Generic read-only vanilla Pawn-to-cell reachability observation. Uses the
    /// vanilla ReachabilityUtility.CanReach extension (region/path-grid based,
    /// TraverseParms.For(pawn) which honours the pawn's own movement capability).
    /// The default PathEndMode.Touch + Danger.Some matches how vanilla
    /// Building_CommsConsole treats a pawn walking to its InteractionCell
    /// (right-click use uses Danger.Some). No reservation, no mutation.
    /// </summary>
    internal static class PawnReachability
    {
        private const int MaxScannedPawns = 4096;

        public static object Check(string pawnId, int x, int z, string pathEndMode, string danger)
        {
            if (string.IsNullOrWhiteSpace(pawnId))
                return Failure("InvalidRequest", "A non-empty pawnId is required.");

            PathEndMode endMode;
            if (!TryParsePathEndMode(pathEndMode, out endMode))
                return Failure("InvalidPathEndMode", "Unsupported PathEndMode '" + pathEndMode + "'. Supported: OnCell, Touch, ClosestTouch, InteractionCell.");

            Danger maxDanger;
            if (!TryParseDanger(danger, out maxDanger))
                return Failure("InvalidDanger", "Unsupported Danger '" + danger + "'. Supported: Unspecified, None, Some, Deadly.");

            try
            {
                Map map = Find.CurrentMap;
                if (map == null)
                    return Failure("CurrentMapUnavailable", "Verse.Find.CurrentMap is null.");

                Pawn pawn = ResolvePawn(map, pawnId);
                if (pawn == null)
                    return Failure("PawnNotFound", "No spawned pawn on the current map has stable id '" + pawnId + "'.");
                if (!pawn.Spawned)
                    return Failure("PawnNotSpawned", "Pawn '" + pawnId + "' is not currently spawned.");
                if (pawn.Map != map)
                    return Failure("PawnMapMismatch", "Pawn '" + pawnId + "' is not on the current map.");

                IntVec3 cell = new IntVec3(x, 0, z);
                if (!cell.InBounds(map))
                    return Failure("TargetCellOutOfBounds", "Target cell (" + x + "," + z + ") is out of bounds on map '" + map.uniqueID + "'.");

                bool reachable = pawn.CanReach(cell, endMode, maxDanger);

                Dictionary<string, object> target = new Dictionary<string, object>(StringComparer.Ordinal);
                target["x"] = x;
                target["z"] = z;

                Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
                result["success"] = true;
                result["pawnId"] = pawnId;
                result["target"] = target;
                result["pathEndMode"] = endMode.ToString();
                result["danger"] = maxDanger.ToString();
                result["mapId"] = "Map_" + map.uniqueID;
                result["reachable"] = reachable;
                result["freshObservation"] = true;
                result["verification"] = "Vanilla ReachabilityUtility.CanReach(pawn, cell, " + endMode + ", " + maxDanger + ") over the pawn's own TraverseParms.";
                return result;
            }
            catch (Exception ex)
            {
                return Failure("ObservationFailed", ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static Pawn ResolvePawn(Map map, string pawnId)
        {
            int scanned = 0;
            foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
            {
                if (scanned++ >= MaxScannedPawns) break;
                if (pawn == null) continue;
                string id;
                try
                {
                    id = ProbeStableId.Read(pawn);
                }
                catch (Exception)
                {
                    continue;
                }
                if (string.Equals(id, pawnId, StringComparison.Ordinal))
                    return pawn;
            }
            return null;
        }

        private static bool TryParsePathEndMode(string value, out PathEndMode mode)
        {
            mode = PathEndMode.Touch;
            if (string.IsNullOrWhiteSpace(value)) return true;
            return Enum.TryParse<PathEndMode>(value, true, out mode);
        }

        private static bool TryParseDanger(string value, out Danger danger)
        {
            danger = Danger.Some;
            if (string.IsNullOrWhiteSpace(value)) return true;
            return Enum.TryParse<Danger>(value, true, out danger);
        }

        private static Dictionary<string, object> Failure(string code, string message)
        {
            Dictionary<string, object> error = new Dictionary<string, object>(StringComparer.Ordinal);
            error["code"] = code;
            error["message"] = message;
            Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
            result["success"] = false;
            result["error"] = error;
            return result;
        }
    }
}
