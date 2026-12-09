using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using RimWorld;
using RimWorldAutoTestHarness.Runtime.Environment;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;

var output = Directory.CreateDirectory(args.Single());
var checks = new List<string>();
var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
void Save(string name, object data) =>
    File.WriteAllText(Path.Combine(output.FullName, name + ".json"), JsonSerializer.Serialize(data, json));
void Check(string name, bool correct)
{
    if (!correct) throw new Exception(name);
    checks.Add(name);
}
var map = new Map("Map_7");
Find.Maps.Add(map);
Find.TickManager.TicksGame = 722;
Pawn NewPawn(string id)
{
    var p = new Pawn { Id = id, MapHeld = map };
    p.abilities = new(p);
    PawnsFinder.All_AliveOrDead.Add(p);
    return p;
}
var pawn = NewPawn("Thing_21");
var bystander = NewPawn("Thing_22");
var skill = new Ability(pawn, 9, "Support", true, 3600, 3722);
var temp = new Ability(pawn, 10, "Support", false, 0, 0);
var idle = new Ability(bystander, 11, "Support", false, 0, 0);
bystander.abilities.abilities.Add(idle);
pawn.abilities.abilities.Add(skill);
pawn.abilities.Cache(false, skill, temp);
PawnAbilitySnapshot Snap(string id = null, int limit = 128, string abilityId = null) =>
    PawnAbilitySnapshot.Capture(id ?? pawn.Id, map.Id, "Support", limit, abilityId);
var before = Snap();
Save("before", before);
Check("mixed sources, unique owned identity", before.Complete && before.State == "owned" &&
    before.OwnedCount == 1 && before.TemporaryCount == 1 && before.SingleOwned.AbilityId == "Ability_9" &&
    before.Instances.Single(a => a.Source == "temporary").AbilityId == "Ability_10");
Check("same-tick active cooldown", before.GameTick == 722 && before.SingleOwned.InCooldown == true &&
    before.SingleOwned.CooldownEndTick == 3722 && before.SingleOwned.CooldownRemainingTicks == 3000 &&
    before.SingleOwned.CooldownTotalTicks == 3600);
Check("visible-only ID", Snap(abilityId: "Ability_10").State == "temporaryOnly");
Find.TickManager.TicksGame += 120;
var later = Snap(abilityId: "Ability_9");
Check("same game across samples", Guid.TryParseExact(before.GameId, "N", out _) && later.GameId == before.GameId);
Save("later", later);
Check("same instance deadline after 120 ticks", later.SingleOwned.AbilityId == before.SingleOwned.AbilityId &&
    later.GameTick == 842 && later.SingleOwned.CooldownEndTick == 3722 && later.SingleOwned.CooldownRemainingTicks == 2880);
var control = Snap(bystander.Id);
Save("control", control);
Check("same Def bystander idle", control.SingleOwned.AbilityId == "Ability_11" &&
    control.SingleOwned.InCooldown == false && control.SingleOwned.CooldownRemainingTicks == 0);
pawn.abilities.Cache(true, temp);
var dirty = Snap();
Check("dirty cache retains owned evidence", !dirty.Complete && dirty.State == "owned" &&
    dirty.SingleOwned.AbilityId == "Ability_9" && dirty.TemporaryCount == null && pawn.abilities.Dirty);
pawn.abilities.abilities.Clear();
var unknown = Snap();
Save("unknown", unknown);
Check("dirty cache cannot prove missing", unknown.State == "unknown" && unknown.OwnedCount == 0 &&
    unknown.TemporaryCount == null && pawn.abilities.Dirty);
pawn.abilities.Cache(false, temp);
var tempOnly = Snap();
Save("temporary", tempOnly);
Check("temporary cannot satisfy ownership", tempOnly.Complete && tempOnly.State == "temporaryOnly" &&
    tempOnly.SingleOwned == null && tempOnly.OwnedCount == 0);
pawn.abilities.Cache(false);
var absent = Snap();
Save("absent", absent);
Check("complete zero", absent.Complete && absent.State == "missing" && absent.ReturnedCount == 0);
pawn.abilities.abilities.AddRange(new[] { skill, temp });
var multiple = Snap();
Check("two owned same Def preserved", multiple.State == "multipleOwned" && multiple.OwnedCount == 2 && multiple.SingleOwned == null);
Check("exact ID selects second instance", Snap(abilityId: "Ability_10").SingleOwned.AbilityId == "Ability_10");
var limited = Snap(limit: 1);
Save("limited", limited);
Check("truncated ambiguity", limited.Truncated && !limited.Complete && limited.State == "unknown" &&
    limited.SingleOwned == null && limited.OwnedCount == null && limited.ReturnedCount == 1);
pawn.abilities.abilities.Add(new Ability(pawn, 9, "Other", false, 0, 0));
Check("duplicate ID outside filter", Snap().Issue == "DuplicateAbilityId" && Snap().State == "unknown");
pawn.abilities.abilities.Clear();
pawn.abilities.abilities.Add(skill);
pawn.abilities.Cache(false, new Ability(pawn, 9, "Other", false, 0, 0));
Check("owned/temporary ID collision", Snap().Issue == "DuplicateAbilityId" && Snap().SingleOwned == null);
pawn.abilities.Cache(false, idle);
Check("foreign pawn", Snap().Issue == "InvalidAbilityIdentity");
pawn.abilities.abilities = null;
Check("unreadable tracker", Snap().State == "unknown" && Snap().OwnedCount == null);
pawn.abilities = null;
var noTracker = Snap();
Save("no-tracker", noTracker);
Check("no tracker", noTracker.Complete && !noTracker.TrackerPresent && noTracker.State == "noTracker" && noTracker.OwnedCount == null);

bool Fails(string id, string mapId, string defName = null, int limit = 128)
{
    object result = PawnAbilitySnapshot.SnapshotPawnAbilities(id, mapId, defName, limit);
    return JsonSerializer.SerializeToElement(result).GetProperty("success").GetBoolean() == false;
}
Check("wrong map", Fails(pawn.Id, "Map_8"));
Check("missing pawn", Fails("Thing_404", map.Id));
Check("invalid selectors and limit", Fails(pawn.Id, map.Id, " ") && Fails(pawn.Id, map.Id, limit: 0));
NewPawn(pawn.Id);
Check("ambiguous pawn", Fails(pawn.Id, map.Id));
Current.Game = new Game();
Find.TickManager.TicksGame = later.GameTick;
PawnsFinder.All_AliveOrDead.Clear();
var restored = NewPawn(pawn.Id);
restored.abilities.abilities.Add(new Ability(restored, 9, "Support", true, 3600, 3722));
var reloaded = Snap();
Check("new game object with preserved ability ID and deadline", reloaded.SingleOwned == later.SingleOwned &&
    reloaded.GameId != later.GameId && reloaded.GameTick == later.GameTick);
Save("reloaded", reloaded);
restored.abilities.abilities.Clear();
restored.abilities.abilities.Add(new Ability(restored, 12, "Support", false, 0, 0));
Check("fresh resolution detects replacement", Snap().SingleOwned.AbilityId == "Ability_12" && Snap(abilityId: "Ability_9").State == "missing");
PawnsFinder.All_AliveOrDead.Clear();
PawnFixture.Prepared = restored;
Check("existing prepared-pawn lookup", Snap().SingleOwned.AbilityId == "Ability_12");

var observer = NewPawn("Thing_23");
observer.abilities.abilities.Add(new Ability(observer, 13, "Support", false, 0, 0));
var casterBefore = Snap();
var observerBefore = Snap(observer.Id);
Find.TickManager.TicksGame++;
Check("no cooldown applied in control window", Snap().SingleOwned == casterBefore.SingleOwned &&
    Snap(observer.Id).SingleOwned == observerBefore.SingleOwned);
restored.abilities.abilities[0].SetCooldown(250);
var configured = Snap().SingleOwned;
Check("configured cooldown on same caster instance only", configured.AbilityId == casterBefore.SingleOwned.AbilityId &&
    configured.InCooldown == true && configured.CooldownRemainingTicks == 250 && configured.CooldownTotalTicks == 250 &&
    configured.CooldownEndTick == Find.TickManager.TicksGame + 250 && Snap(observer.Id).SingleOwned == observerBefore.SingleOwned);
Save("checks", new { source = "production snapshot and locator with in-memory game objects", checks });
Console.WriteLine(checks.Count + " checks passed.");
