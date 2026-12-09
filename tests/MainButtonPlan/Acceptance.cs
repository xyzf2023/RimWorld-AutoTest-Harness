using System;
using System.IO;
using System.Linq;
using System.Threading;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using RimWorldAutoTestHarness.Controller.TestPlans;
using RimWorldAutoTestHarness.Controller.TestPlans.Steps;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace MainButtonPlan;

internal static class Acceptance
{
    private const string Game = "bc167714bc164ccbbda38354b562865a";
    private const string Operation = "e18ca4818b4442d4adc7207b7111847c";
    private const string Element = "ActivateMainButton";
    private static string example;
    private static string reportDirectory;
    private static readonly JsonArray checks = new();

    private static void Main(string[] args)
    {
        if (args.Length == 4 && args[0] == "--stage")
        {
            StagedReceipts.Verify(args[1], args[2], args[3]);
            return;
        }
        if (args.Length != 2 || !File.Exists(args[0]) || File.Exists(args[1]))
            throw new ArgumentException("Expected example XML and a new report file.");
        example = args[0];
        reportDirectory = Path.GetDirectoryName(Path.GetFullPath(args[1]));
        Check("world-example-roundtrip", () => RunExample(false));
        Check("runner-retains-native-rejection", () => RunExample(true));
        ActionCase("opened-tab", "Architect", "map", "tabOpened");
        ActionCase("closed-tab", "Architect", "map", "tabClosed");
        ActionCase("world-closed-tab", "World", "world", "worldTabClosed");
        ActionCase("no-tab-custom-worker-returned", "OfflineCounter", "map", "workerReturned");
        ActionCase("map-exit-preserves-inspect", "World", "world", "map", r =>
        {
            Set(GetObject(r, "before"), "openTabDefName", "Inspect");
            Set(r, "returnedOpenTabDefName", "Inspect");
            Set(GetObject(r, "after"), "openTabDefName", "Inspect");
        }, rejectChange: false);
        ActionCase("map-exit-closes-inspect", "World", "world", "map",
            r => Set(GetObject(r, "before"), "openTabDefName", "Inspect"), rejectChange: false);
        ActionCase("cannot-open-inspect-during-map-exit", "World", "world", "map",
            r => Set(GetObject(r, "after"), "openTabDefName", "Inspect"));
        ActionCase("inspect-cannot-count-as-world-tab-closure", "World", "world", "worldTabClosed",
            r => Set(GetObject(r, "before"), "openTabDefName", "Inspect"));
        ActionCase("worker-only-cannot-claim-ui-proof", "OfflineCounter", "map", "workerReturned",
            r => Set(r, "postconditionVerified", true));
        ActionCase("worker-return-inapplicable-for-tab-worker", "Architect", "map", "workerReturned",
            r => Set(r, "dispatchOnlyApplicable", false));
        WorldReject("returned-mode-request-mismatch", r => Set(r, "returnedViewRequest", "map"));
        WorldReject("before-visible-and-requested-modes-differ",
            r => Set(GetObject(r, "before"), "requestedView", "world"));
        WorldReject("after-visible-and-requested-modes-differ",
            r => Set(GetObject(r, "after"), "requestedView", "map"));
        ActionCase("opened-adjacent-tab", "Architect", "map", "tabOpened",
            r => Set(GetObject(r, "after"), "openTabDefName", "Research"));
        ActionCase("neighbor-opened-at-return-later-changed-to-target", "Architect", "map", "tabOpened",
            r => Set(r, "returnedOpenTabDefName", "Research"));
        ActionCase("closed-wrong-tab", "Architect", "map", "tabClosed",
            r => Set(GetObject(r, "before"), "openTabDefName", "Research"));
        ActionCase("map-opened-target-already-active", "Architect", "map", "tabOpened",
            r => Set(GetObject(r, "before"), "openTabDefName", "Architect"));
        ActionCase("world-map-exit-with-tab-open-before", "World", "world", "map",
            r => Set(GetObject(r, "before"), "openTabDefName", "Research"));
        ActionCase("world-reported-with-tab-open", "World", "map", "world",
            r => Set(GetObject(r, "after"), "openTabDefName", "Research"));
        ActionCase("closing-world-tab-from-no-tab", "World", "world", "worldTabClosed",
            r => Set(GetObject(r, "before"), "openTabDefName", null));

        foreach (var (name, key, value) in new (string, string, object)[] {
            ("same-label-wrong-def", "actualDefName", "WorldOther"),
            ("wrong-operation", "operationId", Guid.NewGuid().ToString("N")),
            ("wrong-selector-echo", "defName", "Other"), ("wrong-command", "command", "open_main_tab"),
            ("wrong-view-echo", "expectedView", "world"), ("wrong-outcome-echo", "outcome", "map"),
            ("hidden-button", "visible", false), ("disabled-button", "disabled", true),
            ("draw-unobserved", "drawMatched", false), ("no-native-entry", "activationCount", 0),
            ("duplicate-worker-entry", "activationCount", 2), ("native-interface-failed", "interfaceReturned", false),
            ("callback-entered-only", "workerReturned", false), ("missing-postcondition", "postconditionVerified", false),
            ("unjustified-business-effect", "actionEffectVerified", true), ("missing-worker-type", "workerType", ""),
            ("wrong-scalar-kind", "activationCount", "1"), ("contradictory-error", "error", Obj(("code","Rejected")))
        })
            WorldReject(name, r => Set(r, key, value));

        foreach (var (name, side, key, value) in new (string, string, string, object)[] {
            ("wrong-game-before", "before", "gameId", Guid.NewGuid().ToString("N")),
            ("reloaded-after", "after", "gameId", Guid.NewGuid().ToString("N")),
            ("wrong-context", "before", "view", "world"), ("world-view-did-not-open", "after", "view", "map"),
            ("same-frame-postcheck", "after", "frame", 120), ("time-regression", "after", "tick", 998)
        })
            WorldReject(name, r => Set(GetObject(r, side), key, value));
        WorldReject("unobserved-tab-field", r => GetObject(r, "after").Remove("openTabDefName"));
        WorldReject("missing-success", r => r.Remove("success"));
        WorldReject("only-input-dispatched", r => { r.Remove("after"); Set(r, "dispatched", true); });
        WorldReject("native-rejected", r => { Set(r, "success", false); Set(r, "error", Obj(("code", "Disabled"), ("message", "fixture"))); });

        foreach (var (key, value) in new[] {
            ("defName", (string)null), ("expectedView", (string)null), ("outcome", (string)null),
            ("expectedView", "planet"), ("outcome", "callback"), ("operationId", "bad"),
            ("operationId", Guid.Empty.ToString("N")), ("timeoutMs", "0"), ("timeoutMs", "60001"),
            ("label", "World"), ("workerType", "Fixture.Counter"), ("screenX", "207")
        })
            Check("invalid-xml-" + key + "-" + (value ?? "missing"), () =>
            {
                var plan = TestPlanParser.Parse(example);
                var attrs = plan.Cases.Single().Act[0].Attributes;
                if (value == null) attrs.Remove(key); else attrs[key] = value;
                try { TestPlanValidator.Validate(plan); }
                catch (TestPlanException e) when (e.Kind == TestPlanErrorKind.ValidationError) { return e.ErrorKindName; }
                throw new InvalidDataException("Invalid XML accepted.");
            });

        using var report = new StreamWriter(new FileStream(args[1], FileMode.CreateNew, FileAccess.Write));
        report.WriteLine(Obj(("source", "Controller XML parser / registry / semantic verification / result summary; synthetic native replies"),
            ("gameStarted", false), ("checks", checks), ("passed", checks.Count)).ToJsonString());
        Console.WriteLine($"{checks.Count} E10 Controller checks passed.");
    }

    private static string RunExample(bool reject)
    {
        var plan = TestPlanParser.Parse(example);
        TestPlanValidator.Validate(plan);
        var replay = new Replay();
        Action<JsonObject> rejection = receipt =>
        {
            Set(receipt, "success", false);
            Set(receipt, "error", Obj(("code", "DuplicateOperation"), ("message", "fixture")));
        };
        Queue(replay, "World", "map", "world", change: reject ? rejection : null);
        if (!reject) Queue(replay, "World", "world", "map");
        var output = Path.Combine(reportDirectory, "plan-" + Guid.NewGuid().ToString("N"));
        var result = TestPlanRunner.RunAsync(replay, plan, output, CancellationToken.None).GetAwaiter().GetResult();
        if (reject)
        {
            var action = result.Cases.Single().Act.Single();
            if (result.Error != 1 || action.Status != "ERROR" || replay.Operations.Count != 1 ||
                GetString(GetObject(action.ResultSummary, "error"), "code") != "DuplicateOperation")
                throw new InvalidDataException("Runner did not retain the rejected receipt. " + output);
            return action.ErrorKind;
        }
        if (result.ExitCode != 0 || result.Pass != 1 || result.Cases.Single().Assert.Any(s => s.Status != "PASS"))
            throw new InvalidDataException("World round trip assertions failed. " + output);
        if (replay.Pending != 0 || replay.Operations.Distinct(StringComparer.Ordinal).Count() != 2)
            throw new InvalidDataException("Two separately identified commands required.");
        return "roundTripAssertionsPassed";
    }

    private static void WorldReject(string name, Action<JsonObject> change) =>
        ActionCase(name, "World", "map", "world", change);

    private static void ActionCase(string name, string def, string view, string outcome, Action<JsonObject> change = null,
        bool rejectChange = true)
    {
        Check(name, () =>
        {
            var plan = TestPlanParser.Parse(example);
            var step = plan.Cases.Single().Act[0];
            step.Attributes["defName"] = def;
            step.Attributes["expectedView"] = view;
            step.Attributes["outcome"] = outcome;
            step.Attributes["operationId"] = Operation;
            step.Attributes["timeoutMs"] = "500";
            TestPlanValidator.Validate(plan);
            var replay = new Replay();
            Queue(replay, def, view, outcome, Operation, 500, change);
            try
            {
                var result = (JsonObject)Run(replay, new TestPlanContext(), step);
                var summary = TestPlanResultSummary.Build(result, Element);
                if (GetString(summary, "operationId") != Operation || GetString(summary, "actualDefName") != def ||
                    GetInt(summary, "activationCount") != 1 || GetObject(summary, "before") == null ||
                    GetObject(summary, "after") == null || GetBool(summary, "postconditionVerified") != (outcome != "workerReturned") ||
                    GetBool(summary, "actionEffectVerified") != false)
                    throw new InvalidDataException("Result summary lost action evidence.");
            }
            catch (SemanticException e) when (change != null && rejectChange && replay.Pending == 0 && replay.Operations.Count == 1)
            {
                return e.Kind.ToString();
            }
            if ((change != null && rejectChange) || replay.Pending != 0 || replay.Operations.Count != 1)
                throw new InvalidDataException("Expected a single dispatch and matching verdict.");
            return "accepted";
        });
    }

    private static object Run(Replay replay, TestPlanContext ctx, TestStepModel step) =>
        StepExecutors.ExecuteAsync(replay, ctx, step, CancellationToken.None).GetAwaiter().GetResult();

    private static void Queue(Replay replay, string def, string view, string outcome,
        string operation = null, int timeout = 3000, Action<JsonObject> change = null)
    {
        replay.Enqueue(new Replay.Call { Def = def, View = view, Outcome = outcome, Operation = operation, Timeout = timeout,
            Reply = id =>
            {
                string beforeTab = outcome == "tabClosed" ? def : outcome == "worldTabClosed" ? "Research" : null;
                string afterTab = outcome == "tabOpened" ? def : null;
                string afterView = outcome == "world" || outcome == "map" ? outcome : view;
                var receipt = Obj(("success",true), ("command","activate_main_button"), ("operationId", id),
                    ("defName",def), ("actualDefName",def), ("expectedView",view), ("outcome",outcome),
                    ("workerType", def == "World" ? "RimWorld.MainButtonWorker_ToggleWorld" :
                        def == "Architect" ? "RimWorld.MainButtonWorker_ToggleTab" : "Fixture.Counter"),
                    ("gameId",Game), ("drawMatched",true), ("visible",true), ("disabled",false),
                    ("activationCount",1), ("interfaceReturned",true), ("workerReturned",true),
                    ("dispatchOnlyApplicable",def == "OfflineCounter"), ("returnedViewRequest",afterView), ("returnedOpenTabDefName",afterTab),
                    ("postconditionVerified", outcome != "workerReturned"), ("actionEffectVerified", false),
                    ("before", State(view,beforeTab,120)), ("after",State(afterView,afterTab,121)),
                    ("error",null));
                change?.Invoke(receipt);
                return receipt;
            }
        });
    }

    private static JsonObject State(string view, string openTab, int frame) =>
        Obj(("view",view), ("requestedView",view), ("openTabDefName",openTab), ("frame",frame), ("gameId",Game), ("tick",999));

    private static void Check(string name, Func<string> run)
    {
        try { checks.Add(Obj(("name",name),("observed",run()))); }
        catch (Exception e) { throw new InvalidDataException("Failed E10 check " + name, e); }
    }

    private static JsonObject Obj(params (string Key, object Value)[] fields)
    {
        var result = new JsonObject();
        foreach (var field in fields) result.Add(field.Key, JsonValue.FromObject(field.Value));
        return result;
    }

    private static void Set(JsonObject target, string key, object value)
    {
        target.Remove(key);
        target.Add(key, JsonValue.FromObject(value));
    }
}
