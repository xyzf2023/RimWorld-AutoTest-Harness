using System;
using System.Collections.Generic;
using System.Globalization;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal sealed class QuestSignalEvidence
{
    internal sealed class Subscription
    {
        internal JsonObject Baseline;
        internal long LoadGeneration;
        internal bool Closed;
    }

    private readonly HashSet<string> epochs = new HashSet<string>(StringComparer.Ordinal);
    private readonly Dictionary<JsonObject, Subscription> cursors = new Dictionary<JsonObject, Subscription>();
    private readonly HashSet<JsonObject> intervals = new HashSet<JsonObject>();
    private readonly HashSet<JsonObject> selectedEvents = new HashSet<JsonObject>();

    private static void Require(JsonObject result, bool valid, string reason)
    {
        if (!valid) throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "Quest signal evidence: " + reason, result);
    }

    internal void AcceptBegin(JsonObject receipt, int questId, string tag, string expectedGame, long generation)
    {
        var cursor = GetObject(receipt, "cursor");
        var baseline = GetObject(receipt, "baseline");
        Verify(receipt, cursor, questId, tag);
        Require(receipt, GetLong(cursor, "sequence") == 0 && GetInt(cursor, "ticksGame") == GetInt(baseline, "gameTick") &&
            (expectedGame == null || GetString(baseline, "gameId") == expectedGame) && epochs.Add(GetString(cursor, "epoch")),
            "invalid initial cursor, Game or reused subscription epoch.");
        cursors.Add(cursor, new Subscription { Baseline = baseline, LoadGeneration = generation });
    }

    internal Subscription RequireSubscription(JsonObject cursor, long generation)
    {
        if (cursor == null || !cursors.TryGetValue(cursor, out var sub))
            throw new TestPlanException(TestPlanErrorKind.StepError, "Expected a cursor issued by this quest signal observation.");
        if (sub.Closed || sub.LoadGeneration != generation)
        {
            var details = new JsonObject();
            details.Add("issue", "StaleQuestSignalCursor");
            details.Add("after", cursor);
            throw new TestPlanException(TestPlanErrorKind.StepError, "StaleQuestSignalCursor", details);
        }
        return sub;
    }

    internal void AcceptInterval(JsonObject receipt, JsonObject requested, Subscription sub, bool closed)
    {
        // 原生端接到 End 并返回后已释放订阅，即使这份回执报告覆盖缺口。
        if (closed) sub.Closed = true;
        var baseline = sub.Baseline;
        Verify(receipt, requested, GetInt(baseline, "questId").Value, GetString(baseline, "tag"));
        var echoed = GetObject(receipt, "baseline");
        Require(receipt, GetString(echoed, "gameId") == GetString(baseline, "gameId") &&
            GetInt(echoed, "gameTick") == GetInt(baseline, "gameTick"), "subscription baseline changed.");
        cursors.Add(GetObject(receipt, "cursor"), sub);
        intervals.Add(receipt);
    }

    internal JsonObject SelectEvent(JsonObject interval, long sequence)
    {
        if (interval == null || !intervals.Contains(interval))
            throw new TestPlanException(TestPlanErrorKind.StepError, "Expected a verified quest signal interval.");
        long after = GetLong(GetObject(interval, "after"), "sequence").Value;
        var rows = ArrayField(interval, "events");
        if (sequence <= after || sequence - after > rows.Count)
            throw new TestPlanException(TestPlanErrorKind.AssertionFailed, "No quest signal event at sequence " + sequence + " in this interval.");
        var row = (JsonObject)rows[(int)(sequence - after - 1)];
        selectedEvents.Add(row);
        return row;
    }

    internal JsonObject SelectPart(JsonObject row, int ordinal)
    {
        if (row == null || !selectedEvents.Contains(row))
            throw new TestPlanException(TestPlanErrorKind.StepError, "Expected a selected quest signal event.");
        var parts = ArrayField(row, "parts");
        if (ordinal < 0 || ordinal >= parts.Count)
            throw new TestPlanException(TestPlanErrorKind.AssertionFailed, "No observed quest part at ordinal " + ordinal + " in this event.");
        return (JsonObject)parts[ordinal];
    }

    private static JsonArray ArrayField(JsonObject value, string key) =>
        value != null && value.TryGet(key, out var field) ? field as JsonArray : null;

    private static bool IsNull(JsonObject value, string key) => value.TryGet(key, out var field) && field.IsNull;

    private static bool ValidIdentity(string value) =>
        value?.Length == 32 && Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty;

    private static bool RouteConsistent(bool global, string tag, int questId, string route)
    {
        if (global) return route == "qualified";
        // 原版 StartsWith 随运行时文化变化。只排除规范 ASCII 任务编号与实际分支的直接矛盾。
        int dot = tag.IndexOf('.');
        if (dot <= 5 || !tag.StartsWith("Quest", StringComparison.Ordinal)) return true;
        string number = tag.Substring(5, dot - 5);
        if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int tagged) ||
            number != tagged.ToString(CultureInfo.InvariantCulture)) return true;
        return (tagged == questId) == (route == "qualified");
    }

    private static void Verify(JsonObject result, JsonObject requested, int questId, string tag)
    {
        Require(result, result != null && result.FirstDuplicateName() == null && GetBool(result, "success") == true &&
            GetBool(result, "complete") == true && GetBool(result, "truncated") == false && GetBool(result, "samplingGap") == false &&
            GetBool(result, "beforeBaselineKnown") == false && IsNull(result, "issue"),
            "incomplete coverage (" + GetString(result, "issue") + ").");
        var baseline = GetObject(result, "baseline");
        Require(result, baseline != null && baseline.FirstDuplicateName() == null &&
            ValidIdentity(GetString(baseline, "gameId")) &&
            GetInt(baseline, "gameTick") >= 0 && GetInt(baseline, "questId") == questId && GetString(baseline, "tag") == tag,
            "invalid Game, quest, tag or baseline tick.");

        var after = GetObject(result, "after");
        var next = GetObject(result, "cursor");
        Require(result, LetterIntervalEvidence.IsCursor(after) && LetterIntervalEvidence.IsCursor(next) &&
            ValidIdentity(GetString(after, "epoch")) &&
            GetString(after, "epoch") == GetString(requested, "epoch") && GetLong(after, "sequence") == GetLong(requested, "sequence") &&
            GetInt(after, "ticksGame") == GetInt(requested, "ticksGame") && GetInt(after, "ticksGame") >= GetInt(baseline, "gameTick") &&
            GetString(next, "epoch") == GetString(after, "epoch") && GetInt(next, "ticksGame") >= GetInt(after, "ticksGame"),
            "invalid or mismatched subscription cursor.");

        var rows = ArrayField(result, "events");
        long sequence = GetLong(after, "sequence").Value;
        long end = GetLong(next, "sequence").Value;
        Require(result, rows != null && rows.Count <= 256 && end >= sequence && end - sequence == rows.Count,
            "event rows do not cover the cursor range.");
        int tick = GetInt(after, "ticksGame").Value;
        int qualified = 0;
        for (int i = 0; i < rows.Count; ++i)
        {
            var row = rows[i] as JsonObject;
            int? eventTick = GetInt(row, "gameTick");
            Require(result, row != null && row.FirstDuplicateName() == null && GetLong(row, "sequence") == ++sequence &&
                eventTick >= tick && eventTick <= GetInt(next, "ticksGame") && GetInt(row, "questId") == questId &&
                GetString(row, "tag") == tag, "invalid identity, order or tick at event " + i + ".");
            tick = eventTick.Value;
            string status = GetString(row, "receiverStatus");
            Require(result, (status == "returned" && IsNull(row, "exceptionType")) ||
                (status == "threw" && !string.IsNullOrWhiteSpace(GetString(row, "exceptionType"))),
                "invalid receiver outcome at event " + i + ".");

            var parts = ArrayField(row, "parts");
            string route = GetString(row, "route");
            bool? global = GetBool(row, "global");
            Require(result, parts != null && parts.Count <= 256 && global.HasValue &&
                (route == "qualified" || (route == "wrongPrefix" && parts.Count == 0)) &&
                RouteConsistent(global.Value, tag, questId, route),
                "invalid route or parts at event " + i + ".");
            if (route == "qualified") ++qualified;
            for (int j = 0; j < parts.Count; ++j)
            {
                var part = parts[j] as JsonObject;
                string outcome = GetString(part, "status");
                Require(result, part != null && part.FirstDuplicateName() == null && GetInt(part, "ordinal") == j &&
                    (outcome == "filtered" || outcome == "returned" || outcome == "threw" || outcome == "filterException") &&
                    (!string.IsNullOrWhiteSpace(GetString(part, "partType")) || (outcome == "filterException" && IsNull(part, "partType"))),
                    "invalid part ordinal, type or status at event " + i + ", part " + j + ".");
            }
        }
        Require(result, GetInt(result, "count") == qualified, "qualified dispatch count disagrees with event rows.");
    }
}
