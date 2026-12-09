using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RimWorld;
using Verse;
using static Program;

internal static class ResourceFixture
{
    // 场景接口还返回显示名。夹具没有加载语言和耐久统计，单独给出固定标签。
    private sealed class FixtureStack : ThingWithComps
    {
        public override string Label => def.label;
    }

    private const string Tool = "rimautotest/read_counted_resource";
    private const string Cache = "ResourceCounter.AllCountedAmounts";
    private static readonly IntVec3 FirstCell = new(20, 0, 20);
    private static readonly IntVec3 SecondCell = new(21, 0, 20);
    private static readonly IntVec3 OutsideStorage = new(22, 0, 20);

    private static T Blank<T>() where T : class
    {
        // 不启动游戏。只建立真实程序集的内存对象，并显式设置本轮需要的地图关系。
        var value = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(value);
        return value;
    }

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingFieldException(type.FullName, name);

    private static void Set<T>(T obj, string name, object value) => Field(typeof(T), name).SetValue(obj, value);
    private static void Tick(int tick) => Set(Current.Game.tickManager, "ticksGameInt", tick);

    private static ThingDef Register(string name, bool counted)
    {
        var def = Blank<ThingDef>();
        def.defName = def.label = name;
        def.category = ThingCategory.Item;
        def.thingClass = typeof(FixtureStack);
        def.thingCategories = [Blank<ThingCategoryDef>()];
        def.resourceReadoutPriority = counted
            ? Enum.GetValues<ResourceCountPriority>().First(p => p != ResourceCountPriority.Uncounted)
            : ResourceCountPriority.Uncounted;
        var named = (Dictionary<string, ThingDef>)Field(typeof(DefDatabase<ThingDef>), "defsByName").GetValue(null);
        named.Add(name, def);
        DefDatabase<ThingDef>.AllDefsListForReading.Add(def);
        return def;
    }

    private static void NewGame(int tick)
    {
        Current.Game = Blank<Game>();
        Set(Current.Game, "maps", new List<Map>());
        Current.Game.tickManager = Blank<TickManager>();
        Current.ProgramState = ProgramState.Playing;
        Tick(tick);
    }

    private static Map AddMap(int id)
    {
        var map = Blank<Map>();
        map.uniqueID = id;
        map.info = new MapInfo { Size = new IntVec3(24, 1, 24) };
        map.cellIndices = new CellIndices(map);
        map.thingGrid = new ThingGrid(map);
        map.listerThings = new ListerThings(ListerThingsUse.Global);
        // 未分配的雾图按原版 IsFogged 的公开行为视为无遮挡。
        map.fogGrid = Blank<FogGrid>();
        map.haulDestinationManager = new HaulDestinationManager(map);
        map.zoneManager = new ZoneManager(map);
        map.resourceCounter = new ResourceCounter(map);
        Current.Game.Maps.Add(map);
        return map;
    }

    private static ThingWithComps Place(Map map, ThingDef def, int id, int amount, IntVec3 cell)
    {
        var item = Blank<FixtureStack>();
        item.def = def;
        item.thingIDNumber = id;
        item.stackCount = amount;
        Set<Thing>(item, "mapIndexOrState", (sbyte)Current.Game.Maps.IndexOf(map));
        Set<Thing>(item, "positionInt", cell);
        map.listerThings.AllThings.Add(item);
        map.thingGrid.ThingsListAt(cell).Add(item);
        return item;
    }

    private static void Move(Thing item, IntVec3 destination)
    {
        var grid = item.Map.thingGrid;
        grid.ThingsListAt(item.Position).Remove(item);
        Set(item, "positionInt", destination);
        grid.ThingsListAt(destination).Add(item);
    }

    internal static void Run(Assembly core)
    {
        var catalog = core.GetType("RimWorldAutoTestHarness.Tools.NativeToolCatalog", true);
        Check("native catalog registration", ((string[])catalog.GetProperty("Names").GetValue(null)).Count(n => n == Tool) == 1);
        var method = catalog.GetMethod("InvokeAsync", [typeof(string), typeof(JsonElement)]);
        JsonElement Invoke(string tool, object request)
        {
            var task = (Task<object>)method.Invoke(null, [tool, JsonSerializer.SerializeToElement(request)]);
            return JsonSerializer.SerializeToElement(task.GetAwaiter().GetResult());
        }

        JsonElement Sample(string key, Map map, string defName, string state, int? count)
        {
            string mapId = map.GetUniqueLoadID();
            var oldCounter = map.resourceCounter;
            var cache = oldCounter?.AllCountedAmounts;
            var entries = cache?.ToArray();
            var query = new { mapId, thingDef = defName };
            var s = Samples[key] = Invoke(Tool, query);
            var again = Invoke(Tool, query);
            string source = state switch { "unknownDef" => "DefDatabase<ThingDef>", "notCounted" => "ThingDef.CountAsResource", _ => Cache };
            Check(key, s.GetProperty("success").GetBoolean() && s.GetProperty("readOnly").GetBoolean()
                && s.GetProperty("mapId").GetString() == mapId && s.GetProperty("thingDef").GetString() == defName
                && s.GetProperty("gameTick").GetInt32() == Current.Game.tickManager.TicksGame && !string.IsNullOrEmpty(s.GetProperty("gameId").GetString())
                && s.GetProperty("state").GetString() == state && s.GetProperty("source").GetString() == source
                && (count.HasValue ? s.GetProperty("count").GetInt32() == count.Value : s.GetProperty("count").ValueKind == JsonValueKind.Null));
            Check(key + " repeated reads preserve counter and all entries",
                s.GetRawText() == again.GetRawText() && ReferenceEquals(map.resourceCounter, oldCounter)
                && ReferenceEquals(oldCounter?.AllCountedAmounts, cache) && (entries == null || cache.SequenceEqual(entries)));
            return s;
        }

        void Scene(string key, Map map, params Thing[] items)
        {
            string mapId = map.GetUniqueLoadID();
            var scene = SceneSamples[key] = Invoke("rimautotest/snapshot_scene", new { scope = "map", category = "item",
                mapId, centerX = FirstCell.x, centerZ = FirstCell.z, radius = 2 });
            var entities = scene.GetProperty("entities").EnumerateArray().ToDictionary(
                row => row.GetProperty("entityId").GetString(), row => row);
            var counts = scene.GetProperty("countsByDef");
            Check(key + " regional scene has the same stacks and positions",
                scene.GetProperty("success").GetBoolean() && !scene.GetProperty("truncated").GetBoolean() && entities.Count == items.Length
                && scene.GetProperty("mapId").GetString() == mapId && scene.GetProperty("gameTick").GetInt32() == Current.Game.tickManager.TicksGame
                && scene.GetProperty("gameId").GetString() == Samples[key].GetProperty("gameId").GetString()
                && items.All(item => entities.TryGetValue(item.GetUniqueLoadID(), out var row)
                    && row.GetProperty("stackCount").GetInt32() == item.stackCount && row.GetProperty("x").GetInt32() == item.Position.x
                    && row.GetProperty("z").GetInt32() == item.Position.z && row.GetProperty("defName").GetString() == item.def.defName)
                && items.GroupBy(i => i.def).All(group => counts.GetProperty(group.Key.defName).GetInt32() == group.Count()));
        }

        void Reject(string key, string mapId, string defName)
        {
            try { Invoke(Tool, new { mapId, thingDef = defName }); }
            catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException or InvalidOperationException)
            {
                Rejections.Add(key, ex.InnerException.GetType().Name + ": " + ex.InnerException.Message);
                Checks.Add(key);
                return;
            }
            throw new InvalidOperationException("意外接受：" + key);
        }

        Field(typeof(PlayDataLoader), "loadedInt").SetValue(null, true);
        var steel = Register("Steel", true);
        var food = Register("Berries", true);
        var uncounted = Register("FixtureUncounted", false);
        ResourceCounter.ResetDefs();
        NewGame(100);
        var map = AddMap(17);
        var other = AddMap(18);
        var zone = new Zone_Stockpile { zoneManager = map.zoneManager };
        zone.cells.AddRange([FirstCell, SecondCell]);
        map.haulDestinationManager.AllGroupsListForReading.Add(zone.GetSlotGroup());
        var three = Place(map, steel, 101, 3, FirstCell);
        var seven = Place(map, steel, 102, 7, SecondCell);
        Sample("beforeRefresh", map, "Steel", "recorded", 0);
        Scene("beforeRefresh", map, three, seven);

        // 人工控制时钟、格网和存储区成员；业务计数始终由原版刷新函数计算。
        for (int tick = 101; tick <= 304; tick++)
        {
            Tick(tick);
            map.resourceCounter.ResourceCounterTick();
            if (tick == 203) Sample("tick203", map, "Steel", "recorded", 0);
            if (tick == 204) Sample("tick204", map, "Steel", "recorded", 10);
        }
        Sample("storedBoth", map, "Steel", "recorded", 10);
        Scene("storedBoth", map, three, seven);
        Sample("otherMap", other, "Steel", "recorded", 0);
        Tick(305);
        Move(seven, OutsideStorage);
        Sample("movedBeforeRefresh", map, "Steel", "recorded", 10);
        Tick(306);
        map.resourceCounter.UpdateResourceCounts();
        Sample("movedAfterRefresh", map, "Steel", "recorded", 3);
        Scene("movedAfterRefresh", map, three, seven);
        Move(seven, SecondCell);
        Tick(307);
        map.resourceCounter.UpdateResourceCounts();
        Sample("storedAgain", map, "Steel", "recorded", 10);

        var berries = Place(map, food, 103, 7, FirstCell);
        var rot = new CompRottable { props = new CompProperties_Rottable(), parent = berries };
        Set(berries, "comps", new List<ThingComp> { rot });
        Tick(308);
        map.resourceCounter.UpdateResourceCounts();
        Sample("foodFresh", map, food.defName, "recorded", 7);
        Tick(309);
        // 人工推进腐败进度；保留同一物品、同一格、同一堆量，再由原版决定是否计数。
        Set(rot, "rotProgressInt", (float)((CompProperties_Rottable)rot.props).TicksToRotStart);
        Check("fixture food reached rotting stage", rot.Stage == RotStage.Rotting);
        Sample("spoiledBeforeRefresh", map, food.defName, "recorded", 7);
        map.resourceCounter.UpdateResourceCounts();
        Sample("foodSpoiled", map, food.defName, "recorded", 0);
        Scene("foodSpoiled", map, three, seven, berries);

        Sample("recordedZero", other, "Steel", "recorded", 0);
        Sample("unknownDef", map, "FixtureUnknown", "unknownDef", null);
        Sample("notCounted", map, uncounted.defName, "notCounted", null);
        string mapId = map.GetUniqueLoadID();
        var counter = map.resourceCounter;
        var cache = counter.AllCountedAmounts;
        // 只在这些反例中直接改缓存，检验残留值、缺键、无字典、无计数器和异常负值。
        cache[uncounted] = 9;
        Sample("uncountedWithStaleEntry", map, uncounted.defName, "notCounted", null);
        cache.Remove(steel);
        Sample("missingKey", map, "Steel", "cacheUnknown", null);
        Set(counter, "countedAmounts", null);
        Sample("missingCache", map, "Steel", "cacheUnknown", null);
        Set(counter, "countedAmounts", cache);
        map.resourceCounter = null;
        Sample("missingCounter", map, "Steel", "cacheUnknown", null);
        map.resourceCounter = other.resourceCounter;
        Reject("foreignCounter", mapId, "Steel");
        map.resourceCounter = counter;
        cache[steel] = -1;
        Reject("negativeCount", mapId, "Steel");
        Reject("unknownMap", "Map_12345", "Steel");
        Reject("nonCanonicalMap", "17", "Steel");
        AddMap(17);
        Reject("ambiguousMap", mapId, "Steel");

        NewGame(309);
        var rebuilt = AddMap(17);
        var after = Sample("reconstructedGame", rebuilt, "Steel", "recorded", 0);
        Check("same map ID re-resolved in new Game", after.GetProperty("gameId").GetString() != Samples["storedBoth"].GetProperty("gameId").GetString());
        Field(typeof(PlayDataLoader), "loadedInt").SetValue(null, false);
        Reject("databaseNotLoaded", mapId, "FixtureUnknown");
        Current.Game = null;
    }
}
