using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

internal static class Program
{
    internal static readonly List<string> Checks = new();
    internal static readonly Dictionary<string, JsonElement> Samples = new();
    internal static void Check(string name, bool condition)
    {
        if (!condition) throw new InvalidOperationException("Failed: " + name);
        Checks.Add(name);
    }

    internal static void Reject(string name, Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            while (error is TargetInvocationException && error.InnerException != null) error = error.InnerException;
            if (error is ArgumentException or InvalidOperationException ||
                error.GetType().Name is "SemanticException" or "TestPlanException") { Checks.Add(name); return; }
            throw;
        }
        throw new InvalidOperationException("Expected rejection: " + name);
    }

    private static int Main(string[] args)
    {
        if (args.Length != 5) throw new ArgumentException("Expected game reference directory, Harmony, candidate Core, Controller, and report path.");
        string game = Path.GetFullPath(args[0]), harmony = Path.GetFullPath(args[1]), core = Path.GetFullPath(args[2]),
            controller = Path.GetFullPath(args[3]), report = Path.GetFullPath(args[4]);
        if (File.Exists(report)) throw new IOException("Report already exists: " + report);
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            string path = name.Name == "0Harmony" ? harmony : Path.Combine(game, name.Name + ".dll");
            return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
        };
        string error = null;
        try { Exercise(core, controller, Path.ChangeExtension(report, ".case.xml")); }
        catch (Exception ex) { error = ex.ToString(); Console.Error.WriteLine(error); }
        string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        var record = new { gameStarted = false, version = File.ReadAllText(Path.Combine(game, "Version.txt")).Trim(),
            gameSha256 = Hash(Path.Combine(game, "Assembly-CSharp.dll")), candidateSha256 = Hash(core),
            controllerSha256 = Hash(controller), harmonySha256 = Hash(harmony), checks = Checks, samples = Samples, error };
        File.WriteAllText(report, JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"{Checks.Count} checks passed.");
        return error == null ? 0 : 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Exercise(string core, string controller, string fixturePath) =>
        IncidentFixture.Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(core),
            AssemblyLoadContext.Default.LoadFromAssemblyPath(controller), fixturePath);
}

internal static partial class IncidentFixture
{
    private static readonly Dictionary<FiringIncident, bool> Responses = new();
    private static int fireCalls;
    // 夹具只控制故事讲述者的布尔返回值，真正的队列负责尝试、保留和移除。
    private static bool FixtureFire(FiringIncident __0, ref bool __result)
    {
        fireCalls++;
        if (!Responses.TryGetValue(__0, out __result))
            throw new KeyNotFoundException("Fixture TryFire failure");
        return false;
    }

    private static T Blank<T>() where T : class
    {
        var value = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(value);
        return value;
    }
    private static void Set<T>(T owner, string name, object value) =>
        (AccessTools.Field(typeof(T), name) ?? throw new MissingFieldException(typeof(T).Name, name)).SetValue(owner, value);
    private static void Clock(int tick) => Set(Current.Game.tickManager, "ticksGameInt", tick);

    private static Map Setup(int tick)
    {
        Current.Game = Blank<Game>();
        Set(Current.Game, "maps", new List<Map>());
        var world = Blank<World>();
        world.info = Blank<WorldInfo>();
        Set(Current.Game, "worldInt", world);
        Current.Game.tickManager = Blank<TickManager>();
        Clock(tick);
        Current.Game.storyteller = Blank<Storyteller>();
        Current.Game.storyteller.incidentQueue = new IncidentQueue();
        Current.ProgramState = ProgramState.Playing;
        var map = Blank<Map>();
        map.uniqueID = 17;
        Current.Game.Maps.Add(map);
        var other = Blank<Map>();
        other.uniqueID = 21;
        Current.Game.Maps.Add(other);
        return map;
    }

    private static QueuedIncident Add(IIncidentTarget target, string def, int tick, int retry, bool accepted)
    {
        var definition = Blank<IncidentDef>();
        definition.defName = def;
        var parms = Blank<IncidentParms>();
        parms.target = target;
        var firing = Blank<FiringIncident>();
        firing.def = definition;
        firing.parms = parms;
        var item = new QueuedIncident(firing, tick, retry);
        Responses.Add(firing, accepted);
        Find.Storyteller.incidentQueue.Add(item);
        return item;
    }

    internal static void Run(Assembly core, Assembly controller, string file)
    {
        const string native = "rimautotest/read_queued_incidents";
        const string rain = "Flashstorm";
        var catalog = core.GetType("RimWorldAutoTestHarness.Tools.NativeToolCatalog", true);
        Program.Check("registered native name", ((string[])catalog.GetProperty("Names").GetValue(null)).Count(n => n == native) == 1);
        var invoke = catalog.GetMethod("InvokeAsync", [typeof(string), typeof(JsonElement)]);
        JsonElement Read(string target = "Map_17", string incidentDef = rain, int limit = 128)
        {
            var args = JsonSerializer.SerializeToElement(new { target, incidentDef, limit });
            var task = (Task<object>)invoke.Invoke(null, [native, args]);
            return JsonSerializer.SerializeToElement(task.GetAwaiter().GetResult());
        }
        JsonElement Sample(string label, string target = "Map_17", string def = rain, int limit = 128) =>
            Program.Samples[label] = Read(target, def, limit);
        static int Total(JsonElement s) => s.GetProperty("totalCount").GetInt32();
        static JsonElement[] Rows(JsonElement s) => s.GetProperty("entries").EnumerateArray().ToArray();
        static bool Bool(JsonElement row, string key) => row.GetProperty(key).GetBoolean();
        static JsonElement[] Events(JsonElement s) => s.GetProperty("execution").GetProperty("events").EnumerateArray().ToArray();
        static JsonElement[] Outcomes(JsonElement s, string state) =>
            Events(s).Where(e => e.GetProperty("outcome").GetString() == state).ToArray();
        static long Id(JsonElement e) => e.GetProperty("instanceId").GetInt64();
        var harmony = new Harmony("harness.tests.n04.fixture");
        var patch = core.GetType("RimWorldAutoTestHarness.Tools.Observation.QueuedIncidentPatches", true);
        var map = Setup(99);
        var absent = Sample("withoutHook");
        Program.Check("uninstalled hook marked unavailable", !Bool(absent.GetProperty("execution"), "available"));
        harmony.Patch(AccessTools.Method(typeof(Storyteller), "TryFire"), prefix: new HarmonyMethod(AccessTools.Method(typeof(IncidentFixture), nameof(FixtureFire))));
        harmony.CreateClassProcessor(patch).Patch();
        var queue = Find.Storyteller.incidentQueue;
        var first = Add(map, rain, 100, 1000, true);
        var denied = Add(map, rain, 100, 1000, false);
        var dropped = Add(map, rain, 100, 0, false);
        var expires = Add(map, rain, 100, 1, false);
        Add(Current.Game.Maps[1], rain, 2500, 100, true);
        Add(Find.World, rain, 2500, 100, false);
        Add(map, "SolarFlare", 2500, 100, true);
        var before = Sample("scheduled");
        Program.Check("four scheduled, two indistinguishable persisted keys",
            Total(before) == 4 && Rows(before).All(r => !Bool(r, "due") && !Bool(r, "triedToFire")) &&
            Rows(before).Count(r => r.GetProperty("multiplicity").GetInt32() == 2) == 2);
        Program.Check("exact Def and world/map selection", Total(Read(incidentDef:null)) == 5 &&
            Total(Sample("world", "world")) == 1 && Total(Sample("otherMap", "Map_21")) == 1 && Total(Read(incidentDef:"Other")) == 0);
        var partial = Sample("truncated", limit:1);
        Program.Check("partial rows flag truncation and preserve whole-key multiplicity", Total(partial) == 4 &&
            Rows(partial).Length == 1 && Bool(partial, "truncated") && !Bool(partial, "complete") &&
            Rows(partial)[0].GetProperty("multiplicity").GetInt32() == Rows(before)[0].GetProperty("multiplicity").GetInt32());
        Program.Reject("unknown map", () => Read("Map_8888"));
        Program.Reject("noncanonical map", () => Read("17"));
        Program.Reject("zero limit", () => Read(limit:0));
        queue.IncidentQueueTick();
        Program.Check("early queue tick cannot attempt", fireCalls == 0);
        Clock(100);
        var due = Sample("dueBeforeTick");
        Program.Check("time alone proves due only", Events(due).Length == 0 && fireCalls == 0 && Total(due) == 4 &&
            Rows(due).All(r => Bool(r, "due") && !Bool(r, "triedToFire")));
        queue.IncidentQueueTick();
        var after = Sample("firstAttempts");
        Program.Check("original tick consumed true, retained failures with a retry, removed failure without retry",
            fireCalls == 4 && Total(after) == 2 && Rows(after).All(r => Bool(r, "triedToFire")) &&
            first.TriedToFire && denied.TriedToFire && dropped.TriedToFire && expires.TriedToFire);
        Program.Check("each attempt and first return has scoped evidence", Outcomes(after,"attempted").Length == 4 &&
            Outcomes(after,"successfullyConsumed").Length == 1 && Outcomes(after,"rejected").Length == 3 &&
            Outcomes(after,"retainedForRetry").Length == 2 && Outcomes(after,"rejectedRemoved").Length == 1);
        Program.Check("identical keys have distinct execution identities", Outcomes(after,"attempted").Select(Id).Distinct().Count() == 4);
        Program.Check("bystander map and world return no execution events", !Events(Read("Map_21")).Any() && !Events(Read("world")).Any());
        Clock(101);
        queue.IncidentQueueTick();
        var expired = Sample("expired");
        Program.Check("retry deadline removes one row without a successful consumption", Total(expired) <= 1 &&
            Outcomes(expired,"expiredRemoved").Length == 1 && Outcomes(expired,"successfullyConsumed").Length == 1);
        Responses[denied.FiringIncident] = true;
        int retryTick = 102;
        while (retryTick % QueuedIncident.RetryIntervalTicks != Rand.RangeSeeded(0, QueuedIncident.RetryIntervalTicks, 100)) retryTick++;
        Clock(retryTick);
        queue.IncidentQueueTick();
        var retried = Sample("retried");
        var successful = Outcomes(retried,"successfullyConsumed").Single(e => Bool(e,"wasRetry"));
        Program.Check("later retry success links to retained original instance", Total(retried) == 0 &&
            Outcomes(after,"retainedForRetry").Any(e => Id(e) == Id(successful)));
        var unobserved = Add(map, rain, 2500, 0, false);
        var priorClear = Sample("queuedBeforeClear");
        queue.Clear();
        var cleared = Sample("cleared");
        Sample("wrongTargetStart", "Map_21");
        Sample("wrongTargetEnd", "Map_21");
        Program.Check("clearing bypasses attempts and cannot certify success", Total(priorClear) == 1 && Total(cleared) == 0 &&
            Events(priorClear).Length == Events(cleared).Length && !unobserved.TriedToFire);

        // 存读原版队列项自身的三个字段；不加载整局，目标和 Def 由新夹具重新绑定。
        var retry = Add(map, rain, 80, 300, false);
        retry.Notify_TriedToFire();
        var saved = Sample("beforeFile");
        var fresh = new QueuedIncident(null, 90, 400);
        Set(retry, "firingInc", null);
        if (File.Exists(file)) throw new IOException("Fixture XML already exists: " + file);
        Scribe.saver.InitSaving(file, "queuedIncidentsFixture");
        void Write(string node, QueuedIncident item)
        {
            Scribe.EnterNode(node);
            item.ExposeData();
            Scribe.ExitNode();
        }
        Write("previouslyAttempted", retry);
        Write("neverAttempted", fresh);
        Scribe.saver.FinalizeSaving();
        var newMap = Setup(1000);
        Scribe.loader.InitLoading(file);
        QueuedIncident Load(string node)
        {
            if (!Scribe.EnterNode(node)) throw new InvalidDataException("Missing node " + node);
            var item = new QueuedIncident();
            if (node == "neverAttempted") item.Notify_TriedToFire();
            item.ExposeData();
            Scribe.ExitNode();
            return item;
        }
        var restored = Load("previouslyAttempted");
        var freshRestored = Load("neverAttempted");
        // 字段已由原版 LoadingVars 读回。夹具无全局游戏设置，不进入需要完整游戏对象的交叉引用与初始化阶段。
        Scribe.ForceStop();
        Program.Check("original Scribe file restores both tried=true and default false, scheduled ticks and retry duration",
            restored.TriedToFire && !freshRestored.TriedToFire && restored.FireTick == 80 && freshRestored.FireTick == 90 &&
            restored.RetryDurationTicks == 300 && freshRestored.RetryDurationTicks == 400);
        var parms = Blank<IncidentParms>();
        parms.target = newMap;
        var binding = Blank<FiringIncident>();
        binding.def = denied.FiringIncident.def;
        binding.parms = parms;
        Set(restored, "firingInc", binding);
        Find.Storyteller.incidentQueue.Add(restored);
        var loaded = Sample("restoredFromFixtureFile");
        Program.Check("file roundtrip retains persisted tried flag across distinct Game identities",
            Rows(loaded).Single().GetProperty("triedToFire").GetBoolean() && Rows(saved).Single().GetRawText() == Rows(loaded).Single().GetRawText() &&
            saved.GetProperty("gameId").GetString() != loaded.GetProperty("gameId").GetString() && !Events(loaded).Any());
        ControllerChecks.Run(controller, Id(successful));
        ExtraHookChecks(Read, Sample);
    }
}
