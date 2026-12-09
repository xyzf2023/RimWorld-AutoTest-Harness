using System;
using RimWorldAutoTestHarness.Controller.Bridge;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.Semantics;

internal static class MainButtonEvidence
{
    internal static bool ValidId(string value) => Guid.TryParseExact(value, "N", out Guid id) &&
        id != Guid.Empty && value == id.ToString("N");

    internal static JsonObject Verify(JsonValue reply, string defName, string operationId, string expectedView, string outcome)
    {
        JsonObject receipt = ResultObject(reply, "Main button receipt is missing.");
        void Require(bool accepted, string reason)
        {
            if (!accepted) throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, reason, receipt);
        }

        Require(receipt.FirstDuplicateName() == null && GetString(receipt, "command") == "activate_main_button" &&
            GetString(receipt, "defName") == defName && GetString(receipt, "operationId") == operationId &&
            GetString(receipt, "expectedView") == expectedView && GetString(receipt, "outcome") == outcome,
            "Main button receipt does not match the request.");
        if (GetBool(receipt, "success") == false)
        {
            JsonObject error = GetObject(receipt, "error");
            Require(error != null && error.FirstDuplicateName() == null && !string.IsNullOrWhiteSpace(GetString(error, "code")) &&
                !string.IsNullOrWhiteSpace(GetString(error, "message")), "Main button rejection has no usable reason.");
            throw new SemanticException(SemanticErrorKind.ActionRejected,
                GetString(error, "code") + ": " + GetString(error, "message"), receipt);
        }
        Require(GetBool(receipt, "success") == true && receipt.TryGet("error", out var failure) && failure.IsNull &&
            GetString(receipt, "actualDefName") == defName && !string.IsNullOrWhiteSpace(GetString(receipt, "workerType")) &&
            GetBool(receipt, "drawMatched") == true && GetBool(receipt, "visible") == true && GetBool(receipt, "disabled") == false &&
            GetBool(receipt, "interfaceReturned") == true && GetInt(receipt, "activationCount") == 1 &&
            GetBool(receipt, "workerReturned") == true && GetBool(receipt, "actionEffectVerified") == false &&
            GetBool(receipt, "dispatchOnlyApplicable") == (outcome == "workerReturned") &&
            GetBool(receipt, "postconditionVerified") == (outcome != "workerReturned"),
            "Missing or inconsistent evidence for the exact, enabled main button and its completed native invocation.");

        string gameId = GetString(receipt, "gameId");
        string returnedView = GetString(receipt, "returnedViewRequest");
        JsonObject before = GetObject(receipt, "before"), after = GetObject(receipt, "after");
        Require(ValidId(gameId) && ValidState(before, gameId) && ValidState(after, gameId) &&
            IsView(returnedView) && ValidTabField(receipt, "returnedOpenTabDefName") &&
            GetInt(after, "tick") >= GetInt(before, "tick") && GetInt(after, "frame") > GetInt(before, "frame") &&
            GetString(before, "view") == expectedView, "Expected ordered UI observations from the same game and starting view.");
        string finalView = GetString(after, "view");
        string firstTab = GetString(before, "openTabDefName"), lastTab = GetString(after, "openTabDefName");
        string returnedTab = GetString(receipt, "returnedOpenTabDefName");
        bool worldRequest = defName == "World" && GetString(before, "requestedView") == expectedView &&
            returnedView == finalView && GetString(after, "requestedView") == finalView;
        bool matched = outcome switch
        {
            "world" => worldRequest && expectedView == "map" && finalView == "world" && returnedTab == null && lastTab == null,
            "map" => worldRequest && expectedView == "world" && finalView == "map" &&
                (firstTab == null || firstTab == "Inspect") &&
                (returnedTab == null || returnedTab == firstTab) && (lastTab == null || lastTab == firstTab),
            "worldTabClosed" => worldRequest && expectedView == "world" && finalView == "world" &&
                firstTab != null && firstTab != "Inspect" && returnedTab == null && lastTab == null,
            "tabOpened" => finalView == expectedView && firstTab != defName && returnedTab == defName && lastTab == defName,
            "tabClosed" => finalView == expectedView && firstTab == defName && returnedTab == null && lastTab == null,
            // 自定义动作的独立业务后继由用例采样，此处只验证真实调用及其返回。
            "workerReturned" => defName != "World",
            _ => false
        };
        Require(matched, "Observed main button successor does not match the requested transition.");
        return receipt;
    }

    private static bool ValidState(JsonObject state, string gameId)
    {
        if (state == null || state.FirstDuplicateName() != null || GetString(state, "gameId") != gameId ||
            !(GetInt(state, "tick") >= 0) || !(GetInt(state, "frame") >= 0)) return false;
        return IsView(GetString(state, "view")) && IsView(GetString(state, "requestedView")) && ValidTabField(state, "openTabDefName");
    }

    private static bool ValidTabField(JsonObject state, string name) => state.TryGet(name, out JsonValue tab) &&
        (tab.IsNull || (tab.IsString && !string.IsNullOrWhiteSpace(tab.AsString())));

    private static bool IsView(string value) => value == "map" || value == "world";
}
