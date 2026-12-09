using System;
using System.IO;
using System.Linq;
using System.Threading;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using RimWorldAutoTestHarness.Controller.TestPlans;
using RimWorldAutoTestHarness.Controller.TestPlans.Steps;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace GameConditionsPlan;

internal static class Acceptance
{
    private static readonly JsonArray Checks = new();
    private static JsonObject samples;

    private static void Main(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("Expected reader.json, game-conditions.xml and a new report path.");
        samples = GetObject(JsonValue.Parse(File.ReadAllText(args[0])).AsObject(), "cases");
        var example = TestPlanParser.Parse(args[1]);
        TestPlanValidator.Validate(example);
        Check("双地图 XML 示例", () =>
        {
            var context = new TestPlanContext();
            Replay(Sample("before"));
            Replay(Sample("underground"));
            var test = example.Cases.Single();
            foreach (var step in test.Act.Concat(test.Assert))
                Run(context, step);
        });
        foreach (var (key, value) in new[] { ("mapId", "Map_017"), ("mapId", ""), ("defName", "SolarFlare "),
            ("limit", "0"), ("limit", "1025"), ("result", "") })
        {
            Check("拒绝无效 XML " + key + "=" + value, () =>
            {
                var invalid = TestPlanParser.Parse(args[1]);
                var attrs = invalid.Cases.Single().Act.First().Attributes;
                if (value == "") attrs.Remove(key);
                else attrs[key] = value;
                TestPlanValidator.Validate(invalid);
            }, "TestPlanValidationError");
        }
        Check("XML 拒绝从其他对象直接抽取裸实例号", () =>
        {
            var invalid = TestPlanParser.Parse(args[1]);
            var assertion = invalid.Cases.Single().Assert.Last(step => step.ElementName == "AssertGameCondition");
            assertion.Attributes.Add("conditionId", "$parent.entry.conditionId");
            TestPlanValidator.Validate(invalid);
        }, "TestPlanValidationError");
        Check("当前样本可匹配规范字面实例号", () => Match(Read("before"), "before", 1,
            ("conditionId", "GameCondition_7"), ("source", "map")));

        Check("按实例确认限时条件退出且永久实例仍登记", () =>
        {
            var context = new TestPlanContext();
            Read(context, "before");
            Read(context, "boundary");
            Read(context, "after");
            Domain(context, "before", "boundary");
            Domain(context, "boundary", "after");
            Match(context, "before", 1, ("source", "map"), ("result", "local"));
            Match(context, "before", 1, ("source", "world"), ("result", "parent"));
            Match(context, "boundary", 1, ("instanceFrom", "$local"), ("result", "expiring"));
            Run(context, Step("AssertEquals", ("actual", "$expiring.entry.remainingTicks"), ("expected", "0")));
            Match(context, "after", 0, ("instanceFrom", "$local"));
            Match(context, "after", 1, ("instanceFrom", "$parent"), ("permanent", "true"));
        });
        Check("完整空样本可证零项", () => Match(Read("empty"), "empty", 0));
        Check("未知范围仍可证登记", () => Match(Read("unknownScope"), "unknownScope", 1, ("source", "world")));
        foreach (string scope in new[] { "true", "false" })
            Check("未知范围不能证明零项 " + scope, () =>
                Match(Read("unknownScope"), "unknownScope", 0, ("appliesToMap", scope)), "TestPlanStepError");
        Check("截断不能证明世界登记为零", () => Match(Read("truncated"), "truncated", 0, ("source", "world")), "TestPlanStepError");
        Check("继承但不适用于地下", () => Match(Read("underground"), "underground", 1, ("appliesToMap", "true")), "AssertionFailed");
        foreach (string other in new[] { "underground", "replacementGame" })
            Check("拒绝跨域比较 " + other, () =>
            {
                var context = Read("before");
                Read(context, other);
                Domain(context, "before", other);
            }, "AssertionFailed");
        foreach (string field in new[] { "worldId", "defName" })
            Check("拒绝比较不同的 " + field, () =>
            {
                var context = Read("empty");
                var different = Sample("empty");
                Set(different, field, "Other");
                Read(context, "other", different);
                Domain(context, "empty", "other");
            }, "AssertionFailed");
        Check("跨档无回执不足以归并同号实例", () =>
        {
            var context = Read("before");
            Read(context, "replacementGame");
            Run(context, Step("AssertSnapshotDomain", ("before", "$before"), ("after", "$replacementGame"),
                ("mode", "verifiedReload")));
        }, "TestPlanStepError");
        Check("重建 Game 同号实例缺回执", () =>
        {
            var context = Read("before");
            Match(context, "before", 1, ("source", "map"), ("result", "local"));
            Read(context, "replacementGame");
            Match(context, "replacementGame", 1, ("instanceFrom", "$local"));
        }, "AssertionFailed");
        Check("另一张地图的同一父级 ID 不能证明同图持续", () =>
        {
            var context = Read("before");
            Match(context, "before", 1, ("source", "world"), ("result", "parent"));
            Read(context, "underground");
            Match(context, "underground", 1, ("instanceFrom", "$parent"));
        }, "AssertionFailed");
        Check("截断不能证明此前父级已结束", () =>
        {
            var context = Read("before");
            Match(context, "before", 1, ("source", "world"), ("result", "parent"));
            Read(context, "truncated");
            Match(context, "truncated", 0, ("instanceFrom", "$parent"));
        }, "TestPlanStepError");
        Check("复制唯一匹配结果不能伪造实例来源", () =>
        {
            var context = Read("before");
            Match(context, "before", 1, ("source", "map"), ("result", "local"));
            var copy = JsonValue.Parse(((JsonObject)context.GetVariable("local")).ToJsonString()).AsObject();
            context.SetResult("copy", copy);
            Read(context, "boundary");
            Match(context, "boundary", 1, ("instanceFrom", "$copy"));
        }, "TestPlanStepError");
        Check("其他步骤的同形数据不能用作游戏条件样本", () =>
        {
            var context = new TestPlanContext();
            context.SetResult("foreign", Sample("before"), "SnapshotScene");
            Match(context, "foreign", 2);
        }, "TestPlanStepError");
        Check("合成已核验回执下重读本地任务实例的身份及时限", VerifiedReload);

        InvalidReply("零项缺登记数组", "empty", sample => sample.Remove("entries"));
        InvalidReply("错图回执", "empty", sample => Set(sample, "mapId", "Map_99"));
        InvalidReply("错误总数", "empty", sample => Set(sample, "totalCount", 1));
        InvalidReply("同 Def 实例身份重复", "before", sample =>
            Set(Row(sample, 1), "conditionId", GetString(Row(sample, 0), "conditionId")));
        InvalidReply("缺少范围证据字段", "underground", sample => Row(sample, 0).Remove("appliesToMap"));
        InvalidReply("永久条件伪造剩余零", "after", sample => Set(Row(sample, 0), "remainingTicks", 0));

        var report = new JsonObject();
        report.Add("gameStarted", false);
        report.Add("checks", Checks);
        using (var writer = new StreamWriter(new FileStream(args[2], FileMode.CreateNew)))
            writer.WriteLine(report.ToJsonString());
        Console.WriteLine(Checks.Count + " N09 Controller plan checks passed.");
    }

    private static void VerifiedReload()
    {
        var context = Read("before");
        Match(context, "before", 1, ("source", "map"), ("result", "original"));
        var before = Sample("before");
        var after = Sample("replacementGame");
        string oldGame = GetString(before, "gameId"), newGame = GetString(after, "gameId");
        string map = GetString(before, "mapId");
        int tick = GetInt(before, "gameTick").Value;
        string saveId = Guid.NewGuid().ToString("N"), loadId = Guid.NewGuid().ToString("N");

        // 合成的是字节、进程与回调回执。读口样本和回执核验均沿用生产实现。
        var fields = Object(("operationId", saveId), ("saveOperationId", saveId), ("runId", "n09-offline"),
            ("processId", 1536), ("processStartUtc", "2026-11-20T08:00:00.0000000Z"),
            ("saveName", "N09"), ("byteEvidence", "writtenSave"), ("sha256", new string('A', 64)),
            ("gameId", oldGame), ("mapId", map), ("ticksGame", tick));
        var saved = ScenarioReceipt.VerifySaveReply(Object(("success", true), ("receipt", fields)), "N09", saveId);
        context.SnapshotDomain.RecordSave(Object(("receipt", saved)));
        context.SnapshotDomain.BeginLoad();

        var loadFields = JsonValue.Parse(fields.ToJsonString()).AsObject();
        Set(loadFields, "operationId", loadId);
        Set(loadFields, "byteEvidence", "lockedScribeInput");
        Set(loadFields, "gameId", newGame);
        loadFields.Add("previousGameId", oldGame);
        loadFields.Add("callbackGameId", newGame);
        loadFields.Add("callbackMapId", map);
        loadFields.Add("callbackTicksGame", tick);
        var loaded = ScenarioReceipt.VerifyLoadReply(Object(("success", true), ("receipt", loadFields)), saved, loadId);
        var state = Object(("gameId", newGame), ("currentMapId", map), ("paused", true), ("playable", true));
        var final = ScenarioReceipt.VerifyCurrentGame(loaded, Object(("ticksGame", tick), ("state", state)));
        var record = Object(("receipt", loaded), ("finalSample", final), ("verified", true));
        context.SnapshotDomain.RecordLoad(saved, record);
        context.SetResult("loaded", record);
        Read(context, "replacementGame", after);
        Run(context, Step("AssertSnapshotDomain", ("before", "$before"), ("after", "$replacementGame"),
            ("mode", "verifiedReload"), ("load", "$loaded")));
        Match(context, "replacementGame", 1, ("instanceFrom", "$original"), ("load", "$loaded"), ("result", "restored"));
        foreach (string field in new[] { "conditionId", "questId", "startTick", "durationTicks", "remainingTicks" })
            Run(context, Step("AssertEquals", ("actual", "$restored.entry." + field),
                ("expected", "$original.entry." + field)));
    }

    private static JsonObject Object(params (string key, object value)[] fields)
    {
        var result = new JsonObject();
        foreach (var field in fields) result.Add(field.key, JsonValue.FromObject(field.value));
        return result;
    }

    private static void InvalidReply(string name, string key, Action<JsonObject> change)
    {
        Check(name, () =>
        {
            var sample = Sample(key);
            var reply = Sample(key);
            change(reply);
            Read(new TestPlanContext(), key, sample, reply);
        }, "SemanticVerificationFailed");
    }

    private static void Check(string name, Action body, string expected = "PASS")
    {
        string status = "PASS";
        Exception failure = null;
        try { body(); }
        catch (TestPlanException ex) { status = ex.ErrorKindName; failure = ex; }
        catch (SemanticException ex) { status = ex.Kind.ToString(); failure = ex; }
        if (status != expected || PlanNativeTool.Pending != 0)
            throw new InvalidDataException(name + ": expected " + expected + ", got " + status, failure);
        var item = new JsonObject();
        item.Add("case", name);
        item.Add("outcome", status);
        Checks.Add(item);
    }

    private static JsonObject Sample(string name) => JsonValue.Parse(GetObject(samples, name).ToJsonString()).AsObject();
    private static JsonObject Row(JsonObject sample, int index)
    {
        sample.TryGet("entries", out var entries);
        return entries.AsArray()[index].AsObject();
    }
    private static void Set(JsonObject obj, string key, object value)
    {
        obj.Remove(key);
        obj.Add(key, JsonValue.FromObject(value));
    }

    private static void Replay(JsonObject sample, JsonObject reply = null)
    {
        var args = new JsonObject();
        args.Add("mapId", GetString(sample, "mapId"));
        if (GetString(sample, "defName") is string def) args.Add("defName", def);
        args.Add("limit", GetInt(sample, "limit").Value);
        PlanNativeTool.Replay("rimautotest/read_game_conditions", args, reply ?? sample);
    }

    private static TestStepModel Step(string name, params (string key, string value)[] attributes)
    {
        var step = new TestStepModel { ElementName = name };
        foreach (var attr in attributes) step.Attributes.Add(attr.key, attr.value);
        return step;
    }

    private static void Run(TestPlanContext context, TestStepModel step)
    {
        object value = StepExecutors.ExecuteAsync(null, context, step, CancellationToken.None).GetAwaiter().GetResult();
        if (step.Attributes.TryGetValue("result", out string name))
            context.SetResult(name, value, step.ElementName);
        if (step.ElementName == "ReadGameConditions" &&
            TestPlanResultSummary.Build(value, step.ElementName).ToJsonString() != ((JsonObject)value).ToJsonString())
            throw new InvalidDataException("Condition read evidence was lost in the result summary.");
    }

    private static TestPlanContext Read(string key)
    {
        var context = new TestPlanContext();
        Read(context, key);
        return context;
    }

    private static void Read(TestPlanContext context, string key, JsonObject sample = null, JsonObject reply = null)
    {
        sample ??= Sample(key);
        var step = Step("ReadGameConditions", ("mapId", GetString(sample, "mapId")), ("result", key));
        if (GetString(sample, "defName") is string def) step.Attributes.Add("defName", def);
        step.Attributes.Add("limit", GetInt(sample, "limit").Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Replay(sample, reply);
        Run(context, step);
    }

    private static void Domain(TestPlanContext context, string first, string last) =>
        Run(context, Step("AssertSnapshotDomain", ("before", "$" + first), ("after", "$" + last)));

    private static void Match(TestPlanContext context, string key, int count, params (string key, string value)[] selectors)
    {
        var step = Step("AssertGameCondition", selectors);
        step.Attributes.Add("sample", "$" + key);
        step.Attributes.Add("expectedCount", count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Run(context, step);
    }
}
