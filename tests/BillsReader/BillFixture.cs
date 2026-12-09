using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RimWorld;
using Verse;
using Verse.AI;
using static Program;

internal static class BillFixture
{
    private static T Blank<T>() where T : class
    {
        // 跳过渲染、地图生成和游戏启动，仅构造读口需要的内存对象。
        var instance = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(instance);
        return instance;
    }

    private static void Set<T>(T instance, string name, object value)
    {
        var field = typeof(T).GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(T).FullName, name);
        field.SetValue(instance, value);
    }

    private static void NewGame(int tick)
    {
        Current.Game = Blank<Game>();
        Set(Current.Game, "maps", new List<Map>());
        Current.Game.tickManager = Blank<TickManager>();
        Set(Current.Game.tickManager, "ticksGameInt", tick);
        Current.ProgramState = ProgramState.Playing;
    }

    private static Map AddMap(int id)
    {
        var map = Blank<Map>();
        map.uniqueID = id;
        map.listerThings = new ListerThings(ListerThingsUse.Global);
        Current.Game.Maps.Add(map);
        return map;
    }

    private static T Spawn<T>(Map map, int id, string name) where T : Thing
    {
        var thing = Blank<T>();
        thing.def = Blank<ThingDef>();
        thing.def.defName = name;
        thing.def.category = ThingCategory.Building;
        thing.thingIDNumber = id;
        Set<Thing>(thing, "mapIndexOrState", (sbyte)Current.Game.Maps.IndexOf(map));
        map.listerThings.AllThings.Add(thing);
        return thing;
    }

    private static Building_WorkTable Bench(Map map)
    {
        var bench = Spawn<Building_WorkTable>(map, 201, "TableMachining");
        bench.billStack = new BillStack(bench);
        return bench;
    }

    private static BillRepeatModeDef Mode(string name)
    {
        var mode = Blank<BillRepeatModeDef>();
        mode.defName = name;
        return mode;
    }

    private static Bill_Production Add(BillStack stack, RecipeDef recipe, int id, int count, bool suspended = false)
    {
        var bill = Blank<Bill_Production>();
        Set<Bill>(bill, "loadID", id);
        bill.recipe = recipe;
        bill.suspended = suspended;
        bill.repeatCount = count;
        bill.repeatMode = BillRepeatModeDefOf.RepeatCount;
        stack.AddBill(bill);
        return bill;
    }

    private static void ExpectFailure(string label, Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
            if (ex is not (ArgumentException or InvalidOperationException or KeyNotFoundException)) throw;
            Rejections.Add(label, ex.GetType().Name + ": " + ex.Message);
            Checks.Add(label);
            return;
        }
        throw new InvalidOperationException("Unexpected success: " + label);
    }

    internal static void Run(Assembly core)
    {
        const string tool = "rimautotest/read_bills";
        var catalog = core.GetType("RimWorldAutoTestHarness.Tools.NativeToolCatalog", true);
        Check("native tool registered once", ((string[])catalog.GetProperty("Names").GetValue(null)).Count(n => n == tool) == 1);
        var invoke = catalog.GetMethod("InvokeAsync", [typeof(string), typeof(JsonElement)]);
        JsonElement Read(object args)
        {
            var task = (Task<object>)invoke.Invoke(null, [tool, JsonSerializer.SerializeToElement(args)]);
            return JsonSerializer.SerializeToElement(task.GetAwaiter().GetResult());
        }

        NewGame(100);
        var map = AddMap(17);
        var other = AddMap(18);
        var bench = Bench(map);
        string mapId = map.GetUniqueLoadID(), giverId = bench.GetUniqueLoadID();
        var query = new { mapId, giverId };
        JsonElement Sample(string name) => Samples[name] = Read(query);
        JsonElement Rows(JsonElement snapshot) => snapshot.GetProperty("bills");
        string Id(JsonElement row) => row.GetProperty("billId").GetString();
        bool IsRow(JsonElement row, int index, Bill_Production bill, int expectedCount) =>
            Id(row) == bill.GetUniqueLoadID() && row.GetProperty("index").GetInt32() == index &&
            row.GetProperty("recipe").GetString() == bill.recipe.defName && row.GetProperty("suspended").GetBoolean() == bill.suspended &&
            row.GetProperty("repeatMode").GetString() == "RepeatCount" && row.GetProperty("repeatCount").GetInt32() == expectedCount;

        var empty = Sample("empty");
        Check("read-only complete empty stack in requested scope",
            empty.GetProperty("readOnly").GetBoolean() && empty.GetProperty("mapId").GetString() == mapId &&
            empty.GetProperty("giverId").GetString() == giverId && empty.GetProperty("complete").GetBoolean() &&
            !empty.GetProperty("truncated").GetBoolean() && empty.GetProperty("totalCount").GetInt32() == 0 &&
            Rows(empty).GetArrayLength() == 0 && empty.GetProperty("limit").GetInt32() == 128);
        BillRepeatModeDefOf.RepeatCount = Mode("RepeatCount");
        var recipe = Blank<RecipeDef>();
        recipe.defName = "Fixture_Recipe";
        recipe.workerClass = typeof(RecipeWorker);
        var stack = bench.billStack;
        var a = Add(stack, recipe, 301, 3, suspended: true);
        var b = Add(stack, recipe, 302, 5);
        var before = Rows(Sample("before"));
        Check("same recipe with independent IDs, counts and suspension", before.GetArrayLength() == 2 &&
            IsRow(before[0], 0, a, 3) && IsRow(before[1], 1, b, 5) && Id(before[0]) != Id(before[1]));
        stack.Reorder(b, -1);
        Set(Current.Game.tickManager, "ticksGameInt", 101);
        var reordered = Rows(Sample("reordered"));
        Check("original Reorder moves both IDs without changing counts", IsRow(reordered[0], 0, b, 5) && IsRow(reordered[1], 1, a, 3));

        // 直接调用作业引用的原版账单通知；离线夹具不模拟整个制作作业。
        var job = Blank<Job>();
        job.loadID = 500;
        job.def = Blank<JobDef>();
        job.def.defName = "DoBill";
        job.targetA = bench;
        job.targetB = LocalTargetInfo.Invalid;
        job.targetC = LocalTargetInfo.Invalid;
        var capture = core.GetType("RimWorldAutoTestHarness.Tools.Observation.PawnJobInstance", true)
            .GetMethod("Capture", BindingFlags.NonPublic | BindingFlags.Static);
        JsonElement CaptureJob() => JsonSerializer.SerializeToElement(capture.Invoke(null, [job, mapId]));
        Check("N01 job without a bill reference has no bill ID", CaptureJob().GetProperty("billId").ValueKind == JsonValueKind.Null);
        job.bill = b;
        var selectedJob = Samples["selectedJob"] = CaptureJob();
        Check("N01 job instance names the selected N13 bill", selectedJob.GetProperty("billId").GetString() == Id(reordered[0]) &&
            selectedJob.GetProperty("targetA").GetProperty("thingId").GetString() == giverId);
        job.bill.Notify_IterationCompleted(null, new List<Thing>());
        Set(Current.Game.tickManager, "ticksGameInt", 102);
        var completed = Rows(Sample("completed"));
        Check("only the instance selected by Job.bill decremented", IsRow(completed[0], 0, b, 4) && IsRow(completed[1], 1, a, 3));
        stack.Delete(a);
        var c = Add(stack, recipe, 303, 3, suspended: true);
        Set(Current.Game.tickManager, "ticksGameInt", 104);
        var replaced = Rows(Sample("replaced"));
        Check("original Delete and same-recipe replacement create a different identity", a.deleted &&
            IsRow(replaced[0], 0, b, 4) && IsRow(replaced[1], 1, c, 3) && Id(replaced[1]) != Id(completed[1]));
        var truncated = Samples["truncated"] = Read(new { mapId, giverId, limit = 1 });
        Check("limited prefix retains order and original cardinality", truncated.GetProperty("truncated").GetBoolean() &&
            !truncated.GetProperty("complete").GetBoolean() && truncated.GetProperty("totalCount").GetInt32() == 2 &&
            Rows(truncated).GetArrayLength() == 1 && IsRow(Rows(truncated)[0], 0, b, 4));
        var duplicate = Add(stack, recipe, 302, 51);
        ExpectFailure("duplicate load ID hidden past limit", () => Read(new { mapId, giverId, limit = 1 }));
        stack.Delete(duplicate);
        var forever = Add(stack, recipe, 304, 82);
        forever.repeatMode = Mode("Forever");
        var target = Add(stack, recipe, 305, 33);
        target.repeatMode = Mode("TargetCount");
        var medical = Blank<Bill_Medical>();
        Set<Bill>(medical, "loadID", 306);
        medical.recipe = recipe;
        stack.AddBill(medical);
        var modes = Rows(Sample("modes"));
        Check("forever and target modes hide irrelevant backing counters", modes[2].GetProperty("repeatMode").GetString() == "Forever" &&
            modes[3].GetProperty("repeatMode").GetString() == "TargetCount" &&
            modes[2].GetProperty("repeatCount").ValueKind == JsonValueKind.Null && modes[3].GetProperty("repeatCount").ValueKind == JsonValueKind.Null &&
            forever.repeatCount == 82 && target.repeatCount == 33);
        Check("non-production bill has neither repeat mode nor count", Id(modes[4]) == medical.GetUniqueLoadID() &&
            modes[4].GetProperty("repeatMode").ValueKind == JsonValueKind.Null && modes[4].GetProperty("repeatCount").ValueKind == JsonValueKind.Null);

        ExpectFailure("foreign map", () => Read(new { mapId = other.GetUniqueLoadID(), giverId }));
        ExpectFailure("missing map", () => Read(new { mapId = "Map_999", giverId }));
        ExpectFailure("missing giver", () => Read(new { mapId, giverId = "Thing_TableMachining999" }));
        var wall = Spawn<Building>(map, 401, "Wall");
        ExpectFailure("spawned thing has no bill stack", () => Read(new { mapId, giverId = wall.GetUniqueLoadID() }));
        ExpectFailure("zero limit", () => Read(new { mapId, giverId, limit = 0 }));
        ExpectFailure("oversized limit", () => Read(new { mapId, giverId, limit = 1025 }));
        var invalid = Add(stack, recipe, -1, 1);
        ExpectFailure("unassigned bill identity", () => Read(query));
        stack.Delete(invalid);
        c.repeatCount = -1;
        ExpectFailure("negative finite count beyond prefix", () => Read(new { mapId, giverId, limit = 1 }));
        c.repeatCount = 0;
        Check("finite zero is a numeric observation", IsRow(Rows(Read(query))[1], 1, c, 0));
        c.repeatCount = 3;
        c.billStack = null;
        ExpectFailure("bill without reciprocal stack", () => Read(query));
        c.billStack = stack;
        c.deleted = true;
        ExpectFailure("deleted bill lingering in list", () => Read(query));
        c.deleted = false;
        stack.Bills.Add(null);
        ExpectFailure("null entry beyond bounded prefix", () => Read(new { mapId, giverId, limit = 1 }));
        stack.Bills.RemoveAt(stack.Bills.Count - 1);
        bench.billStack = null;
        ExpectFailure("absent stack cannot establish empty", () => Read(query));
        bench.billStack = stack;
        var second = Bench(other);
        bench.billStack = second.billStack;
        ExpectFailure("wrong stack owner", () => Read(query));
        bench.billStack = stack;
        Bench(map);
        ExpectFailure("ambiguous spawned giver", () => Read(query));
        // 重建另一 Game 的同号地图、工作台与单据。真实 Scribe 读档留给实机验收。
        NewGame(104);
        var rebuilt = Bench(AddMap(17)).billStack;
        Add(rebuilt, recipe, 302, 4);
        Add(rebuilt, recipe, 303, 3, suspended: true);
        var reloaded = Sample("reloaded");
        Check("re-resolves map and giver in another Game with the same persisted IDs, order and counts",
            reloaded.GetProperty("gameId").GetString() != Samples["replaced"].GetProperty("gameId").GetString() &&
            Rows(reloaded).GetRawText() == replaced.GetRawText() && reloaded.GetProperty("gameTick").GetInt32() == 104);
        Current.Game = null;
        ExpectFailure("no active Game", () => Read(query));
    }
}
