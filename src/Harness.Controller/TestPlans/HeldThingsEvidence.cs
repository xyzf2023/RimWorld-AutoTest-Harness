using System;
using System.Collections.Generic;
using System.Linq;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal sealed class HeldThingsEvidence
    {
        private readonly JsonObject sample;
        private readonly Dictionary<string, JsonObject> byChild = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        internal string Anchor { get; }
        internal string Slot => SemanticJson.GetString(sample, "holderSlot");
        internal bool IsPawnSlot => Slot == "pawn:inventory" || Slot == "pawn:equipment" ||
            Slot == "pawn:carry" || Slot == "pawn:apparel";
        internal bool Empty => byChild.Count == 0;

        private HeldThingsEvidence(JsonObject sample, string anchor)
        {
            this.sample = sample;
            Anchor = anchor;
        }

        internal static HeldThingsEvidence Parse(JsonObject sample)
        {
            string anchor = SemanticJson.GetString(sample, "anchorId");
            if (string.IsNullOrWhiteSpace(anchor) || SemanticJson.GetBool(sample, "success") != true ||
                SemanticJson.GetBool(sample, "readOnly") != true || SemanticJson.GetBool(sample, "complete") != true ||
                SemanticJson.GetBool(sample, "truncated") != false || !sample.TryGet("issues", out JsonValue issues) ||
                !(issues is JsonArray problems) || problems.Count != 0)
                throw Failed("Incomplete held-things evidence for '" + anchor + "': " +
                    (sample != null && sample.TryGet("issues", out JsonValue details) ? details.ToJsonString() : "missing evidence"));
            int depth = SemanticJson.GetInt(sample, "maxDepth") ?? 0;
            int limit = SemanticJson.GetInt(sample, "maxMembers") ?? 0;
            if (depth < 1 || depth > 2 || limit < 1 || limit > 1024 || !sample.TryGetInt64("tick", out _) ||
                !HasMapField(sample) || string.IsNullOrWhiteSpace(SemanticJson.GetString(sample, "holderSlot")) ||
                !sample.TryGet("edges", out JsonValue value) || !(value is JsonArray edges) || edges.Count > limit ||
                (sample.TryGet("returnedCount", out _) && SemanticJson.GetInt(sample, "returnedCount") != edges.Count))
                throw Failed("Invalid sample bounds, identity or edges for '" + anchor + "'.");

            var evidence = new HeldThingsEvidence(sample, anchor);
            if (evidence.Slot.StartsWith("pawn:", StringComparison.Ordinal) && !evidence.IsPawnSlot)
                throw Failed("Unknown Pawn holder slot '" + evidence.Slot + "'.");
            if (evidence.IsPawnSlot)
            {
                string state = edges.Count == 0 ? "empty" : "occupied";
                if (SemanticJson.GetString(sample, "slotState") != state ||
                    string.IsNullOrWhiteSpace(SemanticJson.GetString(sample, "ownerType")) ||
                    string.IsNullOrWhiteSpace(SemanticJson.GetString(sample, "mapId")) ||
                    !Guid.TryParseExact(SemanticJson.GetString(sample, "gameId"), "N", out Guid gameId) || gameId == Guid.Empty ||
                    (SemanticJson.GetLong(sample, "gameTick") ?? -1) < 0 ||
                    SemanticJson.GetInt(sample, "returnedCount") != edges.Count ||
                    SemanticJson.GetLong(sample, "tick") != SemanticJson.GetLong(sample, "gameTick") ||
                    sample.FirstDuplicateName() != null)
                    throw Failed("Missing or inconsistent slot evidence for '" + anchor + "' [" + evidence.Slot + "].");
            }
            for (int i = 0; i < edges.Count; i++)
            {
                var edge = edges[i] as JsonObject;
                string parent = SemanticJson.GetString(edge, "parentId");
                string child = SemanticJson.GetString(edge, "childId");
                int level = SemanticJson.GetInt(edge, "depth") ?? 0;
                if (string.IsNullOrWhiteSpace(parent) || string.IsNullOrWhiteSpace(child) ||
                    level < 1 || level > depth || string.IsNullOrWhiteSpace(SemanticJson.GetString(edge, "holderSlot")) ||
                    string.IsNullOrWhiteSpace(SemanticJson.GetString(edge, "defName")) ||
                    (SemanticJson.GetInt(edge, "stackCount") ?? 0) < 1 || !SemanticJson.GetBool(edge, "spawned").HasValue ||
                    !HasMapField(edge))
                    throw Failed("Incomplete edge '" + parent + "' -> '" + child + "'.");
                if (SemanticJson.GetBool(edge, "reverseMatches") != true || SemanticJson.GetString(edge, "reverseParentId") != parent)
                    throw Failed("Reverse owner mismatch on '" + parent + "' -> '" + child + "'.");
                if (evidence.IsPawnSlot)
                {
                    string ownerType = SemanticJson.GetString(edge, "ownerType");
                    if (edge.FirstDuplicateName() != null || string.IsNullOrWhiteSpace(ownerType) ||
                        SemanticJson.GetString(edge, "reverseOwnerType") != ownerType ||
                        (parent == anchor && ownerType != SemanticJson.GetString(sample, "ownerType")))
                        throw Failed("Tracker owner evidence differs on " + Describe(edge) + ".");
                    if (parent == anchor && (SemanticJson.GetBool(edge, "spawned") != false ||
                        SemanticJson.GetString(edge, "mapId") != null))
                        throw Failed("Direct tracker member is also reported on a map: " + Describe(edge) + ".");
                }
                if (child == anchor || evidence.byChild.ContainsKey(child))
                    throw Failed("Cycle or repeated child on '" + parent + "' -> '" + child + "'.");
                evidence.byChild.Add(child, edge);
            }
            foreach (var edge in evidence.byChild.Values)
            {
                string parent = SemanticJson.GetString(edge, "parentId");
                int? level = SemanticJson.GetInt(edge, "depth");
                bool connected = parent == anchor
                    ? level == 1 && SemanticJson.GetString(edge, "holderSlot") == SemanticJson.GetString(sample, "holderSlot")
                    : evidence.byChild.TryGetValue(parent, out var outer) && SemanticJson.GetInt(outer, "depth") + 1 == level;
                if (!connected) throw Failed("Disconnected or mis-scoped edge " + Describe(edge) + ".");
            }
            return evidence;
        }

        internal void CheckEdge(string parent, string child, bool present)
        {
            if (IsPawnSlot && !present && parent != Anchor)
                throw Failed("A nested parent requires its own resolved slot for an absence assertion.");
            if (parent != Anchor && !byChild.ContainsKey(parent))
                throw Failed("Parent '" + parent + "' was not observed under '" + Anchor + "'.");
            bool found = byChild.TryGetValue(child, out JsonObject edge);
            bool belongs = found && SemanticJson.GetString(edge, "parentId") == parent;
            if (belongs != present)
                throw Failed("Expected '" + parent + "' -> '" + child + "' present=" + present +
                    ". Observed " + (found ? Describe(edge) : "no direct edge to '" + child + "'") + ".");
        }

        internal void CheckEmpty(bool empty)
        {
            if (string.IsNullOrWhiteSpace(SemanticJson.GetString(sample, "ownerType")) ||
                SemanticJson.GetString(sample, "slotState") != (Empty ? "empty" : "occupied"))
                throw Failed("Missing verified root slot state for '" + Anchor + "' [" + Slot + "].");
            if (Empty != empty)
                throw Failed("Expected '" + Anchor + "' [" + Slot + "] empty=" + empty + ".");
        }

        internal void Compare(HeldThingsEvidence expected)
        {
            foreach (string key in new[] { "anchorId", "mapId", "holderSlot", "maxDepth" })
                CompareField(expected.sample, sample, key, "scope of '" + expected.Anchor + "'");
            if (IsPawnSlot)
            {
                CompareField(expected.sample, sample, "ownerType", "tracker of '" + Anchor + "'");
                CompareField(expected.sample, sample, "maxMembers", "tracker of '" + Anchor + "'");
            }
            foreach (var item in expected.byChild)
            {
                if (!byChild.TryGetValue(item.Key, out var actual))
                {
                    string extra = "";
                    foreach (var candidate in byChild)
                        if (!expected.byChild.ContainsKey(candidate.Key)) { extra = " Unexpected " + Describe(candidate.Value) + "."; break; }
                    throw Failed("Missing " + Describe(item.Value) + "." + extra);
                }
                foreach (string key in new[] { "parentId", "holderSlot", "depth", "defName", "stackCount", "spawned", "mapId" })
                    CompareField(item.Value, actual, key, Describe(item.Value));
            }
            foreach (var item in byChild)
                if (!expected.byChild.ContainsKey(item.Key)) throw Failed("Unexpected " + Describe(item.Value) + ".");
        }

        internal static JsonObject Transfer(HeldThingsEvidence from, HeldThingsEvidence fromAfter,
            HeldThingsEvidence to, HeldThingsEvidence toAfter, string child)
        {
            foreach (var part in new[] { from, fromAfter, to, toAfter })
            {
                if (!part.IsPawnSlot) throw Failed("Transfer requires four named Pawn tracker samples.");
                foreach (string key in new[] { "anchorId", "mapId", "maxDepth", "maxMembers" })
                    CompareField(from.sample, part.sample, key, "transfer scope");
            }
            if (from.Slot == to.Slot || fromAfter.Slot != from.Slot || toAfter.Slot != to.Slot)
                throw Failed("Transfer requires two distinct slots with the same selections before and after.");
            CompareField(from.sample, fromAfter.sample, "ownerType", "source tracker");
            CompareField(to.sample, toAfter.sample, "ownerType", "target tracker");
            CheckEndpoint(from, to);
            CheckEndpoint(fromAfter, toAfter);

            from.CheckEdge(from.Anchor, child, true);
            fromAfter.CheckEdge(from.Anchor, child, false);
            to.CheckEdge(to.Anchor, child, false);
            toAfter.CheckEdge(to.Anchor, child, true);
            if (!from.OtherDirectIds(child).SetEquals(fromAfter.OtherDirectIds(child)) ||
                !to.OtherDirectIds(child).SetEquals(toAfter.OtherDirectIds(child)))
                throw Failed("Other direct member IDs changed during transfer of '" + child + "'.");
            JsonObject moved = from.byChild[child];
            foreach (string key in new[] { "defName", "stackCount" })
                CompareField(moved, toAfter.byChild[child], key, "transferred child '" + child + "'");
            var result = new JsonObject();
            result.Add("anchorId", from.Anchor);
            result.Add("sourceSlot", from.Slot);
            result.Add("targetSlot", to.Slot);
            result.Add("childId", child);
            result.Add("defName", SemanticJson.GetString(moved, "defName"));
            result.Add("stackCount", SemanticJson.GetInt(moved, "stackCount").Value);
            result.Add("passed", true);
            return result;
        }

        private HashSet<string> OtherDirectIds(string child) => new HashSet<string>(
            byChild.Where(pair => pair.Key != child && SemanticJson.GetString(pair.Value, "parentId") == Anchor)
                .Select(pair => pair.Key), StringComparer.Ordinal);

        private static void CheckEndpoint(HeldThingsEvidence source, HeldThingsEvidence target)
        {
            CompareField(source.sample, target.sample, "gameId", "paired slot samples");
            CompareField(source.sample, target.sample, "gameTick", "paired slot samples");
            if (source.byChild.Keys.Any(target.byChild.ContainsKey))
                throw Failed("The same child ID occurs in both slot samples at one endpoint.");
        }

        private static bool HasMapField(JsonObject row) =>
            row.TryGet("mapId", out JsonValue map) && (map.IsNull || (map.IsString && !string.IsNullOrWhiteSpace(map.AsString())));

        private static void CompareField(JsonObject expected, JsonObject actual, string key, string context)
        {
            expected.TryGet(key, out var left);
            actual.TryGet(key, out var right);
            if (left.ToJsonString() != right.ToJsonString())
                throw Failed(context + " differs on " + key + ": expected " + left.ToJsonString() + ", observed " + right.ToJsonString() + ".");
        }

        private static string Describe(JsonObject edge) =>
            "'" + SemanticJson.GetString(edge, "parentId") + "' [" + SemanticJson.GetString(edge, "holderSlot") +
            "] -> '" + SemanticJson.GetString(edge, "childId") + "'";

        private static TestPlanException Failed(string message) => new TestPlanException(TestPlanErrorKind.AssertionFailed, message);
    }
}
