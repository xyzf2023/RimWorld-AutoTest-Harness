using System;
using System.Collections.Generic;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class QuestSnapshot
{
    [NativeTool("rimautotest/snapshot_quests", ReadOnly = true)]
    public static object SnapshotQuests(int? questId = null, string rootDef = null, int limit = 128)
    {
        if (questId < 0) throw new ArgumentOutOfRangeException(nameof(questId));
        if (rootDef != null && string.IsNullOrWhiteSpace(rootDef))
            throw new ArgumentException("rootDef must not be blank.", nameof(rootDef));
        if (limit < 1 || limit > 1024)
            throw new ArgumentOutOfRangeException(nameof(limit), "limit must be 1..1024.");

        var game = Current.Game;
        if (Current.ProgramState != ProgramState.Playing || game?.World?.info == null ||
            game.tickManager == null || LongEventHandler.AnyEventNowOrWaiting)
            throw new InvalidOperationException("Quest observation requires a loaded game.");

        // 管理器的全表包含仍保留的历史任务。必须先检查身份，再按根 Def 过滤。
        var quests = Find.QuestManager?.QuestsListForReading
            ?? throw new InvalidOperationException("Quest manager is unavailable.");
        int gameTick = game.tickManager.TicksGame;
        var ids = new HashSet<int>();
        var entries = new List<object>();
        int totalCount = 0;
        foreach (var quest in quests)
        {
            if (quest == null || quest.id < 0 || string.IsNullOrWhiteSpace(quest.root?.defName))
                throw new InvalidOperationException("Quest has no valid ID or root Def.");
            if (!ids.Add(quest.id))
                throw new InvalidOperationException("Duplicate quest ID: " + quest.id);
            if ((questId.HasValue && quest.id != questId.Value) ||
                (rootDef != null && quest.root.defName != rootDef)) continue;

            ++totalCount;
            if (entries.Count < limit)
                entries.Add(new { questId = quest.id, rootDef = quest.root.defName, state = quest.State.ToString() });
        }

        return new
        {
            success = true, readOnly = true, gameId = ScenarioIdentity.GameId(game), gameTick,
            includesHistorical = true, questId, rootDef, limit, totalCount,
            complete = entries.Count == totalCount, truncated = entries.Count < totalCount, entries
        };
    }
}
