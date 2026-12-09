using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class QueuedIncidentSnapshot
{
    private readonly record struct Row(string Def, int FireTick, int RetryDurationTicks, bool TriedToFire);

    [NativeTool("rimautotest/read_queued_incidents")]
    public static object ReadQueuedIncidents(string target, string incidentDef = null, int limit = 128)
    {
        if (limit < 1 || limit > 1024) throw new ArgumentOutOfRangeException(nameof(limit), "limit must be 1..1024.");
        if (incidentDef != null && string.IsNullOrWhiteSpace(incidentDef))
            throw new ArgumentException("incidentDef must not be blank.", nameof(incidentDef));
        var game = Current.Game;
        if (Current.ProgramState != ProgramState.Playing || game?.World?.info == null || LongEventHandler.AnyEventNowOrWaiting)
            throw new InvalidOperationException("A loaded game is required to read queued incidents.");
        var moment = new SnapshotMoment(game);
        var requestedTarget = ResolveTarget(game, target);
        var queue = game.storyteller?.incidentQueue ?? throw new InvalidOperationException("Incident queue is unavailable.");

        // 逐个保留登记项。只为要返回的键累计重数，截断之后的同键项也计入。
        var rows = new List<Row>();
        var counts = new Dictionary<Row, int>();
        int totalCount = 0;
        foreach (QueuedIncident item in queue)
        {
            var firing = item?.FiringIncident;
            var actualTarget = firing?.parms?.target;
            if (actualTarget == null) throw new InvalidOperationException("Queued incident has no identifiable target.");
            if (!ReferenceEquals(actualTarget, requestedTarget)) continue;
            var def = firing.def?.defName;
            if (string.IsNullOrWhiteSpace(def)) throw new InvalidOperationException("Queued incident has no identifiable Def.");
            if (incidentDef != null && incidentDef != def) continue;
            totalCount++;
            var row = new Row(def, item.FireTick, item.RetryDurationTicks, item.TriedToFire);
            if (rows.Count < limit)
            {
                rows.Add(row);
                counts.TryAdd(row, 0);
            }
            if (counts.TryGetValue(row, out int previous)) counts[row] = previous + 1;
        }

        var entries = new List<object>(rows.Count);
        foreach (var row in rows)
            entries.Add(new { target, incidentDef = row.Def, fireTick = row.FireTick, retryDurationTicks = row.RetryDurationTicks,
                triedToFire = row.TriedToFire, due = moment.Tick >= row.FireTick, multiplicity = counts[row] });
        var execution = QueuedIncidentHistory.Read(game, queue, requestedTarget, target, incidentDef);
        return new { success = true, readOnly = true, gameId = moment.VerifiedGameId(), gameTick = moment.Tick,
            target, incidentDef, limit, totalCount, complete = totalCount == entries.Count, truncated = totalCount > entries.Count,
            entries, execution };
    }

    internal static IIncidentTarget ResolveTarget(Game game, string target)
    {
        if (target == "world") return game.World ?? throw new InvalidOperationException("World is unavailable.");
        var map = SceneIdentity.FindLoadedMap(target, out _);
        if (map == null || map.GetUniqueLoadID() != target)
            throw new ArgumentException("target must be world or the exact ID of one loaded map.", nameof(target));
        return map;
    }
}
