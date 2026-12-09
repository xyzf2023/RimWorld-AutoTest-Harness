using System;
using System.Collections.Generic;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal sealed class PawnJobEvidence
{
    private readonly Dictionary<JsonObject, JsonObject> intervals = new Dictionary<JsonObject, JsonObject>();
    private readonly Dictionary<JsonObject, JobOrigin> jobOrigins = new Dictionary<JsonObject, JobOrigin>();

    private sealed class JobOrigin
    {
        internal JsonObject Scope;
        internal string Epoch;
        internal long Sequence;
        internal bool Ended;
    }

    // 游标签发时的端点是下段的起点。数字作业编号的来源只在本用例内登记。
    internal void RecordInterval(JsonObject interval)
    {
        var cursor = GetObject(interval, "cursor");
        intervals.Add(cursor, interval);
        var scope = GetObject(interval, "baseline");
        string epoch = GetString(cursor, "epoch");
        RegisterId(GetObject(scope, "job"), scope, epoch, 0);
        RegisterId(GetObject(GetObject(interval, "endpoint"), "job"), scope, epoch, GetLong(cursor, "sequence").Value);
    }

    internal JsonObject FromCursor(JsonObject cursor) =>
        ValidCursor(cursor) && intervals.TryGetValue(cursor, out var source) ? source : null;

    internal void RecordMatch(JsonObject result, JsonObject row, JsonObject interval)
    {
        var scope = GetObject(interval, "baseline");
        string epoch = GetString(GetObject(interval, "cursor"), "epoch");
        long sequence = GetLong(row, "sequence").Value;
        bool ended = GetString(row, "kind") == "ended";
        RegisterId(result, scope, epoch, sequence, ended);
        RegisterId(GetObject(row, "job"), scope, epoch, sequence, ended);
    }

    private void RegisterId(JsonObject owner, JsonObject scope, string epoch, long sequence, bool ended = false)
    {
        if (owner != null) jobOrigins[owner] = new JobOrigin { Scope = scope, Epoch = epoch, Sequence = sequence, Ended = ended };
    }

    internal JsonObject JobScope(JsonObject owner) =>
        owner != null && jobOrigins.TryGetValue(owner, out var origin) ? origin.Scope : null;

    internal long? ResolveEndSequence(TestPlanContext context, string raw, JsonObject interval, string kind)
    {
        if (raw == null || !raw.StartsWith("$", StringComparison.Ordinal)) return null;
        const string field = ".jobId";
        var owner = raw.EndsWith(field, StringComparison.Ordinal) ?
            context.ResolveValue(raw.Substring(0, raw.Length - field.Length)) as JsonObject : null;
        if (owner == null || !jobOrigins.TryGetValue(owner, out var origin))
            throw new TestPlanException(TestPlanErrorKind.StepError, raw + " must reference a verified jobId.");
        JsonObject source = origin.Scope, scope = GetObject(interval, "baseline");
        string game = GetString(source, "gameId"), pawn = GetString(source, "pawnId");
        if (game != GetString(scope, "gameId") || pawn != GetString(scope, "pawnId"))
            throw new TestPlanException(TestPlanErrorKind.StepError, raw + " belongs to " + game + "/" + pawn +
                ", expected " + GetString(scope, "gameId") + "/" + GetString(scope, "pawnId") + ".");
        if (kind != "ended") return null;
        if (origin.Epoch != GetString(GetObject(interval, "cursor"), "epoch"))
            throw new TestPlanException(TestPlanErrorKind.StepError, raw + " belongs to a different subscription. Anchor the attempt in the current interval.");
        // 单个 Pawn 只能占用一个作业槽。已知占槽后的下一条事件必须是该次退出。
        if (origin.Ended) return origin.Sequence;
        return origin.Sequence == long.MaxValue ? 0 : origin.Sequence + 1;
    }

    internal static bool ValidCursor(JsonObject value) =>
        value != null && value.FirstDuplicateName() == null && !string.IsNullOrWhiteSpace(GetString(value, "epoch")) && GetLong(value, "sequence") >= 0 &&
        GetInt(value, "ticksGame").HasValue;

    internal static bool ValidOutcome(string value) =>
        value == "succeeded" || value == "interrupted" || value == "replaced" || value == "failed" || value == "unknown";

    internal static JsonArray Verify(JsonObject result, JsonObject requested, JsonObject previous = null)
    {
        void Require(bool valid, string reason)
        {
            if (!valid) throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                "Pawn job evidence: " + reason, result);
        }

        Require(result != null && result.FirstDuplicateName() == null && GetBool(result, "success") == true && GetBool(result, "complete") == true &&
            GetBool(result, "truncated") == false && GetBool(result, "samplingGap") == false &&
            GetBool(result, "beforeBaselineKnown") == false && IsNull(result, "issue"), "incomplete coverage (" + GetString(result, "issue") + ").");

        JsonObject after = GetObject(result, "after"), next = GetObject(result, "cursor");
        Require(ValidCursor(requested) && ValidCursor(after) && ValidCursor(next) &&
            GetString(after, "epoch") == GetString(requested, "epoch") && GetString(next, "epoch") == GetString(after, "epoch") &&
            GetLong(after, "sequence") == GetLong(requested, "sequence") &&
            GetInt(after, "ticksGame") == GetInt(requested, "ticksGame"), "invalid cursor or subscription.");

        long sequence = GetLong(after, "sequence").Value;
        int tick = GetInt(after, "ticksGame").Value, endTick = GetInt(next, "ticksGame").Value;
        var baseline = GetObject(result, "baseline");
        var endpoint = GetObject(result, "endpoint");
        string pawn = GetString(baseline, "pawnId"), game = GetString(baseline, "gameId");
        Require(!string.IsNullOrWhiteSpace(pawn) && !string.IsNullOrWhiteSpace(game) &&
            GetString(endpoint, "pawnId") == pawn && GetString(endpoint, "gameId") == game &&
            GetInt(baseline, "gameTick") <= tick && tick <= endTick && GetInt(endpoint, "gameTick") == endTick,
            "unexpected Pawn, Game or tick.");
        Require(ValidBoundaryJob(baseline) && ValidBoundaryJob(endpoint), "missing or invalid boundary job.");

        var events = result.TryGet("events", out var raw) ? raw as JsonArray : null;
        Require(events != null && GetInt(result, "count") == events.Count &&
            GetLong(next, "sequence") - sequence == events.Count, "event count does not cover the cursor range.");

        // 续读时从签发该游标的端点接续。原始基线仍须属于同一次订阅。
        JsonObject previousBaseline = GetObject(previous, "baseline");
        if (previous != null)
            Require(GetString(previousBaseline, "gameId") == game && GetString(previousBaseline, "pawnId") == pawn &&
                GetInt(previousBaseline, "gameTick") == GetInt(baseline, "gameTick") &&
                GetString(previousBaseline, "mapId") == GetString(baseline, "mapId") &&
                SameInstance(GetObject(previousBaseline, "job"), GetObject(baseline, "job")), "subscription baseline changed.");
        bool currentKnown = previous != null || sequence == 0;
        JsonObject current = GetObject(previous == null ? baseline : GetObject(previous, "endpoint"), "job");
        for (int i = 0; i < events.Count; ++i)
        {
            var row = events[i] as JsonObject;
            var job = GetObject(row, "job");
            int? eventTick = GetInt(row, "gameTick");
            Require(row != null && row.FirstDuplicateName() == null && GetLong(row, "sequence") == ++sequence && eventTick >= tick && eventTick <= endTick &&
                GetString(row, "pawnId") == pawn && ValidJob(job), "invalid event order, tick or identity at row " + i + ".");
            tick = eventTick.Value;
            string kind = GetString(row, "kind"), outcome = GetString(row, "outcome"), condition = GetString(row, "condition");
            if (kind == "started")
            {
                Require((!currentKnown || current == null) && IsNull(row, "outcome") && IsNull(row, "condition"),
                    "start overlaps another job or reports an outcome at row " + i + ".");
                current = job;
            }
            else
            {
                Require(kind == "ended" && (!currentKnown || SameInstance(current, job)) &&
                    (IsNull(row, "condition") || condition != null) && ValidEnd(outcome, condition),
                    "end lacks a matching instance or consistent outcome at row " + i + ".");
                if (outcome == "replaced")
                {
                    var replacement = i + 1 < events.Count ? events[i + 1] as JsonObject : null;
                    Require(GetString(replacement, "kind") == "started" && GetInt(replacement, "gameTick") == tick &&
                        GetInt(GetObject(replacement, "job"), "jobId") != GetInt(job, "jobId"),
                        "replacement lacks the next instance at the same tick.");
                }
                current = null;
            }
            currentKnown = true;
        }
        Require(!currentKnown || SameInstance(current, GetObject(endpoint, "job")), "endpoint disagrees with observed transitions.");
        return events;
    }

    private static bool ValidBoundaryJob(JsonObject boundary) =>
        boundary != null && boundary.FirstDuplicateName() == null && boundary.TryGet("job", out var job) && (job.IsNull || ValidJob(job as JsonObject));

    private static bool SameInstance(JsonObject left, JsonObject right) =>
        left == null || right == null ? left == right :
            GetInt(left, "jobId") == GetInt(right, "jobId") && GetString(left, "jobDef") == GetString(right, "jobDef");

    private static bool ValidEnd(string outcome, string condition)
    {
        switch (condition)
        {
            case "Succeeded": return outcome == "succeeded";
            case "InterruptForced":
            case "InterruptOptional": return outcome == "interrupted";
            case "Incompletable":
            case "Errored":
            case "ErroredPather":
            case "QueuedNoLongerValid": return outcome == "failed";
            case null: return outcome == "unknown" || outcome == "replaced";
            default: return false;
        }
    }

    private static bool ValidJob(JsonObject job) =>
        job != null && job.FirstDuplicateName() == null && GetInt(job, "jobId") >= 0 && !string.IsNullOrWhiteSpace(GetString(job, "jobDef")) &&
        (!job.TryGet("billId", out var billId) || billId.IsNull || (billId.IsString && !string.IsNullOrWhiteSpace(billId.AsString()))) &&
        ValidTarget(GetObject(job, "targetA")) && ValidTarget(GetObject(job, "targetB")) && ValidTarget(GetObject(job, "targetC"));

    private static bool ValidTarget(JsonObject target)
    {
        if (target == null || target.FirstDuplicateName() != null) return false;
        bool noCell = IsNull(target, "x") && IsNull(target, "z");
        bool noThing = IsNull(target, "thingId");
        switch (GetString(target, "kind"))
        {
            case "thing": return noCell && !string.IsNullOrWhiteSpace(GetString(target, "thingId")) &&
                    (IsNull(target, "mapId") || !string.IsNullOrWhiteSpace(GetString(target, "mapId")));
            case "cell": return noThing && !string.IsNullOrWhiteSpace(GetString(target, "mapId")) &&
                    GetInt(target, "x").HasValue && GetInt(target, "z").HasValue;
            case "none": return noThing && noCell && IsNull(target, "mapId");
            default: return false;
        }
    }

    private static bool IsNull(JsonObject value, string key) =>
        value != null && value.TryGet(key, out var field) && field.IsNull;
}
