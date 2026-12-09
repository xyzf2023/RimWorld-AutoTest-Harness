using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class QuestSignalObservation
{
    private const int MaxSubscriptions = 16;
    private const int MaxEvents = 256;
    private const int MaxParts = 256;
    private static readonly ConditionalWeakTable<Game, Dictionary<string, Subscription>> Games = new();
    private static readonly object Sync = new();

    // 同次接收只保存一份实际路由，各订阅在各自的序列中为它占位。嵌套接收有自己的对象。
    private sealed class Dispatch(Game game, Quest quest, Signal signal, int tick)
    {
        internal readonly Game Game = game;
        private readonly int questId = quest.id;
        private readonly string tag = signal.tag;
        private readonly bool global = signal.global;
        private readonly List<QuestSignalPart> parts = new();
        private QuestPart pending;
        private bool entered;
        internal bool Missing;
        internal string Route = "unknown";
        internal string Receiver = "unknown";
        internal string ExceptionType;

        internal void Part(QuestPart part, int ordinal, string status)
        {
            if (Route != "qualified" || Receiver != "unknown" || ordinal < 0 || ordinal >= MaxParts)
            {
                Missing = true;
                return;
            }
            if (status is "returned" or "threw")
            {
                if (!entered || ordinal != parts.Count - 1 || !ReferenceEquals(part, pending))
                {
                    Missing = true;
                    return;
                }
                parts[ordinal] = parts[ordinal] with { Status = status };
                entered = false;
                pending = null;
                return;
            }
            if (ordinal != parts.Count || entered || status is not ("filtered" or "filterException" or "entered") ||
                (part == null && status != "filterException"))
            {
                Missing = true;
                return;
            }
            entered = status == "entered";
            pending = entered ? part : null;
            parts.Add(new(ordinal, part?.GetType().FullName, entered ? "unknown" : status));
        }

        internal bool Incomplete => Missing || entered || Route == "unknown" || Receiver == "unknown";
        internal QuestSignalEvent Freeze(long sequence) =>
            new(sequence, tick, questId, tag, global, Route, Receiver, ExceptionType, parts.ToArray());
    }

    private sealed class Subscription(Quest quest, QuestSignalBoundary baseline)
    {
        internal readonly Quest Quest = quest;
        internal readonly QuestSignalBoundary Baseline = baseline;
        internal readonly QuestSignalCursor Start = new(Guid.NewGuid().ToString("N"), 0, baseline.GameTick);
        private readonly Queue<(long Sequence, Dispatch Dispatch)> events = new();
        private readonly Queue<QuestSignalCursor> issued = new();
        private long sequence, discardedThrough, lastGap;
        private long generation = QuestSignalPatches.Generation;
        private bool unavailable;

        internal void Gap() => lastGap = ++sequence;
        internal bool Issued(QuestSignalCursor cursor) => cursor == Start || issued.Contains(cursor);

        internal void Append(Dispatch call)
        {
            events.Enqueue((++sequence, call));
            if (events.Count > MaxEvents) discardedThrough = events.Dequeue().Sequence;
        }

        internal QuestSignalInterval Read(QuestSignalCursor after, Game game)
        {
            var moment = new SnapshotMoment(game);
            string issue = null;
            try
            {
                if (!QuestSignalPatches.Installed) throw new InvalidOperationException("QuestSignalHooksUnavailable");
                if (!ReferenceEquals(Resolve(Baseline.QuestId), Quest))
                    throw new InvalidOperationException("QuestSignalTargetReplaced");
                if (moment.VerifiedGameId() != Baseline.GameId) throw new InvalidOperationException("QuestSignalGameChanged");
                if (unavailable || generation != QuestSignalPatches.Generation) Gap();
                generation = QuestSignalPatches.Generation;
                unavailable = false;
            }
            catch (Exception ex)
            {
                Gap();
                unavailable = true;
                issue = ex.Message;
            }
            var next = new QuestSignalCursor(Start.Epoch, sequence, moment.Tick);
            if (!Issued(next))
            {
                issued.Enqueue(next);
                if (issued.Count > MaxEvents) issued.Dequeue();
            }
            var window = events.Where(e => e.Sequence > after.Sequence).ToArray();
            bool truncated = after.Sequence < discardedThrough;
            bool gap = after.Sequence < lastGap || window.Any(e => e.Dispatch.Incomplete) ||
                events.Any(e => e.Dispatch.Receiver == "unknown");
            return new(after, next, Baseline, window.Select(e => e.Dispatch.Freeze(e.Sequence)).ToArray(), truncated, gap,
                issue ?? (gap ? "SamplingGap" : truncated ? "HistoryTruncated" : null));
        }
    }

    private static Game ActiveGame()
    {
        var game = Current.Game;
        if (Current.ProgramState != ProgramState.Playing || game?.World?.info == null ||
            game.tickManager == null || LongEventHandler.AnyEventNowOrWaiting)
            throw new InvalidOperationException("Quest signal observation requires a loaded game.");
        return game;
    }

    private static Quest Resolve(int id)
    {
        var quests = Find.QuestManager?.QuestsListForReading ?? throw new InvalidOperationException("QuestManagerUnavailable");
        Quest match = null;
        foreach (var candidate in quests)
        {
            if (candidate?.id != id) continue;
            if (match != null) throw new InvalidOperationException("DuplicateQuestId");
            match = candidate;
        }
        return match ?? throw new InvalidOperationException("QuestNotRegistered");
    }

    [NativeTool("rimautotest/begin_quest_signals")]
    public static QuestSignalInterval Begin(int questId, string tag, string expectedGameId = null)
    {
        if (questId < 0) throw new ArgumentOutOfRangeException(nameof(questId));
        if (string.IsNullOrWhiteSpace(tag) || tag.Length > 256)
            throw new ArgumentException("Provide an exact tag of 1 to 256 characters.", nameof(tag));
        var game = ActiveGame();
        lock (Sync)
        {
            var moment = new SnapshotMoment(game);
            if (!QuestSignalPatches.Installed) throw new InvalidOperationException("QuestSignalHooksUnavailable");
            var quest = Resolve(questId);
            var baseline = new QuestSignalBoundary(moment.VerifiedGameId(), moment.Tick, questId, tag);
            if (expectedGameId != null && expectedGameId != baseline.GameId)
                throw new ArgumentException("QuestSignalGameMismatch", nameof(expectedGameId));
            var subscriptions = Games.GetOrCreateValue(game);
            if (subscriptions.Count >= MaxSubscriptions) throw new InvalidOperationException("QuestSignalSubscriptionLimit");
            var sub = new Subscription(quest, baseline);
            subscriptions.Add(sub.Start.Epoch, sub);
            return new(sub.Start, sub.Start, baseline, Array.Empty<QuestSignalEvent>(), false, false, null);
        }
    }

    [NativeTool("rimautotest/read_quest_signals")]
    public static QuestSignalInterval Read(QuestSignalCursor cursor) => Finish(cursor, false);

    [NativeTool("rimautotest/end_quest_signals")]
    public static QuestSignalInterval End(QuestSignalCursor cursor) => Finish(cursor, true);

    private static QuestSignalInterval Finish(QuestSignalCursor cursor, bool close)
    {
        var game = ActiveGame();
        lock (Sync)
        {
            if (cursor?.Epoch == null || !Games.TryGetValue(game, out var subscriptions) ||
                !subscriptions.TryGetValue(cursor.Epoch, out var sub) || !sub.Issued(cursor))
                throw new ArgumentException("Unknown, expired, closed or cross-game quest signal cursor.");
            try { return sub.Read(cursor, game); }
            finally
            {
                if (close)
                {
                    subscriptions.Remove(cursor.Epoch);
                    if (subscriptions.Count == 0) Games.Remove(game);
                }
            }
        }
    }

    internal static object Enter(Quest quest, Signal signal)
    {
        var game = Current.Game;
        if (quest == null || game == null || !Games.TryGetValue(game, out var subscriptions)) return null;
        lock (Sync)
        {
            Dispatch call = null;
            foreach (var sub in subscriptions.Values)
            {
                if (!string.Equals(signal.tag, sub.Baseline.Tag, StringComparison.Ordinal)) continue;
                if (sub.Baseline.QuestId != quest.id && !ReferenceEquals(sub.Quest, quest)) continue;
                try
                {
                    if (!ReferenceEquals(sub.Quest, quest) || !ReferenceEquals(Resolve(sub.Baseline.QuestId), quest) ||
                        !ReferenceEquals(ActiveGame(), game)) sub.Gap();
                    else sub.Append(call ??= new Dispatch(game, quest, signal, game.tickManager.TicksGame));
                }
                catch (Exception) { sub.Gap(); }
            }
            return call;
        }
    }

    internal static void Route(object token, bool qualified)
    {
        if (token is not Dispatch call) return;
        lock (Sync)
        {
            if (call.Route != "unknown") call.Missing = true;
            call.Route = qualified ? "qualified" : "wrongPrefix";
        }
    }

    internal static void Part(object token, QuestPart part, int ordinal, string status)
    {
        if (token is not Dispatch call) return;
        lock (Sync) call.Part(part, ordinal, status);
    }

    internal static void Gap(object token)
    {
        if (token is Dispatch call)
            lock (Sync) call.Missing = true;
    }

    internal static void Complete(object token, Exception exception)
    {
        if (token is not Dispatch call) return;
        lock (Sync)
        {
            if (!ReferenceEquals(call.Game, Current.Game) || call.Receiver != "unknown") call.Missing = true;
            call.Receiver = exception == null ? "returned" : "threw";
            call.ExceptionType = exception?.GetType().FullName;
        }
    }
}
