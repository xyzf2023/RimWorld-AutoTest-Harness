using System;
using System.IO;
using System.Linq;
using System.Threading;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using RimWorldAutoTestHarness.Controller.TestPlans;
using RimWorldAutoTestHarness.Controller.TestPlans.Steps;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace ResearchPlan;

internal static class Acceptance
{
    private const string Reader = "ReadResearch";
    private const string Invalid = "SemanticVerificationFailed";
    private static readonly JsonArray Checks = new();
    private static JsonObject samples;

    private static void Main(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("需要 reader.json、科研示例 XML 和新的报告路径。");
        samples = GetObject(JsonValue.Parse(File.ReadAllText(args[0])).AsObject(), "cases");
        Check("通用 XML 经解析、校验和生产步骤执行", () => Example(args[1]));
        foreach (string key in new[] { "projectDef", "result", "expectedGameId" })
            Check("XML 拒绝无效 " + key, () =>
            {
                var plan = TestPlanParser.Parse(args[1]);
                var test = plan.Cases.Single();
                var attrs = test.Arrange.Concat(test.Act).First(step => step.ElementName == Reader).Attributes;
                if (key == "expectedGameId") attrs[key] = Guid.Empty.ToString("N");
                else attrs.Remove(key);
                TestPlanValidator.Validate(plan);
            }, "TestPlanValidationError");

        Check("从未记录、选中未开工和已有零点条目", () =>
        {
            var ctx = new TestPlanContext();
            foreach (string name in new[] { "unstarted", "selected", "recordedZero" })
            {
                Read(ctx, name);
                Range(ctx, name, "0", "0");
                Flag(ctx, name, "isCurrent", name != "unstarted");
                Flag(ctx, name, "recorded", name == "recordedZero");
                Flag(ctx, name, "finished", false);
            }
        });
        Check("切至 B 后 A 保留部分进度，B 尚无进展", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "partial");
            Read(ctx, "switched");
            Domain(ctx, "partial", "switched");
            Flag(ctx, "partial", "isCurrent", true);
            Flag(ctx, "switched", "isCurrent", false);
            Range(ctx, "partial", "150", "150");
            Range(ctx, "switched", "$partial.progress", "$partial.progress");
            Flag(ctx, "switched", "finished", false);
            Read(ctx, "selectedB");
            Range(ctx, "selectedB", "0", "0");
            Flag(ctx, "selectedB", "isCurrent", true);
            Flag(ctx, "selectedB", "finished", false);
        });
        Check("完成点数达到运行时成本", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "completed");
            Range(ctx, "completed", "$completed.baseCost", "$completed.baseCost");
            Flag(ctx, "completed", "finished", true);
        });
        Check("E06 拒绝把部分点数当作完成", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "switched");
            Range(ctx, "switched", "$switched.baseCost", "$switched.baseCost");
        }, "AssertionFailed");
        Check("已选择的 B 不能充当 A 的结束样本", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "partial");
            Read(ctx, "selectedB");
            Domain(ctx, "partial", "selectedB");
        }, "AssertionFailed");
        Check("同项目的新 Game 不能作同局比较", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "completed");
            Read(ctx, "reloaded");
            Domain(ctx, "completed", "reloaded");
        }, "AssertionFailed");
        Check("跨 Game 比较缺少回执", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "completed");
            Read(ctx, "reloaded");
            Run(ctx, Step("AssertSnapshotDomain", ("before", "$completed"), ("after", "$reloaded"), ("mode", "verifiedReload")));
        }, "TestPlanStepError");
        Check("绑定核验过的合成加载回执后复查回退的科研进度", VerifiedReload);
        Check("读取期望 Game 与回执不符", () => Read(new TestPlanContext(), "reloaded",
            expectedGame: GetString(Sample("partial"), "gameId")), Invalid);

        foreach (string name in new[] { "missing", "knowledge", "techprint", "invalidProgress" })
            Check("无可用普通科研读数 " + name, () => Read(new TestPlanContext(), name), Invalid);
        foreach (var (key, value) in new (string, object)[] {
            ("projectDef", "Smithing"), ("state", "missingDef"), ("source", "ResearchWindow"),
            ("unit", "percent"), ("gameId", Guid.Empty.ToString("N")), ("gameTick", -1),
            ("progress", -1), ("progress", 601), ("progress", "150"), ("progress", null),
            ("progress", "NaN"), ("baseCost", 0), ("finished", true), ("isCurrent", null),
            ("recorded", false), ("readOnly", false)
        })
            Check("拒绝篡改 " + key + "=" + value, () =>
            {
                var reply = Sample("partial");
                string project = GetString(reply, "projectDef");
                Set(reply, key, value);
                Read(new TestPlanContext(), "bad", reply, project);
            }, Invalid);
        Check("缺少项目点数不能视作零", () =>
        {
            var reply = Sample("unstarted");
            reply.Remove("progress");
            Read(new TestPlanContext(), "bad", reply);
        }, Invalid);
        using (var writer = new StreamWriter(new FileStream(args[2], FileMode.CreateNew)))
            writer.WriteLine(Obj(("gameStarted", false), ("checks", Checks)).ToJsonString());
        Console.WriteLine(Checks.Count + " N07 Controller checks passed.");
    }

    private static void Example(string path)
    {
        var plan = TestPlanParser.Parse(path);
        TestPlanValidator.Validate(plan);
        var ctx = new TestPlanContext();
        var test = plan.Cases.Single();
        foreach (var step in test.Arrange.Concat(test.Act).Concat(test.Assert).Concat(test.Cleanup))
        {
            const string project = "Stonecutting";
            if (step.ElementName == "ReadLoadedDef")
            {
                var request = Obj(("defName", project), ("defType", "ResearchProjectDef"));
                var reply = Obj(("success", true), ("readOnly", true), ("source", "DefDatabase"), ("defType", "ResearchProjectDef"),
                    ("defName", project), ("status", "found"), ("exists", true), ("actualType", "Verse.ResearchProjectDef"),
                    ("packageId", "ludeon.rimworld"), ("fields", new JsonObject()));
                PlanNativeTool.Replay("rimautotest/read_loaded_def", request, reply);
            }
            if (step.ElementName == Reader)
            {
                var reply = Sample("switched");
                Queue(reply, project, step.Attributes.ContainsKey("expectedGameId") ? GetString(reply, "gameId") : null);
            }
            Run(ctx, step);
        }
    }

    private static void VerifiedReload()
    {
        var ctx = new TestPlanContext();
        string oldGame = GetString(Sample("completed"), "gameId"), newGame = GetString(Sample("reloaded"), "gameId");
        int tick = GetInt(Sample("reloaded"), "gameTick").Value;
        string saveId = Guid.NewGuid().ToString("N"), loadId = Guid.NewGuid().ToString("N");
        var fields = Obj(("operationId", saveId), ("saveOperationId", saveId), ("runId", "n07-offline"),
            ("processId", 1707), ("processStartUtc", "2026-11-20T08:00:00.0000000Z"),
            ("saveName", "N07"), ("byteEvidence", "writtenSave"), ("sha256", new string('A', 64)),
            ("gameId", oldGame), ("mapId", "Map_17"), ("ticksGame", tick));
        var saved = ScenarioReceipt.VerifySaveReply(Obj(("success", true), ("receipt", fields)), "N07", saveId);
        ctx.SnapshotDomain.RecordSave(Obj(("receipt", saved)));
        Read(ctx, "completed");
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
        Read(ctx, "reloaded");
        Run(ctx, Step("AssertSnapshotDomain", ("before", "$completed"), ("after", "$reloaded"),
            ("mode", "verifiedReload"), ("load", "$loaded")));
        Flag(ctx, "completed", "finished", true);
        Range(ctx, "completed", "600", "600");
        Flag(ctx, "reloaded", "finished", false);
        Range(ctx, "reloaded", "60", "60");
    }

    private static JsonObject Sample(string name) =>
        JsonValue.Parse(GetObject(samples, name).ToJsonString()).AsObject();

    private static void Read(TestPlanContext ctx, string name, JsonObject reply = null, string project = null, string expectedGame = null)
    {
        reply ??= Sample(name);
        project ??= GetString(reply, "projectDef");
        Queue(reply, project, expectedGame);
        var step = Step(Reader, ("projectDef", project), ("result", name));
        if (expectedGame != null) step.Attributes.Add("expectedGameId", expectedGame);
        Run(ctx, step);
    }

    private static void Queue(JsonObject reply, string project, string expectedGame)
    {
        var args = Obj(("projectDef", project));
        if (expectedGame != null) args.Add("expectedGameId", expectedGame);
        PlanNativeTool.Replay("rimautotest/read_research", args, reply);
    }

    private static void Domain(TestPlanContext ctx, string before, string after) =>
        Run(ctx, Step("AssertSnapshotDomain", ("before", "$" + before), ("after", "$" + after)));

    private static void Range(TestPlanContext ctx, string name, string min, string max) =>
        Run(ctx, Step("AssertNumberInRange", ("actual", "$" + name + ".progress"), ("min", min), ("max", max)));

    private static void Flag(TestPlanContext ctx, string name, string field, bool expected) =>
        Run(ctx, Step(expected ? "AssertTrue" : "AssertFalse", ("value", "$" + name + "." + field)));

    private static TestStepModel Step(string name, params (string key, string value)[] attrs)
    {
        var step = new TestStepModel { ElementName = name };
        foreach (var attr in attrs) step.Attributes.Add(attr.key, attr.value);
        return step;
    }

    private static void Run(TestPlanContext ctx, TestStepModel step)
    {
        var value = StepExecutors.ExecuteAsync(null, ctx, step, CancellationToken.None).GetAwaiter().GetResult();
        if (step.Attributes.TryGetValue("result", out var result)) ctx.SetResult(result, value, step.ElementName);
        if (step.ElementName == Reader && TestPlanResultSummary.Build(value, Reader).ToJsonString() != ((JsonObject)value).ToJsonString())
            throw new InvalidDataException("科研结果摘要遗漏原始证据。");
    }

    private static void Check(string name, Action action, string expected = "PASS")
    {
        string actual = "PASS";
        Exception error = null;
        try { action(); }
        catch (SemanticException e) { actual = e.Kind.ToString(); error = e; }
        catch (TestPlanException e) { actual = e.ErrorKindName; error = e; }
        if (actual != expected || PlanNativeTool.Pending != 0)
            throw new InvalidDataException(name + ": " + actual + ", expected " + expected, error);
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
}
