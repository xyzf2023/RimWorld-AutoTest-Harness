using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using Verse;
using Verse.AI;
using static Program;

internal static class GasFixture
{
    private const string Tool = "rimworld/get_cells_info";
    private const int Size = 70;
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static bool biotech;
    private static bool anomaly;

    // 仅替换候选读口对两个活动 DLC 标志的取值，避免 ModsConfig 静态初始化扫描 Steam。
    private static IEnumerable<CodeInstruction> FixtureDlcFlags(IEnumerable<CodeInstruction> code)
    {
        var biotechGetter = typeof(ModsConfig).GetProperty(nameof(ModsConfig.BiotechActive)).GetMethod;
        var anomalyGetter = typeof(ModsConfig).GetProperty(nameof(ModsConfig.AnomalyActive)).GetMethod;
        int biotechCalls = 0, anomalyCalls = 0;
        foreach (var instruction in code)
        {
            if (instruction.Calls(biotechGetter))
            {
                instruction.operand = AccessTools.Method(typeof(GasFixture), nameof(BiotechActive));
                biotechCalls++;
            }
            else if (instruction.Calls(anomalyGetter))
            {
                instruction.operand = AccessTools.Method(typeof(GasFixture), nameof(AnomalyActive));
                anomalyCalls++;
            }
            yield return instruction;
        }
        if (biotechCalls != 1 || anomalyCalls != 1) throw new InvalidOperationException("未匹配两个预期的 DLC 属性。");
    }

    private static bool BiotechActive() => biotech;
    private static bool AnomalyActive() => anomaly;

    private static T Blank<T>() where T : class
    {
        var obj = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(obj);
        return obj;
    }

    private static void Set<T>(T target, string field, object value)
    {
        var member = typeof(T).GetField(field, Fields) ?? throw new MissingFieldException(typeof(T).FullName, field);
        member.SetValue(target, value);
    }

    private static Map AddMap(int id, out uint[] values)
    {
        var map = Blank<Map>();
        map.uniqueID = id;
        map.info = new MapInfo { Size = new IntVec3(Size, 1, Size) };
        map.cellIndices = new CellIndices(map);
        // 直接布置原版每格四个字节。待验证的读取走候选工具和原版 DensityAt。
        values = new uint[map.cellIndices.NumGridCells];
        map.gasGrid = Blank<GasGrid>();
        Set(map.gasGrid, "map", map);
        Set(map.gasGrid, "gasDensity", values);
        Current.Game.Maps.Add(map);
        return map;
    }

    internal static void Run(Assembly core)
    {
        var reader = core.GetType("RimWorldAutoTestHarness.Tools.GasDensitySnapshot", true).GetMethod("Read", Fields);
        var patch = AccessTools.Method(typeof(GasFixture), nameof(FixtureDlcFlags));
        var scope = new Harmony("rath.tests.e07.active-dlcs");
        scope.Patch(reader, transpiler: new HarmonyMethod(patch));
        try { RunChecks(core); }
        finally { scope.Unpatch(reader, patch); }
    }

    private static void RunChecks(Assembly core)
    {
        var catalog = core.GetType("RimWorldAutoTestHarness.Tools.VanillaToolCatalog", true);
        var names = (string[])catalog.GetProperty("Names", Fields).GetValue(null);
        Check("registered once", names.Count(n => n == Tool) == 1);
        var schema = JsonSerializer.SerializeToElement(catalog.GetMethod("Describe", Fields).Invoke(null, [Tool])).GetProperty("inputSchema");
        Check("tool describes four gas types and conditional map", schema.GetProperty("properties").GetProperty("gasType").GetProperty("enum")
            .EnumerateArray().Select(t => t.GetString()).ToHashSet().SetEquals(["BlindSmoke", "RotStink", "ToxGas", "DeadlifeDust"]) &&
            schema.GetProperty("dependentRequired").GetProperty("gasType")[0].GetString() == "mapId");
        var invoke = catalog.GetMethod("InvokeAsync", BindingFlags.NonPublic | BindingFlags.Static)
            .CreateDelegate<Func<string, JsonElement, CancellationToken, Task<object>>>();
        JsonElement Read(object request) => JsonSerializer.SerializeToElement(
            invoke(Tool, JsonSerializer.SerializeToElement(request), CancellationToken.None).GetAwaiter().GetResult());

        Current.Game = Blank<Game>();
        Set(Current.Game, "maps", new List<Map>());
        Current.Game.tickManager = Blank<TickManager>();
        Current.ProgramState = ProgramState.Playing;
        Set(Current.Game.tickManager, "ticksGameInt", 100);
        var first = AddMap(17, out var values);
        var other = AddMap(18, out var others);
        Set(Current.Game, "currentMapIndex", (sbyte)0);
        int center = 6 * Size + 5;
        values[center] = 0xE94381B5u;
        values[center + Size] = 29;
        values[center + Size + 1] = 255;
        others[center] = 13;

        string gameId = null;
        void Sample(string key, string gas, int? expected, string dlc = null, bool available = true,
            int x = 5, int z = 6, Map map = null, int width = 1, int height = 1, int[] area = null)
        {
            map ??= first;
            string mapId = map.GetUniqueLoadID();
            object request = width == 1 && height == 1 ? new { mapId, gasType = gas, x, z }
                : new { mapId, gasType = gas, x, z, width, height };
            uint[] grid = ReferenceEquals(map, first) ? values : others;
            var before = (uint[])grid.Clone();
            var sample = Read(request);
            Samples.Add(key, sample);
            var cells = sample.GetProperty("cells");
            var scalar = sample.GetProperty("density");
            gameId ??= sample.GetProperty("gameId").GetString();
            Check(key + " provenance", sample.GetProperty("success").GetBoolean() && sample.GetProperty("readOnly").GetBoolean() &&
                sample.GetProperty("source").GetString() == "GasGrid.DensityAt" &&
                Guid.TryParseExact(gameId, "N", out _) && sample.GetProperty("gameId").GetString() == gameId &&
                sample.GetProperty("gameTick").GetInt32() == Current.Game.tickManager.TicksGame &&
                sample.GetProperty("mapId").GetString() == mapId && sample.GetProperty("gasType").GetString() == gas &&
                sample.GetProperty("requiredDlc").GetString() == dlc &&
                sample.GetProperty("x").GetInt32() == x && sample.GetProperty("z").GetInt32() == z &&
                sample.GetProperty("width").GetInt32() == width && sample.GetProperty("height").GetInt32() == height);
            var expectedValues = area ?? (expected.HasValue ? [expected.Value] : Array.Empty<int>());
            var rows = cells.EnumerateArray().ToArray();
            Check(key + " exact result", sample.GetProperty("state").GetString() == (available ? "sampled" : "dlcUnavailable") &&
                !sample.GetProperty("truncated").GetBoolean() && rows.Length == expectedValues.Length &&
                (expected.HasValue ? scalar.GetInt32() == expected.Value : scalar.ValueKind == JsonValueKind.Null) &&
                rows.Select((row, i) => row.GetProperty("x").GetInt32() == x + i % width &&
                    row.GetProperty("z").GetInt32() == z + i / width &&
                    row.GetProperty("density").GetInt32() == expectedValues[i]).All(correct => correct));
            Check(key + " repeat preserves grid", JsonElement.DeepEquals(sample, Read(request)) && grid.SequenceEqual(before));
        }

        Sample("smoke", "BlindSmoke", 181);
        Sample("rot", "RotStink", 67);
        Sample("zero", "BlindSmoke", 0, x: 6);
        Sample("area", "BlindSmoke", null, width: 2, height: 2, area: [181, 0, 29, 255]);
        Sample("otherMap", "BlindSmoke", 13, map: other);
        // 旧入口仍只取地形、可走性和物件。暂时移除当前图气体网格，检查没有隐式气体依赖。
        first.thingGrid = new ThingGrid(first);
        first.terrainGrid = new TerrainGrid(first);
        Array.Fill(first.terrainGrid.topGrid, new TerrainDef { defName = "FixtureSoil" });
        first.designationManager = Blank<DesignationManager>();
        Set(first.designationManager, "map", first);
        Set(first.designationManager, "designationsAtCell", new List<Designation>[Size * Size]);
        first.pathing = Blank<Pathing>();
        var path = new PathingContext(first, new PathGrid(first, null));
        Set(first.pathing, "normal", path);
        Set(first.pathing, "fenceBlocked", path);
        var savedGrid = first.gasGrid;
        first.gasGrid = null;
        var legacy = Read(new { x = 5, z = 6, width = 2 });
        first.gasGrid = savedGrid;
        Samples.Add("legacy", legacy);
        Check("ordinary cell request has no gas dependency or added payload", legacy.GetProperty("success").GetBoolean() &&
            legacy.EnumerateObject().Select(p => p.Name).ToHashSet().SetEquals(["success", "cells"]) &&
            legacy.GetProperty("cells").GetArrayLength() == 2 &&
            legacy.GetProperty("cells").EnumerateArray().All(row => row.GetProperty("terrainDef").GetString() == "FixtureSoil" &&
                row.GetProperty("walkable").GetBoolean() && row.GetProperty("standable").GetBoolean() &&
                row.GetProperty("designationCount").GetInt32() == 0 && !row.TryGetProperty("density", out _)));
        Sample("toxOff", "ToxGas", null, "Biotech", available: false);
        Sample("deadOff", "DeadlifeDust", null, "Anomaly", available: false);
        biotech = true;
        Sample("toxOn", "ToxGas", 129, "Biotech");
        Sample("deadStillOff", "DeadlifeDust", null, "Anomaly", available: false);
        biotech = false;
        anomaly = true;
        Sample("deadOn", "DeadlifeDust", 233, "Anomaly");
        Sample("toxStillOff", "ToxGas", null, "Biotech", available: false);
        // 设置另一个采样端点，保留同格另一种气体。本夹具不推进游戏扩散或衰减。
        Set(Current.Game.tickManager, "ticksGameInt", 101);
        values[center] &= ~0xffu;
        Sample("afterSmoke", "BlindSmoke", 0);
        Sample("afterRot", "RotStink", 67);

        void Reject(string key, object request)
        {
            try { Read(request); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                Rejections.Add(key, ex.Message);
                Check(key + " rejected", !string.IsNullOrWhiteSpace(ex.Message));
                return;
            }
            throw new InvalidOperationException("应拒绝此请求：" + key);
        }

        const string mapId = "Map_17", gasType = "BlindSmoke";
        Reject("missingMap", new { mapId = "Map_999", gasType, x = 5, z = 6 });
        Reject("nonCanonicalMap", new { mapId = "17", gasType, x = 5, z = 6 });
        Reject("outside", new { mapId, gasType, x = Size, z = 6 });
        Reject("crossesMapEdge", new { mapId, gasType, x = Size - 1, z = Size - 1, width = 2 });
        Reject("oversize", new { mapId, gasType, x = 0, z = 0, width = 65, height = 64 });
        Reject("zeroWidth", new { mapId, gasType, x = 5, z = 6, width = 0 });
        Reject("overflow", new { mapId, gasType, x = 5, z = 6, width = int.MaxValue, height = int.MaxValue });
        Reject("unknownGas", new { mapId, gasType = "OtherGas", x = 5, z = 6 });
        Reject("numericGas", new { mapId, gasType = "0", x = 5, z = 6 });
        Reject("absentMap", new { gasType, x = 5, z = 6 });
        Reject("absentX", new { mapId, gasType, z = 6 });
        Reject("nullGas", new { mapId, gasType = (string)null, x = 5, z = 6 });
        Reject("unknownKey", new { mapId, gasType, x = 5, z = 6, limit = 1 });
        using var duplicate = JsonDocument.Parse("""{"mapId":"Map_17","gasType":"BlindSmoke","x":5,"x":6,"z":6}""");
        Reject("duplicateX", duplicate.RootElement);

        var limit = Read(new { mapId, gasType, x = 0, z = 0, width = 64, height = 64 });
        var limitCells = limit.GetProperty("cells").EnumerateArray().ToArray();
        Check("4096 complete coordinates and densities", !limit.GetProperty("truncated").GetBoolean() && limitCells.Length == 4096 &&
            limitCells.Select((c, i) => c.GetProperty("x").GetInt32() == i % 64 && c.GetProperty("z").GetInt32() == i / 64 &&
                c.GetProperty("density").GetInt32() == (values[(i / 64) * Size + i % 64] & 255)).All(ok => ok));

        other.gasGrid = null;
        Reject("noGasGrid", new { mapId = "Map_18", gasType, x = 5, z = 6 });
        other.gasGrid = first.gasGrid;
        Reject("foreignGasGrid", new { mapId = "Map_18", gasType, x = 5, z = 6 });
        AddMap(17, out _);
        Reject("ambiguousMap", new { mapId, gasType, x = 5, z = 6 });
    }
}
