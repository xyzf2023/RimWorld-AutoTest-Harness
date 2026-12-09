using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using RimWorldAutoTestHarness.Runtime.Environment;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class FactionRelationSnapshot
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly FieldInfo Relations = typeof(Faction).GetField("relations", PrivateInstance);
    private static readonly FieldInfo CachedSituations = typeof(GoodwillSituationManager).GetField("cachedData", PrivateInstance);

    [NativeTool("rimautotest/read_faction_relation", ReadOnly = true)]
    public static object ReadFactionRelation(string fromId, string toId)
    {
        RequireId(fromId, nameof(fromId));
        RequireId(toId, nameof(toId));
        if (fromId == toId)
            throw new ArgumentException("Cannot read a faction's relation to itself: " + fromId);
        var game = Current.Game;
        var manager = game?.World?.factionManager;
        if (Current.ProgramState != ProgramState.Playing || LongEventHandler.AnyEventNowOrWaiting ||
            manager?.AllFactionsListForReading == null || game.questManager?.QuestsListForReading == null)
            throw new InvalidOperationException("An active Game with faction and quest registries is required.");
        var moment = new SnapshotMoment(game);
        var from = Resolve(fromId, nameof(fromId));
        var to = Resolve(toId, nameof(toId));
        var relation = StoredRelation(from, to);
        int baseGoodwill = relation.baseGoodwill;
        if (baseGoodwill is < -100 or > 100)
            throw new InvalidOperationException($"Invalid stored base goodwill for {fromId} -> {toId}.");
        var player = from.IsPlayer ? from : to.IsPlayer ? to : null;
        if (player != null && (from.IsPlayer == to.IsPlayer || !ReferenceEquals(manager.OfPlayer, player)))
            throw new InvalidOperationException("The selected player faction conflicts with the current faction registry.");
        var nonPlayer = player == null ? null : ReferenceEquals(player, from) ? to : from;
        int? goodwill = nonPlayer == null ? baseGoodwill : PlayerGoodwill(manager.goodwillSituationManager, nonPlayer, baseGoodwill);

        // 负向许可包含双方固定规则和任务锁；正向仅另加“玩家正在攻击该派系聚落”的限制。
        bool canDecrease = from.CanChangeGoodwillFor(to, -1);
        bool canIncrease = canDecrease;
        if (canIncrease && nonPlayer != null)
        {
            foreach (var map in game.Maps)
            {
                if (map?.info == null)
                    throw new InvalidOperationException("A loaded map has no map information.");
                if (map.info.parent is not Settlement settlement || !ReferenceEquals(settlement.Faction, nonPlayer))
                    continue;
                // 原版 HostileTo 默认会为缺失方向返回临时关系。只核实这一判断实际需要的方向。
                var towardsPlayer = ReferenceEquals(from, nonPlayer) ? relation : StoredRelation(nonPlayer, player);
                canIncrease = towardsPlayer.kind != FactionRelationKind.Hostile;
                break;
            }
        }
        if (!ReferenceEquals(game.World?.factionManager, manager))
            throw new InvalidOperationException("The faction registry changed during observation.");
        return new { success = true, readOnly = true, state = "observed", gameId = moment.VerifiedGameId(),
            gameTick = moment.Tick, fromId, toId, direction = "outgoing", kind = relation.kind.ToString(),
            baseGoodwill, goodwillState = goodwill.HasValue ? "known" : "uncached", goodwill, canIncrease, canDecrease };
    }

    private static void RequireId(string id, string parameter)
    {
        const string prefix = "Faction_";
        if (id == null || !id.StartsWith(prefix, StringComparison.Ordinal) ||
            !int.TryParse(id.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ||
            id != prefix + number.ToString(CultureInfo.InvariantCulture))
            throw new ArgumentException("Expected a canonical Faction_<nonnegative Int32> load ID.", parameter);
    }

    private static Faction Resolve(string id, string parameter)
    {
        try
        {
            var faction = PawnFixture.ResolveFaction(null, id, false);
            if (faction.def == null)
                throw new InvalidOperationException($"Faction '{id}' has no FactionDef.");
            return faction;
        }
        catch (PawnFixtureException ex)
        {
            throw new InvalidOperationException($"{parameter} '{id}': {ex.Code}.", ex);
        }
    }

    private static FactionRelation StoredRelation(Faction from, Faction to)
    {
        string pair = from.GetUniqueLoadID() + " -> " + to.GetUniqueLoadID();
        if (Relations?.GetValue(from) is not List<FactionRelation> rows)
            throw new InvalidOperationException("Faction relation records unavailable for " + pair + ".");
        FactionRelation match = null;
        foreach (var row in rows)
        {
            if (row?.other == null)
                throw new InvalidOperationException("A stored faction relation has no target when reading " + pair + ".");
            if (row.other.loadID != to.loadID) continue;
            if (!ReferenceEquals(row.other, to) || match != null)
                throw new InvalidOperationException("Ambiguous or stale faction relation for " + pair + ".");
            match = row;
        }
        if (match == null)
            throw new InvalidOperationException("Missing outgoing faction relation for " + pair + ".");
        if (!Enum.IsDefined(typeof(FactionRelationKind), match.kind))
            throw new InvalidOperationException("Invalid stored faction relation kind for " + pair + ".");
        return match;
    }

    private static int? PlayerGoodwill(GoodwillSituationManager manager, Faction other, int baseGoodwill)
    {
        // GetMaxGoodwill 在未命中时会重算情境、写缓存并通知关系变化，只取已存在的实值。
        if (manager == null || CachedSituations?.GetValue(manager) is not Dictionary<Faction, List<GoodwillSituationManager.CachedSituation>> cache)
            throw new InvalidOperationException("The existing goodwill situation cache is unavailable.");
        if (!cache.TryGetValue(other, out var situations)) return null;
        if (situations == null) throw new InvalidOperationException("Invalid cached goodwill situations.");
        int goodwill = baseGoodwill;
        foreach (var situation in situations)
            goodwill = Math.Min(goodwill, situation.maxGoodwill);
        if (goodwill < -100) throw new InvalidOperationException("The cached goodwill cap is outside the supported range.");
        return goodwill;
    }
}
