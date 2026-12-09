using System;
using System.IO;
using System.Linq;
using System.Threading;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using RimWorldAutoTestHarness.Controller.TestPlans;
using RimWorldAutoTestHarness.Controller.TestPlans.Steps;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace BillsPlan;

internal static class Acceptance
{
    private static JsonObject samples;
    private static readonly JsonArray Checks = new();

    private static void Main(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("需要 reader.json、bills.xml 和新报告路径。");
        samples = GetObject(JsonValue.Parse(File.ReadAllText(args[0])).AsObject(), "samples");
        Check("按 XML 示例和合成存读档回执核对原序、实例与余次", () => Example(args[1]));
        Check("交换两同配方单只改变序位", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "before");
            Read(ctx, "reordered");
            Domain(ctx, "before", "reordered");
            Select(ctx, "before", 0, "a");
            Select(ctx, "before", 1, "b");
            Select(ctx, "reordered", 0, "bNow");
            Select(ctx, "reordered", 1, "aNow");
            SameRow(ctx, "a", "aNow");
            SameRow(ctx, "b", "bNow");
            Equal(ctx, "$a.recipe", "$b.recipe");
        });
        Check("完成原第二张单一次仅该 ID 的余次从五变四", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "reordered");
            Read(ctx, "completed");
            Domain(ctx, "reordered", "completed");
            Select(ctx, "reordered", 0, "b");
            Select(ctx, "completed", 0, "bNow");
            Select(ctx, "reordered", 1, "a");
            Select(ctx, "completed", 1, "aNow");
            SameRow(ctx, "a", "aNow");
            Equal(ctx, "$b.billId", "$bNow.billId");
            Equal(ctx, "$b.repeatCount", "5");
            Equal(ctx, "$bNow.repeatCount", "4");
        });
        Check("同配方同余次的新单不能冒用旧单 ID", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "completed");
            Read(ctx, "replaced");
            Domain(ctx, "completed", "replaced");
            Select(ctx, "completed", 1, "old");
            Select(ctx, "replaced", 1, "fresh");
            Equal(ctx, "$old.recipe", "$fresh.recipe");
            Equal(ctx, "$old.repeatCount", "$fresh.repeatCount");
            // 前两项是此反控的前置条件，只有最后一次比较允许失败。
            Reject(() => Equal(ctx, "$old.billId", "$fresh.billId"), "AssertionFailed");
        });
        Check("空栈与截断前缀分别报告", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "empty");
            Read(ctx, "truncated");
            Equal(ctx, "$empty.complete", "true");
            Equal(ctx, "$empty.totalCount", "0");
            Equal(ctx, "$truncated.truncated", "true");
            Equal(ctx, "$truncated.complete", "false");
            Equal(ctx, "$truncated.totalCount", "2");
            SelectMustFail(ctx, "truncated", 0);
            SelectMustFail(ctx, "empty", 0);
        });
        Check("无限和其他非定次模式明确返回空余次", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "modes");
            var rows = Rows(Sample("modes"));
            bool forever = false;
            for (int i = 0; i < rows.Count; i++)
            {
                if (GetString(rows[i].AsObject(), "repeatMode") == "RepeatCount") continue;
                Select(ctx, "modes", i, "modeRow");
                Equal(ctx, "$modeRow.repeatCount", "null");
                forever |= GetString(rows[i].AsObject(), "repeatMode") == "Forever";
            }
            if (!forever) throw new InvalidDataException("缺少无限模式样本。");
        });
        Check("跨 Game 同锚点缺少对应加载回执", () =>
        {
            var ctx = new TestPlanContext();
            Read(ctx, "replaced");
            Read(ctx, "reloaded");
            Reject(() => Domain(ctx, "replaced", "reloaded"), "AssertionFailed");
            Reject(() => Run(ctx, Step("AssertSnapshotDomain", ("before", "$replaced"), ("after", "$reloaded"),
                ("mode", "verifiedReload"))), "TestPlanStepError");
        });
        foreach (var (field, value) in new[] { ("mapId", "Map_18"), ("giverId", "Thing_TableMachining202") })
            Check("拒绝不同采样对象 " + field, () =>
            {
                var ctx = new TestPlanContext();
                Read(ctx, "before");
                var other = Sample("before");
                Set(other, field, value);
                Read(ctx, "other", other);
                Reject(() => Domain(ctx, "before", "other"), "AssertionFailed");
            });
        InvalidReply("相同 billId", reply => Set(Rows(reply)[1].AsObject(), "billId", GetString(Rows(reply)[0].AsObject(), "billId")));
        InvalidReply("顺序号矛盾", reply => Set(Rows(reply)[1].AsObject(), "index", 0));
        InvalidReply("无限模式伪造有限余次", reply => Set(Rows(reply)[0].AsObject(), "repeatMode", "Forever"));
        InvalidReply("缺少暂停标记", reply => Rows(reply)[0].AsObject().Remove("suspended"));
        InvalidReply("错误工作台", reply => Set(reply, "giverId", "Thing_TableMachining202"));
        InvalidReply("计数矛盾", reply => Set(reply, "totalCount", 0));
        InvalidReply("截断标记矛盾", reply => Set(reply, "complete", false));
        InvalidReply("时钟无效", reply => Set(reply, "gameTick", -1));
        InvalidReply("缺少账单列表", reply => reply.Remove("bills"));
        foreach (var (attr, value) in new[] { ("mapId", ""), ("giverId", ""), ("limit", "0"), ("limit", "1025"), ("result", "") })
            Check("XML 拒绝无效的 " + attr + "=" + value, () =>
            {
                var plan = TestPlanParser.Parse(args[1]);
                var attrs = plan.Cases.Single().Arrange.First().Attributes;
                if (value == "") attrs.Remove(attr);
                else attrs[attr] = value;
                Reject(() => TestPlanValidator.Validate(plan), "TestPlanValidationError");
            });
        using var writer = new StreamWriter(new FileStream(args[2], FileMode.CreateNew));
        writer.WriteLine(Obj(("gameStarted", false), ("scenarioReceipts", "synthetic"), ("checks", Checks)).ToJsonString());
        Console.WriteLine(Checks.Count + " N13 Controller checks passed.");
    }

    private static void Example(string path)
    {
        var plan = TestPlanParser.Parse(path);
        TestPlanValidator.Validate(plan);
        var test = plan.Cases.Single();
        var ctx = new TestPlanContext();
        var before = Sample("replaced");
        var after = Sample("reloaded");
        foreach (var step in test.Arrange.Concat(test.Act).Concat(test.Assert).Concat(test.Cleanup))
        {
            switch (step.ElementName)
            {
                case "SaveScenario":
                    ScenarioFixture.Save(ctx, step, before);
                    break;
                case "LoadScenario":
                    ScenarioFixture.Load(ctx, step, after);
                    break;
                default:
                    if (step.ElementName == "ReadBills")
                    {
                        var sample = step.Attributes["result"] == "before" ? before : after;
                        Queue(sample, sample);
                    }
                    Run(ctx, step);
                    break;
            }
        }
    }

    private static void SameRow(TestPlanContext ctx, string left, string right)
    {
        foreach (string field in new[] { "billId", "recipe", "suspended", "repeatMode", "repeatCount" })
            Equal(ctx, "$" + left + "." + field, "$" + right + "." + field);
    }

    private static void InvalidReply(string name, Action<JsonObject> corrupt) => Check("回执拒绝" + name, () =>
    {
        var original = Sample("before");
        var reply = Sample("before");
        corrupt(reply);
        Reject(() => Read(new TestPlanContext(), "bad", reply, original), "SemanticVerificationFailed");
    });

    private static JsonObject Sample(string name) => JsonValue.Parse(GetObject(samples, name).ToJsonString()).AsObject();

    private static JsonArray Rows(JsonObject sample) => sample.TryGet("bills", out var array) ? array.AsArray() :
        throw new InvalidDataException("缺少账单。");

    private static void Queue(JsonObject args, JsonObject reply) => PlanNativeTool.Replay("rimautotest/read_bills",
        Obj(("mapId", GetString(args, "mapId")), ("giverId", GetString(args, "giverId")), ("limit", GetInt(args, "limit"))), reply);

    private static void Read(TestPlanContext ctx, string name, JsonObject reply = null, JsonObject request = null)
    {
        reply ??= Sample(name);
        request ??= reply;
        Queue(request, reply);
        Run(ctx, Step("ReadBills", ("mapId", GetString(request, "mapId")), ("giverId", GetString(request, "giverId")),
            ("limit", GetInt(request, "limit").Value.ToString()), ("result", name)));
    }

    private static void Domain(TestPlanContext ctx, string before, string after) =>
        Run(ctx, Step("AssertSnapshotDomain", ("before", "$" + before), ("after", "$" + after)));

    private static void Select(TestPlanContext ctx, string sample, int index, string result) =>
        Run(ctx, Step("SelectBill", ("actual", "$" + sample), ("index", index.ToString()), ("result", result)));

    private static void SelectMustFail(TestPlanContext ctx, string sample, int index) =>
        Reject(() => Select(ctx, sample, index, "missing"), "TestPlanStepError");

    private static void Equal(TestPlanContext ctx, string actual, string expected) =>
        Run(ctx, Step("AssertEquals", ("actual", actual), ("expected", expected)));

    private static TestStepModel Step(string name, params (string key, string value)[] fields)
    {
        var step = new TestStepModel { ElementName = name };
        foreach (var field in fields) step.Attributes.Add(field.key, field.value);
        return step;
    }

    private static void Run(TestPlanContext ctx, TestStepModel step)
    {
        var result = StepExecutors.ExecuteAsync(null, ctx, step, CancellationToken.None).GetAwaiter().GetResult();
        if (step.Attributes.TryGetValue("result", out string name)) ctx.SetResult(name, result, step.ElementName);
        if (step.ElementName == "ReadBills" &&
            TestPlanResultSummary.Build(result, "ReadBills").ToJsonString() != ((JsonObject)result).ToJsonString())
            throw new InvalidDataException("步骤摘要遗漏账单原始回执。");
    }

    private static void Reject(Action action, string kind)
    {
        try { action(); }
        catch (SemanticException ex) when (ex.Kind.ToString() == kind) { return; }
        catch (TestPlanException ex) when (ex.ErrorKindName == kind) { return; }
        throw new InvalidDataException("应当拒绝：" + kind);
    }

    private static void Check(string name, Action action)
    {
        try { action(); }
        catch (Exception ex) { throw new InvalidDataException(name, ex); }
        if (PlanNativeTool.Pending != 0) throw new InvalidDataException("原生回执尚未消耗：" + name);
        Checks.Add(Obj(("case", name), ("passed", true)));
    }

    internal static JsonObject Obj(params (string key, object value)[] fields)
    {
        var obj = new JsonObject();
        foreach (var field in fields) obj.Add(field.key, JsonValue.FromObject(field.value));
        return obj;
    }

    internal static void Set(JsonObject obj, string key, object value)
    {
        obj.Remove(key);
        obj.Add(key, JsonValue.FromObject(value));
    }
}
