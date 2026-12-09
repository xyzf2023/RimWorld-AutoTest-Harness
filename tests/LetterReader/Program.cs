using System.Text.Json;
using HarmonyLib;
using RimWorld;
using RimWorldAutoTestHarness.Tools;
using Verse;

if (args.Length != 1) throw new ArgumentException("Expected output JSON path.");
var checks = new List<string>();
var samples = new Dictionary<string, object>();
void Check(string name, bool passed)
{
    if (!passed) throw new InvalidOperationException(name);
    checks.Add(name);
}
void Reject<T>(string name, Action action) where T : Exception
{
    try { action(); }
    catch (T) { checks.Add(name); return; }
    throw new InvalidOperationException("Expected rejection: " + name);
}

var harmony = new Harmony("offline.e05.letter-reader");
harmony.CreateClassProcessor(typeof(LetterDeliveryPatch)).Patch();
Check("production delivery hook installed on fixture", LetterDeliveryPatch.Installed);
var stack = Find.LetterStack;
var a = new Quest(11);
var b = new Quest(12);
Find.QuestManager.QuestsListForReading.AddRange([a, b]);
var x = new Faction(41);
var y = new Faction(42);
Find.FactionManager.AllFactionsListForReading.AddRange([x, y]);
string xid = x.GetUniqueLoadID(), yid = y.GetUniqueLoadID();
ChoiceLetter Invite(int id, Quest quest, Faction faction) => new(id) { quest = quest, relatedFaction = faction };
var first = Invite(1, a, x);
var second = Invite(2, b, y);
var third = Invite(3, b, x);
var delayed = Invite(4, a, y);

var start = LetterObservation.Capture();
stack.ReceiveLetter(delayed, delay: 10);
Check("delayed fixture branch records no arrival", LetterObservation.Read(start, questId: a.id).Count == 0);
stack.ReceiveLetter(first);
stack.ReceiveLetter(second);
stack.ReceiveLetter(third);
var through = LetterObservation.Capture();
stack.Open.Clear();
first.quest = b;
first.relatedFaction = y;
var initial = LetterObservation.Read(start, through, "FixtureInvite", "Same title", "Same body");
samples["deliveredAndClosed"] = initial;
Check("closed same-tick letters retain independent identities", initial.Count == 3 &&
    initial.Matches.All(r => r.TicksGame == start.TicksGame && r.QuestState == "present" && r.FactionState == "present") &&
    initial.Matches.Select(r => (r.LetterId, r.QuestId, r.FactionId)).SequenceEqual(
        [(first.GetUniqueLoadID(), (int?)a.id, xid), (second.GetUniqueLoadID(), (int?)b.id, yid), (third.GetUniqueLoadID(), (int?)b.id, xid)]));
var oneQuest = LetterObservation.Read(start, through, questId: a.id);
Check("exact quest filter and echo", oneQuest.QuestId == a.id && oneQuest.Matches.Single().LetterId == first.GetUniqueLoadID());
var oneFaction = LetterObservation.Read(start, through, factionId: xid);
Check("exact faction filter and echo", oneFaction.FactionId == xid &&
    oneFaction.Matches.Select(r => r.LetterId).SequenceEqual([first.GetUniqueLoadID(), third.GetUniqueLoadID()]));
var both = LetterObservation.Read(start, through, questId: b.id, factionId: xid);
samples["twoFilters"] = both;
Check("intersection selects one delivery", both.Matches.Single().LetterId == third.GetUniqueLoadID());
Check("interval and both cursors identify the game", both.GameId == ScenarioIdentity.GameId(Current.Game) &&
    both.After.GameId == both.GameId && both.Through.GameId == both.GameId);
LetterCursor Legacy(LetterCursor cursor) => JsonSerializer.SerializeToElement(new
{
    epoch = cursor.Epoch, sequence = cursor.Sequence, ticksGame = cursor.TicksGame
}).Deserialize<LetterCursor>();
var legacyInterval = LetterObservation.Read(Legacy(start), Legacy(through), questId: b.id, factionId: xid);
Check("legacy wire cursors gain verified game IDs on both boundaries", legacyInterval.After == start &&
    legacyInterval.Through == through && legacyInterval.GameId == both.GameId &&
    legacyInterval.Matches.Single().LetterId == third.GetUniqueLoadID());
var empty = LetterObservation.Read(start, through, questId: a.id, factionId: yid);
samples["empty"] = empty;
Check("co-occurrence does not create an association", empty.Count == 0);
Find.TickManager.TicksGame += 10;
stack.DeliverNext();
Check("delayed fixture delivery appears once", LetterObservation.Read(through, questId: a.id, factionId: yid).Matches.Single().LetterId == delayed.GetUniqueLoadID());
Check("earlier closed interval stays unchanged", LetterObservation.Read(start, through).Count == 3);

var plainStart = LetterObservation.Capture();
stack.ReceiveLetter(Invite(5, null, null));
var plain = LetterObservation.Read(plainStart).Matches.Single();
samples["noReferences"] = plain;
Check("both supported fields empty", plain.QuestState == "none" && plain.QuestId == null &&
    plain.FactionState == "none" && plain.FactionId == null);
Check("observed nulls allow exact filtered zero", LetterObservation.Read(plainStart, questId: a.id).Count == 0 &&
    LetterObservation.Read(plainStart, factionId: xid).Count == 0);

var questOnlyStart = LetterObservation.Capture();
stack.ReceiveLetter(Invite(11, a, null));
var questOnly = LetterObservation.Read(questOnlyStart, questId: a.id).Matches.Single();
samples["questWithoutFaction"] = questOnly;
Check("invitation retains exact quest and independently verified absent faction", questOnly.QuestState == "present" &&
    questOnly.QuestId == a.id && questOnly.FactionState == "none" && questOnly.FactionId == null &&
    LetterObservation.Read(questOnlyStart, questId: a.id, factionId: xid).Count == 0);

var foreignStart = LetterObservation.Capture();
stack.ReceiveLetter(Invite(6, new Quest(a.id), new Faction(x.loadID)));
var foreign = LetterObservation.Read(foreignStart).Matches.Single();
samples["unregisteredCopies"] = foreign;
Check("same IDs on foreign references stay unknown", foreign.QuestState == "unobservable" && foreign.QuestId == null &&
    foreign.FactionState == "unobservable" && foreign.FactionId == null);
Reject<InvalidOperationException>("foreign quest cannot prove count", () => LetterObservation.Read(foreignStart, questId: a.id));
Reject<InvalidOperationException>("foreign faction cannot prove count", () => LetterObservation.Read(foreignStart, factionId: xid));
Check("known different title excludes unknown references", LetterObservation.Read(foreignStart, title: "Other", questId: a.id).Count == 0);

var partialStart = LetterObservation.Capture();
var twin = new Quest(a.id);
Find.QuestManager.QuestsListForReading.Add(twin);
stack.ReceiveLetter(Invite(7, a, x));
Find.QuestManager.QuestsListForReading.Remove(twin);
var partial = LetterObservation.Read(partialStart).Matches.Single();
Check("duplicate registered quest ID invalidates only that field", partial.QuestState == "unobservable" &&
    partial.QuestId == null && partial.FactionState == "present" && partial.FactionId == xid);
Reject<InvalidOperationException>("candidate with unknown quest stops exact intersected count",
    () => LetterObservation.Read(partialStart, questId: a.id, factionId: xid));
Check("known different faction excludes unknown quest", LetterObservation.Read(partialStart, questId: a.id, factionId: yid).Count == 0);
var repeatedFactionStart = LetterObservation.Capture();
var rival = new Faction(y.loadID);
Find.FactionManager.AllFactionsListForReading.Add(rival);
stack.ReceiveLetter(Invite(8, b, y));
Find.FactionManager.AllFactionsListForReading.Remove(rival);
var repeatedFaction = LetterObservation.Read(repeatedFactionStart).Matches.Single();
Check("duplicate registered faction ID invalidates only that field", repeatedFaction.QuestState == "present" &&
    repeatedFaction.FactionState == "unobservable" && repeatedFaction.FactionId == null);

var unsupportedStart = LetterObservation.Capture();
stack.ReceiveLetter(new Letter(10) { relatedFaction = x });
var unsupported = LetterObservation.Read(unsupportedStart).Matches.Single();
Check("non-choice letter has no observable quest field", unsupported.QuestState == "unobservable" &&
    unsupported.QuestId == null && unsupported.FactionState == "present" && unsupported.FactionId == xid);
Reject<InvalidOperationException>("non-choice letter prevents exact quest count", () => LetterObservation.Read(unsupportedStart, questId: a.id));
Check("faction filter still counts supported reference", LetterObservation.Read(unsupportedStart, factionId: xid).Count == 1);

var managerStart = LetterObservation.Capture();
var manager = Current.Game.factionManager;
Current.Game.factionManager = null;
stack.ReceiveLetter(Invite(9, a, x));
Current.Game.factionManager = manager;
var missingManager = LetterObservation.Read(managerStart).Matches.Single();
Check("missing roster is not an empty reference", missingManager.QuestState == "present" &&
    missingManager.FactionState == "unobservable" && missingManager.FactionId == null);
Reject<InvalidOperationException>("missing roster prevents filtered zero", () => LetterObservation.Read(managerStart, factionId: yid));

var overflowStart = LetterObservation.Capture();
for (int i = 0; i < 257; ++i) stack.ReceiveLetter(Invite(100 + i, b, y));
Reject<InvalidOperationException>("history loss prevents filtered zero", () => LetterObservation.Read(overflowStart, questId: a.id));
var old = LetterObservation.Capture();
Current.Game = new Game { letterStack = stack };
Find.TickManager.TicksGame = old.TicksGame;
var fresh = LetterObservation.Capture();
Check("new game sharing the same stack starts a fresh interval", fresh.Epoch != old.Epoch && LetterObservation.Read(fresh).Count == 0);
Reject<ArgumentException>("matching epoch with foreign game ID rejected", () => LetterObservation.Read(fresh with { GameId = old.GameId }));
Reject<ArgumentException>("foreign after cursor rejected", () => LetterObservation.Read(old));
Reject<ArgumentException>("foreign through cursor rejected", () => LetterObservation.Read(fresh, old));
Reject<ArgumentException>("future through cursor rejected", () => LetterObservation.Read(fresh, fresh with { Sequence = fresh.Sequence + 1 }));
Reject<ArgumentException>("negative quest selector rejected", () => LetterObservation.Read(fresh, questId: -1));
Reject<ArgumentException>("blank faction selector rejected", () => LetterObservation.Read(fresh, factionId: " "));
Reject<ArgumentException>("faction name is not an identity selector", () => LetterObservation.Read(fresh, factionId: x.Name));
Reject<ArgumentException>("noncanonical faction ID rejected", () => LetterObservation.Read(fresh, factionId: "Faction_041"));

var receive = AccessTools.Method(typeof(LetterStack), nameof(LetterStack.ReceiveLetter));
var transpiler = AccessTools.Method(typeof(LetterDeliveryPatch), "Transpiler");
harmony.Unpatch(receive, transpiler);
stack.ReceiveLetter(Invite(401, null, null));
Reject<InvalidOperationException>("removed delivery hook prevents claiming zero", () => LetterObservation.Read(fresh));
Reject<InvalidOperationException>("removed delivery hook prevents new cursor", () => LetterObservation.Capture());
harmony.CreateClassProcessor(typeof(LetterDeliveryPatch)).Patch();
Reject<ArgumentException>("reinstallation cannot certify a previous interval", () => LetterObservation.Read(fresh));
var restored = LetterObservation.Capture();
stack.ReceiveLetter(Invite(402, null, null));
Check("new interval after reinstallation observes the next arrival once", restored.GameId == fresh.GameId &&
    restored.Epoch != fresh.Epoch && LetterObservation.Read(restored).Matches.Single().LetterId == "Letter_402");

// 缺口期间不调用观察接口，也必须在下一次读取时识别跨代游标。
harmony.Unpatch(receive, transpiler);
stack.ReceiveLetter(Invite(403, null, null));
harmony.CreateClassProcessor(typeof(LetterDeliveryPatch)).Patch();
Reject<ArgumentException>("unobserved uninstall and reinstall still invalidates cursor", () => LetterObservation.Read(restored));

var path = Path.GetFullPath(args[0]);
Directory.CreateDirectory(Path.GetDirectoryName(path)!);
File.WriteAllText(path, JsonSerializer.Serialize(new
{
    scope = "Production letter observer and Harmony transpiler, synthetic game and delivery stack",
    gameStarted = false, checks, samples
}, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{checks.Count} letter reader checks passed. {path}");
