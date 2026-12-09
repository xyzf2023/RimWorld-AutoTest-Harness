using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class GameConditionSnapshot
{
    [NativeTool("rimautotest/read_game_conditions", ReadOnly = true)]
    public static object ReadGameConditions(string mapId, string defName = null, int limit = 128)
    {
        if (limit is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(limit), "limit must be 1..1024.");
        if (defName != null && (defName.Length == 0 || defName != defName.Trim()))
            throw new ArgumentException("Expected an exact, non-blank defName.", nameof(defName));
        var game = Current.Game;
        var world = game?.World;
        string worldId = world?.info?.name;
        if (Current.ProgramState != ProgramState.Playing || string.IsNullOrWhiteSpace(worldId) || LongEventHandler.AnyEventNowOrWaiting)
            throw new InvalidOperationException("Game condition observation requires a loaded game and world.");
        var moment = new SnapshotMoment(game);
        var map = SceneIdentity.FindLoadedMap(mapId, out _);
        if (map == null || map.GetUniqueLoadID() != mapId)
            throw new ArgumentException("Expected the exact ID of one loaded map.", nameof(mapId));
        var local = map.gameConditionManager;
        var parent = world.gameConditionManager;
        if (local == null || parent == null || !ReferenceEquals(local.ownerMap, map) ||
            parent.ownerMap != null || !ReferenceEquals(local.Parent, parent))
            throw new InvalidOperationException("Game condition manager chain is unavailable or inconsistent.");

        var ids = new HashSet<int>();
        var entries = new List<object>();
        int totalCount = 0;
        ReadManager(local, "map", mapId);
        ReadManager(parent, "world", null);
        if (!ReferenceEquals(game.World, world) || !ReferenceEquals(SceneIdentity.FindLoadedMap(mapId, out _), map) ||
            !ReferenceEquals(local, map.gameConditionManager) || !ReferenceEquals(parent, world.gameConditionManager))
            throw new InvalidOperationException("Game condition observation target changed during the sample.");
        return new { success = true, readOnly = true, gameId = moment.VerifiedGameId(), gameTick = moment.Tick,
            worldId, mapId, defName, limit, totalCount, complete = totalCount == entries.Count,
            truncated = totalCount > entries.Count, entries };

        void ReadManager(GameConditionManager manager, string source, string sourceMapId)
        {
            var conditions = manager.ActiveConditions ?? throw new InvalidOperationException("Condition registry is unavailable.");
            foreach (var condition in conditions)
            {
                if (condition == null || !ReferenceEquals(condition.gameConditionManager, manager) ||
                    string.IsNullOrWhiteSpace(condition.def?.defName) || condition.uniqueID < 0 || !ids.Add(condition.uniqueID))
                    throw new InvalidOperationException("Condition registration or identity is missing, inconsistent or duplicated.");
                if (defName != null && condition.def.defName != defName) continue;
                ++totalCount;
                if (entries.Count >= limit) continue;

                // GetActiveCondition 只返回同 Def 首项。这里按登记实例读取，不凭倒计时自行判定已退场。
                int? questId = condition.quest?.id;
                if (questId < 0) throw new InvalidOperationException("Referenced quest has no valid ID.");
                bool permanent = condition.Permanent;
                entries.Add(new { conditionId = condition.GetUniqueLoadID(), defName = condition.def.defName, source,
                    sourceMapId, appliesToMap = AppliesToMap(condition, map), startTick = condition.startTick, permanent,
                    durationTicks = permanent ? (int?)null : condition.Duration,
                    remainingTicks = permanent ? (int?)null : condition.TicksLeft, questId });
            }
        }
    }

    private static bool? AppliesToMap(GameCondition condition, Map map)
    {
        // 与原版 GetAllGameConditionsAffectingMap 相同。地图范围读取失败时仍可证明实例登记。
        try { return condition.CanApplyOnMap(map); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }
}
