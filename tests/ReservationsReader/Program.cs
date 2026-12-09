using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using RimWorld;
using Verse;
using Verse.AI;

internal static class Program
{
    internal static readonly List<string> Checks = new();
    internal static readonly Dictionary<string, JsonElement> Samples = new();

    private static int Main(string[] args)
    {
        if (args.Length != 4) throw new ArgumentException("Expected game reference directory, Harmony DLL, candidate DLL and report path.");
        string gameDir = Path.GetFullPath(args[0]), harmony = Path.GetFullPath(args[1]), candidate = Path.GetFullPath(args[2]);
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            string path = name.Name == "0Harmony" ? harmony : Path.Combine(gameDir, name.Name + ".dll");
            return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
        };
        string error = null;
        try { RunFixture(AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate)); }
        catch (Exception ex) { error = ex.ToString(); Console.Error.WriteLine(error); }
        string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        var report = new { scope = "In-memory maps and pawns, original manager methods, candidate native catalog; no game loop or IPC",
            version = File.ReadAllText(Path.Combine(gameDir, "Version.txt")).Trim(), gameStarted = false,
            gameSha256 = Hash(Path.Combine(gameDir, "Assembly-CSharp.dll")), candidateSha256 = Hash(candidate),
            checks = Checks, samples = Samples, error };
        File.WriteAllText(args[3], JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"{Checks.Count} checks passed");
        return error == null ? 0 : 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunFixture(Assembly candidate) => ReservationFixture.Run(candidate);
}

internal static class ReservationFixture
{
    private const string ToolName = "rimautotest/read_reservations";

    private static void Check(string name, bool pass)
    {
        if (!pass) throw new InvalidOperationException("Failed: " + name);
        Program.Checks.Add(name);
    }

    private static T Blank<T>() where T : class
    {
        // 仅构造读口依赖的内存关系，避免触发游戏、渲染与存档的完整初始化。
        var value = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(value);
        return value;
    }

    private static void Field<T>(T instance, string name, object value)
    {
        var field = typeof(T).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingFieldException(typeof(T).FullName, name);
        field.SetValue(instance, value);
    }

    private static Map MakeMap(int id)
    {
        var map = Blank<Map>();
        map.uniqueID = id;
        map.info = new MapInfo { Size = new IntVec3(30, 1, 30) };
        map.events = Blank<MapEvents>();
        map.reservationManager = new ReservationManager(map);
        map.physicalInteractionReservationManager = new PhysicalInteractionReservationManager();
        map.listerThings = new ListerThings(ListerThingsUse.Global);
        return map;
    }

    private static T Spawn<T>(Map map, int id, string defName) where T : Thing
    {
        var thing = Blank<T>();
        thing.thingIDNumber = id;
        thing.def = Blank<ThingDef>();
        thing.def.defName = defName;
        thing.stackCount = 10;
        Field<Thing>(thing, "positionInt", new IntVec3(7, 0, 9));
        Field<Thing>(thing, "mapIndexOrState", (sbyte)Current.Game.Maps.IndexOf(map));
        map.listerThings.AllThings.Add(thing);
        return thing;
    }

    private static Job MakeJob(int id)
    {
        var job = Blank<Job>();
        job.loadID = id;
        job.def = Blank<JobDef>();
        job.def.defName = "HaulToCell";
        return job;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Run(Assembly candidate)
    {
        var catalog = candidate.GetType("RimWorldAutoTestHarness.Tools.NativeToolCatalog", throwOnError: true);
        var names = (string[])catalog.GetProperty("Names").GetValue(null);
        Check("production native name", names.Count(name => name == ToolName) == 1);
        var invoke = catalog.GetMethod("InvokeAsync", new[] { typeof(string), typeof(JsonElement) })
            ?? throw new MissingMethodException(catalog.FullName, "InvokeAsync");
        JsonElement Read(object args)
        {
            var task = (Task<object>)invoke.Invoke(null, new object[] { ToolName, JsonSerializer.SerializeToElement(args) });
            return JsonSerializer.SerializeToElement(task.GetAwaiter().GetResult());
        }
        void Reject(string name, object args)
        {
            try { Read(args); }
            catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException or InvalidOperationException or KeyNotFoundException)
            {
                Program.Checks.Add(name);
                return;
            }
            throw new InvalidOperationException("Unexpected success: " + name);
        }

        Current.Game = Blank<Game>();
        Field(Current.Game, "maps", new List<Map>());
        Current.Game.tickManager = Blank<TickManager>();
        Current.ProgramState = ProgramState.Playing;
        var map = MakeMap(17);
        var other = MakeMap(21);
        Current.Game.Maps.Add(map);
        Current.Game.Maps.Add(other);
        string mapId = map.GetUniqueLoadID(), otherMapId = other.GetUniqueLoadID();
        var stack = Spawn<Thing>(map, 901, "Steel");
        var neighbor = Spawn<Thing>(map, 902, "Steel");
        var first = Spawn<Pawn>(map, 31, "Human");
        var second = Spawn<Pawn>(map, 32, "Human");
        var remote = Spawn<Pawn>(other, 33, "Human");
        var faction = Blank<Faction>();
        Field<Thing>(first, "factionInt", faction);
        Field<Thing>(second, "factionInt", faction);
        string thingId = stack.GetUniqueLoadID();
        var normal = new { mapId, thingId, layer = "@default" };
        var all = new { mapId, thingId };
        var cell = new IntVec3(7, 0, 9);
        var cellQuery = new { mapId, x = cell.x, z = cell.z };
        var manager = map.reservationManager;
        var job1 = MakeJob(41);
        var job2 = MakeJob(42);
        var job3 = MakeJob(43);
        var layer = Blank<ReservationLayerDef>();
        layer.defName = "FixtureLayer";
        DefDatabase<ReservationLayerDef>.Add(layer);
        bool Reserve(Pawn pawn, Job job, LocalTargetInfo target, ReservationLayerDef scope = null, int max = 1, int count = -1)
            => manager.Reserve(pawn, job, target, max, count, scope, errorOnFailed: false);
        JsonElement Sample(string name, object args) => Program.Samples[name] = Read(args);
        JsonElement[] Rows(JsonElement result) => result.GetProperty("entries").EnumerateArray().ToArray();
        bool Exact(JsonElement result, int count) => result.GetProperty("complete").GetBoolean() &&
            result.GetProperty("totalCount").GetInt32() == count && !result.GetProperty("truncated").GetBoolean() &&
            Rows(result).Length == count;
        bool Matches(JsonElement row, Pawn pawn, Job job, string layerName, int max, int count) =>
            row.GetProperty("claimantId").GetString() == pawn.GetUniqueLoadID() &&
            row.GetProperty("jobId").GetInt32() == job.loadID && row.GetProperty("jobDef").GetString() == job.def.defName &&
            row.GetProperty("layer").GetString() == layerName && row.GetProperty("stackCount").GetInt32() == count &&
            row.GetProperty("maxPawns").GetInt32() == max;

        Check("CanReserve does not register a row", manager.CanReserve(first, stack) && Exact(Read(normal), 0));
        Check("first takes exclusive target and same-faction contender is refused",
            Reserve(first, job1, stack) && !manager.CanReserve(second, stack) && !Reserve(second, job2, stack));
        var occupied = Sample("firstOwner", normal);
        Check("first pawn and job alone own default layer", Exact(occupied, 1) && Matches(Rows(occupied)[0], first, job1, null, 1, -1));
        Check("neighbor at identical cell and def has no claim", Exact(Read(new { mapId, thingId = neighbor.GetUniqueLoadID() }), 0));
        Check("thing on cell does not claim cell", Exact(Read(cellQuery), 0));
        Check("named layer accepts another job for same pawn and target", Reserve(first, job3, stack, layer));
        var named = Read(new { mapId, thingId, layer = layer.defName });
        Check("layer selects its job", Exact(named, 1) && Matches(Rows(named)[0], first, job3, layer.defName, 1, -1));
        Check("omitted layer includes both jobs", Exact(Read(all), 2));
        var truncated = Sample("truncated", new { mapId, thingId, limit = 1 });
        Check("truncation retains partial evidence", !truncated.GetProperty("complete").GetBoolean() &&
            truncated.GetProperty("truncated").GetBoolean() && Rows(truncated).Length == 1);
        manager.Release(stack, first, job1);
        Check("Release removes exact pawn/job only", Exact(Sample("empty", normal), 0) && Exact(Read(all), 1) &&
            Matches(Rows(Read(all))[0], first, job3, layer.defName, 1, -1));
        Check("second takes released default layer", Reserve(second, job2, stack));
        var transfer = Sample("secondOwner", normal);
        Check("sample binds new owner and job", Exact(transfer, 1) && Matches(Rows(transfer)[0], second, job2, null, 1, -1));
        manager.Release(stack, second, job2);
        manager.Release(stack, first, job3);
        Check("partial reservations share one stack", Reserve(first, job1, stack, max: 2, count: 3) &&
            Reserve(second, job2, stack, max: 2, count: 4));
        var partial = Sample("partial", all);
        Check("both partial amounts and maximum are preserved", Exact(partial, 2) &&
            Rows(partial).Any(r => Matches(r, first, job1, null, 2, 3)) && Rows(partial).Any(r => Matches(r, second, job2, null, 2, 4)));
        Check("same coordinates on two maps can have different owners", Reserve(first, job1, cell) &&
            other.reservationManager.Reserve(remote, job3, cell));
        var local = Sample("cell", cellQuery);
        var distant = Read(new { mapId = otherMapId, x = cell.x, z = cell.z });
        Check("cell kind coordinates and map remain distinct", Exact(local, 1) && Exact(distant, 1) &&
            local.GetProperty("target").GetProperty("kind").GetString() == "cell" &&
            local.GetProperty("target").GetProperty("x").GetInt32() == cell.x &&
            local.GetProperty("target").GetProperty("z").GetInt32() == cell.z &&
            distant.GetProperty("target").GetProperty("mapId").GetString() == otherMapId &&
            Matches(Rows(local)[0], first, job1, null, 1, -1) && Matches(Rows(distant)[0], remote, job3, null, 1, -1));

        Reject("foreign-map target", new { mapId = otherMapId, thingId });
        Reject("missing map", new { mapId = "Map_404", thingId });
        Reject("missing thing", new { mapId, thingId = "Thing_Steel404" });
        Reject("invalid layer", new { mapId, thingId, layer = "MissingLayer" });
        Reject("out of bounds cell", new { mapId, x = 30, z = 9 });
        Reject("mixed thing and cell", new { mapId, thingId, x = 7, z = 9 });
        Reject("zero limit", new { mapId, thingId, limit = 0 });
        Reject("oversized limit", new { mapId, thingId, limit = 1025 });
        var list = manager.ReservationsReadOnly;
        var broken = new ReservationManager.Reservation(first, null, 1, -1, stack, null);
        list.Add(broken);
        Reject("missing job cannot pass as a readable owner even beyond limit", new { mapId, thingId, limit = 1 });
        list.Remove(broken);
        list.Add(null);
        Reject("unreadable registration cannot establish empty neighbor", new { mapId, thingId = neighbor.GetUniqueLoadID() });
        list.RemoveAt(list.Count - 1);
        map.reservationManager = null;
        Reject("missing manager cannot establish zero", cellQuery);
        Current.Game = null;
        Reject("missing active game", cellQuery);
    }
}
