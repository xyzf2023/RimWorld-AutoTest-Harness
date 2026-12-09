using System.Text.Json;
using RimWorld;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;

var output = Directory.CreateDirectory(args.Single());
var checks = new List<string>();
const string target = "TargetQuest";
JsonElement Read(string name = null, int? id = null, string root = target, int limit = 128)
{
    var snapshot = JsonSerializer.SerializeToElement(QuestSnapshot.SnapshotQuests(id, root, limit));
    if (name != null) File.WriteAllText(Path.Combine(output.FullName, name + ".json"), snapshot.GetRawText());
    return snapshot;
}
void Check(string name, bool passed)
{
    if (!passed) throw new InvalidOperationException(name);
    checks.Add(name);
}
bool Rejected(Func<JsonElement> read)
{
    try { return !read().GetProperty("success").GetBoolean(); }
    catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return true; }
}
static bool Matches(JsonElement sample, params (int Id, string State)[] expected) =>
    sample.GetProperty("success").GetBoolean() && sample.GetProperty("complete").GetBoolean() &&
    !sample.GetProperty("truncated").GetBoolean() && sample.GetProperty("totalCount").GetInt32() == expected.Length &&
    sample.GetProperty("entries").EnumerateArray()
        .Select(r => (r.GetProperty("questId").GetInt32(), r.GetProperty("state").GetString()))
        .OrderBy(r => r.Item1).SequenceEqual(expected.OrderBy(r => r.Id));

Current.Game = new Game();
var game = Current.Game;
game.tickManager.TicksGame = 100;
var quests = game.questManager.QuestsListForReading;
var historical = new Quest(31, target, QuestState.EndedSuccess);
var issued = new Quest(64, target, QuestState.Ongoing);
quests.Add(new Quest(77, "OtherRoot", QuestState.Ongoing));
var empty = Read("empty");
Check("complete filtered empty set", Matches(empty) &&
    empty.GetProperty("gameId").GetString() == game.FixtureId &&
    empty.GetProperty("gameTick").GetInt32() == 100 && empty.GetProperty("includesHistorical").GetBoolean());
quests.Add(historical);
Check("existing same-root historical quest", Matches(Read("before"), (31, "EndedSuccess")));
game.tickManager.TicksGame++;
quests.Add(issued);
quests.Add(new Quest(78, "OtherRoot", QuestState.Ongoing));
var after = Read("after");
Check("both same-root IDs, unrelated concurrent addition excluded", Matches(after, (31, "EndedSuccess"), (64, "Ongoing")) &&
    after.GetProperty("entries").EnumerateArray().All(r => r.GetProperty("rootDef").GetString() == target));
Check("unfiltered sample includes unrelated roots", Read("all", root: null).GetProperty("totalCount").GetInt32() == 4);
Check("exact limit is complete", Matches(Read(limit: 2), (31, "EndedSuccess"), (64, "Ongoing")));
var truncated = Read("truncated", limit: 1);
Check("truncated returns true filtered total", truncated.GetProperty("totalCount").GetInt32() == 2 &&
    truncated.GetProperty("entries").GetArrayLength() == 1 && truncated.GetProperty("truncated").GetBoolean() &&
    !truncated.GetProperty("complete").GetBoolean());
Check("id alone", Matches(Read(id: 64, root: null), (64, "Ongoing")));
Check("id and root intersect", Matches(Read(id: 64, root: "OtherRoot")));
var byId = Read("ongoing", 64);
Check("exact quest ID and root", Matches(byId, (64, "Ongoing")) && byId.GetProperty("questId").GetInt32() == 64);
game.tickManager.TicksGame++;
issued.State = QuestState.EndedFailed;
Check("same ID now ended", Matches(Read("ended", 64), (64, "EndedFailed")));
Check("state-only transition keeps both IDs", Matches(Read("changed"), (31, "EndedSuccess"), (64, "EndedFailed")));
quests.Remove(issued);
game.tickManager.TicksGame++;
Check("removed ID has no observed terminal state", Matches(Read("removed"), (31, "EndedSuccess")));
Check("invalid bounds rejected", Rejected(() => Read(limit: 0)) && Rejected(() => Read(limit: int.MaxValue)));
quests.Add(new Quest(31, target, QuestState.Ongoing));
Check("duplicate IDs rejected", Rejected(() => Read()));
quests.RemoveAt(quests.Count - 1);
Current.Game = new Game();
Current.Game.tickManager.TicksGame = 200;
var reloaded = Read("reloaded");
Check("new Game receives distinct identity", reloaded.GetProperty("gameId").GetString() != game.FixtureId);
LongEventHandler.AnyEventNowOrWaiting = true;
Check("read during transition rejected", Rejected(() => Read()));
LongEventHandler.AnyEventNowOrWaiting = false;
Current.Game = null;
Check("no Game rejected", Rejected(() => Read()));
File.WriteAllText(Path.Combine(output.FullName, "checks.json"),
    JsonSerializer.Serialize(new { source = "production Quest reader with in-memory game fixture", checks }));
Console.WriteLine($"{checks.Count} checks passed. Samples: {output.FullName}");
