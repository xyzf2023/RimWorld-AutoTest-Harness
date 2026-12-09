using RimWorldAutoTestHarness.Controller.Bridge;
using static RimWorldAutoTestHarness.Controller.Semantics.MapTargeterEvidence;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class WorldTargeterEvidence
    {
        internal static bool HasWorldSession(JsonObject state)
        {
            return HasOwner(state, "world") && GetBool(state, "targeterStateReadable") == true &&
                !string.IsNullOrWhiteSpace(GetString(state, "gameId")) &&
                !string.IsNullOrWhiteSpace(GetString(state, "sessionId"));
        }

        internal static void RequireWorldSession(JsonObject state, string expectedSession)
        {
            if (!HasOwner(state, "world") || GetBool(state, "targeterStateReadable") != true)
                throw new SemanticException(SemanticErrorKind.TargeterNotActive,
                    "World target selection requires exclusive world targeter ownership.", state);
            string session = GetString(state, "sessionId");
            if (!HasWorldSession(state) || (expectedSession != null && expectedSession != session))
                throw Verification("The world targeter's game or stage is missing or stale.", state);
        }

        internal static void RequireSelector(int? tileId, int? layerId, string worldObjectId)
        {
            if (worldObjectId == null
                ? tileId.HasValue && tileId >= 0 && layerId.HasValue && layerId >= 0
                : !string.IsNullOrWhiteSpace(worldObjectId) && !tileId.HasValue && !layerId.HasValue)
                return;
            throw new SemanticException(SemanticErrorKind.TargeterVerificationFailed,
                "Specify a nonnegative tileId and layerId together, or an exact worldObjectId.");
        }

        internal static JsonObject VerifyClick(
            JsonObject before, JsonObject bridge, JsonObject after, string sessionId,
            int? tileId, int? layerId, string worldObjectId, bool expectedAccepted)
        {
            RequireWorldSession(before, sessionId);
            RequireSelector(tileId, layerId, worldObjectId);
            JsonObject result = Evidence(before, bridge, after);
            if (string.IsNullOrWhiteSpace(sessionId) || bridge == null || bridge.FirstDuplicateName() != null ||
                GetBool(bridge, "success") != true || GetString(bridge, "command") != "click_world_target" ||
                GetBool(bridge, "targeterStateReadable") != true || GetBool(after, "targeterStateReadable") != true ||
                GetString(bridge, "owner") != "world" || GetString(bridge, "sessionId") != sessionId ||
                GetBool(bridge, "beforeWorldTargeting") != true || GetBool(bridge, "beforeMapTargeting") != false ||
                !SameGame(before, bridge, after) || GetBool(bridge, "hit") != true ||
                GetBool(bridge, "consumed") != true || !MatchesTarget(bridge, tileId, layerId, worldObjectId))
                throw Verification("The delivered world input does not identify the requested game, session and target.", result);
            if (!MatchesOutcome(bridge, expectedAccepted))
                throw Verification("The world targeter's validation, action return and stop evidence disagree.", result);

            string nextOwner = GetString(bridge, "afterOwner");
            string next = GetString(bridge, "afterSessionId");
            if (!MatchesSuccessor(bridge, after, sessionId, nextOwner, next, expectedAccepted))
                throw Verification("The fresh targeter state does not confirm the reported world selection stage.", result);

            result.Add("success", true);
            result.Add("command", "click_world_target");
            result.Add("owner", "world");
            result.Add("gameId", GetString(before, "gameId"));
            result.Add("sessionId", sessionId);
            result.Add("tileId", GetInt(bridge, "actualTileId").Value);
            result.Add("layerId", GetInt(bridge, "actualLayerId").Value);
            result.Add("worldObjectId", worldObjectId);
            result.Add("expectedAccepted", expectedAccepted);
            result.Add("accepted", expectedAccepted);
            result.Add("continuesTargeting", nextOwner != "none");
            result.Add("afterOwner", nextOwner);
            result.Add("afterSessionId", next);
            result.Add("freshResolved", true);
            result.Add("actionEffectVerified", false);
            return result;
        }

        private static bool MatchesTarget(JsonObject bridge, int? tileId, int? layerId, string worldObjectId)
        {
            // 对象同样绑定投递前解析的层和地块，以排除同格错对象及投递期间的移动。
            int? requestedTile = GetInt(bridge, "requestedTileId");
            int? requestedLayer = GetInt(bridge, "requestedLayerId");
            if (!requestedTile.HasValue || requestedTile < 0 || !requestedLayer.HasValue || requestedLayer < 0 ||
                GetInt(bridge, "actualTileId") != requestedTile || GetInt(bridge, "actualLayerId") != requestedLayer)
                return false;
            if (worldObjectId != null)
                return GetString(bridge, "requestedWorldObjectId") == worldObjectId &&
                    GetString(bridge, "actualWorldObjectId") == worldObjectId;
            return requestedTile == tileId && requestedLayer == layerId &&
                IsExplicitNull(bridge, "requestedWorldObjectId") && IsExplicitNull(bridge, "actualWorldObjectId");
        }

        private static bool MatchesOutcome(JsonObject bridge, bool accepted)
        {
            bool? validator = GetBool(bridge, "validatorPresent");
            bool? validation = GetBool(bridge, "validation");
            if (!validator.HasValue || !validation.HasValue ||
                GetBool(bridge, "accepted") != accepted || GetBool(bridge, "stopObserved") != accepted)
                return false;
            // 无验证器等价于允许调用动作；验证器拒绝时，动作返回必须明确为空。
            return validation.Value
                ? GetBool(bridge, "actionResult") == accepted
                : validator.Value && !accepted && IsExplicitNull(bridge, "actionResult");
        }

        private static bool MatchesSuccessor(
            JsonObject bridge, JsonObject after, string sessionId, string owner, string next, bool accepted)
        {
            if ((owner != "world" && owner != "none" && owner != "map") || !HasOwner(after, owner) ||
                GetBool(bridge, "afterWorldTargeting") != (owner == "world") ||
                GetBool(bridge, "afterMapTargeting") != (owner == "map"))
                return false;
            if (owner == "none")
                return accepted && IsExplicitNull(bridge, "afterSessionId") && IsExplicitNull(after, "sessionId");
            if (string.IsNullOrWhiteSpace(next) || GetString(after, "sessionId") != next)
                return false;
            if (!accepted) return owner == "world" && next == sessionId;
            if (next == sessionId) return false;
            return owner != "map" || (!string.IsNullOrWhiteSpace(GetString(after, "mapId")) &&
                GetString(bridge, "afterMapId") == GetString(after, "mapId"));
        }
    }
}
