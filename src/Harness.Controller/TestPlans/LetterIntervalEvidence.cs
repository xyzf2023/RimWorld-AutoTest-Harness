using System;
using System.Globalization;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal static class LetterIntervalEvidence
{
    internal static bool IsFactionId(string value) =>
        value != null && value.StartsWith("Faction_", StringComparison.Ordinal) &&
        int.TryParse(value.Substring(8), NumberStyles.None, CultureInfo.InvariantCulture, out int id) &&
        value == "Faction_" + id.ToString(CultureInfo.InvariantCulture);

    internal static bool IsCursor(JsonObject cursor) =>
        cursor != null && cursor.FirstDuplicateName() == null && !string.IsNullOrWhiteSpace(GetString(cursor, "epoch")) &&
        GetLong(cursor, "sequence") >= 0 && GetInt(cursor, "ticksGame").HasValue;

    private static bool SameCursor(JsonObject observed, JsonObject expected) =>
        IsCursor(observed) && IsCursor(expected) && GetString(observed, "epoch") == GetString(expected, "epoch") &&
        GetLong(observed, "sequence") == GetLong(expected, "sequence") && GetInt(observed, "ticksGame") == GetInt(expected, "ticksGame");

    internal static void RequireFilterSource(TestPlanContext context, string raw, string field, JsonObject cursor)
    {
        if (!raw.StartsWith("$", StringComparison.Ordinal)) return;
        if (context.SnapshotDomain.RequireObservedFilterGame(context, raw, field) != GetString(cursor, "gameId"))
            throw SnapshotComparisonDomain.Mismatch("gameId", "信件筛选标识与游标不属于同一 Game");
    }

    internal static void Verify(JsonObject result, JsonObject request)
    {
        var after = GetObject(result, "after");
        var through = GetObject(result, "through");
        var start = GetObject(request, "after");
        var end = GetObject(request, "through");
        string game = GetString(result, "gameId");
        if (result.FirstDuplicateName() != null || !Guid.TryParseExact(game, "N", out var gameGuid) || gameGuid == Guid.Empty ||
            GetString(after, "gameId") != game || GetString(through, "gameId") != game ||
            !SameCursor(after, start) || !IsCursor(through) ||
            GetString(through, "epoch") != GetString(after, "epoch") || GetLong(through, "sequence") < GetLong(after, "sequence") ||
            (GetString(start, "gameId") != null && GetString(start, "gameId") != game) ||
            (end != null && (!SameCursor(through, end) || (GetString(end, "gameId") != null && GetString(end, "gameId") != game))))
            throw Invalid(result, "Invalid interval or mismatched cursor.");

        foreach (string key in new[] { "questId", "factionId" })
        {
            var expected = request.TryGet(key, out var filter) ? filter : JsonValue.Null;
            if (!result.TryGet(key, out var echoed) || !SameJsonValue(expected, echoed))
                throw Invalid(result, "Missing or mismatched " + key + " filter.");
        }
        if (!result.TryGet("matches", out var matches) || !(matches is JsonArray rows) || GetInt(result, "count") != rows.Count)
            throw Invalid(result, "Invalid matches or count.");

        long previous = GetLong(after, "sequence").Value;
        long last = GetLong(through, "sequence").Value;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i] as JsonObject;
            long? sequence = GetLong(row, "sequence");
            int? tick = GetInt(row, "ticksGame");
            if (string.IsNullOrWhiteSpace(GetString(row, "letterId")) || string.IsNullOrWhiteSpace(GetString(row, "letterDef")) ||
                !tick.HasValue || tick < 0 || tick < GetInt(after, "ticksGame") || tick > GetInt(through, "ticksGame"))
                throw Invalid(result, "Missing letter identity or invalid delivery tick at row " + i + ".");
            if (row == null || row.FirstDuplicateName() != null || !sequence.HasValue || sequence <= previous || sequence > last ||
                !ValidAssociation(row, request, "questState", "questId") || !ValidAssociation(row, request, "factionState", "factionId"))
                throw Invalid(result, "Invalid delivery sequence or association at row " + i + ".");
            foreach (string key in new[] { "letterDef", "title", "body" })
                if (request.TryGet(key, out var expected) && (!row.TryGet(key, out var value) || !SameJsonValue(expected, value)))
                    throw Invalid(result, "Delivery at row " + i + " differs from the requested " + key + ".");
            previous = sequence.Value;
        }
    }

    private static bool ValidAssociation(JsonObject row, JsonObject request, string stateKey, string idKey)
    {
        if (!row.TryGet(idKey, out var id)) return false;
        var state = GetString(row, stateKey);
        if (request.TryGet(idKey, out var expected)) return state == "present" && SameJsonValue(id, expected);
        if (state == "none" || state == "unobservable") return id.IsNull;
        if (state != "present") return false;
        return idKey == "questId" ? GetInt(row, idKey) >= 0 : IsFactionId(GetString(row, idKey));
    }

    private static SemanticException Invalid(JsonObject result, string reason) =>
        new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "ReadReceivedLetters: " + reason, result);
}
