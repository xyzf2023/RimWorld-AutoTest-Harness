using System.Text.Json;
using HarmonyLib;
using RimWorld;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;

var checks = new List<string>();
var samples = new Dictionary<string, JsonElement>();
void Check(string name, bool condition)
{
    if (!condition) throw new InvalidOperationException(name);
    checks.Add(name);
}

var map = new Map("Map_1");
var otherMap = new Map("Map_2");
Find.Maps.AddRange([map, otherMap]);
Find.TickManager.TicksGame = 850;
PlayDataLoader.Loaded = true;
var consciousness = new PawnCapacityDef { defName = "Consciousness" };
var moving = new PawnCapacityDef { defName = "Moving" };
DefDatabase<PawnCapacityDef>.AllDefsListForReading.AddRange([consciousness, moving]);

Pawn CreatePawn(string id)
{
    var result = new Pawn { Id = id, MapHeld = map };
    result.health = new(result);
    PawnsFinder.All_AliveOrDead.Add(result);
    return result;
}

JsonElement Read(string id, string def = "Consciousness", string mapId = "Map_1") =>
    JsonSerializer.SerializeToElement(PawnCapacityObservation.ReadPawnCapacity(id, def, mapId),
        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
bool Observed(JsonElement sample, Pawn target, string capacity, float expected) =>
    sample.GetProperty("success").GetBoolean() && sample.GetProperty("readOnly").GetBoolean() &&
    sample.GetProperty("state").GetString() == "observed" &&
    sample.GetProperty("pawnId").GetString() == target.Id &&
    sample.GetProperty("capacityDef").GetString() == capacity &&
    sample.GetProperty("mapId").GetString() == target.MapHeld?.Id &&
    sample.GetProperty("dead").GetBoolean() == target.Dead &&
    sample.GetProperty("gameTick").GetInt32() == Find.TickManager.TicksGame &&
    Guid.TryParseExact(sample.GetProperty("gameId").GetString(), "N", out var gameId) && gameId != Guid.Empty &&
    sample.GetProperty("level").GetSingle() == expected;
bool Failed(JsonElement sample, string state) =>
    !sample.GetProperty("success").GetBoolean() &&
    sample.GetProperty("state").GetString() == state &&
    !string.IsNullOrWhiteSpace(sample.GetProperty("error").GetString()) &&
    !sample.TryGetProperty("level", out _);

var pawn = CreatePawn("Thing_21");
var control = CreatePawn("Thing_22");
Check("monitor unavailable before attachment", Failed(Read(pawn.Id), "insufficient"));
pawn.health.Dead = true;
Check("dead sample without fault monitor", Failed(Read(pawn.Id), "insufficient"));
pawn.health.Dead = false;
var harmony = new Harmony("offline.n12.capacity.reader");
harmony.CreateClassProcessor(typeof(PawnCapacityPatches)).Patch();
harmony.CreateClassProcessor(typeof(PawnCapacityInvalidationPatches)).Patch();
pawn.health.Hediffs.Add("Bruise");
float independentFactor = 0.75f;
pawn.health.capacities.Evaluate = def => def == consciousness ? independentFactor : 0f;
var live = samples["live"] = Read(pawn.Id);
Check("target final level", Observed(live, pawn, "Consciousness", 0.75f));
string[] injuriesBefore = pawn.health.Hediffs.ToArray();
independentFactor = 0.5f;
pawn.health.capacities.Notify_CapacityLevelsDirty();
Find.TickManager.TicksGame++;
var after = samples["liveAfter"] = Read(pawn.Id);
Check("unchanged Hediffs and changed independent input", injuriesBefore.SequenceEqual(pawn.health.Hediffs) &&
    Observed(after, pawn, "Consciousness", 0.5f) &&
    after.GetProperty("gameId").GetString() == live.GetProperty("gameId").GetString());
var bystander = samples["bystander"] = Read(control.Id);
Check("same-name healthy control", pawn.Label == control.Label && pawn.Id != control.Id &&
    control.health.Hediffs.Count == 0 && Observed(bystander, control, "Consciousness", 1f));
Check("name cannot substitute for pawn ID", Failed(Read(pawn.Label), "insufficient"));
Check("live zero", Observed(samples["liveZero"] = Read(pawn.Id, "Moving"), pawn, "Moving", 0f));

var dead = CreatePawn("Thing_23");
dead.health.Dead = true;
Check("dead zero", Observed(samples["dead"] = Read(dead.Id), dead, "Consciousness", 0f));
Check("unknown Def even on dead pawn", Failed(samples["missing"] = Read(dead.Id, "Unknown"), "missingDef"));
Check("exact case-sensitive capacity", Failed(Read(pawn.Id, "consciousness"), "missingDef"));
Check("missing pawn", Failed(Read("Thing_404"), "insufficient"));
Check("existing wrong map", Failed(Read(pawn.Id, mapId: otherMap.Id), "insufficient"));
var duplicatePawn = CreatePawn(pawn.Id);
Check("ambiguous pawn", Failed(Read(pawn.Id), "insufficient"));
PawnsFinder.All_AliveOrDead.Remove(duplicatePawn);
var duplicateDef = new PawnCapacityDef { defName = moving.defName };
DefDatabase<PawnCapacityDef>.AllDefsListForReading.Add(duplicateDef);
Check("ambiguous capacity", Failed(Read(pawn.Id, "Moving"), "insufficient"));
DefDatabase<PawnCapacityDef>.AllDefsListForReading.Remove(duplicateDef);
PlayDataLoader.Loaded = false;
Check("registry unavailable", Failed(Read(pawn.Id), "insufficient"));
PlayDataLoader.Loaded = true;

var unsupported = CreatePawn("Thing_24");
unsupported.RaceProps.body.CanHaveCapacity = () => false;
Check("unsupported body skips level getter", Failed(Read(unsupported.Id), "notApplicable") &&
    unsupported.health.capacities.Calls == 0);
unsupported.health.Dead = true;
Check("unsupported body remains inapplicable after death", Failed(Read(unsupported.Id), "notApplicable") &&
    unsupported.health.capacities.Calls == 0);
unsupported.health.capacities = null;
Check("missing tracker", Failed(Read(unsupported.Id), "insufficient"));
var movesTime = CreatePawn("Thing_25");
movesTime.health.capacities.Evaluate = _ => { Find.TickManager.TicksGame++; return 1f; };
Check("tick changed during sample", Failed(Read(movesTime.Id), "insufficient"));
var movesGame = CreatePawn("Thing_26");
movesGame.health.capacities.Evaluate = _ =>
{
    int tick = Find.TickManager.TicksGame;
    Current.Game = new Game();
    Find.TickManager.TicksGame = tick;
    return 1f;
};
Check("game instance changed at same tick", Failed(Read(movesGame.Id), "insufficient"));
var nonfinite = CreatePawn("Thing_27");
nonfinite.health.capacities.Evaluate = _ => float.NaN;
Check("nonfinite level", Failed(Read(nonfinite.Id), "insufficient"));
var fault = CreatePawn("Thing_28");
fault.health.capacities.Evaluate = _ => throw new InvalidOperationException("fixture evaluation failure");
Check("getter exception", Failed(Read(fault.Id), "insufficient"));
fault.health.capacities.Evaluate = _ => 1f;
Check("exception cannot legitimize cached zero", Failed(Read(fault.Id), "insufficient"));
fault.health.Dead = true;
Check("clean death after older cached fault", Observed(Read(fault.Id), fault, "Consciousness", 0f));
fault.health.Dead = false;
fault.health.capacities.Notify_CapacityLevelsDirty();
Check("clean evaluation after cache invalidation", Observed(Read(fault.Id), fault, "Consciousness", 1f));
var loop = CreatePawn("Thing_29");
var handler = loop.health.capacities;
handler.Evaluate = def => def == consciousness ? handler.GetLevel(moving) + 0.25f : handler.GetLevel(consciousness);
float outerResult = handler.GetLevel(consciousness);
Check("nested reentry invalidates positive and zero cached results",
    outerResult == 0.25f && Failed(Read(loop.Id), "insufficient") && Failed(Read(loop.Id, "Moving"), "insufficient"));
handler.Clear();
handler.Evaluate = _ => 0.8f;
Check("reentry recovery after cache invalidation", Observed(Read(loop.Id), loop, "Consciousness", 0.8f));

var dyingHandler = dead.health.capacities;
dyingHandler.BeforeLevel = def =>
{
    dyingHandler.BeforeLevel = null;
    dyingHandler.GetLevel(def);
};
Check("new reentry during dead sample", Failed(samples["deadReentry"] = Read(dead.Id), "insufficient"));
var dependency = CreatePawn("Thing_34");
dependency.health.capacities.Evaluate = _ => throw new InvalidOperationException("fixture dependent failure");
dyingHandler.BeforeLevel = def =>
{
    try { dependency.health.capacities.GetLevel(def); }
    catch (InvalidOperationException) { }
};
Check("caught dependency exception during dead sample", Failed(samples["deadFault"] = Read(dead.Id), "insufficient"));
dyingHandler.BeforeLevel = null;
Check("clean death after transient faults", Observed(Read(dead.Id), dead, "Consciousness", 0f));

var swapsTracker = CreatePawn("Thing_30");
swapsTracker.health.capacities.Evaluate = _ =>
{
    swapsTracker.health = new(swapsTracker);
    return 1f;
};
Check("health tracker changed during sampling", Failed(Read(swapsTracker.Id), "insufficient"));
swapsTracker.RaceProps.body.CanHaveCapacity = () =>
{
    Find.TickManager.TicksGame++;
    return false;
};
Check("domain changed during applicability check", Failed(Read(swapsTracker.Id), "insufficient"));
var replaced = CreatePawn("Thing_31");
replaced.health.capacities.Evaluate = _ =>
{
    PawnsFinder.All_AliveOrDead.Remove(replaced);
    CreatePawn(replaced.Id);
    return 1f;
};
Check("pawn replaced during evaluation", Failed(Read(replaced.Id), "insufficient"));
var redefined = CreatePawn("Thing_32");
redefined.health.capacities.Evaluate = def =>
{
    var defs = DefDatabase<PawnCapacityDef>.AllDefsListForReading;
    defs[defs.IndexOf(def)] = new PawnCapacityDef { defName = def.defName };
    return 1f;
};
Check("capacity registration replaced during evaluation", Failed(Read(redefined.Id), "insufficient"));
var offMap = CreatePawn("Thing_33");
offMap.MapHeld = null;
Check("off-map optional map domain", Observed(Read(offMap.Id, mapId: null), offMap, "Consciousness", 1f));

var evidence = JsonSerializer.Serialize(new { source = "Production read_pawn_capacity with in-memory Verse substitutes", checks, samples },
    new JsonSerializerOptions { WriteIndented = true });
if (args.Length == 1)
{
    using var stream = new FileStream(args[0], FileMode.CreateNew);
    using var writer = new StreamWriter(stream);
    writer.WriteLine(evidence);
}
Console.WriteLine($"{checks.Count} checks passed.");
