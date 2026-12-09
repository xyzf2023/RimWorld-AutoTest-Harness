using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class TargetDamageObservation
{
    private const int MaxSubscriptions = 16;
    private const int MaxTargets = 16;
    private const int MaxEvents = 256;
    private static readonly ConditionalWeakTable<Game, Dictionary<string, Subscription>> Games = new();
    private static readonly object Sync = new();

    private sealed class Invocation(Game game)
    {
        internal readonly Game Game = game;
        internal readonly List<Call> Calls = new();
    }

    // 入口立即在队列占位。嵌套调用先返回时，只更新自己的行，不改变到达顺序。
    private sealed class Call
    {
        internal TargetDamageEvent Row;

        internal void Complete(string branch, float? amount)
        {
            bool valid = amount.HasValue && float.IsFinite(amount.Value);
            string outcome = branch switch
            {
                "destroyed" when amount == 0 => "skippedDestroyed",
                "zeroInput" when amount == 0 => "skippedZero",
                "absorbed" when amount == 0 => "absorbed",
                "applied" when amount == 0 => "zero",
                "applied" when valid && amount > 0 => "applied",
                _ => "unknown"
            };
            if (Row.DamageDef == null || !Row.RequestedAmount.HasValue) outcome = "unknown";
            Row = Row with { Branch = branch, ReturnedAmount = valid ? amount : null, Outcome = outcome };
        }
    }

    private sealed class Subscription
    {
        internal readonly Map Map;
        internal readonly Dictionary<Thing, string> Targets;
        internal readonly HashSet<string> Ids;
        internal readonly TargetDamageCursor Start;
        internal readonly TargetDamageBoundary Baseline;
        private readonly Queue<Call> events = new();
        private readonly Queue<TargetDamageCursor> issued = new();
        private long sequence;
        private long discardedThrough;
        private long lastGap;
        private long generation = TargetDamagePatches.Generation;
        private bool unavailable;

        internal Subscription(Map map, Dictionary<Thing, string> targets, TargetDamageBoundary baseline)
        {
            Map = map;
            Targets = targets;
            Ids = new HashSet<string>(targets.Values, StringComparer.Ordinal);
            Baseline = baseline;
            Start = new(Guid.NewGuid().ToString("N"), 0, baseline.GameTick);
        }

        internal void Gap() => lastGap = ++sequence;

        internal Call Enter(Thing target, string targetId, DamageInfo request)
        {
            if (target.GetUniqueLoadID() != targetId ||
                (!ReferenceEquals(target.Map, Map) && !(target.Map == null && target.Destroyed)))
            {
                Gap();
                return null;
            }
            var moment = new SnapshotMoment(Current.Game);
            var source = request.Instigator;
            string sourceId = source?.thingIDNumber >= 0 ? source.GetUniqueLoadID() : null;
            string def = request.Def?.defName;
            float requested = request.Amount;
            if (moment.VerifiedGameId() != Baseline.GameId) throw new InvalidOperationException("Damage game changed.");
            var call = new Call
            {
                Row = new(++sequence, moment.Tick, targetId, string.IsNullOrWhiteSpace(def) ? null : def,
                    string.IsNullOrWhiteSpace(sourceId) ? null : sourceId,
                    float.IsFinite(requested) ? requested : null, null, "gap", "unknown")
            };
            events.Enqueue(call);
            if (events.Count > MaxEvents) discardedThrough = events.Dequeue().Row.Sequence;
            return call;
        }

        internal bool Issued(TargetDamageCursor cursor) => cursor == Start || issued.Contains(cursor);

        private void VerifyTargets()
        {
            var visible = new HashSet<string>(StringComparer.Ordinal);
            foreach (Thing thing in SceneIdentity.LiveMapThings(Map))
            {
                string id = thing.GetUniqueLoadID();
                if (!Ids.Contains(id)) continue;
                if (!Targets.ContainsKey(thing) || !visible.Add(id))
                    throw new InvalidOperationException("DamageTargetReplaced");
            }
            foreach (var pair in Targets)
            {
                // 原对象销毁后可缺席；死亡 Pawn 可能已由本图的尸体持有。
                Thing thing = pair.Key;
                bool terminal = thing.Destroyed || thing is Pawn { Dead: true } pawn && ReferenceEquals(pawn.MapHeld, Map);
                if (thing.GetUniqueLoadID() != pair.Value || (!terminal &&
                    (!ReferenceEquals(thing.Map, Map) || !visible.Contains(pair.Value))))
                    throw new InvalidOperationException("DamageTargetUnavailable");
            }
        }

        internal TargetDamageInterval Read(TargetDamageCursor after, Game game)
        {
            var moment = new SnapshotMoment(game);
            string issue = null;
            try
            {
                if (!TargetDamagePatches.Installed) throw new InvalidOperationException("DamageHooksUnavailable");
                if (!ReferenceEquals(SceneIdentity.FindLoadedMap(Baseline.MapId, out _), Map))
                    throw new InvalidOperationException("DamageMapUnavailable");
                VerifyTargets();
                if (moment.VerifiedGameId() != Baseline.GameId) throw new InvalidOperationException("DamageGameChanged");
                long currentGeneration = TargetDamagePatches.Generation;
                if (unavailable || currentGeneration != generation) Gap();
                unavailable = false;
                generation = currentGeneration;
            }
            catch (Exception ex)
            {
                Gap();
                unavailable = true;
                issue = ex.Message;
            }
            var cursor = new TargetDamageCursor(Start.Epoch, sequence, moment.Tick);
            if (!Issued(cursor))
            {
                issued.Enqueue(cursor);
                if (issued.Count > MaxEvents) issued.Dequeue();
            }
            var rows = events.Where(e => e.Row.Sequence > after.Sequence).Select(e => e.Row).ToArray();
            bool truncated = after.Sequence < discardedThrough;
            bool gap = after.Sequence < lastGap || rows.Any(row => row.Outcome == "unknown");
            return new(after, cursor, Baseline, rows, truncated, gap,
                issue ?? (gap ? "SamplingGap" : truncated ? "HistoryTruncated" : null));
        }
    }

    private static Game ActiveGame()
    {
        PawnObservationTarget.RequireGame();
        if (LongEventHandler.AnyEventNowOrWaiting)
            throw new InvalidOperationException("Damage observation requires a loaded game.");
        return Current.Game;
    }

    [NativeTool("rimautotest/begin_target_damage")]
    public static TargetDamageInterval Begin(string mapId, string[] targetIds)
    {
        var game = ActiveGame();
        var moment = new SnapshotMoment(game);
        if (!TargetDamagePatches.Installed) throw new InvalidOperationException("DamageHooksUnavailable");
        var map = SceneIdentity.FindLoadedMap(mapId, out _);
        if (map == null || map.GetUniqueLoadID() != mapId)
            throw new ArgumentException("An exact, uniquely loaded map ID is required.");
        if (targetIds == null || targetIds.Length < 1 || targetIds.Length > MaxTargets ||
            targetIds.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Provide 1 to 16 distinct target IDs.");
        var ids = new HashSet<string>(targetIds, StringComparer.Ordinal);
        if (ids.Count != targetIds.Length) throw new ArgumentException("Duplicate damage target ID.");
        var targets = new Dictionary<Thing, string>(ReferenceEqualityComparer.Instance);
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (Thing thing in SceneIdentity.LiveMapThings(map))
        {
            if (thing.thingIDNumber < 0 || !ReferenceEquals(thing.Map, map)) continue;
            string id = thing.GetUniqueLoadID();
            if (!ids.Contains(id)) continue;
            if (!found.Add(id)) throw new ArgumentException("Ambiguous damage target: " + id);
            targets.Add(thing, id);
        }
        if (targets.Count != ids.Count) throw new ArgumentException("Damage target missing on the requested map.");
        var baseline = new TargetDamageBoundary(moment.VerifiedGameId(), moment.Tick, mapId, Array.AsReadOnly(targetIds.ToArray()));
        lock (Sync)
        {
            var subscriptions = Games.GetOrCreateValue(game);
            if (subscriptions.Count >= MaxSubscriptions) throw new InvalidOperationException("Damage subscription limit reached.");
            var sub = new Subscription(map, targets, baseline);
            subscriptions.Add(sub.Start.Epoch, sub);
            return new(sub.Start, sub.Start, baseline, Array.Empty<TargetDamageEvent>(), false, false, null);
        }
    }

    [NativeTool("rimautotest/read_target_damage")]
    public static TargetDamageInterval Read(TargetDamageCursor cursor) => Finish(cursor, false);

    [NativeTool("rimautotest/end_target_damage")]
    public static TargetDamageInterval End(TargetDamageCursor cursor) => Finish(cursor, true);

    private static TargetDamageInterval Finish(TargetDamageCursor cursor, bool close)
    {
        var game = ActiveGame();
        lock (Sync)
        {
            if (cursor?.Epoch == null || !Games.TryGetValue(game, out var subscriptions) ||
                !subscriptions.TryGetValue(cursor.Epoch, out var sub) || !sub.Issued(cursor))
                throw new ArgumentException("Unknown, expired, closed or cross-game damage cursor.");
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

    internal static object Enter(Thing target, DamageInfo request)
    {
        var game = Current.Game;
        if (target == null || game == null || !Games.TryGetValue(game, out var subscriptions)) return null;
        lock (Sync)
        {
            Invocation matching = null;
            foreach (var sub in subscriptions.Values)
            {
                try
                {
                    if (!sub.Targets.TryGetValue(target, out string id))
                    {
                        // 同 ID 替身可能在下一次读取前就离图。
                        if (ReferenceEquals(target.Map, sub.Map) && sub.Ids.Contains(target.GetUniqueLoadID())) sub.Gap();
                        continue;
                    }
                    var call = sub.Enter(target, id, request);
                    if (call != null) (matching ??= new(game)).Calls.Add(call);
                }
                catch (Exception)
                {
                    // 读观察字段失败只使本订阅产生缺口，仍让游戏继续执行原调用。
                    sub.Gap();
                }
            }
            return matching;
        }
    }

    internal static void Complete(object token, string branch, float? returnedAmount)
    {
        if (token is not Invocation invocation) return;
        lock (Sync)
        {
            if (!ReferenceEquals(invocation.Game, Current.Game))
            {
                branch = "gap";
                returnedAmount = null;
            }
            foreach (var call in invocation.Calls) call.Complete(branch, returnedAmount);
        }
    }
}
