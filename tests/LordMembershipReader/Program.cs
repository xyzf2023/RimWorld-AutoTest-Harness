using System.Text.Json;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;
using Verse.AI.Group;
using Observer = RimWorldAutoTestHarness.Tools.Observation.LordMembershipObservation;

var checks = new List<string>();
var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
var evidence = args.Length == 0 ? null : Directory.CreateDirectory(args.Single());
void Save(string name, object value)
{
    if (evidence == null) return;
    File.WriteAllText(Path.Combine(evidence.FullName, name + ".json"), JsonSerializer.Serialize(value, json));
}
void Check(string name, bool pass)
{
    if (!pass) throw new InvalidOperationException("Failed: " + name);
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
Map AddMap(string id)
{
    var map = new Map(id);
    Find.Maps.Add(map);
    return map;
}
Lord AddLord(Map map, string id)
{
    var lord = new Lord(id, map);
    map.lordManager.lords.Add(lord);
    return lord;
}
Pawn AddPawn(Map map, string id)
{
    var pawn = new Pawn(id) { Map = map, Position = new IntVec3(0, 0, 17) };
    Current.Game.Pawns.Add(pawn);
    return pawn;
}
// 事件注入点代表内存中的单次成员变更；此处没有启动游戏或执行 Harmony 补丁。
void Join(Lord lord, Pawn pawn)
{
    lord.ownedPawns.Add(pawn);
    pawn.lord = lord;
    Observer.Record(lord, pawn, true, null);
}
void Leave(Lord lord, Pawn pawn, PawnLostCondition? cause)
{
    if (!lord.ownedPawns.Remove(pawn)) throw new InvalidOperationException("Bad fixture setup");
    pawn.lord = null;
    Observer.Record(lord, pawn, false, cause);
}

var map = AddMap("Map_1");
var otherMap = AddMap("Map_2");
var group = AddLord(map, "Lord_3");
var replacement = AddLord(map, "Lord_4");
var neighbor = AddLord(map, "Lord_5");
var tracked = AddPawn(map, "Thing_30");
var guard = AddPawn(map, "Thing_31");
var outsider = AddPawn(map, "Thing_32");
Find.TickManager.TicksGame = 500;
Join(group, tracked);
Join(group, guard);
var byLord = Observer.Begin("Map_1", lordId: "Lord_3");
var byPawn = Observer.Begin("Map_1", pawnId: "Thing_30");
Check("complete two-member baseline", byLord.Baseline.Members.Select(m => m.PawnId).Order().SequenceEqual(["Thing_30", "Thing_31"]));
Check("baseline binds pawn and old lord", byPawn.Baseline.Members.Single().LordId == "Lord_3");
Join(neighbor, outsider);
Leave(neighbor, outsider, PawnLostCondition.Killed);
var clean = Observer.Read(byLord.Cursor);
Check("bystanders excluded from complete empty interval", clean.Complete && clean.Count == 0);
Check("empty interval starts at observation", !clean.BeforeBaselineKnown && clean.Baseline.GameTick == 500);
Find.TickManager.TicksGame++;
Leave(group, tracked, PawnLostCondition.ForcedToJoinOtherLord);
Join(replacement, tracked);
var transfer = Observer.Read(byPawn.Cursor);
Save("same-tick-transfer", transfer);
var events = transfer.Events.ToArray();
Check("transfer preserves both same-tick changes", transfer.Complete && transfer.Count == 2 &&
    events[0].GameTick == 501 && events[1].GameTick == 501 && events[0].Sequence < events[1].Sequence);
Check("old lord reason and new lord identity", events[0].Kind == "left" && events[0].LordId == "Lord_3" &&
    events[0].Reason == "ForcedToJoinOtherLord" && events[1].Kind == "joined" && events[1].LordId == "Lord_4" &&
    events[1].Reason == null && events.All(e => e.PawnId == "Thing_30"));
Check("endpoint follows actual pawn ownership", transfer.Endpoint.Members.Single().LordId == "Lord_4");
var reread = Observer.Read(byPawn.Cursor);
Check("old cursor can be read without consuming events", reread.Events.SequenceEqual(events));
var next = Observer.Read(transfer.Cursor);
Check("incremental read excludes previous events", next.Complete && next.Count == 0);
Reject("future sequence cannot extend an interval", () => Observer.Read(transfer.Cursor with { Sequence = 2000 }));
Reject("forged tick is not an issued cursor", () => Observer.End(transfer.Cursor with { TicksGame = 100 }));
Check("invalid end preserves valid subscription", Observer.Read(transfer.Cursor).Complete);
Check("lord observer excludes new team join", Observer.Read(byLord.Cursor).Events.Single().Kind == "left");
Find.TickManager.TicksGame++;
Leave(group, guard, PawnLostCondition.ExitedMap);
guard.Map = null;
map.lordManager.lords.Remove(group);
var removal = Observer.End(byLord.Cursor);
Save("exit", removal);
var departed = removal.Events.Last();
Check("departure reports original map, cause and exact position", removal.Complete && departed.PawnId == "Thing_31" &&
    departed.MapId == "Map_1" && departed.PawnMapId == "Map_1" && departed.Reason == "ExitedMap" &&
    departed.Position.X == 0 && departed.Position.Z == 17 && departed.Toil != null);
Check("registered team removal after last exit", removal.Endpoint.LordRegistered == false && !removal.Endpoint.Members.Any());
Reject("end releases previous cursors", () => Observer.Read(byLord.Cursor));
Leave(replacement, tracked, null);
var plain = Observer.End(transfer.Cursor);
Check("direct removal carries no invented reason", plain.Complete && plain.Events.Single().Reason == null);
foreach (var condition in new[] { PawnLostCondition.Undefined, (PawnLostCondition)99 })
{
    Join(neighbor, tracked);
    var watch = Observer.Begin("Map_1", pawnId: "Thing_30");
    Leave(neighbor, tracked, condition);
    var unknown = Observer.End(watch.Cursor);
    Check("unspecified loss condition " + condition, unknown.Complete && unknown.Events.Single().Reason == null);
}
var late = Observer.Begin("Map_1", pawnId: "Thing_30");
var lateEnd = Observer.End(late.Cursor);
Check("subscription after leave cannot establish prehistory", !lateEnd.BeforeBaselineKnown && lateEnd.Complete &&
    lateEnd.Count == 0 && !lateEnd.Baseline.Members.Any());

Join(neighbor, tracked);
var control = Observer.Begin("Map_1", pawnId: "Thing_30");
Leave(neighbor, tracked, PawnLostCondition.Killed);
var controlled = Observer.End(control.Cursor);
Check("sole loss does not imply a subsequent join or normal exit", controlled.Complete && controlled.Count == 1 &&
    controlled.Events.Single().Reason == "Killed" && !controlled.Endpoint.Members.Any());
// 出口判据只在用例中使用；错误出口、不同队员、死亡三种终态都可能是原队内无人。
bool IsExpectedExit(LordMembershipEvent item, string pawnId, int x, int z) =>
    item.Kind == "left" && item.PawnId == pawnId && item.Reason == "ExitedMap" &&
    item.PawnMapId == "Map_1" && item.Position == new LordMembershipCell(x, z);
Check("same endpoint cannot substitute incorrect exit, pawn, or death", IsExpectedExit(departed, "Thing_31", 0, 17) &&
    !IsExpectedExit(departed, "Thing_31", 0, 11) && !IsExpectedExit(departed, "Thing_30", 0, 17) &&
    !IsExpectedExit(controlled.Events.Single(), "Thing_30", 0, 17));
var gapStart = Observer.Begin("Map_1", pawnId: "Thing_30");
Observer.MarkGap(neighbor, outsider);
Check("unrelated pawn gap isolated", Observer.Read(gapStart.Cursor).Complete);
Observer.MarkGap(neighbor, tracked);
var gap = Observer.End(gapStart.Cursor);
Save("gap", gap);
Check("recording gap cannot establish zero events", !gap.Complete && gap.SamplingGap && gap.Count == null);
var unseen = Observer.Begin("Map_1", pawnId: "Thing_30");
neighbor.ownedPawns.Add(tracked);
tracked.lord = neighbor;
var mismatch = Observer.End(unseen.Cursor);
Check("endpoint disagreement exposes missed callback", !mismatch.Complete && mismatch.SamplingGap && mismatch.Count == null);
var overflow = Observer.Begin("Map_1", pawnId: "Thing_30");
for (int i = 0; i < 128; i++)
{
    Leave(neighbor, tracked, null);
    Join(neighbor, tracked);
}
var retained = Observer.Read(overflow.Cursor);
Check("exact capacity retains complete evidence", retained.Complete && retained.Count == 256);
Leave(neighbor, tracked, null);
var clipped = Observer.Read(overflow.Cursor);
Save("overflow", clipped);
Check("overrun is bounded and cannot establish exact count", !clipped.Complete && clipped.Truncated &&
    clipped.Count == null && clipped.Events.Count() <= 256);
var retainedTail = Observer.End(retained.Cursor);
Check("cursor beyond discarded prefix keeps its complete suffix", retainedTail.Complete && retainedTail.Count == 1);

Reject("wrong map", () => Observer.Begin("Map_2", pawnId: "Thing_30"));
Reject("unknown lord", () => Observer.Begin("Map_1", lordId: "Lord_404"));
Reject("ambiguous selectors", () => Observer.Begin("Map_1", "Lord_5", "Thing_30"));
var duplicateLord = AddLord(map, "Lord_5");
Reject("duplicate lord ID", () => Observer.Begin("Map_1", lordId: "Lord_5"));
map.lordManager.lords.Remove(duplicateLord);
var duplicatePawn = AddPawn(map, "Thing_30");
Reject("duplicate pawn ID", () => Observer.Begin("Map_1", pawnId: "Thing_30"));
Current.Game.Pawns.Remove(duplicatePawn);
var overfull = AddLord(map, "Lord_99");
for (int i = 0; i <= LordMembershipMembers.MaximumMembers; i++)
{
    var member = new Pawn("Bulk_" + i) { Map = map, lord = overfull };
    overfull.ownedPawns.Add(member);
}
Reject("oversized baseline", () => Observer.Begin("Map_1", lordId: "Lord_99"));
var mapLoss = Observer.Begin("Map_1", lordId: "Lord_5");
map.Disposed = true;
var lostMap = Observer.End(mapLoss.Cursor);
Check("unloaded map cannot establish zero", !lostMap.Complete && lostMap.SamplingGap && lostMap.Count == null && lostMap.Endpoint == null);
map.Disposed = false;
Reject("incomplete end still releases subscription", () => Observer.Read(mapLoss.Cursor));
var interrupted = Observer.Begin("Map_1", lordId: "Lord_5");
LordMembershipPatches.Installed = false;
var unavailable = Observer.Read(interrupted.Cursor);
LordMembershipPatches.Installed = true;
var recovered = Observer.Read(unavailable.Cursor);
Check("unavailable endpoint cannot start a complete interval", unavailable.Endpoint == null && !unavailable.Complete &&
    recovered.Endpoint != null && recovered.SamplingGap && !recovered.Complete && recovered.Count == null);
var trustedSuffix = Observer.End(recovered.Cursor);
Check("complete suffix begins at restored boundary", trustedSuffix.Complete && trustedSuffix.Count == 0);
Save("hook-recovery", new { unavailable, recovered, trustedSuffix });
var repatch = Observer.Begin("Map_1", lordId: "Lord_5");
LordMembershipPatches.Generation++;
var changedHooks = Observer.Read(repatch.Cursor);
Check("reinstalled hooks invalidate an interval between two available boundaries",
    changedHooks.SamplingGap && changedHooks.Count == null && Observer.End(changedHooks.Cursor).Complete);
var groupLoss = Observer.Begin("Map_1", lordId: "Lord_5");
map.lordManager.lords.Remove(neighbor);
map.lordManager.lords.Add(duplicateLord);
var newIdentity = Observer.End(groupLoss.Cursor);
Check("same-ID replacement is not the observed lord", !newIdentity.Complete && newIdentity.Count == null);
map.lordManager.lords.Remove(duplicateLord);
map.lordManager.lords.Add(neighbor);
neighbor.ownedPawns.Add(tracked);
Reject("inconsistent reverse membership", () => Observer.Begin("Map_1", lordId: "Lord_5"));
tracked.lord = neighbor;
neighbor.ownedPawns.Add(tracked);
Reject("duplicate member identity", () => Observer.Begin("Map_1", lordId: "Lord_5"));
neighbor.ownedPawns.RemoveAt(1);
var active = Enumerable.Range(0, 16).Select(i => Observer.Begin("Map_1", lordId: "Lord_5")).ToList();
Reject("bounded concurrent subscriptions", () => Observer.Begin("Map_1", lordId: "Lord_5"));
Observer.End(active[0].Cursor);
var reopened = Observer.Begin("Map_1", lordId: "Lord_5");
Check("release makes subscription slot reusable", reopened.Baseline.Members.Single().PawnId == "Thing_30");
Current.Game = new Game();
var restoredMap = AddMap("Map_1");
var restoredGroup = AddLord(restoredMap, "Lord_5");
var restoredPawn = AddPawn(restoredMap, "Thing_30");
Join(restoredGroup, restoredPawn);
Reject("same IDs in a different game invalidate old cursor", () => Observer.Read(reopened.Cursor));
var fresh = Observer.Begin("Map_1", lordId: "Lord_5");
var freshEnd = Observer.End(fresh.Cursor);
Check("new game observes its own baseline", freshEnd.Complete);
Check("same game across subscriptions, distinct game across loads",
    !string.IsNullOrEmpty(byPawn.Baseline.GameId) && byPawn.Baseline.GameId == byLord.Baseline.GameId &&
    byLord.Baseline.GameId == removal.Endpoint.GameId && fresh.Baseline.GameId == freshEnd.Endpoint.GameId &&
    byLord.Baseline.GameId != fresh.Baseline.GameId);
Save("game-identity", new { firstPawn = byPawn.Baseline.GameId, firstLord = byLord.Baseline.GameId,
    firstEndpoint = removal.Endpoint.GameId, restoredBaseline = fresh.Baseline.GameId, restoredEndpoint = freshEnd.Endpoint.GameId });
LordMembershipPatches.Installed = false;
Reject("missing hook coverage", () => Observer.Begin("Map_1", lordId: "Lord_5"));
Save("checks", new { source = "Production observer and membership validator with in-memory game objects and injected callbacks", checks });
Console.WriteLine(checks.Count + " checks passed.");
