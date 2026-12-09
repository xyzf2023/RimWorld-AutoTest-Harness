using System;
using System.Collections.Generic;
using System.Linq;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal static class QueuedIncidentEvidence
{
    internal static void ValidateRead(JsonObject sample, string target, string incidentDef, int limit)
    {
        void Require(bool valid, string reason)
        {
            if (!valid) throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                "ReadQueuedIncidents: " + reason, sample);
        }

        int? tick = GetInt(sample, "gameTick"), total = GetInt(sample, "totalCount");
        Require(sample != null && sample.FirstDuplicateName() == null && GetBool(sample, "success") == true &&
            GetBool(sample, "readOnly") == true && Guid.TryParseExact(GetString(sample, "gameId"), "N", out var game) &&
            game != Guid.Empty && tick >= 0, "缺少有效的只读采样身份或时钟。");
        Require(GetString(sample, "target") == target && (incidentDef == null
            ? sample.TryGet("incidentDef", out var rawDef) && rawDef.IsNull
            : GetString(sample, "incidentDef") == incidentDef) && GetInt(sample, "limit") == limit,
            "响应选择器与请求不一致。");
        var entries = Array(sample, "entries");
        Require(total >= 0 && limit >= 1 && limit <= 1024 && entries != null &&
            entries.Count == Math.Min(total.Value, limit) && GetBool(sample, "complete") == (total <= limit) &&
            GetBool(sample, "truncated") == (total > limit), "条数、上限或截断状态不一致。");
        var rows = new List<JsonObject>(entries.Count);
        for (int i = 0; i < entries.Count; ++i)
        {
            var row = entries[i] as JsonObject;
            int? fire = GetInt(row, "fireTick"), multiplicity = GetInt(row, "multiplicity");
            string def = GetString(row, "incidentDef");
            Require(row != null && row.FirstDuplicateName() == null && GetString(row, "target") == target &&
                !string.IsNullOrWhiteSpace(def) && (incidentDef == null || incidentDef == def) && fire.HasValue &&
                GetInt(row, "retryDurationTicks").HasValue && GetBool(row, "triedToFire").HasValue &&
                GetBool(row, "due") == (tick >= fire) && multiplicity >= 1 && multiplicity <= total,
                "队列项字段、目标、Def、到期标记或重数无效，行 " + i + "。");
            rows.Add(row);
        }
        long represented = 0;
        foreach (var group in rows.GroupBy(Key))
        {
            int observed = group.Count(), declared = GetInt(group.First(), "multiplicity").Value;
            Require(group.All(row => GetInt(row, "multiplicity") == declared) && declared >= observed &&
                (total > limit || declared == observed), "同键队列项的多重集计数不一致。");
            represented += declared;
        }
        Require(represented <= total, "返回键声明的重数超过队列总数。");
    }

    // 时间推进可能改变 due。持久化对比只看直接登记的排程字段，各重复行独立计数。
    private static (string, string, int, int, bool) Key(JsonObject row) =>
        (GetString(row, "target"), GetString(row, "incidentDef"), GetInt(row, "fireTick").Value,
         GetInt(row, "retryDurationTicks").Value, GetBool(row, "triedToFire").Value);

    private static JsonArray Array(JsonObject sample, string key) =>
        sample != null && sample.TryGet(key, out var raw) ? raw as JsonArray : null;

    private static IEnumerable<JsonObject> CompleteRows(JsonObject sample)
    {
        var rows = Array(sample, "entries");
        if (GetBool(sample, "complete") != true || GetBool(sample, "truncated") != false || rows == null)
            throw SnapshotComparisonDomain.Insufficient("entries", "截断或缺失的队列不能用于精确断言");
        return Enumerable.Range(0, rows.Count).Select(i => (JsonObject)rows[i]);
    }

    internal static int CountMatching(JsonObject sample, int? fireTick, int? retryDurationTicks, bool? triedToFire, bool? due) =>
        CompleteRows(sample).Count(row =>
            (!fireTick.HasValue || GetInt(row, "fireTick") == fireTick) &&
            (!retryDurationTicks.HasValue || GetInt(row, "retryDurationTicks") == retryDurationTicks) &&
            (!triedToFire.HasValue || GetBool(row, "triedToFire") == triedToFire) &&
            (!due.HasValue || GetBool(row, "due") == due));

    internal static void AssertEqual(JsonObject before, JsonObject after)
    {
        var first = CompleteRows(before).GroupBy(Key).ToDictionary(group => group.Key, group => group.Count());
        var second = CompleteRows(after).GroupBy(Key).ToDictionary(group => group.Key, group => group.Count());
        if (first.Count != second.Count || first.Any(pair => !second.TryGetValue(pair.Key, out var count) || count != pair.Value))
            throw new TestPlanException(TestPlanErrorKind.AssertionFailed, "原版队列排程字段或多重集条数发生变化。");
    }

    internal static bool ValidOutcome(string outcome) => outcome == "attempted" || outcome == "rejected" ||
        outcome == "retainedForRetry" || outcome == "successfullyConsumed" || outcome == "rejectedRemoved" ||
        outcome == "expiredRemoved";

    internal static int CountOutcomes(JsonObject before, JsonObject after, string outcome, long? instanceId, bool? wasRetry) =>
        MatchOutcomes(before, after, outcome, instanceId, wasRetry, null, out _);

    internal static int MatchOutcomes(JsonObject before, JsonObject after, string outcome, long? instanceId, bool? wasRetry,
        string verifiedInstanceDef, out JsonObject single)
    {
        void Require(bool valid, string field)
        {
            if (!valid) throw SnapshotComparisonDomain.Insufficient(field, "事件区间的范围、序号或钩子证据不足");
        }

        CompleteRows(before);
        CompleteRows(after);
        Require(ValidOutcome(outcome) && (!instanceId.HasValue || instanceId >= 1), "outcome");
        string target = GetString(before, "target"), def = GetString(before, "incidentDef");
        Require(target != null && target == GetString(after, "target") && def == GetString(after, "incidentDef") &&
            GetString(before, "gameId") == GetString(after, "gameId"), "scope");
        var start = GetObject(before, "execution");
        var end = GetObject(after, "execution");
        Require(GetBool(start, "available") == true && GetBool(end, "available") == true &&
            start.FirstDuplicateName() == null && end.FirstDuplicateName() == null &&
            !string.IsNullOrWhiteSpace(GetString(start, "epoch")) && GetString(start, "epoch") == GetString(end, "epoch"), "epoch");
        long? left = GetLong(start, "through"), right = GetLong(end, "through");
        long? gap = GetLong(end, "discardedThrough"), earlierGap = GetLong(start, "discardedThrough");
        Require(left >= 0 && right >= left && earlierGap >= 0 && earlierGap <= left && gap >= earlierGap && gap <= left,
            "discardedThrough");
        var events = Array(end, "events");
        Require(events != null, "events");
        long previous = 0;
        int count = 0;
        int windowRows = 0;
        bool observedInstance = verifiedInstanceDef != null || !instanceId.HasValue;
        single = null;
        int? startTick = GetInt(before, "gameTick"), endTick = GetInt(after, "gameTick");
        int previousTick = 0;
        for (int i = 0; i < events.Count; i++)
        {
            var row = events[i] as JsonObject;
            long? seq = GetLong(row, "sequence"), id = GetLong(row, "instanceId");
            int? tick = GetInt(row, "ticksGame");
            string eventDef = GetString(row, "incidentDef"), observed = GetString(row, "outcome");
            bool? retry = GetBool(row, "wasRetry");
            Require(row != null && row.FirstDuplicateName() == null && seq > previous && seq <= right &&
                tick >= previousTick && tick <= endTick && (seq <= left || tick >= startTick) && id >= 1 &&
                GetString(row, "target") == target && !string.IsNullOrWhiteSpace(eventDef) && (def == null || eventDef == def) &&
                GetInt(row, "fireTick").HasValue && GetInt(row, "retryDurationTicks").HasValue &&
                retry.HasValue && ValidOutcome(observed), "events[" + i + "]");
            if (verifiedInstanceDef != null && id == instanceId) Require(eventDef == verifiedInstanceDef, "instanceFrom.incidentDef");
            if (seq > left && observed == outcome && (!instanceId.HasValue || instanceId == id) &&
                (!wasRetry.HasValue || wasRetry == retry))
            {
                count++;
                single = count == 1 ? row : null;
            }
            if (seq > left) ++windowRows;
            if (id == instanceId) observedInstance = true;
            previous = seq.Value;
            previousTick = tick.Value;
        }
        Require(observedInstance, "instanceId");
        // 序号属于目标。在未按 Def 筛选的完整区间里，每一个新序号都应可见。
        Require(def != null || windowRows == right - left, "sequence");
        return count;
    }
}
