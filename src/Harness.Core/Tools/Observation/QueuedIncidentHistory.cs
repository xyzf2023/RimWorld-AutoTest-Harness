using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

// 序号只在本次游戏、本队列和目标引用对应的观察期内有效。
internal sealed record QueuedIncidentEvent(long sequence, int ticksGame, long instanceId, string target,
    string incidentDef, int fireTick, int retryDurationTicks, bool wasRetry, string outcome);

internal sealed record QueuedIncidentExecution(bool available, string epoch, long through, long discardedThrough,
    QueuedIncidentEvent[] events);

internal static class QueuedIncidentHistory
{
    private static readonly ConditionalWeakTable<Game,
        ConditionalWeakTable<IncidentQueue, ConditionalWeakTable<IIncidentTarget, History>>> Games = new();

    internal sealed record Id(long Value);

    internal sealed class History(string target)
    {
        internal readonly string Target = target;
        internal readonly string Epoch = Guid.NewGuid().ToString("N");
        internal readonly long Generation = QueuedIncidentPatches.Generation;
        internal readonly ConditionalWeakTable<QueuedIncident, Id> Ids = new();
        internal readonly Queue<QueuedIncidentEvent> Rows = new();
        internal long NextId;
        internal long Sequence;
        internal long Discarded;

        internal void Gap() => Discarded = ++Sequence;

        internal void Append(QueuedIncidentEvent row, string outcome)
        {
            Rows.Enqueue(row with { sequence = ++Sequence, outcome = outcome });
            if (Rows.Count > 256) Discarded = Math.Max(Discarded, Rows.Dequeue().sequence);
        }
    }

    internal sealed class Attempt
    {
        private readonly History history;
        private readonly Game game;
        private readonly IncidentQueue queue;
        private readonly IIncidentTarget target;
        private readonly QueuedIncident item;
        private readonly QueuedIncidentEvent row;
        internal bool? Accepted;

        internal Attempt(Game game, IncidentQueue queue, QueuedIncident item, History history)
        {
            this.game = game;
            this.queue = queue;
            this.item = item;
            target = item.FiringIncident.parms.target;
            this.history = history;
            string def = item.FiringIncident.def?.defName;
            if (string.IsNullOrWhiteSpace(def)) throw new InvalidOperationException("Queued incident Def is unavailable.");
            long id = history.Ids.GetValue(item, _ => new Id(++history.NextId)).Value;
            row = new(0, game.tickManager.TicksGame, id, history.Target, def, item.FireTick, item.RetryDurationTicks,
                item.TriedToFire, null);
        }

        internal void Gap() => history.Gap();

        internal void Append(IncidentQueue actualQueue, QueuedIncident actualItem, string outcome)
        {
            if (ReferenceEquals(game, Current.Game) && ReferenceEquals(actualQueue, queue) &&
                ReferenceEquals(game.storyteller?.incidentQueue, queue) && ReferenceEquals(actualItem, item) &&
                ReferenceEquals(target, item.FiringIncident?.parms?.target) && item.FiringIncident?.def?.defName == row.incidentDef &&
                row.fireTick == item.FireTick && row.retryDurationTicks == item.RetryDurationTicks && row.ticksGame == game.tickManager.TicksGame)
                history.Append(row, outcome);
            else history.Gap();
        }
    }

    internal static QueuedIncidentExecution Read(Game game, IncidentQueue queue, IIncidentTarget selected,
        string target, string incidentDef)
    {
        if (!QueuedIncidentPatches.Installed) return new(false, null, 0, 0, Array.Empty<QueuedIncidentEvent>());
        var targets = Games.GetOrCreateValue(game).GetOrCreateValue(queue);
        if (targets.TryGetValue(selected, out var old) && old.Generation != QueuedIncidentPatches.Generation)
            targets.Remove(selected);
        var history = targets.GetValue(selected, _ => new History(target));
        return new(true, history.Epoch, history.Sequence, history.Discarded,
            history.Rows.Where(r => incidentDef == null || r.incidentDef == incidentDef).ToArray());
    }

    internal static Attempt Observe(IncidentQueue queue, QueuedIncident item)
    {
        var game = Current.Game;
        if (game == null || !ReferenceEquals(game.storyteller?.incidentQueue, queue) || !Games.TryGetValue(game, out var queues)
            || !queues.TryGetValue(queue, out var targets)) return null;
        var target = item?.FiringIncident?.parms?.target;
        if (target == null) throw new InvalidOperationException("Queued incident target is unavailable.");
        if (!targets.TryGetValue(target, out var history)) return null;
        if (!HasCount(queue, item, 1))
        {
            history.Gap();
            return null;
        }
        return new Attempt(game, queue, item, history);
    }

    internal static bool HasCount(IncidentQueue queue, QueuedIncident item, int expected)
    {
        int count = 0;
        foreach (var entry in queue)
            if (ReferenceEquals(item, entry) && ++count > expected) return false;
        return count == expected;
    }
}
