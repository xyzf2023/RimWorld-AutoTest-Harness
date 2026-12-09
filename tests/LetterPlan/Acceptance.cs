using System;
using System.Globalization;
using System.IO;
using System.Threading;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using RimWorldAutoTestHarness.Controller.TestPlans;
using RimWorldAutoTestHarness.Controller.TestPlans.Steps;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace LetterPlan;

internal static class Acceptance
{
    private static void Main(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("Expected reader.json and an output file.");
        var samples = GetObject(JsonValue.Parse(File.ReadAllText(args[0])).AsObject(), "samples");
        var hit = GetObject(samples, "twoFilters");
        var empty = GetObject(samples, "empty");
        if (GetInt(hit, "count") != 1 || GetInt(empty, "count") != 0)
            throw new InvalidDataException("Expected one intersection and one empty intersection.");
        var checks = new JsonArray();

        void Case(string name, JsonObject sample, string expected = "PASS", Action<JsonObject> corrupt = null,
            bool dynamic = false, string foreignSource = null, bool wrongField = false, bool questDelta = false)
        {
            var context = new TestPlanContext();
            var step = new TestStepModel { ElementName = "ReadReceivedLetters", Phase = TestPlanPhase.Act };
            var request = new JsonObject();
            foreach (string key in new[] { "after", "through" })
            {
                var cursor = GetObject(sample, key);
                context.SetResult(key, cursor, "CaptureLetterCursor");
                request.Add(key, cursor);
                step.Attributes.Add(key, "$" + key);
            }
            int questId = GetInt(sample, "questId").Value;
            string factionId = GetString(sample, "factionId");
            string questRef = questDelta ? "$delta.singleAdded.questId" : "$quests.questId";
            step.Attributes.Add("questId", dynamic ? (wrongField ? "$quests.gameTick" : questRef)
                : questId.ToString(CultureInfo.InvariantCulture));
            step.Attributes.Add("factionId", dynamic ? "$health.factionId" : factionId);
            request.Add("questId", questId);
            request.Add("factionId", factionId);
            if (dynamic)
            {
                // 使用与送达区间同号的任务和派系，另造一次跨 Game 的同号采样。
                var game = GetString(sample, "gameId");
                string differentGame = Guid.NewGuid().ToString("N");
                var quests = JsonValue.Parse("{\"success\":true,\"readOnly\":true,\"includesHistorical\":true,\"complete\":true,\"truncated\":false,\"rootDef\":null,\"limit\":128,\"totalCount\":1}").AsObject();
                quests.Add("gameId", foreignSource == "quest" ? differentGame : game);
                quests.Add("gameTick", questId);
                quests.Add("questId", questId);
                var row = JsonValue.Parse("{\"rootDef\":\"FixtureQuest\",\"state\":\"Ongoing\"}").AsObject();
                row.Add("questId", questId);
                var entries = new JsonArray();
                entries.Add(row);
                quests.Add("entries", entries);
                context.SetResult("quests", quests, "SnapshotQuests");
                if (questDelta)
                {
                    var before = JsonValue.Parse(quests.ToJsonString()).AsObject();
                    Change(before, "totalCount", 0);
                    Change(before, "entries", new JsonArray());
                    context.SetResult("before", before, "SnapshotQuests");
                    var compare = new TestStepModel { ElementName = "AssertQuestDelta", Phase = TestPlanPhase.Assert };
                    compare.Attributes.Add("before", "$before");
                    compare.Attributes.Add("after", "$quests");
                    compare.Attributes.Add("addedCount", "1");
                    compare.Attributes.Add("removedCount", "0");
                    compare.Attributes.Add("changedCount", "0");
                    var delta = StepExecutors.ExecuteAsync(null, context, compare, CancellationToken.None).GetAwaiter().GetResult();
                    context.SetResult("delta", delta, compare.ElementName);
                }
                var health = new JsonObject();
                health.Add("gameId", foreignSource == "faction" ? differentGame : game);
                health.Add("factionId", factionId);
                context.SetResult("health", health, "SnapshotPawnHealth");
            }
            var reply = JsonValue.Parse(sample.ToJsonString()).AsObject();
            corrupt?.Invoke(reply);
            if (foreignSource == null && !wrongField)
                PlanNativeTool.Replay("rimautotest/read_received_letters", request, reply);
            string outcome = "PASS";
            try
            {
                var actual = StepExecutors.ExecuteAsync(null, context, step, CancellationToken.None)
                    .GetAwaiter().GetResult();
                var summary = TestPlanResultSummary.Build(actual, step.ElementName);
                foreach (string key in new[] { "gameId", "questId", "factionId", "after", "through", "count", "matches" })
                    if (!summary.TryGet(key, out var value) || !sample.TryGet(key, out var original) ||
                        value.ToJsonString() != original.ToJsonString())
                        throw new InvalidDataException("Summary lost field " + key);
            }
            catch (TestPlanException ex) { outcome = ex.ErrorKindName; }
            catch (SemanticException ex) { outcome = ex.Kind.ToString(); }
            if (outcome != expected || PlanNativeTool.Pending != 0)
                throw new InvalidDataException(name + ": " + outcome + ", expected " + expected);
            var check = new JsonObject();
            check.Add("case", name);
            check.Add("outcome", outcome);
            checks.Add(check);
        }
        Case("literal_intersection", hit);
        Case("valid_zero", empty);
        Case("same_game_snapshot_ids", hit, dynamic: true);
        Case("same_game_quest_delta", hit, dynamic: true, questDelta: true);
        Case("quest_from_previous_game", hit, "AssertionFailed", dynamic: true, foreignSource: "quest");
        Case("faction_from_previous_game", hit, "AssertionFailed", dynamic: true, foreignSource: "faction");
        Case("tick_has_same_number_as_quest_id", hit, "TestPlanStepError", dynamic: true, wrongField: true);
        const string invalid = "SemanticVerificationFailed";
        Case("zero_without_filter_echo", empty, invalid, r => r.Remove("questId"));
        Case("wrong_faction_echo", empty, invalid, r => Change(r, "factionId", "Faction_12345"));
        Case("wrong_interval_epoch", hit, invalid, r => Change(GetObject(r, "through"), "epoch", Guid.NewGuid().ToString("N")));
        Case("wrong_game", hit, invalid, r => Change(r, "gameId", Guid.NewGuid().ToString("N")));
        Case("count_disagrees", hit, invalid, r => Change(r, "count", 0));
        Case("wrong_quest_row", hit, invalid, r => Change(First(r), "questId", 998));
        Case("unknown_quest_row", hit, invalid, r => Change(First(r), "questState", "unobservable"));
        Case("faction_field_missing", hit, invalid, r => First(r).Remove("factionState"));
        Case("letter_identity_missing", hit, invalid, r => First(r).Remove("letterId"));
        var report = new JsonObject();
        report.Add("scope", "Registered Controller steps with production reader samples and in-process native receipt replay");
        report.Add("gameStarted", false);
        report.Add("checks", checks);
        File.WriteAllText(args[1], report.ToJsonString());
        Console.WriteLine(checks.Count + " Controller letter checks passed.");
    }

    private static JsonObject First(JsonObject reply)
    {
        if (!reply.TryGet("matches", out var rows)) throw new InvalidDataException("Missing reader rows.");
        return rows.AsArray()[0].AsObject();
    }

    private static void Change(JsonObject obj, string field, object value)
    {
        obj.Remove(field);
        obj.Add(field, JsonValue.FromObject(value));
    }
}
