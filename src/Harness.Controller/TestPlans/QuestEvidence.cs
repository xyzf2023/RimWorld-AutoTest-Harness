using System;
using System.Collections.Generic;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal sealed class QuestEvidence
{
    internal const int DefaultLimit = 128;
    internal const int MaxLimit = 1024;
    internal readonly int? QuestId;
    internal readonly string RootDef;
    internal readonly int Limit;
    private readonly string gameId;
    private readonly int gameTick;
    private readonly bool complete;
    private readonly SortedDictionary<int, JsonObject> entries;

    internal QuestEvidence(JsonObject snapshot)
    {
        gameId = SemanticJson.GetString(snapshot, "gameId");
        gameTick = SemanticJson.GetInt(snapshot, "gameTick") ?? -1;
        Limit = SemanticJson.GetInt(snapshot, "limit") ?? 0;
        int total = SemanticJson.GetInt(snapshot, "totalCount") ?? -1;
        if (SemanticJson.GetBool(snapshot, "success") != true || SemanticJson.GetBool(snapshot, "readOnly") != true ||
            SemanticJson.GetBool(snapshot, "includesHistorical") != true || string.IsNullOrWhiteSpace(gameId) ||
            gameTick < 0 || total < 0 || Limit < 1 || Limit > MaxLimit)
            throw Invalid("Invalid Quest snapshot identity, history coverage, count or limit.");

        QuestId = SemanticJson.GetInt(snapshot, "questId");
        RootDef = SemanticJson.GetString(snapshot, "rootDef");
        if (!snapshot.TryGet("questId", out var id) || (!id.IsNull && !(QuestId >= 0)) ||
            !snapshot.TryGet("rootDef", out var def) || (!def.IsNull && string.IsNullOrWhiteSpace(RootDef)) ||
            (QuestId.HasValue && total > 1))
            throw Invalid("Invalid Quest snapshot filter or multiple matches for a unique questId.");

        complete = total <= Limit;
        if (SemanticJson.GetBool(snapshot, "complete") != complete || SemanticJson.GetBool(snapshot, "truncated") != !complete ||
            !snapshot.TryGet("entries", out var value) || !(value is JsonArray rows) || rows.Count != Math.Min(total, Limit))
            throw Invalid("Inconsistent Quest snapshot rows, count or completeness.");
        entries = Index(rows);
    }

    private void RequireComplete()
    {
        if (!complete) throw Invalid("Quest assertion requires a complete snapshot. The sample was truncated.");
    }

    private SortedDictionary<int, JsonObject> Index(JsonArray rows)
    {
        if (rows == null || rows.Count > MaxLimit) throw Invalid("Expected a bounded Quest array.");
        var indexed = new SortedDictionary<int, JsonObject>();
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i] as JsonObject;
            int id = SemanticJson.GetInt(row, "questId") ?? -1;
            string root = SemanticJson.GetString(row, "rootDef");
            string state = SemanticJson.GetString(row, "state");
            if (id < 0 || string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(state) ||
                (QuestId.HasValue && id != QuestId) || (RootDef != null && RootDef != root))
                throw Invalid("Invalid Quest row or row outside the filter at index " + i + ".");
            if (indexed.ContainsKey(id)) throw Invalid("Duplicate questId " + id + ".");
            indexed.Add(id, row);
        }
        return indexed;
    }

    internal JsonObject AssertSet(JsonArray expected)
    {
        RequireComplete();
        var wanted = Index(expected);
        if (entries.Count != wanted.Count) throw Invalid("Expected " + wanted.Count + " quests, observed " + entries.Count + ".");
        foreach (var pair in wanted)
        {
            if (!entries.TryGetValue(pair.Key, out var actual) ||
                SemanticJson.GetString(actual, "rootDef") != SemanticJson.GetString(pair.Value, "rootDef") ||
                SemanticJson.GetString(actual, "state") != SemanticJson.GetString(pair.Value, "state"))
                throw Invalid("Quest " + pair.Key + " was missing or differed in rootDef or state.");
        }
        var result = new JsonObject();
        result.Add("passed", true);
        result.Add("matchedCount", entries.Count);
        return result;
    }

    internal JsonObject Delta(QuestEvidence after)
    {
        RequireComplete();
        after.RequireComplete();
        if (gameId != after.gameId || QuestId != after.QuestId || RootDef != after.RootDef || gameTick > after.gameTick)
            throw Invalid("Quest delta requires the same Game, matching filters and forward sampling order.");

        var added = new JsonArray();
        var removed = new JsonArray();
        var changed = new JsonArray();
        foreach (var pair in entries)
        {
            if (!after.entries.TryGetValue(pair.Key, out var next))
            {
                removed.Add(pair.Value);
                continue;
            }
            string root = SemanticJson.GetString(pair.Value, "rootDef");
            if (root != SemanticJson.GetString(next, "rootDef"))
                throw Invalid("Quest " + pair.Key + " changed rootDef between samples.");
            string beforeState = SemanticJson.GetString(pair.Value, "state");
            string afterState = SemanticJson.GetString(next, "state");
            if (beforeState != afterState)
            {
                var change = new JsonObject();
                change.Add("questId", pair.Key);
                change.Add("rootDef", root);
                change.Add("beforeState", beforeState);
                change.Add("afterState", afterState);
                changed.Add(change);
            }
        }
        foreach (var pair in after.entries)
            if (!entries.ContainsKey(pair.Key)) added.Add(pair.Value);

        var result = new JsonObject();
        result.Add("gameId", gameId);
        result.Add("added", added);
        result.Add("removed", removed);
        result.Add("changed", changed);
        result.Add("addedCount", added.Count);
        result.Add("removedCount", removed.Count);
        result.Add("changedCount", changed.Count);
        result.Add("singleAdded", added.Count == 1 ? added[0] : JsonValue.Null);
        result.Add("singleRemoved", removed.Count == 1 ? removed[0] : JsonValue.Null);
        result.Add("singleChanged", changed.Count == 1 ? changed[0] : JsonValue.Null);
        return result;
    }

    private static TestPlanException Invalid(string message) => new TestPlanException(TestPlanErrorKind.AssertionFailed, message);
}
