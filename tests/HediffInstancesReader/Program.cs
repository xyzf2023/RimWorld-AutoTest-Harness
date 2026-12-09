using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using RimWorld;
using RimWorldAutoTestHarness.Tools;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;

var results = new List<string>();
void Check(string name, bool condition)
{
    if (!condition) throw new Exception(name);
    results.Add(name);
}
void Rejected(string name, Action run, string reason)
{
    try { run(); }
    catch (Exception error) when (error.Message.Contains(reason, StringComparison.Ordinal))
    {
        results.Add(name);
        return;
    }
    throw new Exception("Expected rejection: " + name);
}
var output = Directory.CreateDirectory(args.Single());
var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
    RespectRequiredConstructorParameters = true };
void Save(string name, object value) => File.WriteAllText(Path.Combine(output.FullName, name + ".json"), JsonSerializer.Serialize(value, json));

var target = new Pawn { Id = "Thing_21" };
var bystander = new Pawn { Id = "Thing_22" };
PawnsFinder.All_AliveOrDead.AddRange(new[] { target, bystander });
var arm = new BodyPartRecord { Index = 3, body = target.RaceProps.body, def = new Def { defName = "Arm" } };
HediffWithComps Add(Pawn owner, int id, BodyPartRecord part, float severity, int? left)
{
    var effect = new HediffWithComps { pawn = owner, loadID = id, Part = part, def = new Def { defName = "Effect" }, Severity = severity };
    if (left.HasValue) effect.comps.Add(new FixtureTimer { parent = effect, disappearsAfterTicks = 50, ticksToDisappear = left.Value });
    owner.health.hediffSet.hediffs.Add(effect);
    return effect;
}
PawnHealthSnapshot Snap(Pawn pawn, bool details = true, int limit = 256)
    => PawnHealthSnapshot.Capture(pawn.Id, "Map_7", limit, details);

var effect = Add(target, 1, null, .75f, 1);
var timer = (FixtureTimer)effect.comps.Single();
Add(bystander, 2, null, .25f, 30);
Find.TickManager.TicksGame = 40;
var before = Snap(target);
Save("before", before);
var control = Snap(bystander);
Check("1 tick before expiry", before.ReadInstances("Effect", "whole", requireUnique: true).Single.RemainingTicks == 1);
Find.TickManager.TicksGame++;
timer.ticksToDisappear = 50;
var refreshed = Snap(target);
var retained = PawnHealthDiff.Compare(before, refreshed).InstanceChanges.Retained.Single();
Check("refresh retains ID and raw duration", retained.Before.HediffId == retained.After.HediffId && retained.RemainingTicksDelta == 49 &&
    retained.After.TotalTicks == 50 && retained.After.TimerType == typeof(FixtureTimer).FullName && retained.After.GameTick == 41);
Check("same-kind bystander unchanged", PawnHealthDiff.Compare(control, Snap(bystander)).InstanceChanges.Retained.Single().RemainingTicksDelta == 0);
Save("refreshed", refreshed);
effect.Severity = .25f;
var wrong = Snap(target);
Check("incorrect severity leaves aggregate count one", wrong.Check(minCount: 1, maxCount: 1).Passed);
Check("incorrect severity is visible", wrong.ReadInstances(requireUnique: true).Single.Severity != .75f &&
    PawnHealthDiff.Compare(refreshed, wrong).InstanceChanges.Retained.Single().SeverityDelta == -.5);
Save("wrong-severity", wrong);
Find.TickManager.TicksGame++;
timer.ticksToDisappear = 0;
Check("timer zero with instance present", Snap(target).ReadInstances(requireUnique: true).Single.RemainingTicks == 0);
target.health.hediffSet.hediffs.Clear();
var gone = Snap(target);
Check("removed distinct from zero", gone.ReadInstances(hediffId: "Hediff_1").State == "missing" &&
    PawnHealthDiff.Compare(before, gone).InstanceChanges.Removed.Single().HediffId == "Hediff_1");
Save("absent", gone);
Add(target, 3, null, 0, null);
var replacement = Snap(target);
var swapped = PawnHealthDiff.Compare(before, replacement);
var row = replacement.ReadInstances(requireUnique: true).Single;
Check("replacement despite identical count", swapped.AddedCount == 0 && swapped.RemovedCount == 0 &&
    swapped.InstanceChanges.Added.Single().HediffId == "Hediff_3" && swapped.InstanceChanges.Removed.Single().HediffId == "Hediff_1");
Check("same game health comparison reports its basis", swapped.ComparisonBasis == "matchingGameFields");
Rejected("same game reversed samples", () => PawnHealthDiff.Compare(replacement, before), "sample order");
var unidentified = before with { GameId = null };
Rejected("legacy identity insufficient for same game", () => PawnHealthDiff.Compare(unidentified, before), "Insufficient identity");
Check("legacy values remain readable", unidentified.Check(minCount: 1).Passed &&
    PawnHealthDiff.CompareRecordedValues(unidentified, replacement).ComparisonBasis == "recordedValues");
Check("zero severity and no timer", row.Severity == 0 && !row.HasDisappearTimer && row.RemainingTicks == null && row.TotalTicks == null);
Save("untimed", replacement);
Add(target, 4, arm, .4f, 0);
Add(target, 5, arm, .5f, 20);
var duplicate = Snap(target);
var pair = duplicate.ReadInstances("Effect", "3");
Check("same Def and same part retained", pair.State == "multiple" && pair.Count == 2 && pair.Single == null);
Check("exact identity within part", duplicate.ReadInstances("Effect", "3", "Hediff_5", true).Single.RemainingTicks == 20);
Rejected("ambiguous selector", () => duplicate.ReadInstances("Effect", "3", requireUnique: true), "Ambiguous");
Save("multiple", duplicate);
var limited = Snap(target, limit: 2);
Check("aggregate complete with detail limit", !limited.Truncated && limited.InstancesTruncated == true && limited.Check(minCount: 3).Passed);
Rejected("truncation cannot prove absence", () => limited.ReadInstances(hediffId: "Hediff_5"), "Incomplete");
Save("limited", limited);
var legacy = Snap(target, false);
Check("old snapshot format", !JsonSerializer.Serialize(legacy, json).Contains("instances") && legacy.Check(minCount: 3).Passed);
Rejected("missing detail is not absence", () => legacy.ReadInstances(), "not requested");
Rejected("different pawn", () => PawnHealthDiff.Compare(before, control), "same pawn");
Rejected("missing pawn", () => PawnHealthSnapshot.Capture("Thing_missing", null, 5, true), "not found");
Rejected("duplicate ID", () => (duplicate with { Instances = new[] { row, pair.Matches[0], pair.Matches[0] } }).ReadInstances(), "duplicate");
Rejected("mixed sample ticks", () => (before with { Instances = new[] { before.Instances[0] with { GameTick = 9 } } }).ReadInstances(), "Invalid");
Rejected("missing timer field", () => (before with { Instances = new[] { before.Instances[0] with { RemainingTicks = null } } }).ReadInstances(), "Invalid");
var latest = duplicate.Instances.ToArray();
latest[1] = latest[1] with { BodyPartIndex = null, BodyPartDefName = null };
Rejected("details disagree with aggregate", () => (duplicate with { Instances = latest }).ReadInstances(), "aggregate");
effect.comps.Add(new FixtureTimer { parent = effect });
target.health.hediffSet.hediffs.Add(effect);
Rejected("multiple timer components", () => Snap(target), "Ambiguous");
// 从另一个 Game 重新按同一 ID 查找 Pawn，复现相同世界、地图、时钟和总数的分支替换。
Current.Game = new Game();
PawnsFinder.All_AliveOrDead.Clear();
var restored = new Pawn { Id = target.Id };
PawnsFinder.All_AliveOrDead.Add(restored);
Find.TickManager.TicksGame = before.GameTick;
Add(restored, 8, null, .75f, 1);
var branch = Snap(restored);
Check("branch reuses identity fields and tick", branch.PawnId == before.PawnId && branch.MapId == before.MapId &&
    branch.WorldSeed == before.WorldSeed && branch.WorldPersistentRandomValue == before.WorldPersistentRandomValue &&
    branch.GameTick == before.GameTick && branch.GameId != before.GameId && branch.TotalCount == before.TotalCount);
Rejected("same Def replacement from another Game at the same tick", () => PawnHealthDiff.Compare(before, branch), "Different Game");
var values = PawnHealthDiff.CompareRecordedValues(before, branch);
Check("explicit values comparison finds replacement without claiming identity", values.ComparisonBasis == "recordedValues" &&
    values.AddedCount == 0 && values.RemovedCount == 0 &&
    values.InstanceChanges.Added.Single().HediffId == "Hediff_8" &&
    values.InstanceChanges.Removed.Single().HediffId == "Hediff_1");
Check("same pawn ID and tick on distinct game branches", Guid.TryParseExact(before.GameId, "N", out _) &&
    before.GameId == refreshed.GameId && branch.GameId != before.GameId &&
    branch.GameTick == before.GameTick && branch.PawnId == before.PawnId);
Rejected("stale pawn reference cannot sample the replacement game", () => PawnHealthSnapshot.Capture(target), "active Game");
Save("other-branch", branch);
JsonElement NativeDiff(JsonElement first, JsonElement last, string mode = "strictSameGame") =>
    JsonSerializer.SerializeToElement(PawnHealthTools.DiffPawnHealth(first, last, mode), json);
var wireBefore = JsonSerializer.SerializeToElement(before, json);
var wireAfter = JsonSerializer.SerializeToElement(refreshed, json);
var reply = NativeDiff(wireBefore, wireAfter);
Check("native health response echoes both identities and ticks", reply.GetProperty("success").GetBoolean() &&
    reply.GetProperty("comparisonBasis").GetString() == "matchingGameFields" &&
    reply.GetProperty("beforeGameId").GetString() == before.GameId && reply.GetProperty("afterGameId").GetString() == refreshed.GameId &&
    reply.GetProperty("beforeGameTick").GetInt32() == before.GameTick && reply.GetProperty("afterGameTick").GetInt32() == refreshed.GameTick);
var oldWire = JsonSerializer.SerializeToElement(unidentified, json);
Check("old native health JSON readable with explicit values mode", !oldWire.TryGetProperty("gameId", out _) &&
    NativeDiff(oldWire, wireAfter, "recordedValues").GetProperty("success").GetBoolean() &&
    !NativeDiff(oldWire, wireAfter).GetProperty("success").GetBoolean());
var wireBranch = JsonSerializer.SerializeToElement(branch, json);
Check("native caller cannot claim a verified reload", !NativeDiff(wireBefore, wireBranch, "verifiedReload").GetProperty("success").GetBoolean());
using var duplicateFields = JsonDocument.Parse("{\"gameId\":\"" + branch.GameId + "\"," + wireBefore.GetRawText().Substring(1));
Check("duplicate gameId fields rejected by native health comparison",
    !NativeDiff(duplicateFields.RootElement, wireAfter).GetProperty("success").GetBoolean());
Save("reader-results", new { source = "in-memory Verse fixture with production reader source", results });
Console.WriteLine(results.Count + " checks passed.");

sealed class FixtureTimer : HediffComp_Disappears { }
