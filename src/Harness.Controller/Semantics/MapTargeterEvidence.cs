using RimWorldAutoTestHarness.Controller.Bridge;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class MapTargeterEvidence
    {
        internal static bool HasOwner(JsonObject state, string owner)
        {
            return state != null && state.FirstDuplicateName() == null && GetBool(state, "success") == true && GetString(state, "owner") == owner &&
                GetBool(state, "mapTargeting") == (owner == "map") &&
                GetBool(state, "worldTargeting") == (owner == "world") &&
                GetBool(state, "anyTargeting") == (owner != "none");
        }

        internal static void RequireMapSession(JsonObject state, string expectedMap, string expectedSession)
        {
            if (!HasOwner(state, "map"))
                throw new SemanticException(SemanticErrorKind.TargeterNotActive,
                    "Map target selection requires exclusive ownership by the active map targeter.", state);
            string map = GetString(state, "mapId");
            string session = GetString(state, "sessionId");
            if (string.IsNullOrWhiteSpace(GetString(state, "gameId")) ||
                string.IsNullOrWhiteSpace(map) || string.IsNullOrWhiteSpace(session) ||
                (expectedMap != null && expectedMap != map) ||
                (expectedSession != null && expectedSession != session))
                throw new SemanticException(SemanticErrorKind.TargeterVerificationFailed,
                    "The map or targeter session is missing or differs from the requested identity.", state);
        }

        internal static JsonObject VerifyClick(
            JsonObject before, JsonObject bridge, JsonObject after, string mapId, string sessionId,
            int? x, int? z, string entityId, bool expectedAccepted)
        {
            RequireMapSession(before, mapId, sessionId);
            JsonObject result = Evidence(before, bridge, after);
            bool? continues = GetBool(bridge, "continuesTargeting");
            string next = GetString(bridge, "afterSessionId");
            if (string.IsNullOrWhiteSpace(mapId) || string.IsNullOrWhiteSpace(sessionId) ||
                bridge.FirstDuplicateName() != null || GetBool(bridge, "success") != true ||
                GetString(bridge, "command") != "click_map_target_cell" ||
                GetString(bridge, "mapId") != mapId || GetString(bridge, "sessionId") != sessionId ||
                !SameGame(before, bridge, after) || !MatchesTarget(bridge, x, z, entityId) || GetBool(bridge, "inputConsumed") != true ||
                GetBool(bridge, "validationPassed") != expectedAccepted || GetBool(bridge, "completedBranch") != expectedAccepted ||
                GetBool(bridge, "accepted") != expectedAccepted ||
                GetBool(bridge, "actionEffectVerified") != false || !continues.HasValue)
                throw Verification("Missing or inconsistent target identity, input, validation or acceptance evidence.", result);

            // 拒绝须停留在同一次选点；继续选择须能读回另一阶段。
            if (continues.Value)
            {
                if (!HasOwner(after, "map") || GetString(after, "mapId") != mapId ||
                    string.IsNullOrWhiteSpace(next) || GetString(after, "sessionId") != next ||
                    (expectedAccepted ? next == sessionId : next != sessionId))
                    throw Verification("The observed selection stage does not match the targeter's receipt.", result);
            }
            else if (!expectedAccepted || GetString(after, "mapId") != mapId || !IsExplicitNull(bridge, "afterSessionId") ||
                !IsExplicitNull(after, "sessionId") || !HasOwner(after, "none"))
            {
                throw Verification("The delivered input and the subsequent inactive map targeter disagree.", result);
            }

            result.Add("success", true);
            result.Add("command", "click_map_target_cell");
            result.Add("mapId", mapId);
            result.Add("sessionId", sessionId);
            result.Add("owner", "map");
            if (entityId == null)
            {
                result.Add("x", x.Value);
                result.Add("z", z.Value);
            }
            else result.Add("entityId", entityId);
            result.Add("expectedAccepted", expectedAccepted);
            result.Add("accepted", expectedAccepted);
            result.Add("continuesTargeting", continues.Value);
            result.Add("afterSessionId", next);
            result.Add("afterOwner", GetString(after, "owner"));
            result.Add("actionEffectVerified", false);
            result.Add("freshResolved", true);
            return result;
        }

        private static bool MatchesTarget(JsonObject bridge, int? x, int? z, string entityId)
        {
            int? actualX = GetInt(bridge, "actualX");
            int? actualZ = GetInt(bridge, "actualZ");
            if (!actualX.HasValue || !actualZ.HasValue || actualX < 0 || actualZ < 0) return false;
            if (entityId == null)
                return x.HasValue && z.HasValue && GetInt(bridge, "requestedX") == x &&
                    GetInt(bridge, "requestedZ") == z && actualX == x && actualZ == z &&
                    IsExplicitNull(bridge, "requestedEntityId") && IsExplicitNull(bridge, "actualEntityId");
            return !string.IsNullOrWhiteSpace(entityId) && !x.HasValue && !z.HasValue &&
                GetString(bridge, "requestedEntityId") == entityId && GetString(bridge, "actualEntityId") == entityId &&
                IsExplicitNull(bridge, "requestedX") && IsExplicitNull(bridge, "requestedZ");
        }

        internal static JsonObject VerifyCancel(JsonObject before, JsonObject bridge, JsonObject after)
        {
            JsonObject result = Evidence(before, bridge, after);
            string owner = GetString(before, "owner");
            bool map = owner == "map";
            if (map) RequireMapSession(before, null, null);
            else WorldTargeterEvidence.RequireWorldSession(before, null);
            if (bridge == null || bridge.FirstDuplicateName() != null ||
                GetString(bridge, "command") != "cancel_current_targeter" ||
                GetBool(bridge, "success") != true || GetBool(bridge, "changed") != true ||
                GetString(bridge, "owner") != owner || GetString(bridge, "afterOwner") != "none" ||
                GetBool(bridge, "beforeMapTargeting") != map || GetBool(bridge, "beforeWorldTargeting") != !map ||
                GetBool(bridge, "afterMapTargeting") != false || GetBool(bridge, "afterWorldTargeting") != false ||
                !IsExplicitNull(bridge, "afterSessionId") || !HasOwner(after, "none") || !IsExplicitNull(after, "sessionId"))
                throw Verification("Cancellation requires an acknowledged change of input owner and a fresh inactive state.", result);
            if (!SameGame(before, bridge, after) || GetString(bridge, "sessionId") != GetString(before, "sessionId") ||
                (!map && (GetBool(bridge, "stopObserved") != true || GetBool(bridge, "targeterStateReadable") != true ||
                    GetBool(after, "targeterStateReadable") != true)) ||
                (map && (GetString(bridge, "mapId") != GetString(before, "mapId") ||
                    GetString(after, "mapId") != GetString(before, "mapId"))))
                throw Verification("The cancelled targeter differs from the bound game or session, or its stop was not confirmed.", result);
            result.Add("command", "cancel_current_targeter");
            result.Add("owner", owner);
            result.Add("afterOwner", GetString(after, "owner"));
            result.Add("mapId", GetString(before, "mapId"));
            result.Add("sessionId", GetString(before, "sessionId"));
            result.Add("afterSessionId", GetString(after, "sessionId"));
            result.Add("success", true);
            result.Add("changed", true);
            result.Add("freshResolved", true);
            result.Add("bridgeReportedSuccess", true);
            return result;
        }

        internal static bool SameGame(JsonObject before, JsonObject bridge, JsonObject after)
        {
            string id = GetString(before, "gameId");
            return !string.IsNullOrWhiteSpace(id) && id == GetString(bridge, "gameId") && id == GetString(after, "gameId");
        }

        internal static bool IsExplicitNull(JsonObject obj, string name)
        {
            return obj.TryGet(name, out JsonValue value) && value.IsNull;
        }

        internal static JsonObject Evidence(JsonObject before, JsonObject bridge, JsonObject after)
        {
            var details = new JsonObject();
            details.Add("before", before);
            details.Add("bridge", bridge);
            details.Add("after", after);
            return details;
        }

        internal static SemanticException Verification(string message, JsonObject details)
        {
            return new SemanticException(SemanticErrorKind.TargeterVerificationFailed, message, details);
        }
    }
}
