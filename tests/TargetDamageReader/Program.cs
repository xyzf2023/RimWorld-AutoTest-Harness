using System.Text.Json;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;
using Observer = RimWorldAutoTestHarness.Tools.Observation.TargetDamageObservation;

if (args.Length != 1) throw new ArgumentException("Expected result JSON path.");
var checks = new List<string>();
var intervals = new Dictionary<string, object>();
void Check(string name, bool pass)
{
    if (!pass) throw new InvalidOperationException(name);
    checks.Add(name);
}
void Reject(string name, Action operation)
{
    try { operation(); }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
    {
        checks.Add(name);
        return;
    }
    throw new InvalidOperationException("Expected rejection: " + name);
}
Thing Make(Map on, string id, int n)
{
    var thing = new Thing(id, n, on);
    on.Things.Add(thing);
    return thing;
}
var map = new Map("Map_1");
Current.Game.Maps.Add(map);
Find.TickManager.TicksGame = 100;
var a = Make(map, "Target_1", 1);
var b = Make(map, "Target_2", 2);
var bystander = Make(map, "Target_3", 3);
var source1 = Make(map, "Source_10", 10);
var source2 = Make(map, "Source_20", 20);
string[] ids = [a.GetUniqueLoadID(), b.GetUniqueLoadID(), bystander.GetUniqueLoadID()];
var bullet = new DamageDef("Bullet");
object Enter(Thing thing, Thing source = null, float requested = 14) =>
    Observer.Enter(thing, new DamageInfo(bullet, requested, source));
TargetDamageInterval Begin() => Observer.Begin("Map_1", ids);

var otherMap = new Map("Map_2");
Current.Game.Maps.Add(otherMap);
var duplicateOnOtherMap = Make(otherMap, "Target_1", 1);
Reject("cannot select another map's missing targets", () => Observer.Begin("Map_2", ids));
Reject("duplicate IDs are rejected", () => Observer.Begin("Map_1", [ids[0], ids[0]]));
Reject("empty target list is rejected", () => Observer.Begin("Map_1", []));
Reject("over-limit target list is rejected", () => Observer.Begin("Map_1", Enumerable.Range(1, 17).Select(i => $"Target_{i}").ToArray()));
var ambiguity = Begin();
var twin = Make(map, ids[0], 1);
Reject("ambiguous target rejects the subscription", () => Begin());
Check("replacement with identical ID cannot impersonate subscribed reference", Enter(twin) == null);
map.Things.Remove(twin);
Check("transient same-map impersonation leaves a gap", Observer.End(ambiguity.Cursor).SamplingGap);

var begin = Begin();
Check("subscription starts at a verified empty boundary", begin.Complete && begin.Count == 0 &&
    !begin.BeforeBaselineKnown && begin.Baseline.TargetIds.SequenceEqual(ids));
Check("unsubscribed reference with identical target ID on another map excluded", Enter(duplicateOnOtherMap) == null);
Check("unsubscribed source taking damage excluded", Enter(source1) == null);

// 同 tick 内嵌套两个来源的调用；第二次先返回，输出顺序仍以进入 TakeDamage 为准。
var outer = Enter(a, source1);
var inner = Enter(b, source2);
Observer.Complete(inner, "absorbed", 0);
Observer.Complete(outer, "applied", 4.5f);
Observer.Complete(Enter(a, requested: 0), "zeroInput", 0);
Observer.Complete(Enter(b), "applied", 0);
var read = Observer.Read(begin.Cursor);
var end = Observer.End(read.Cursor);
intervals["primary"] = new { begin, read, end };
Check("entry order survives nested reverse returns", read.Complete && read.Count == 4 &&
    read.Events.Select(e => e.Sequence).SequenceEqual([1L,2L,3L,4L]) && read.Events.All(e => e.GameTick == 100));
Check("distinct targets and sources at one tick", read.Events.Select(e => e.TargetId).SequenceEqual([ids[0],ids[1],ids[0],ids[1]]) &&
    read.Events.Select(e => e.InstigatorId).SequenceEqual(["Source_10","Source_20",null,null]));
Check("settled, absorbed, zero-input and worker-zero distinguished", read.Events.Select(e => e.Outcome)
    .SequenceEqual(["applied","absorbed","skippedZero","zero"]) && read.Events.All(e => e.DamageDef == "Bullet"));
Check("actual returned amount retained independently of requested amount", read.Events[0].RequestedAmount == 14 &&
    read.Events[0].ReturnedAmount == 4.5f && read.Events[3].Branch == "applied" && read.Events[3].ReturnedAmount == 0);
Check("subscribed bystander has no observed call", read.Complete && read.Events.All(e => e.TargetId != ids[2]));
Check("incremental end and cursor invalidation", end.Count == 0 && end.After == read.Cursor);
Reject("closed cursor rejected", () => Observer.Read(end.Cursor));

var skip = Begin();
a.Destroyed = true;
a.Map = null;
Observer.Complete(Enter(a), "destroyed", 0);
Check("destroyed subscribed object remains distinguishable", Observer.End(skip.Cursor).Events.Single().Outcome == "skippedDestroyed");
a.Destroyed = false;
a.Map = map;
var sourceUnknown = Begin();
Observer.Complete(Enter(b, new Thing("unstable", -1, map)), "applied", 3);
var noSource = Observer.End(sourceUnknown.Cursor);
Check("unissued source ID stays unknown with a verified target result", noSource.Count == 1 && noSource.Events[0].InstigatorId == null);

var broken = Begin();
Observer.Complete(Enter(a), "gap", null);
var gap = Observer.End(broken.Cursor);
intervals["gap"] = new { begin = broken, read = gap };
Check("unobserved return cannot become an absence or a zero", gap.SamplingGap && gap.Count == null &&
    gap.Events.Single().ReturnedAmount == null && gap.Events[0].Outcome == "unknown");
var skipped = Begin();
Observer.Complete(Enter(a), "skipped", null);
var declined = Observer.End(skipped.Cursor);
Check("cancelled original cannot prove absorption", declined.Count == null && declined.Events.Single().Branch == "skipped");
var incomplete = Begin();
var unfinished = Enter(b, source1);
var pending = Observer.Read(incomplete.Cursor);
Check("unfinished call is not a result", pending.SamplingGap && pending.Count == null);
Observer.Complete(unfinished, "applied", 2);
Check("completed call can be verified by rereading the entry interval", Observer.End(incomplete.Cursor).Count == 1);
var departed = Begin();
b.Map = null;
Check("unavailable live target cannot support a negative claim", Observer.End(departed.Cursor).SamplingGap);
b.Map = map;
var replaced = Begin();
b.Destroyed = true;
b.Map = null;
var replacement = Make(map, ids[1], 2);
Check("new object after destruction with identical ID makes target ambiguous", Observer.End(replaced.Cursor).SamplingGap);
map.Things.Remove(replacement);
b.Destroyed = false;
b.Map = map;
var pawn = new Pawn("Pawn_51", 51, map);
map.Things.Add(pawn);
var dying = Observer.Begin("Map_1", [pawn.GetUniqueLoadID()]);
var fatal = Enter(pawn, source1);
pawn.Dead = true;
pawn.Map = null;
Observer.Complete(fatal, "applied", 7);
var sameMap = Observer.Read(dying.Cursor);
Check("dead pawn held on its original map retains verified settlement", sameMap.Count == 1 && sameMap.Events[0].ReturnedAmount == 7);
pawn.MapHeld = otherMap;
Check("dead pawn held elsewhere cannot certify the same map boundary", Observer.End(sameMap.Cursor).SamplingGap);
var malformed = Begin();
Observer.Complete(Enter(a, requested: float.PositiveInfinity), "applied", 2);
Observer.Complete(Enter(a), "applied", float.NaN);
Observer.Complete(Enter(a), "absorbed", 1);
var invalid = Observer.End(malformed.Cursor);
Check("non-finite measurements and inconsistent absorption remain unknown", invalid.Count == null &&
    invalid.Events.Length == 3 && invalid.Events.All(e => e.Outcome == "unknown"));

var bounded = Begin();
for (int i = 0; i < 256; i++) Observer.Complete(Enter(a), "applied", 1);
var boundary = Observer.Read(bounded.Cursor);
Check("exact capacity complete", boundary.Count == 256);
Observer.Complete(Enter(b), "applied", 2);
var overflow = Observer.Read(bounded.Cursor);
intervals["overflow"] = new { begin = bounded, read = overflow };
Check("overflow has no complete count", !overflow.Complete && overflow.Truncated && overflow.Count == null && overflow.Events.Length == 256);
Check("retained suffix is verifiable", Observer.End(boundary.Cursor).Events.Single().Sequence == 257);
var hookStart = Begin();
TargetDamagePatches.Installed = false;
Reject("missing hooks block begin", () => Begin());
var lost = Observer.Read(hookStart.Cursor);
Check("lost hook is a gap", !lost.Complete && lost.Count == null && lost.Issue == "DamageHooksUnavailable");
TargetDamagePatches.Installed = true;
TargetDamagePatches.Generation++;
Check("restored hook cannot certify the missing interval", Observer.End(lost.Cursor).SamplingGap);
var changed = Begin();
TargetDamagePatches.Generation++;
Check("hook reinstalled between reads invalidates the previous boundary", Observer.End(changed.Cursor).SamplingGap);
var subs = Enumerable.Range(0, 16).Select(i => Begin()).ToArray();
Reject("subscription bound enforced", () => Begin());
foreach (var sub in subs) Observer.End(sub.Cursor);
var prior = Begin();
Reject("fabricated unissued cursor rejected", () => Observer.Read(prior.Cursor with { TicksGame = 99 }));
Current.Game = new Game();
Find.TickManager.TicksGame = 100;
var restored = new Map("Map_1");
Current.Game.Maps.Add(restored);
for (int i = 0; i < ids.Length; i++) Make(restored, ids[i], i + 1);
Reject("identical map, thing IDs and tick in new Game reject old cursor", () => Observer.Read(prior.Cursor));
var fresh = Begin();
Check("post-load subscription has fresh identity and empty baseline", fresh.Count == 0 &&
    fresh.Baseline.GameId != prior.Baseline.GameId && !fresh.BeforeBaselineKnown);
Observer.End(fresh.Cursor);
var path = Path.GetFullPath(args[0]);
Directory.CreateDirectory(Path.GetDirectoryName(path)!);
File.WriteAllText(path, JsonSerializer.Serialize(new { source = "production ledger with injected hook callbacks",
    gameStarted = false, checks, intervals }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{checks.Count} reader checks passed. {path}");
