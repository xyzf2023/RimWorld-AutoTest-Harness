using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Verse;
using Verse.AI;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class PawnJobObservation
{
    private const int MaxSubscriptions = 16;
    private const int MaxEvents = 256;
    private static readonly ConditionalWeakTable<Game, Dictionary<string, Subscription>> Games = new();

    private sealed class Subscription
    {
        internal readonly Pawn_JobTracker Tracker;
        internal readonly PawnJobCursor Start;
        internal readonly PawnJobBoundary Baseline;
        internal long WriteVersion;

        private readonly Pawn pawn;
        private readonly string pawnId;
        private readonly Queue<PawnJobEvent> events = new();
        private readonly Queue<PawnJobCursor> issued = new();
        private long sequence;
        private long discardedThrough;
        private long lastGap;
        private long generation = PawnJobPatches.Generation;
        private bool boundaryUnavailable;
        private Job expected;
        private int? expectedId;
        private string expectedDef;

        internal Subscription(Pawn pawn)
        {
            this.pawn = pawn;
            pawnId = pawn.GetUniqueLoadID();
            Tracker = pawn.jobs ?? throw new InvalidOperationException("Pawn has no job tracker.");
            Baseline = Snapshot();
            SetExpected(Tracker.curJob, Baseline.Job);
            Start = new(Guid.NewGuid().ToString("N"), 0, Baseline.GameTick);
        }

        private PawnJobBoundary Snapshot()
        {
            if (!ReferenceEquals(pawn.jobs, Tracker) || pawn.Destroyed || pawn.GetUniqueLoadID() != pawnId)
                throw new InvalidOperationException("The observed pawn or job tracker is no longer available.");
            var moment = new SnapshotMoment(Current.Game);
            // 原版 LocalTargetInfo 的格子不带地图，只在执行者当前地图中解释。
            var job = PawnJobInstance.Capture(Tracker.curJob, pawn.Map?.GetUniqueLoadID());
            if (job?.TargetsKnown == false)
                throw new InvalidOperationException("Current job target identity is unavailable.");
            string mapId = pawn.MapHeld?.GetUniqueLoadID();
            return new(moment.VerifiedGameId(), moment.Tick, pawnId, mapId, job);
        }

        private void SetExpected(Job job, PawnJobInstance snapshot)
        {
            expected = job;
            expectedId = snapshot?.JobId;
            expectedDef = snapshot?.JobDef;
        }

        // 引用可能被池化复用；同时比较进入时固定的编号和 Def。目标本身允许在工作期间变化。
        private bool MatchesExpected(Job job) => ReferenceEquals(job, expected) &&
            job?.loadID == expectedId && job?.def?.defName == expectedDef;

        internal void Gap() => lastGap = ++sequence;

        internal void Record(Job previous, Job next, JobCondition? condition)
        {
            if (!ReferenceEquals(Tracker.curJob, next) || !ReferenceEquals(pawn.jobs, Tracker) ||
                pawn.Destroyed || pawn.GetUniqueLoadID() != pawnId)
            {
                Gap();
                return;
            }
            if (!MatchesExpected(previous)) Gap();
            if (ReferenceEquals(previous, next)) return;

            var moment = new SnapshotMoment(Current.Game);
            string mapId = pawn.Map?.GetUniqueLoadID();
            var before = PawnJobInstance.Capture(previous, mapId);
            var after = PawnJobInstance.Capture(next, mapId);
            moment.VerifiedGameId();
            if (before?.TargetsKnown == false || after?.TargetsKnown == false ||
                (before != null && after != null && before.JobId == after.JobId)) Gap();
            if (before != null)
            {
                string outcome = condition switch
                {
                    JobCondition.Succeeded => "succeeded",
                    JobCondition.InterruptOptional or JobCondition.InterruptForced => "interrupted",
                    JobCondition.Incompletable or JobCondition.Errored or JobCondition.ErroredPather or
                        JobCondition.QueuedNoLongerValid => "failed",
                    _ => after != null ? "replaced" : "unknown"
                };
                string reason = outcome is "succeeded" or "interrupted" or "failed" ? Enum.GetName(condition.Value) : null;
                Append(moment.Tick, "ended", before, reason, outcome);
            }
            if (after != null) Append(moment.Tick, "started", after, null, null);
            SetExpected(next, after);
        }

        private void Append(int tick, string kind, PawnJobInstance job, string condition, string outcome)
        {
            events.Enqueue(new(++sequence, tick, pawnId, kind, job, condition, outcome));
            if (events.Count > MaxEvents) discardedThrough = events.Dequeue().Sequence;
        }

        internal bool Issued(PawnJobCursor cursor) => cursor == Start || issued.Contains(cursor);

        internal PawnJobInterval Read(PawnJobCursor after)
        {
            PawnJobBoundary endpoint = null;
            string issue = null;
            try
            {
                if (!PawnJobPatches.Installed)
                    throw new InvalidOperationException("Job event hooks are unavailable.");
                if (!ReferenceEquals(PawnObservationTarget.Resolve(pawnId, null), pawn))
                    throw new InvalidOperationException("The observed pawn identity was replaced.");
                endpoint = Snapshot();
                if (generation != PawnJobPatches.Generation || boundaryUnavailable || !MatchesExpected(Tracker.curJob))
                {
                    // 端点只重新建立观察基准，无法补写之间发生的转换或结束条件。
                    Gap();
                    SetExpected(Tracker.curJob, endpoint.Job);
                }
                boundaryUnavailable = false;
                generation = PawnJobPatches.Generation;
            }
            catch (Exception ex)
            {
                Gap();
                boundaryUnavailable = true;
                issue = ex.Message;
            }
            var cursor = new PawnJobCursor(Start.Epoch, sequence, Find.TickManager.TicksGame);
            if (!Issued(cursor))
            {
                issued.Enqueue(cursor);
                if (issued.Count > MaxEvents) issued.Dequeue();
            }
            bool truncated = after.Sequence < discardedThrough;
            bool gap = after.Sequence < lastGap;
            return new(after, cursor, Baseline, endpoint, events.Where(e => e.Sequence > after.Sequence).ToArray(),
                truncated, gap, issue ?? (gap ? "SamplingGap" : truncated ? "HistoryTruncated" : null));
        }
    }

    private static Game ActiveGame()
    {
        PawnObservationTarget.RequireGame();
        if (LongEventHandler.AnyEventNowOrWaiting)
            throw new InvalidOperationException("Job observation requires a loaded game.");
        return Current.Game;
    }

    [NativeTool("rimautotest/begin_pawn_jobs")]
    public static PawnJobInterval Begin(string pawnId, string mapId = null)
    {
        var game = ActiveGame();
        if (!PawnJobPatches.Installed) throw new InvalidOperationException("Job event hooks are unavailable.");
        var subscriptions = Games.GetOrCreateValue(game);
        if (subscriptions.Count >= MaxSubscriptions)
            throw new InvalidOperationException("End an existing pawn job subscription before beginning another.");
        var sub = new Subscription(PawnObservationTarget.Resolve(pawnId, mapId));
        subscriptions.Add(sub.Start.Epoch, sub);
        return new(sub.Start, sub.Start, sub.Baseline, sub.Baseline, Array.Empty<PawnJobEvent>(), false, false, null);
    }

    [NativeTool("rimautotest/read_pawn_jobs")]
    public static PawnJobInterval Read(PawnJobCursor cursor) => Finish(cursor, false);

    [NativeTool("rimautotest/end_pawn_jobs")]
    public static PawnJobInterval End(PawnJobCursor cursor) => Finish(cursor, true);

    private static PawnJobInterval Finish(PawnJobCursor cursor, bool close)
    {
        var game = ActiveGame();
        if (cursor?.Epoch == null || !Games.TryGetValue(game, out var subscriptions) ||
            !subscriptions.TryGetValue(cursor.Epoch, out var sub) || !sub.Issued(cursor))
            throw new ArgumentException("Unknown, expired, closed or cross-game pawn job cursor.");
        try { return sub.Read(cursor); }
        finally { if (close) subscriptions.Remove(cursor.Epoch); }
    }

    // 同一清理调用里可能嵌套退出、重新入场，哪怕引用和 loadID 都没变也不可套用外层原因。
    internal static long WriteVersion(Pawn_JobTracker tracker)
    {
        if (Current.Game != null && Games.TryGetValue(Current.Game, out var subscriptions))
            foreach (var sub in subscriptions.Values)
                if (ReferenceEquals(sub.Tracker, tracker)) return sub.WriteVersion;
        return -1;
    }

    internal static void Record(Pawn_JobTracker tracker, Job previous, Job next, JobCondition? condition) =>
        Observe(tracker, previous, next, condition, false);

    internal static void MarkGap(Pawn_JobTracker tracker) => Observe(tracker, null, null, null, true);

    private static void Observe(Pawn_JobTracker tracker, Job previous, Job next, JobCondition? condition, bool gap)
    {
        if (Current.Game == null || !Games.TryGetValue(Current.Game, out var subscriptions)) return;
        foreach (var sub in subscriptions.Values)
        {
            if (!ReferenceEquals(sub.Tracker, tracker)) continue;
            ++sub.WriteVersion;
            try
            {
                if (gap) sub.Gap();
                else sub.Record(previous, next, condition);
            }
            catch (Exception)
            {
                // 冻结实例或目标时的异常仅使该订阅产生缺口。
                sub.Gap();
            }
        }
    }
}
