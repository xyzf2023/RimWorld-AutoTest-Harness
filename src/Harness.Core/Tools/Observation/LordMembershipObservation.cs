using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Verse;
using Verse.AI.Group;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal sealed record LordMembershipCursor(
    [property: JsonRequired, JsonPropertyName("epoch")] string Epoch,
    [property: JsonRequired, JsonPropertyName("sequence")] long Sequence,
    [property: JsonRequired, JsonPropertyName("ticksGame")] int TicksGame);

internal sealed record LordMembershipPair(
    [property: JsonPropertyName("lordId")] string LordId,
    [property: JsonPropertyName("pawnId")] string PawnId);

internal sealed record LordMembershipBoundary(
    [property: JsonPropertyName("gameId")] string GameId,
    [property: JsonPropertyName("gameTick")] int GameTick,
    [property: JsonPropertyName("mapId")] string MapId,
    [property: JsonPropertyName("lordId")] string LordId,
    [property: JsonPropertyName("pawnId")] string PawnId,
    [property: JsonPropertyName("lordRegistered")] bool? LordRegistered,
    [property: JsonPropertyName("pawnMapId")] string PawnMapId,
    [property: JsonPropertyName("members")] LordMembershipPair[] Members);

internal sealed record LordMembershipCell(
    [property: JsonPropertyName("x")] int X,
    [property: JsonPropertyName("z")] int Z);

internal sealed record LordMembershipEvent(
    [property: JsonPropertyName("sequence")] long Sequence,
    [property: JsonPropertyName("gameTick")] int GameTick,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("mapId")] string MapId,
    [property: JsonPropertyName("lordId")] string LordId,
    [property: JsonPropertyName("pawnId")] string PawnId,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("pawnMapId")] string PawnMapId,
    [property: JsonPropertyName("position")] LordMembershipCell Position,
    [property: JsonPropertyName("toil")] string Toil);

internal sealed record LordMembershipInterval(
    [property: JsonPropertyName("after")] LordMembershipCursor After,
    [property: JsonPropertyName("cursor")] LordMembershipCursor Cursor,
    [property: JsonPropertyName("baseline")] LordMembershipBoundary Baseline,
    [property: JsonPropertyName("endpoint")] LordMembershipBoundary Endpoint,
    [property: JsonPropertyName("events")] LordMembershipEvent[] Events,
    [property: JsonPropertyName("truncated")] bool Truncated,
    [property: JsonPropertyName("samplingGap")] bool SamplingGap,
    [property: JsonPropertyName("issue")] string Issue)
{
    [JsonPropertyName("success")] public bool Success => true;
    [JsonPropertyName("complete")] public bool Complete => !Truncated && !SamplingGap;
    [JsonPropertyName("count")] public int? Count => Complete ? Events.Length : null;
    [JsonPropertyName("beforeBaselineKnown")] public bool BeforeBaselineKnown => false;
}

internal static class LordMembershipObservation
{
    private const int MaxSubscriptions = 16;
    private const int MaxEvents = 256;
    private static readonly ConditionalWeakTable<Game, Dictionary<string, Subscription>> Games = new();

    private sealed class Subscription
    {
        internal readonly string Epoch = Guid.NewGuid().ToString("N");
        internal readonly Map Map;
        internal readonly string MapId;
        internal readonly Lord Lord;
        internal readonly Pawn Pawn;
        internal readonly string LordId;
        internal readonly string PawnId;
        internal readonly LordMembershipBoundary Baseline;
        internal readonly LordMembershipCursor Start;
        internal readonly HashSet<LordMembershipPair> Expected;
        internal readonly Queue<LordMembershipEvent> Events = new();
        internal readonly Queue<LordMembershipCursor> Issued = new();
        internal long Sequence;
        internal long DiscardedThrough;
        internal long LastGap;
        private bool boundaryUnavailable;
        private long hookGeneration = LordMembershipPatches.Generation;

        internal Subscription(Map map, Lord lord, Pawn pawn)
        {
            Map = map;
            MapId = map.GetUniqueLoadID();
            Lord = lord;
            Pawn = pawn;
            LordId = lord?.GetUniqueLoadID();
            PawnId = pawn?.GetUniqueLoadID();
            Baseline = Snapshot();
            Expected = Baseline.Members.ToHashSet();
            Start = new(Epoch, 0, Baseline.GameTick);
        }

        internal LordMembershipBoundary Snapshot()
        {
            if (FindMap(MapId) != Map)
                throw new InvalidOperationException("The observed map is no longer loaded.");
            var members = new List<LordMembershipPair>();
            bool? registered = null;
            if (Lord != null)
            {
                var found = LordMembershipMembers.FindLord(Map, LordId);
                if (found != null && found != Lord)
                    throw new InvalidOperationException("The observed Lord identity was replaced.");
                registered = found != null;
                if (found != null)
                    foreach (var pawn in LordMembershipMembers.VerifiedMembers(found, LordMembershipMembers.MaximumMembers))
                        members.Add(new(LordId, pawn.GetUniqueLoadID()));
            }
            else
            {
                // 即使反向指针为空，也要检查本图的成员表能否支持该结论。
                var back = Pawn.GetLord();
                foreach (var group in Map.lordManager.lords)
                {
                    if (group != back && !group.ownedPawns.Any(p => p?.GetUniqueLoadID() == PawnId)) continue;
                    var verified = LordMembershipMembers.VerifiedMembers(group, LordMembershipMembers.MaximumMembers);
                    string id = group.GetUniqueLoadID();
                    if (group != back || !verified.Contains(Pawn) || members.Count != 0 ||
                        string.IsNullOrWhiteSpace(id) || LordMembershipMembers.FindLord(Map, id) != group)
                        throw new InvalidOperationException("Inconsistent or ambiguous pawn ownership.");
                    members.Add(new(id, PawnId));
                }
                if (back != null && back.Map == Map && members.Count == 0)
                    throw new InvalidOperationException("Pawn refers to an unregistered Lord.");
            }
            return new(ScenarioIdentity.GameId(Current.Game), Find.TickManager.TicksGame, MapId, LordId, PawnId,
                registered, Pawn?.Map?.GetUniqueLoadID(),
                members.OrderBy(m => m.PawnId, StringComparer.Ordinal).ToArray());
        }

        internal void Gap() => LastGap = ++Sequence;

        internal void Append(Lord lord, Pawn pawn, bool joined, PawnLostCondition? reason)
        {
            var pair = new LordMembershipPair(lord.GetUniqueLoadID(), pawn.GetUniqueLoadID());
            if (string.IsNullOrWhiteSpace(pair.LordId) || string.IsNullOrWhiteSpace(pair.PawnId) ||
                (Lord != null && pair.LordId != LordId) || (Pawn != null && pair.PawnId != PawnId))
                throw new InvalidOperationException("Membership identity changed.");
            if (joined)
            {
                if (Expected.Count >= LordMembershipMembers.MaximumMembers || !Expected.Add(pair)) Gap();
            }
            else if (!Expected.Remove(pair)) Gap();

            var cell = pawn.Spawned && pawn.Map != null ? new LordMembershipCell(pawn.Position.x, pawn.Position.z) : null;
            string cause = !joined && reason.HasValue && reason.Value != PawnLostCondition.Undefined
                ? Enum.GetName(reason.Value) : null;
            Events.Enqueue(new(++Sequence, Find.TickManager.TicksGame, joined ? "joined" : "left", MapId,
                pair.LordId, pair.PawnId, cause, pawn.Map?.GetUniqueLoadID(), cell,
                lord.CurLordToil?.GetType().FullName));
            if (Events.Count > MaxEvents) DiscardedThrough = Events.Dequeue().Sequence;
        }

        internal LordMembershipInterval Read(LordMembershipCursor after)
        {
            LordMembershipBoundary endpoint = null;
            string issue = null;
            try
            {
                if (!LordMembershipPatches.Installed)
                    throw new InvalidOperationException("Membership event hooks are unavailable.");
                endpoint = Snapshot();
                long currentGeneration = LordMembershipPatches.Generation;
                if (boundaryUnavailable || currentGeneration != hookGeneration || !Expected.SetEquals(endpoint.Members))
                {
                    // 终点只能揭示漏采，不能用它补写事件、原因或时间。
                    Gap();
                    Expected.Clear();
                    Expected.UnionWith(endpoint.Members);
                }
                boundaryUnavailable = false;
                hookGeneration = currentGeneration;
            }
            catch (Exception ex)
            {
                Gap();
                boundaryUnavailable = true;
                issue = ex.Message;
            }
            bool truncated = after.Sequence < DiscardedThrough;
            bool gap = after.Sequence < LastGap;
            var cursor = new LordMembershipCursor(Epoch, Sequence, Find.TickManager.TicksGame);
            if (cursor != Start && !Issued.Contains(cursor))
            {
                Issued.Enqueue(cursor);
                if (Issued.Count > MaxEvents) Issued.Dequeue();
            }
            return new(after, cursor, Baseline, endpoint, Events.Where(e => e.Sequence > after.Sequence).ToArray(),
                truncated, gap, issue ?? (gap ? "SamplingGap" : truncated ? "HistoryTruncated" : null));
        }
    }

    private static Map FindMap(string mapId) =>
        Find.Maps.SingleOrDefault(m => !m.Disposed && m.GetUniqueLoadID() == mapId);

    private static Game ActiveGame()
    {
        PawnObservationTarget.RequireGame();
        if (LongEventHandler.AnyEventNowOrWaiting)
            throw new InvalidOperationException("Membership observation requires a loaded game.");
        return Current.Game;
    }

    [NativeTool("rimautotest/begin_lord_membership")]
    public static LordMembershipInterval Begin(string mapId, string lordId = null, string pawnId = null)
    {
        var game = ActiveGame();
        if (string.IsNullOrWhiteSpace(mapId) || (lordId == null) == (pawnId == null) ||
            (lordId != null && string.IsNullOrWhiteSpace(lordId)) || (pawnId != null && string.IsNullOrWhiteSpace(pawnId)))
            throw new ArgumentException("Provide mapId and exactly one nonblank lordId or pawnId.");
        if (!LordMembershipPatches.Installed)
            throw new InvalidOperationException("Membership event hooks are unavailable.");
        var map = FindMap(mapId) ?? throw new InvalidOperationException("Map is not loaded: " + mapId);
        var subscriptions = Games.GetOrCreateValue(game);
        if (subscriptions.Count >= MaxSubscriptions)
            throw new InvalidOperationException("End an existing Lord membership subscription before beginning another.");
        Lord lord = lordId == null ? null : LordMembershipMembers.FindLord(map, lordId)
            ?? throw new InvalidOperationException("Lord was not found on the requested map: " + lordId);
        Pawn pawn = pawnId == null ? null : PawnObservationTarget.Resolve(pawnId, mapId);
        var sub = new Subscription(map, lord, pawn);
        subscriptions.Add(sub.Epoch, sub);
        return new(sub.Start, sub.Start, sub.Baseline, sub.Baseline, Array.Empty<LordMembershipEvent>(), false, false, null);
    }

    [NativeTool("rimautotest/read_lord_membership")]
    public static LordMembershipInterval Read(LordMembershipCursor cursor) => Finish(cursor, false);

    [NativeTool("rimautotest/end_lord_membership")]
    public static LordMembershipInterval End(LordMembershipCursor cursor) => Finish(cursor, true);

    private static LordMembershipInterval Finish(LordMembershipCursor cursor, bool close)
    {
        var game = ActiveGame();
        if (cursor?.Epoch == null || !Games.TryGetValue(game, out var subscriptions) ||
            !subscriptions.TryGetValue(cursor.Epoch, out var sub) ||
            (cursor != sub.Start && !sub.Issued.Contains(cursor)))
            throw new ArgumentException("Unknown, expired, closed or cross-game membership cursor.");
        try { return sub.Read(cursor); }
        finally { if (close) subscriptions.Remove(sub.Epoch); }
    }

    internal static void Record(Lord lord, Pawn pawn, bool joined, PawnLostCondition? reason)
        => Observe(lord, pawn, joined, reason);

    internal static void MarkGap(Lord lord, Pawn pawn = null) => Observe(lord, pawn, null, null);

    private static void Observe(Lord lord, Pawn pawn, bool? joined, PawnLostCondition? reason)
    {
        if (Current.Game == null || !Games.TryGetValue(Current.Game, out var subscriptions)) return;
        foreach (var sub in subscriptions.Values)
        {
            try
            {
                if (sub.Lord != null && sub.Lord != lord) continue;
                if (sub.Pawn != null && pawn != null && sub.Pawn != pawn) continue;
                if (lord.Map != sub.Map) continue;
                if (sub.Pawn != null && pawn == null && sub.Pawn.GetLord() != lord &&
                    !lord.ownedPawns.Contains(sub.Pawn) && !sub.Expected.Contains(new(lord.GetUniqueLoadID(), sub.PawnId)))
                    continue;
                if (joined.HasValue) sub.Append(lord, pawn, joined.Value, reason);
                else sub.Gap();
            }
            catch (Exception)
            {
                // 观测失败仅使本次证据不完整，原版和其他订阅继续运行。
                sub.Gap();
            }
        }
    }
}
