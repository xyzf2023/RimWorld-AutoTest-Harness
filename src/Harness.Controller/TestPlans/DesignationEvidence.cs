using System;
using System.Collections.Generic;
using System.Linq;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using Entry = (string Def, string Kind, int X, int Z, string ThingId);

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal sealed class DesignationEvidence
{
    internal readonly string MapId;
    internal readonly string DefName;
    internal readonly (int X, int Z, int Width, int Height) Rect;
    internal readonly int Tick;
    internal readonly int Limit;
    internal readonly bool Complete;
    internal readonly HashSet<Entry> Entries;

    internal DesignationEvidence(JsonObject sample)
    {
        MapId = SemanticJson.GetString(sample, "mapId");
        var rect = SemanticJson.GetObject(sample, "rect");
        Rect = (Integer(rect, "x"), Integer(rect, "z"), Integer(rect, "width"), Integer(rect, "height"));
        Tick = Integer(sample, "gameTick");
        Limit = Integer(sample, "limit");
        int total = Integer(sample, "totalCount");
        if (string.IsNullOrWhiteSpace(MapId) || SemanticJson.GetBool(sample, "success") != true ||
            SemanticJson.GetBool(sample, "readOnly") != true || Tick < 0 || total < 0 || Limit < 1 || Limit > 1024 ||
            Rect.X < 0 || Rect.Z < 0 || Rect.Width < 1 || Rect.Height < 1 || (long)Rect.Width * Rect.Height > 4096)
            throw Failed("Invalid designation snapshot header.");
        if (!sample.TryGet("defName", out var filter) ||
            !(filter.IsNull || filter.IsString && !string.IsNullOrWhiteSpace(filter.AsString())))
            throw Failed("Invalid designation filter.");
        DefName = SemanticJson.GetString(sample, "defName");
        Complete = total <= Limit;
        if (SemanticJson.GetBool(sample, "complete") != Complete || SemanticJson.GetBool(sample, "truncated") != !Complete ||
            !sample.TryGet("entries", out var rows) || !(rows is JsonArray array) || array.Count != Math.Min(total, Limit))
            throw Failed("Inconsistent designation count or completeness.");
        Entries = ParseEntries(array);
    }

    internal void RequireComplete()
    {
        if (!Complete) throw Failed("Exact designation assertion requires a complete snapshot. The sample was truncated.");
    }

    internal void CheckSelection(DesignationEvidence after)
    {
        if (MapId != after.MapId || Rect != after.Rect || DefName != after.DefName)
            throw Failed("Designation snapshots differ in map, rect or defName filter.");
    }

    internal HashSet<Entry> ParseEntries(JsonArray array)
    {
        if (array == null || array.Count > 1024) throw Failed("Expected an array of at most 1024 designations.");
        var entries = new HashSet<Entry>();
        for (int i = 0; i < array.Count; ++i)
        {
            var row = array[i] as JsonObject;
            string def = SemanticJson.GetString(row, "defName");
            string kind = SemanticJson.GetString(row, "targetKind");
            string thingId = SemanticJson.GetString(row, "thingId");
            int x = Integer(row, "x"), z = Integer(row, "z");
            if (string.IsNullOrWhiteSpace(def) || (DefName != null && def != DefName) ||
                x < Rect.X || x >= (long)Rect.X + Rect.Width || z < Rect.Z || z >= (long)Rect.Z + Rect.Height)
                throw Failed("Designation row outside the snapshot's rectangle or Def filter.");
            if (kind == "thing" ? string.IsNullOrWhiteSpace(thingId) :
                kind != "cell" || (row.TryGet("thingId", out var id) && !id.IsNull))
                throw Failed("Invalid designation targetKind or thingId.");
            if (!entries.Add((def, kind, x, z, thingId))) throw Failed("Duplicate designation row at " + x + "," + z + ".");
        }
        return entries;
    }

    internal static void AssertSet(string field, HashSet<Entry> expected, IEnumerable<Entry> observed)
    {
        PlanRowSet.AssertEqual("Designation " + field, expected, observed);
    }

    private static int Integer(JsonObject row, string key) => SemanticJson.GetInt(row, key)
        ?? throw Failed("Missing or invalid designation field: " + key + ".");
    private static TestPlanException Failed(string message) => new TestPlanException(TestPlanErrorKind.AssertionFailed, message);
}
