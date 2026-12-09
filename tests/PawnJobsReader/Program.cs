using System.Text.Json;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;
using Verse.AI;
using Observer = RimWorldAutoTestHarness.Tools.Observation.PawnJobObservation;

if (args.Length != 1) throw new ArgumentException("Expected output JSON file path.");
var checks = new List<string>();
var intervals = new Dictionary<string, object>();
void Check(string name, bool passed)
{
    if (!passed) throw new InvalidOperationException("Failed: " + name);
    checks.Add(name);
}
void Reject(string name, Action action)
{
    try { action(); }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
    {
        checks.Add(name);
        return;
    }
    throw new InvalidOperationException("Expected rejection: " + name);
}
Map MapWithPawn(out Pawn tracked)
{
    var map = new Map("Map_1");
    Current.Game.Maps.Add(map);
    tracked = new Pawn("Pawn_1", 1) { Map = map };
    Current.Game.Pawns.Add(tracked);
    return map;
}
var map = MapWithPawn(out var pawn);
var target = new Thing("Bench_40", 40) { Map = map };
var otherTarget = new Thing("Bench_41", 41) { Map = map };
var bystander = new Pawn("Pawn_2", 2) { Map = map };
Current.Game.Pawns.Add(bystander);
var billDef = new JobDef { defName = "DoBill" };
Job Work(int id, Thing bench) => new()
{
    loadID = id, def = billDef, targetA = new(bench), targetB = new(new IntVec3(0, 0, 7))
};
// 注入与写入槽位相邻的回调。这里不运行游戏 AI、排队逻辑或 Harmony。
void Change(Pawn actor, Job next, JobCondition? condition = null)
{
    var tracker = actor.jobs;
    var old = tracker.curJob;
    tracker.curJob = next;
    Observer.Record(tracker, old, next, condition);
}
var first = Work(10, otherTarget);
var second = Work(11, target);
Find.TickManager.TicksGame = 100;
var begin = Observer.Begin("Pawn_1", "Map_1");
Check("idle baseline has no prehistory", begin.Complete && begin.Baseline.Job == null &&
    !begin.BeforeBaselineKnown && begin.Count == 0);
Change(bystander, Work(50, target));
Change(bystander, null, JobCondition.Succeeded);
Check("other pawn's same-def completion excluded", Observer.Read(begin.Cursor).Count == 0);
Change(pawn, first);
Change(pawn, null, JobCondition.InterruptForced);
Change(pawn, second);
Change(pawn, null, JobCondition.Succeeded);
var read = Observer.Read(begin.Cursor);
var end = Observer.End(read.Cursor);
intervals.Add("completed", new { begin, read, end });
Check("four ordered events in one tick", read.Complete && read.Count == 4 &&
    read.Events.Select(row => row.Sequence).SequenceEqual([1L, 2L, 3L, 4L]) &&
    read.Events.All(row => row.GameTick == 100 && row.PawnId == "Pawn_1" && row.Job.JobDef == "DoBill"));
Check("same def preserves interruption then success by instance", read.Events.Select(e => e.Job.JobId).SequenceEqual([10,10,11,11]) &&
    read.Events.Select(e => e.Kind).SequenceEqual(["started","ended","started","ended"]) &&
    read.Events[1].Condition == "InterruptForced" && read.Events[1].Outcome == "interrupted" &&
    read.Events[3].Condition == "Succeeded" && read.Events[3].Outcome == "succeeded");
Check("both stable thing identities captured", read.Events[1].Job.TargetA.Kind == "thing" &&
    read.Events[1].Job.TargetA.ThingId == "Bench_41" && read.Events[3].Job.TargetA.ThingId == "Bench_40");
Check("DoBill without a bill reference keeps the job and reports no bill ID",
    read.Events.All(row => row.Job.BillId == null));
var cell = read.Events[3].Job.TargetB;
Check("B cell and empty C distinguished", cell.Kind == "cell" && cell.MapId == "Map_1" &&
    cell.X == 0 && cell.Z == 7 && read.Events[3].Job.TargetC.Kind == "none");
Check("incremental end omits prior events", end.Complete && end.Count == 0 && end.Endpoint.Job == null);
Reject("closed cursor rejected", () => Observer.Read(read.Cursor));

var commonBegin = Observer.Begin("Pawn_1", "Map_1");
var recipe = new RecipeDef { defName = "CookMealSimple" };
var interrupted = Work(70, target);
interrupted.bill = new RimWorld.Bill("Bill_CookMealSimple_40", recipe);
var succeeded = Work(71, target);
succeeded.bill = new RimWorld.Bill("Bill_CookMealSimple_41", recipe);
Change(pawn, interrupted);
Change(pawn, null, JobCondition.InterruptOptional);
Change(pawn, succeeded);
Change(pawn, null, JobCondition.Succeeded);
var commonRead = Observer.Read(commonBegin.Cursor);
intervals.Add("commonTarget", new { begin = commonBegin, read = commonRead, end = Observer.End(commonRead.Cursor) });
Check("same tick, def and target still expose two instance IDs", commonRead.Complete &&
    commonRead.Events.All(e => e.GameTick == 100 && e.Job.TargetA.ThingId == "Bench_40") &&
    commonRead.Events.Select(e => e.Job.JobId).SequenceEqual([70,70,71,71]));
Check("same giver and recipe retain each job's referenced bill ID", commonRead.Complete &&
    commonRead.Events.Select(e => e.Job.BillId).SequenceEqual(
        ["Bill_CookMealSimple_40", "Bill_CookMealSimple_40", "Bill_CookMealSimple_41", "Bill_CookMealSimple_41"]));

var persistent = Work(72, target);
var priorBegin = Observer.Begin("Pawn_1", "Map_1");
Change(pawn, persistent);
var priorRead = Observer.Read(priorBegin.Cursor);
intervals.Add("priorGame", new { begin = priorBegin, read = priorRead, end = Observer.End(priorRead.Cursor) });
var sameBegin = Observer.Begin("Pawn_1", "Map_1");
Change(pawn, null, JobCondition.Succeeded);
var sameRead = Observer.Read(sameBegin.Cursor);
intervals.Add("sameGame", new { begin = sameBegin, read = sameRead, end = Observer.End(sameRead.Cursor) });
var incrementalBegin = Observer.Begin("Pawn_1", "Map_1");
Change(pawn, Work(73, target));
var incrementalRead = Observer.Read(incrementalBegin.Cursor);
Change(pawn, null, JobCondition.Succeeded);
var incrementalEnd = Observer.End(incrementalRead.Cursor);
intervals.Add("incremental", new { begin = incrementalBegin, read = incrementalRead, end = incrementalEnd });
Check("same subscription continuation connects start and end across reads", incrementalRead.Events.Single().Kind == "started" &&
    incrementalEnd.Events.Single().Kind == "ended" && incrementalEnd.After == incrementalRead.Cursor &&
    incrementalRead.Endpoint.Job.JobId == incrementalEnd.Events[0].Job.JobId);
Change(pawn, first);
var replaceBegin = Observer.Begin("Pawn_1", "Map_1");
Check("already active job is baseline only", replaceBegin.Baseline.Job.JobId == 10 && replaceBegin.Count == 0);
Change(pawn, second);
Change(pawn, null);
var replaceRead = Observer.Read(replaceBegin.Cursor);
intervals.Add("replaced", new { begin = replaceBegin, read = replaceRead, end = Observer.End(replaceRead.Cursor) });
Check("direct replacement preserves separate new start", replaceRead.Complete && replaceRead.Count == 3 &&
    replaceRead.Events[0].Job.JobId == 10 && replaceRead.Events[0].Outcome == "replaced" &&
    replaceRead.Events[0].Condition == null && replaceRead.Events[1].Kind == "started" && replaceRead.Events[1].Job.JobId == 11);
Check("clear without condition keeps outcome unknown", replaceRead.Events[2].Kind == "ended" &&
    replaceRead.Events[2].Job.JobId == 11 && replaceRead.Events[2].Outcome == "unknown");

var pooled = Work(25, target);
var reuseBegin = Observer.Begin("Pawn_1", "Map_1");
Change(pawn, pooled);
Change(pawn, null, JobCondition.InterruptOptional);
Change(pawn, pooled);
pooled.targetA = new LocalTargetInfo(otherTarget);
Change(pawn, null, JobCondition.Succeeded);
pooled.loadID = 26;
Change(pawn, pooled);
Change(pawn, null, JobCondition.Incompletable);
var reuseRead = Observer.Read(reuseBegin.Cursor);
intervals.Add("resume", new { begin = reuseBegin, read = reuseRead, end = Observer.End(reuseRead.Cursor) });
Check("same instance re-entry distinguished from pooled new ID", reuseRead.Complete &&
    reuseRead.Events.Select(e => e.Job.JobId).SequenceEqual([25,25,25,25,26,26]) &&
    reuseRead.Events[1].Outcome == "interrupted" && reuseRead.Events[3].Outcome == "succeeded" &&
    reuseRead.Events[5].Outcome == "failed");
Check("start target frozen and successful exit records changed target", reuseRead.Events[2].Job.TargetA.ThingId == "Bench_40" &&
    reuseRead.Events[3].Job.TargetA.ThingId == "Bench_41");

var idleBegin = Observer.Begin("Pawn_1", "Map_1");
// 队列候选入队再拒绝，未写入当前槽。这里只模拟队列状态，不执行原版 AI。
var candidates = new Queue<Job>();
candidates.Enqueue(Work(90, target));
var rejectedCandidate = candidates.Dequeue();
Find.TickManager.TicksGame += 1000;
var idleRead = Observer.Read(idleBegin.Cursor);
intervals.Add("idle", new { begin = idleBegin, read = idleRead, end = Observer.End(idleRead.Cursor) });
Check("no current-slot transition despite elapsed ticks", idleRead.Complete && idleRead.Count == 0 && idleRead.Endpoint.Job == null);
Check("rejected queue-only candidate has neither start nor end", rejectedCandidate.loadID == 90 && candidates.Count == 0 &&
    idleRead.Events.Length == 0 && idleRead.Complete);
var invalidBegin = Observer.Begin("Pawn_1", "Map_1");
Change(pawn, rejectedCandidate);
Change(pawn, null, JobCondition.QueuedNoLongerValid);
var invalidRead = Observer.Read(invalidBegin.Cursor);
intervals.Add("invalidAfterStart", new { begin = invalidBegin, read = invalidRead, end = Observer.End(invalidRead.Cursor) });
Check("assigned instance rejected with QueuedNoLongerValid records failure", invalidRead.Complete && invalidRead.Count == 2 &&
    invalidRead.Events[0].Kind == "started" && invalidRead.Events[1].Condition == "QueuedNoLongerValid" &&
    invalidRead.Events[1].Outcome == "failed" && invalidRead.Events.All(e => e.Job.JobId == 90));
var gapBegin = Observer.Begin("Pawn_1", "Map_1");
pawn.jobs.curJob = first;
var gapRead = Observer.End(gapBegin.Cursor);
intervals.Add("missed", new { begin = gapBegin, read = gapRead });
Check("unexplained endpoint change cannot report complete zero", !gapRead.Complete && gapRead.SamplingGap && gapRead.Count == null);
var hookStart = Observer.Begin("Pawn_1");
PawnJobPatches.Installed = false;
var hookLost = Observer.Read(hookStart.Cursor);
Reject("cannot subscribe without lifecycle hook", () => Observer.Begin("Pawn_1"));
PawnJobPatches.Installed = true;
PawnJobPatches.Generation++;
var returned = Observer.End(hookLost.Cursor);
Check("missing hook unknown across reads", hookLost.SamplingGap && !hookLost.Complete &&
    hookLost.Count == null && returned.SamplingGap && returned.Count == null);
var reinstalled = Observer.Begin("Pawn_1");
PawnJobPatches.Generation++;
var hookInterval = Observer.End(reinstalled.Cursor);
Check("hook generation change invalidates equal endpoints", !hookInterval.Complete && hookInterval.Count == null);
Change(pawn, null);
var fullBegin = Observer.Begin("Pawn_1", "Map_1");
for (int i = 0; i < 128; i++)
{
    Change(pawn, Work(100 + i, target));
    Change(pawn, null, JobCondition.Succeeded);
}
var atCapacity = Observer.Read(fullBegin.Cursor);
Check("exact capacity complete", atCapacity.Complete && atCapacity.Count == 256);
Change(pawn, Work(228, target));
var overflow = Observer.Read(fullBegin.Cursor);
intervals.Add("overrun", new { begin = fullBegin, read = overflow });
Check("discarded start invalidates entire count", overflow.Truncated && !overflow.Complete && overflow.Count == null &&
    overflow.Events.Length <= 256);
var suffix = Observer.End(atCapacity.Cursor);
Check("issued retained suffix is complete", suffix.Complete && suffix.Count == 1 && suffix.Events[0].Job.JobId == 228);
var oldGame = Observer.Begin("Pawn_1");
Reject("unissued tick rejected", () => Observer.End(oldGame.Cursor with { TicksGame = -17 }));
Current.Game = new Game();
MapWithPawn(out var restoredPawn);
restoredPawn.jobs.curJob = Work(228, target);
Find.TickManager.TicksGame = oldGame.Cursor.TicksGame;
Reject("identical IDs and tick after load cannot reuse cursor", () => Observer.Read(oldGame.Cursor));
var fresh = Observer.Begin("Pawn_1");
Check("fresh game fresh subscription with baseline only", fresh.Baseline.GameId != oldGame.Baseline.GameId &&
    fresh.Baseline.Job.JobId == 228 && fresh.Count == 0 && !fresh.BeforeBaselineKnown);
Observer.End(fresh.Cursor);
var unidentifiable = Work(229, new Thing("unissued", -1));
var unavailableStart = Observer.Begin("Pawn_1");
Change(restoredPawn, unidentifiable);
Change(restoredPawn, null, JobCondition.Succeeded);
var unavailable = Observer.End(unavailableStart.Cursor);
Check("success condition with unidentifiable target cannot yield complete interval", !unavailable.Complete &&
    unavailable.SamplingGap && unavailable.Count == null);
var missingMapBegin = Observer.Begin("Pawn_1");
restoredPawn.Map = null;
Change(restoredPawn, Work(230, target));
var missingMap = Observer.Read(missingMapBegin.Cursor);
restoredPawn.Map = Current.Game.Maps.Single();
var restoredBoundary = Observer.Read(missingMap.Cursor);
var trustedTail = Observer.End(restoredBoundary.Cursor);
Check("cell target needs a map and recovery needs a new verified boundary", missingMap.Count == null &&
    missingMap.SamplingGap && restoredBoundary.SamplingGap && trustedTail.Complete && trustedTail.Count == 0);
var unknownBegin = Observer.Begin("Pawn_1");
Change(restoredPawn, null, (JobCondition)999);
var undefined = Observer.End(unknownBegin.Cursor);
Check("unrecognized condition cannot imply success", undefined.Complete && undefined.Events.Single().Outcome == "unknown" &&
    undefined.Events[0].Condition == null);
var afterLoadBegin = Observer.Begin("Pawn_1", "Map_1");
Change(restoredPawn, Work(72, new Thing("Bench_40", 40) { Map = restoredPawn.Map }));
Change(restoredPawn, null, JobCondition.Succeeded);
var afterLoadRead = Observer.Read(afterLoadBegin.Cursor);
intervals.Add("newGame", new { begin = afterLoadBegin, read = afterLoadRead, end = Observer.End(afterLoadRead.Cursor) });
Check("same numeric job identity only correlates within a Game and Pawn", priorRead.Baseline.GameId == sameRead.Baseline.GameId &&
    sameRead.Baseline.GameId != afterLoadRead.Baseline.GameId && sameRead.Events.Single().Job.JobId == afterLoadRead.Events[1].Job.JobId);
var path = Path.GetFullPath(args[0]);
Directory.CreateDirectory(Path.GetDirectoryName(path)!);
var report = new { source = "production-reader-injected-slot-transitions", gameStarted = false, checks, intervals };
File.WriteAllText(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{checks.Count} reader checks passed. {path}");
