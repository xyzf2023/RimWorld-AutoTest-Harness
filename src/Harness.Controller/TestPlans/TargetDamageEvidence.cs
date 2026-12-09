using System;
using System.Collections.Generic;
using System.Globalization;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal sealed class TargetDamageEvidence
{
    private readonly Dictionary<JsonObject, JsonObject> cursors = new Dictionary<JsonObject, JsonObject>();
    private readonly HashSet<JsonObject> segments = new HashSet<JsonObject>();
    private readonly HashSet<string> epochs = new HashSet<string>(StringComparer.Ordinal);

    internal void AcceptBegin(JsonObject result, string mapId, JsonArray targetIds)
    {
        var cursor = GetObject(result, "cursor");
        var scope = GetObject(result, "baseline");
        Verify(result, cursor, mapId, targetIds);
        Require(result, GetLong(cursor, "sequence") == 0 && GetInt(cursor, "ticksGame") == GetInt(scope, "gameTick") &&
            epochs.Add(GetString(cursor, "epoch")), "invalid initial cursor or reused subscription epoch.");
        cursors.Add(cursor, scope);
    }

    internal JsonObject ScopeForCursor(JsonObject cursor)
    {
        if (cursor == null || !cursors.TryGetValue(cursor, out var scope))
            throw new TestPlanException(TestPlanErrorKind.StepError, "An issued target damage cursor is required.");
        return scope;
    }

    internal void AcceptInterval(JsonObject result, JsonObject requested, JsonObject scope)
    {
        Verify(result, requested, GetString(scope, "mapId"), ArrayField(scope, "targetIds"));
        var baseline = GetObject(result, "baseline");
        Require(result, GetString(baseline, "gameId") == GetString(scope, "gameId") &&
            GetInt(baseline, "gameTick") == GetInt(scope, "gameTick"), "subscription changed Game or baseline tick.");
        cursors.Add(GetObject(result, "cursor"), scope);
        segments.Add(result);
    }

    internal bool IsVerifiedInterval(JsonObject result) => result != null && segments.Contains(result);

    internal static JsonArray ArrayField(JsonObject json, string key) =>
        json != null && json.TryGet(key, out var value) ? value as JsonArray : null;

    private static void Require(JsonObject result, bool valid, string reason)
    {
        if (!valid) throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "Target damage evidence: " + reason, result);
    }

    internal static bool Contains(JsonArray ids, string target)
    {
        for (int i = 0; i < ids.Count; i++)
            if (ids[i].IsString && ids[i].AsString() == target) return true;
        return false;
    }

    private static void Verify(JsonObject result, JsonObject requested, string mapId, JsonArray targets)
    {
        Require(result, result != null && result.FirstDuplicateName() == null && GetBool(result, "success") == true &&
            GetBool(result, "complete") == true && GetBool(result, "truncated") == false &&
            GetBool(result, "samplingGap") == false && GetBool(result, "beforeBaselineKnown") == false &&
            result.TryGet("issue", out var issue) && issue.IsNull, "incomplete interval (" + GetString(result, "issue") + ").");

        var after = GetObject(result, "after");
        var next = GetObject(result, "cursor");
        var scope = GetObject(result, "baseline");
        Require(result, after != null && after.FirstDuplicateName() == null && next != null && next.FirstDuplicateName() == null &&
            !string.IsNullOrWhiteSpace(GetString(after, "epoch")) && GetString(after, "epoch") == GetString(requested, "epoch") &&
            GetString(next, "epoch") == GetString(after, "epoch") &&
            GetLong(after, "sequence") >= 0 && GetLong(after, "sequence") == GetLong(requested, "sequence") &&
            GetInt(after, "ticksGame") == GetInt(requested, "ticksGame"), "invalid cursor or subscription epoch.");
        Require(result, scope != null && scope.FirstDuplicateName() == null && !string.IsNullOrWhiteSpace(GetString(scope, "gameId")) &&
            GetString(scope, "mapId") == mapId && SameJsonValue(ArrayField(scope, "targetIds"), targets) &&
            GetInt(scope, "gameTick") >= 0 && GetInt(after, "ticksGame") >= GetInt(scope, "gameTick") &&
            GetInt(next, "ticksGame") >= GetInt(after, "ticksGame"), "invalid target set, Game, map or tick range.");

        var events = ArrayField(result, "events");
        long seq = GetLong(after, "sequence").Value;
        int tick = GetInt(after, "ticksGame").Value;
        long? end = GetLong(next, "sequence");
        Require(result, events != null && events.Count <= 256 && GetInt(result, "count") == events.Count && end >= seq && end - seq == events.Count,
            "event count does not cover the cursor range.");
        for (int i = 0; i < events.Count; i++)
        {
            var row = events[i] as JsonObject;
            int? rowTick = GetInt(row, "gameTick");
            Require(result, row != null && row.FirstDuplicateName() == null && GetLong(row, "sequence") == ++seq && rowTick >= tick &&
                rowTick <= GetInt(next, "ticksGame") && Contains(targets, GetString(row, "targetId")) &&
                !string.IsNullOrWhiteSpace(GetString(row, "damageDef")) && row.TryGet("instigatorId", out var instigator) &&
                (instigator.IsNull || (instigator.IsString && !string.IsNullOrWhiteSpace(instigator.AsString()))) &&
                Number(row, "requestedAmount").HasValue && MatchesSettlement(row), "invalid order, identity or settlement at row " + i + ".");
            tick = rowTick.Value;
        }
    }

    private static double? Number(JsonObject row, string name)
    {
        if (row.TryGet(name, out var raw) && raw is JsonNumber n &&
            double.TryParse(n.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
            !double.IsNaN(value) && !double.IsInfinity(value)) return value;
        return null;
    }

    private static bool MatchesSettlement(JsonObject row)
    {
        string outcome = GetString(row, "outcome");
        double? amount = Number(row, "returnedAmount");
        switch (GetString(row, "branch"))
        {
            case "applied": return (amount > 0 && outcome == "applied") || (amount == 0 && outcome == "zero");
            case "absorbed": return amount == 0 && outcome == "absorbed";
            case "zeroInput": return amount == 0 && outcome == "skippedZero";
            case "destroyed": return amount == 0 && outcome == "skippedDestroyed";
            default: return false;
        }
    }
}
