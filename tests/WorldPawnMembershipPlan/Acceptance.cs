using System;
using System.IO;
using System.Linq;
using System.Threading;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using RimWorldAutoTestHarness.Controller.TestPlans;
using RimWorldAutoTestHarness.Controller.TestPlans.Steps;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace WorldPawnMembershipPlan;

internal static class Acceptance
{
    private const string Reader = "ReadWorldPawnMembership";
    private const string Invalid = "SemanticVerificationFailed";
    private static JsonObject samples;
    private static readonly JsonArray Checks = new();

    private static void Main(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("需要 reader.json、名册示例 XML 和新建报告路径。");
        samples = GetObject(JsonValue.Parse(File.ReadAllText(args[0])).AsObject(), "cases");
        var example = TestPlanParser.Parse(args[1]);
        TestPlanValidator.Validate(example);
        Check("执行世界名册 XML 示例", () =>
        {
            var context = new TestPlanContext();
            var test = example.Cases.Single();
            foreach (var step in test.Act.Concat(test.Assert))
            {
                if (step.ElementName == Reader) Enqueue(Sample("dead"), step.Attributes.ContainsKey("expectedGameId") ? Game("dead") : null);
                Run(context, step);
            }
        });

        foreach (var (key, value) in new[] { ("pawnId", ""), ("pawnId", "Colonist"), ("pawnId", "Thing_1"), ("pawnId", "Thing_Human42 "),
            ("expectedGameId", Guid.Empty.ToString("N")), ("result", "") })
        {
            Check("静态拒绝 " + key + "=" + value, () =>
            {
                var invalid = TestPlanParser.Parse(args[1]);
                var attrs = invalid.Cases.Single().Act.First(s => s.ElementName == Reader).Attributes;
                if (value.Length == 0) attrs.Remove(key);
                else attrs[key] = value;
                TestPlanValidator.Validate(invalid);
            }, "TestPlanValidationError");
        }
        Check("动态选择器拒绝同名字符串", () =>
        {
            var ctx = new TestPlanContext();
            ctx.SetResult("wrong", "Visitor");
            Run(ctx, Step(Reader, ("pawnId", "$wrong"), ("result", "sample")));
        }, "TestPlanStepError");

        Check("名册与地图分别举证，入图和离图均可复查同一身份", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "mapOnly");
            Read(ctx, "present");
            Domain(ctx, "mapOnly", "present");
            Read(ctx, "sameReference");
            Domain(ctx, "present", "sameReference");
            Run(ctx, Step("AssertFalse", ("value", "$mapOnly.contains")));
            Run(ctx, Step("AssertTrue", ("value", "$mapOnly.spawned")));
            Run(ctx, Step("AssertTrue", ("value", "$present.contains")));
            Run(ctx, Step("AssertFalse", ("value", "$present.spawned")));
            Run(ctx, Step("AssertTrue", ("value", "$sameReference.contains")));
            Run(ctx, Step("AssertTrue", ("value", "$sameReference.spawned")));
        });
        Check("分组、完整空集与未知均保留原类型", () =>
        {
            var ctx = new TestPlanContext();
            foreach (string name in new[] { "empty", "mothballed", "dead", "missingGroup", "ambiguous" }) Read(ctx, name);
            Run(ctx, Step("AssertFalse", ("value", "$empty.contains")));
            foreach (string name in new[] { "mothballed", "dead" }) Equal(ctx, "$" + name + ".group", name);
            foreach (string name in new[] { "missingGroup", "ambiguous" }) Equal(ctx, "$" + name + ".membership", "unknown");
        });
        Check("信息缺失不能通过不在册断言", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "missingGroup");
            Run(ctx, Step("AssertFalse", ("value", "$missingGroup.contains")));
        }, "TestPlanStepError");
        Check("恰满预算的完整名册可判定；截断时屏蔽已见与未见两种结果", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "exactLimit");
            Run(ctx, Step("AssertTrue", ("value", "$exactLimit.contains")));
            foreach (string name in new[] { "truncated", "truncatedMiss", "truncatedLateHit" })
            {
                Read(ctx, name);
                Equal(ctx, "$" + name + ".membership", "unknown");
                Equal(ctx, "$" + name + ".contains", "null");
                Run(ctx, Step("AssertTrue", ("value", "$" + name + ".truncated")));
            }
        });
        Check("同世界名同号 Pawn 不足以证明同一 Game", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "present");
            Read(ctx, "replacementGame");
            Domain(ctx, "present", "replacementGame");
        }, "AssertionFailed");
        foreach (var (key, value) in new[] { ("worldId", "Other"), ("pawnId", "Thing_Human77") })
            Check("同一 Game 拒绝不同 " + key, () =>
            {
                var ctx = new TestPlanContext();
                Read(ctx, "present");
                var other = Sample("present");
                Set(other, key, value);
                Read(ctx, "other", other);
                Domain(ctx, "present", "other");
            }, "AssertionFailed");
        Check("相同世界和 ID 的跨档核验需要加载回执", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "present");
            Read(ctx, "replacementGame");
            Run(ctx, Step("AssertSnapshotDomain", ("before", "$present"), ("after", "$replacementGame"), ("mode", "verifiedReload")));
        }, "TestPlanStepError");
        Check("以核验过的合成保存和加载回执跨 Game 核对", VerifiedReload);

        Check("已绑定 Game 的查询拒绝另一 Game 的回执", () =>
        {
            var ctx = new TestPlanContext();
            var reply = Sample("replacementGame");
            Enqueue(reply, Game("present"));
            Run(ctx, Step(Reader, ("pawnId", GetString(reply, "pawnId")), ("expectedGameId", Game("present")), ("result", "other")));
        }, Invalid);
        foreach (var (name, key, value) in new (string, string, object)[] {
            ("present", "gameTick", -1), ("present", "worldId", ""), ("present", "pawnId", "Thing_Human43"),
            ("present", "gameId", Guid.Empty.ToString("N")), ("present", "group", "other"),
            ("empty", "truncated", true), ("empty", "complete", false), ("empty", "dead", false), ("mapOnly", "spawned", false),
            ("ambiguous", "contains", false), ("missingGroup", "reason", null), ("dead", "spawned", null),
            ("truncated", "scannedCount", 0), ("truncated", "contains", true), ("exactLimit", "scanLimit", 65535),
            ("present", "scannedCount", 0)
        })
            Check("拒绝错误回执 " + name + "." + key, () =>
            {
                var sample = Sample(name);
                string requested = GetString(sample, "pawnId");
                Set(sample, key, value);
                Enqueue(sample, null, requested);
                Run(new TestPlanContext(), Step(Reader, ("pawnId", requested), ("result", "bad")));
            }, Invalid);

        var report = Obj(("gameStarted", false), ("checks", Checks));
        using (var writer = new StreamWriter(new FileStream(args[2], FileMode.CreateNew))) writer.WriteLine(report.ToJsonString());
        Console.WriteLine(Checks.Count + " N06 Controller checks passed.");
    }

    private static void VerifiedReload()
    {
        var ctx = new TestPlanContext();
        Read(ctx, "present");
        string oldGame = Game("present"), newGame = Game("replacementGame");
        string saveId = Guid.NewGuid().ToString("N"), loadId = Guid.NewGuid().ToString("N");
        int tick = GetInt(Sample("present"), "gameTick").Value;
        var fields = Obj(("operationId", saveId), ("saveOperationId", saveId), ("runId", "n06-offline"),
            ("processId", 1536), ("processStartUtc", "2026-11-20T08:00:00.0000000Z"),
            ("saveName", "N06"), ("byteEvidence", "writtenSave"), ("sha256", new string('A', 64)),
            ("gameId", oldGame), ("mapId", "Map_17"), ("ticksGame", tick));
        var saved = ScenarioReceipt.VerifySaveReply(Obj(("success", true), ("receipt", fields)), "N06", saveId);
        ctx.SnapshotDomain.RecordSave(Obj(("receipt", saved)));
        ctx.SnapshotDomain.BeginLoad();
        var loadedFields = JsonValue.Parse(fields.ToJsonString()).AsObject();
        Set(loadedFields, "operationId", loadId);
        Set(loadedFields, "byteEvidence", "lockedScribeInput");
        Set(loadedFields, "gameId", newGame);
        loadedFields.Add("previousGameId", oldGame);
        loadedFields.Add("callbackGameId", newGame);
        loadedFields.Add("callbackMapId", "Map_17");
        loadedFields.Add("callbackTicksGame", tick);
        var loaded = ScenarioReceipt.VerifyLoadReply(Obj(("success", true), ("receipt", loadedFields)), saved, loadId);
        var state = Obj(("gameId", newGame), ("currentMapId", "Map_17"), ("paused", true), ("playable", true));
        var final = ScenarioReceipt.VerifyCurrentGame(loaded, Obj(("ticksGame", tick), ("state", state)));
        var record = Obj(("receipt", loaded), ("finalSample", final), ("verified", true));
        ctx.SnapshotDomain.RecordLoad(saved, record);
        ctx.SetResult("loaded", record);
        Read(ctx, "replacementGame");
        Run(ctx, Step("AssertSnapshotDomain", ("before", "$present"), ("after", "$replacementGame"),
            ("mode", "verifiedReload"), ("load", "$loaded")));
    }

    private static JsonObject Sample(string name) => JsonValue.Parse(GetObject(samples, name).ToJsonString()).AsObject();
    private static string Game(string name) => GetString(Sample(name), "gameId");
    private static void Check(string name, Action run, string expected = "PASS")
    {
        string actual = "PASS";
        Exception error = null;
        try { run(); }
        catch (SemanticException e) { actual = e.Kind.ToString(); error = e; }
        catch (TestPlanException e) { actual = e.ErrorKindName; error = e; }
        if (actual != expected || PlanNativeTool.Pending != 0) throw new InvalidDataException(name + ": " + actual + " expected " + expected, error);
        Checks.Add(Obj(("case", name), ("outcome", actual)));
    }
    private static JsonObject Obj(params (string key, object value)[] fields)
    {
        var obj = new JsonObject();
        foreach (var field in fields) obj.Add(field.key, JsonValue.FromObject(field.value));
        return obj;
    }
    private static void Set(JsonObject obj, string key, object value)
    {
        obj.Remove(key);
        obj.Add(key, JsonValue.FromObject(value));
    }
    private static TestStepModel Step(string name, params (string key, string value)[] attrs)
    {
        var step = new TestStepModel { ElementName = name };
        foreach (var attr in attrs) step.Attributes.Add(attr.key, attr.value);
        return step;
    }
    private static void Enqueue(JsonObject sample, string expectedGame, string pawn = null)
    {
        var args = Obj(("pawnId", pawn ?? GetString(sample, "pawnId")));
        if (expectedGame != null) args.Add("expectedGameId", expectedGame);
        PlanNativeTool.Replay("rimautotest/read_world_pawn_membership", args, sample);
    }
    private static void Read(TestPlanContext ctx, string name, JsonObject sample = null)
    {
        sample ??= Sample(name);
        Enqueue(sample, null);
        Run(ctx, Step(Reader, ("pawnId", GetString(sample, "pawnId")), ("result", name)));
    }
    private static void Run(TestPlanContext ctx, TestStepModel step)
    {
        var value = StepExecutors.ExecuteAsync(null, ctx, step, CancellationToken.None).GetAwaiter().GetResult();
        if (step.Attributes.TryGetValue("result", out var name)) ctx.SetResult(name, value, step.ElementName);
        if (step.ElementName == Reader && TestPlanResultSummary.Build(value, Reader).ToJsonString() != ((JsonObject)value).ToJsonString())
            throw new InvalidDataException("名册结果摘要未保存完整回执。");
    }
    private static void Domain(TestPlanContext ctx, string before, string after) =>
        Run(ctx, Step("AssertSnapshotDomain", ("before", "$" + before), ("after", "$" + after)));
    private static void Equal(TestPlanContext ctx, string actual, string expected) =>
        Run(ctx, Step("AssertEquals", ("actual", actual), ("expected", expected)));
}
