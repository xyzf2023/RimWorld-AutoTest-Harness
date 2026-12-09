using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class PawnReachabilitySemanticService
    {
        public static async Task<JsonObject> CheckAsync(
            IGameRuntime runtime,
            string pawnId,
            int x,
            int z,
            string pathEndMode,
            string danger,
            CancellationToken cancellationToken)
        {
            IPawnReachabilityRuntime reachability =
                AgentPawnReachabilityRuntime.Resolve(runtime);
            JsonValue raw = await reachability.CheckPawnReachabilityAsync(
                pawnId,
                x,
                z,
                pathEndMode,
                danger,
                cancellationToken);
            JsonObject result = SemanticJson.ResultObject(raw, "check_pawn_reachability returned a non-object result.");
            bool? success = SemanticJson.GetBool(result, "success");
            if (success != true)
            {
                JsonObject error = SemanticJson.GetObject(result, "error");
                string detail = SemanticJson.GetString(error, "message");
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    string.IsNullOrEmpty(detail)
                        ? "Pawn reachability observation failed."
                        : detail,
                    result);
            }

            // Fail-closed contract: every field must be present and exact.
            // No implicit defaults, no fresh ?? true fallback.
            string returnedPawnId = SemanticJson.GetString(result, "pawnId");
            if (string.IsNullOrEmpty(returnedPawnId) ||
                !string.Equals(returnedPawnId, pawnId, StringComparison.Ordinal))
            {
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Pawn reachability returned a different pawnId than requested.",
                    result);
            }

            JsonObject target = SemanticJson.GetObject(result, "target");
            if (target == null)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Pawn reachability is missing 'target'.",
                    result);
            int? targetX = SemanticJson.GetInt(target, "x");
            int? targetZ = SemanticJson.GetInt(target, "z");
            if (!targetX.HasValue || !targetZ.HasValue || targetX.Value != x || targetZ.Value != z)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Pawn reachability returned a different target than requested.",
                    result);

            bool? reachable = SemanticJson.GetBool(result, "reachable");
            if (!reachable.HasValue)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Pawn reachability observation is missing boolean 'reachable'.",
                    result);

            bool? fresh = SemanticJson.GetBool(result, "freshObservation");
            if (fresh != true)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Pawn reachability observation is missing or false 'freshObservation'.",
                    result);

            string returnedPathEndMode = SemanticJson.GetString(result, "pathEndMode");
            if (!EnumNormalizedEquals(returnedPathEndMode, pathEndMode))
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Pawn reachability returned pathEndMode '" + returnedPathEndMode +
                    "' instead of the requested '" + pathEndMode + "'.",
                    result);

            string returnedDanger = SemanticJson.GetString(result, "danger");
            if (!EnumNormalizedEquals(returnedDanger, danger))
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Pawn reachability returned danger '" + returnedDanger +
                    "' instead of the requested '" + danger + "'.",
                    result);

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "observation.check_pawn_reachability");
            output.Add("pawnId", returnedPawnId);
            output.Add("target", target);
            output.Add("pathEndMode", returnedPathEndMode);
            output.Add("danger", returnedDanger);
            output.Add("mapId", SemanticJson.GetString(result, "mapId"));
            output.Add("reachable", reachable.Value);
            output.Add("freshObservation", true);
            return output;
        }

        private static bool EnumNormalizedEquals(string returned, string requested)
        {
            if (string.IsNullOrEmpty(returned) || string.IsNullOrEmpty(requested))
                return false;
            return string.Equals(
                returned.Trim(),
                requested.Trim(),
                StringComparison.OrdinalIgnoreCase);
        }
    }
}
