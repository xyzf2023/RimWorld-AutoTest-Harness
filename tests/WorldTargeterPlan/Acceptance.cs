using System;
using System.IO;
using System.Linq;
using System.Threading;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using RimWorldAutoTestHarness.Controller.TestPlans;
using RimWorldAutoTestHarness.Controller.TestPlans.Steps;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace WorldTargeterPlan;

internal static class Acceptance
{
    private const int Tile = 73;
    private const string Entity = "WorldObject_42";
    private static readonly JsonArray Checks = new();
    private static string directory;

    private static void Main(string[] args)
    {
        if (args.Length != 2 || File.Exists(args[1]))
            throw new ArgumentException("Expected examples directory and a new report file.");
        directory = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1])), "plans-" + Guid.NewGuid().ToString("N"))).FullName;
        foreach (string name in new[] { "world-target-tile", "world-target-object", "world-target-reject-cancel" })
            Check("example-" + name, () => TestPlanValidator.Validate(
                TestPlanParser.Parse(Path.Combine(args[0], name + ".xml"))));

        TestClick("tile-upper-layer", layer: 1);
        TestClick("same-tile-lower-layer", layer: 0);
        TestClick("object-with-no-loaded-map", entity: Entity);
        TestClick("absent-validator", change: f => Set(f.Receipt, "validatorPresent", false));
        TestClick("validator-rejects", validation: false, action: null);
        TestClick("action-returns-false", action: false);
        TestClick("world-followed-by-map", nextOwner: "map");
        TestClick("world-followed-by-new-world-session", nextOwner: "world");
        TestClick("same-index-wrong-layer", change: f => Set(f.Receipt, "actualLayerId", 0), fail: true);
        TestClick("wrong-tile", change: f => Set(f.Receipt, "actualTileId", Tile + 1), fail: true);
        TestClick("same-tile-wrong-object", entity: Entity,
            change: f => Set(f.Receipt, "actualWorldObjectId", "WorldObject_43"), fail: true);
        TestClick("empty-tile-hit-object", change: f => Set(f.Receipt, "actualWorldObjectId", Entity), fail: true);
        TestClick("tile-missing-explicit-object-read", change: f => f.Receipt.Remove("actualWorldObjectId"), fail: true);
        TestClick("action-return-missing", change: f => f.Receipt.Remove("actionResult"), fail: true);
        TestClick("rejected-but-action-ran", validation: false, action: null,
            change: f => Set(f.Receipt, "actionResult", false), fail: true);
        TestClick("no-validator-fabricated-veto", validation: false, action: null,
            change: f => Set(f.Receipt, "validatorPresent", false), fail: true);
        TestClick("input-consumed-only", change: f => f.Receipt = Obj(("success",true),("consumed",true)), fail: true);
        TestClick("hit-unobserved", change: f => Set(f.Receipt, "hit", false), fail: true);
        TestClick("input-unconsumed", change: f => Set(f.Receipt, "consumed", false), fail: true);
        TestClick("before-components-unreadable", change: f => Set(f.Before, "targeterStateReadable", false), fail: true, actions: 0);
        TestClick("dispatch-components-unreadable", change: f => f.Receipt.Remove("targeterStateReadable"), fail: true);
        TestClick("stale-session-before", change: f => Set(f.Before, "sessionId", "old"), fail: true, actions: 0);
        TestClick("wrong-before-owner", change: f => f.Before = State("map", Fixture.Session), fail: true, actions: 0);
        TestClick("no-active-targeter", change: f => f.Before = State("none", null), fail: true, actions: 0);
        TestClick("two-input-owners", change: f => Set(f.Before, "mapTargeting", true), fail: true, actions: 0);
        TestClick("stale-session-receipt", change: f => Set(f.Receipt, "sessionId", "old"), fail: true);
        TestClick("stale-game-receipt", change: f => Set(f.Receipt, "gameId", "old"), fail: true);
        TestClick("readback-failed", change: f => Set(f.After, "success", false), fail: true);
        TestClick("component-unreadable", change: f => Set(f.After, "targeterStateReadable", false), fail: true);
        TestClick("reloaded-during-input", change: f => Set(f.After, "gameId", "new-game"), fail: true);
        TestClick("world-followup-mismatched", nextOwner: "world",
            change: f => Set(f.After, "sessionId", "another-session"), fail: true);
        TestClick("world-followup-same-session", nextOwner: "world",
            change: f => { Set(f.After, "sessionId", Fixture.Session); Set(f.Receipt, "afterSessionId", Fixture.Session); }, fail: true);
        TestClick("map-followup-wrong-map", nextOwner: "map", change: f => Set(f.After, "mapId", "Map_2"), fail: true);
        TestClick("validator-rejected-but-session-ended", validation: false, action: null,
            change: f => f.After = State("none", null), fail: true);
        TestClick("missing-observed-stop", change: f => Set(f.Receipt, "stopObserved", false), fail: true);
        TestClick("stale-entity-cannot-count-as-veto", entity: Entity, action: false,
            change: f => f.Receipt = Obj(("success", false), ("error", "WorldTargetObjectStale")), fail: true);
        TestClick("occluded-hit-cannot-count-as-veto", action: false,
            change: f => f.Receipt = Obj(("success", false), ("error", "WorldTargetOccluded")), fail: true);
        TestLoadedMap("legacy-loaded-map-selection");
        TestLoadedMap("legacy-stale-session", f => Set(GetObject(f.Receipt, "worldSelection"), "sessionId", "previous-world-stage"));
        TestLoadedMap("legacy-neighbour-parent", f => Set(GetObject(f.Receipt, "worldSelection"), "actualWorldObjectId", "WorldObject_43"));
        TestLoadedMap("legacy-wrong-loaded-map", f => Set(f.Receipt, "mapId", "Map_2"));
        TestLoadedMap("legacy-success-without-hit", f => f.Receipt.Remove("worldSelection"));

        TestCancel("world-cancel");
        TestCancel("cancel-stale", f => Set(f.Before, "sessionId", "replaced"), actions: 0);
        TestCancel("cancel-wrong-owner", f => f.Before = State("map", Fixture.Session), actions: 0);
        TestCancel("cancel-unobserved-stop", f => f.Receipt.Remove("stopObserved"));
        TestCancel("cancel-stale-receipt", f => Set(f.Receipt, "sessionId", "old"));
        TestCancel("cancel-without-transition", f => Set(f.Receipt, "changed", false));
        TestCancel("cancel-continued", f => f.After = State("world", Fixture.Session));
        TestCancel("cancel-unreadable", f => Set(f.After, "success", false));
        TestCancel("cancel-unreadable-ended-state", f => Set(f.After, "targeterStateReadable", false));

        TestPredicate("world-session", "owner='world'", "world", true);
        TestPredicate("world-session-unreadable", "owner='world'", "world", false, s => Set(s, "targeterStateReadable", false));
        TestPredicate("world-session-id-missing", "owner='world'", "world", false, s => s.Remove("sessionId"));
        foreach (var (key, attr) in new[] { ("none", "owner='none'"), ("idle", "anyTargeting='false'") })
        {
            TestPredicate(key, attr, "none", true);
            TestPredicate(key + "-unreadable", attr, "none", false, s => Set(s, "targeterStateReadable", false));
            TestPredicate(key + "-missing-readability", attr, "none", false, s => s.Remove("targeterStateReadable"));
            TestPredicate(key + "-conflicting-world", attr, "none", false, s => Set(s, "worldTargeting", true));
        }
        TestPredicate("world-false-unreadable", "worldTargeting='false'", "none", false, s => s.Remove("targeterStateReadable"));

        foreach (var (name, attributes) in new[] {
            ("no-selector",""), ("partial-tile","tileId='1'"), ("layer-only","layerId='1'"),
            ("negative-tile","tileId='-1' layerId='0'"), ("negative-layer","tileId='1' layerId='-1'"),
            ("mixed-selector","worldObjectId='WorldObject_42' tileId='1' layerId='1'"),
            ("blank-object","worldObjectId=' '"), ("bad-timeout","worldObjectId='WorldObject_42' timeoutMs='100000'"),
            ("mapId-in-world","worldObjectId='WorldObject_42' mapId='Map_1'") })
            Check("invalid-xml-" + name, () => Parse(name, "<ClickWorldTarget " + attributes + "/>"), "xml");
        Check("invalid-world-cancel-map-binding", () => Parse("invalid-world-cancel-map-binding",
            "<CancelCurrentTargeter expectedOwner='world' mapId='Map_1'/>"), "xml");

        File.WriteAllText(args[1], Obj(("gameStarted", false),
            ("source", "Controller XML / executor / semantics with in-process synthetic targeter replies"),
            ("passed", Checks.Count), ("checks", Checks)).ToJsonString());
        Console.WriteLine($"{Checks.Count} E09 Controller checks passed. {args[1]}");
    }

    private static void TestClick(string name, int layer = 1, string entity = null, bool validation = true,
        bool? action = true, string nextOwner = null, Action<Fixture> change = null, bool fail = false, int actions = 1)
    {
        bool accepted = action == true;
        nextOwner ??= accepted ? "none" : "world";
        string nextSession = nextOwner == "none" ? null : accepted ? "stage-2" : Fixture.Session;
        var f = new Fixture { Before = State("world", Fixture.Session), After = State(nextOwner, nextSession),
            Tile = entity == null ? Tile : null, Layer = entity == null ? layer : null, ObjectId = entity };
        f.Receipt = ClickReceipt(layer, entity, validation, action, nextOwner, nextSession);
        change?.Invoke(f);
        string selector = entity == null ? $"tileId='{Tile}' layerId='{layer}'" : $"worldObjectId='{entity}'";
        Check(name, () =>
        {
            var step = Parse(name, $"<ClickWorldTarget {selector} sessionId='$current.sessionId' timeoutMs='500' expectedAccepted='{(accepted ? "true" : "false")}'/>");
            JsonObject result = Run(step, f);
            if (GetBool(result, "success") != true || GetBool(result, "accepted") != accepted ||
                GetString(result, "afterOwner") != nextOwner || GetString(result, "afterSessionId") != nextSession ||
                GetInt(result, "tileId") != Tile || GetInt(result, "layerId") != layer ||
                GetString(result, "worldObjectId") != entity || GetBool(result, "actionEffectVerified") != false)
                throw new InvalidDataException("Unexpected selection summary " + result.ToJsonString());
        }, fail ? "semantic" : null);
        RequireCounts(f, actions, fail);
    }

    private static JsonObject ClickReceipt(int layer, string entity, bool validation, bool? action, string nextOwner, string nextSession)
    {
        return Obj(("success", true), ("targeterStateReadable", true), ("command", "click_world_target"), ("owner", "world"), ("gameId", Fixture.Game),
            ("sessionId", Fixture.Session), ("requestedTileId", Tile), ("requestedLayerId", layer), ("requestedWorldObjectId", entity),
            ("actualTileId", Tile), ("actualLayerId", layer), ("actualWorldObjectId", entity), ("hit", true),
            ("consumed", true), ("validatorPresent", true), ("validation", validation), ("actionResult", action),
            ("stopObserved", action == true), ("accepted", action == true), ("beforeWorldTargeting", true), ("beforeMapTargeting", false),
            ("afterWorldTargeting", nextOwner == "world"), ("afterMapTargeting", nextOwner == "map"), ("afterOwner", nextOwner),
            ("afterSessionId", nextSession), ("afterMapId", nextOwner == "map" ? "Map_1" : null), ("actionEffectVerified", false));
    }

    private static void TestLoadedMap(string name, Action<Fixture> change = null)
    {
        var f = new Fixture { LoadedMap = true, ObjectId = Entity, Before = State("world", Fixture.Session),
            After = State("none", null), Receipt = Obj(("command", "choose_loaded_world_map"), ("worldObjectId", Entity),
                ("mapId", "Map_1"), ("tile", "73"), ("worldTargetingBefore", true), ("worldTargetingAfter", false),
                ("mapTargetingAfter", false), ("verified", true), ("success", true),
                ("worldSelection", ClickReceipt(1, Entity, true, true, "none", null))) };
        var maps = new JsonArray();
        maps.Add(Obj(("mapId", "Map_1"), ("worldObjectId", Entity), ("tile", "73"), ("tileId", Tile), ("layerId", 1)));
        Set(f.Before, "loadedMaps", maps);
        change?.Invoke(f);
        Check(name, () =>
        {
            var step = Parse(name, "<ChooseLoadedWorldMap mapId='Map_1' timeoutMs='500'/>");
            var result = Run(step, f);
            if (GetBool(result, "success") != true || GetString(result, "command") != "choose_loaded_world_map" ||
                GetString(result, "mapId") != "Map_1" || GetString(result, "worldObjectId") != Entity ||
                GetBool(result, "beforeWorldTargeting") != true || GetBool(result, "afterWorldTargeting") != false)
                throw new InvalidDataException("Legacy loaded-map result changed. " + result.ToJsonString());
        }, change == null ? null : "semantic");
        RequireCounts(f, 1, change != null);
    }

    private static void TestCancel(string name, Action<Fixture> change = null, int actions = 1)
    {
        var f = new Fixture { Cancel = true, Before = State("world", Fixture.Session), After = State("none", null),
            Receipt = Obj(("success", true), ("targeterStateReadable", true), ("command", "cancel_current_targeter"), ("owner", "world"), ("afterOwner", "none"),
                ("gameId", Fixture.Game), ("sessionId", Fixture.Session), ("afterSessionId", null), ("mapId", null),
                ("beforeWorldTargeting", true), ("beforeMapTargeting", false), ("afterWorldTargeting", false),
                ("afterMapTargeting", false), ("changed", true), ("stopObserved", true)) };
        change?.Invoke(f);
        Check(name, () =>
        {
            var step = Parse(name, "<CancelCurrentTargeter expectedOwner='world' sessionId='$current.sessionId'/>");
            var result = Run(step, f);
            if (GetBool(result, "changed") != true || GetString(result, "afterOwner") != "none")
                throw new InvalidDataException("Missing cancellation transition.");
        }, change == null ? null : "semantic");
        RequireCounts(f, actions, change != null);
    }

    private static void RequireCounts(Fixture f, int actions, bool failed)
    {
        if (f.Actions != actions || f.Reads < 1 || (!failed && f.Reads != 2))
            throw new InvalidDataException($"Dispatch count {f.Actions}, state reads {f.Reads}.");
    }

    private static void TestPredicate(string name, string attribute, string owner, bool expected, Action<JsonObject> change = null)
    {
        Check("predicate-" + name, () =>
        {
            var f = new Fixture { Before = State(owner, owner == "world" ? Fixture.Session : null) };
            change?.Invoke(f.Before);
            var wait = Parse("predicate-" + name,
                $"<WaitUntil timeoutSeconds='1' pollMilliseconds='100'><TargeterState {attribute}/></WaitUntil>");
            var actual = TestPlanStepRegistry.Default.EvaluatePredicateAsync(f, new TestPlanContext(),
                wait.Children.Single(), CancellationToken.None).GetAwaiter().GetResult();
            if (actual.Satisfied != expected || f.Reads != 1 || f.Actions != 0)
                throw new InvalidDataException($"Expected {expected} from a single read: {actual.Summary}");
        });
    }

    private static JsonObject Run(TestStepModel step, Fixture f)
    {
        var context = new TestPlanContext();
        context.SetResult("current", State("world", Fixture.Session), "SnapshotTargeterState");
        return (JsonObject)StepExecutors.ExecuteAsync(f, context, step, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static TestStepModel Parse(string name, string element)
    {
        string path = Path.Combine(directory, name + ".xml");
        File.WriteAllText(path, $"<TestPlan version='1'><TestCase id='{name}'><Act>{element}</Act></TestCase></TestPlan>");
        var plan = TestPlanParser.Parse(path);
        TestPlanValidator.Validate(plan);
        return plan.Cases.Single().Act.Single();
    }

    private static JsonObject State(string owner, string session) => Obj(("success", true), ("targeterStateReadable", true), ("gameId", Fixture.Game),
        ("owner", owner), ("sessionId", session), ("mapId", owner == "map" ? "Map_1" : null), ("mapTargeting", owner == "map"),
        ("worldTargeting", owner == "world"), ("anyTargeting", owner != "none"), ("loadedMaps", new JsonArray()));

    private static JsonObject Obj(params (string key, object value)[] values)
    {
        var result = new JsonObject();
        foreach (var pair in values) result.Add(pair.key, JsonValue.FromObject(pair.value));
        return result;
    }

    private static void Set(JsonObject obj, string field, object value)
    {
        obj.Remove(field);
        obj.Add(field, JsonValue.FromObject(value));
    }

    private static void Check(string name, Action test, string expected = null)
    {
        string observed = null;
        try { test(); }
        catch (SemanticException e) when (expected == "semantic") { observed = e.Kind.ToString(); }
        catch (TestPlanException e) when (expected == "xml" && e.Kind == TestPlanErrorKind.ValidationError)
        { observed = e.ErrorKindName; }
        catch (Exception e) { throw new InvalidDataException("Failed case " + name, e); }
        if (expected != null && observed == null) throw new InvalidDataException("False pass: " + name);
        Checks.Add(Obj(("name", name), ("outcome", observed ?? "success")));
    }
}
