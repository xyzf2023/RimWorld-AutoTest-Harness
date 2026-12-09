using System.Text.Json;
using RimWorld;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;

if (args.Length > 1) throw new ArgumentException("可选参数为新建报告的 JSON 路径。");
var checks = new List<string>();
var cases = new Dictionary<string, JsonElement>();
const string flare = "SolarFlare";
const string surfaceId = "Map_17";
const string undergroundId = "Map_18";
var game = Current.Game = new Game();
var surface = new Map(17);
var underground = new Map(18);
game.Maps.AddRange([surface, underground]);
var local = surface.gameConditionManager;
var world = game.World.gameConditionManager;

GameCondition Register(GameConditionManager manager, int id, string name)
{
    var condition = new GameCondition { uniqueID = id, def = new(name), gameConditionManager = manager };
    manager.ActiveConditions.Add(condition);
    return condition;
}
JsonElement Read(string map = surfaceId, string def = flare, int limit = 128) =>
    JsonSerializer.SerializeToElement(GameConditionSnapshot.ReadGameConditions(map, def, limit));
JsonElement Save(string label, JsonElement sample)
{
    cases.Add(label, sample);
    return sample;
}
void Check(string name, bool passed)
{
    if (!passed) throw new InvalidOperationException("校验失败：" + name);
    checks.Add(name);
}
void Reject(string name, Func<JsonElement> read)
{
    try { read(); }
    catch (Exception error) when (error is InvalidOperationException or ArgumentException)
    {
        checks.Add(name);
        return;
    }
    throw new InvalidOperationException("错误样例仍返回了样本：" + name);
}
JsonElement Row(JsonElement sample, GameCondition condition) => sample.GetProperty("entries").EnumerateArray()
    .Single(row => row.GetProperty("conditionId").GetString() == condition.GetUniqueLoadID());
bool HasRows(JsonElement sample, params GameCondition[] expected)
{
    var ids = sample.GetProperty("entries").EnumerateArray().Select(row => row.GetProperty("conditionId").GetString());
    return sample.GetProperty("success").GetBoolean() && sample.GetProperty("readOnly").GetBoolean()
        && sample.GetProperty("complete").GetBoolean() && !sample.GetProperty("truncated").GetBoolean()
        && sample.GetProperty("totalCount").GetInt32() == expected.Length
        && ids.Order().SequenceEqual(expected.Select(c => c.GetUniqueLoadID()).Order());
}
bool IsNull(JsonElement row, string field) => row.GetProperty(field).ValueKind == JsonValueKind.Null;

var empty = Save("empty", Read());
string gameId = empty.GetProperty("gameId").GetString();
Check("两级登记表确认为空", HasRows(empty) && !string.IsNullOrEmpty(gameId)
    && empty.GetProperty("gameTick").GetInt32() == 100 && empty.GetProperty("mapId").GetString() == surfaceId
    && empty.GetProperty("worldId").GetString() == game.World.info.name);
var other = Register(world, 5, "Fog");
Check("有效精确筛选可返回零项", HasRows(Read()));
var timed = Register(local, 7, flare);
timed.quest = new(42);
var permanent = Register(world, 9, flare);
permanent.Permanent = true;
permanent.Scope = map => ReferenceEquals(map, surface);
var before = Save("before", Read(limit: 2));
var localRow = Row(before, timed);
var worldRow = Row(before, permanent);
Check("同 Def 局部和父级实例均保留独立 ID", HasRows(before, timed, permanent)
    && localRow.GetProperty("source").GetString() == "map" && localRow.GetProperty("sourceMapId").GetString() == surfaceId
    && worldRow.GetProperty("source").GetString() == "world" && IsNull(worldRow, "sourceMapId")
    && localRow.GetProperty("appliesToMap").GetBoolean() && worldRow.GetProperty("appliesToMap").GetBoolean());
Check("限时条件实际起点、期限、剩余和任务引用", !localRow.GetProperty("permanent").GetBoolean()
    && localRow.GetProperty("startTick").GetInt32() == 90 && localRow.GetProperty("durationTicks").GetInt32() == 20
    && localRow.GetProperty("remainingTicks").GetInt32() == 10 && localRow.GetProperty("questId").GetInt32() == 42);
Check("永久条件两个时长均为空且无任务引用", worldRow.GetProperty("permanent").GetBoolean()
    && IsNull(worldRow, "remainingTicks") && IsNull(worldRow, "durationTicks") && IsNull(worldRow, "questId"));
Check("不筛选时包含不同 Def", HasRows(Read(def: null), timed, permanent, other));
Check("Def 筛选区分大小写", HasRows(Read(def: "solarflare")));
var second = Save("underground", Read(undergroundId));
Check("另一地图看不到局部登记，继承候选明确不适用", HasRows(second, permanent)
    && !Row(second, permanent).GetProperty("appliesToMap").GetBoolean()
    && second.GetProperty("mapId").GetString() == undergroundId && second.GetProperty("gameId").GetString() == gameId);
var limited = Save("truncated", Read(limit: 1));
Check("截断保留精确筛选总数", !limited.GetProperty("complete").GetBoolean() && limited.GetProperty("truncated").GetBoolean()
    && limited.GetProperty("totalCount").GetInt32() == 2 && limited.GetProperty("entries").GetArrayLength() == 1);

game.tickManager.TicksGame = 110;
var boundary = Save("boundary", Read());
Check("边界零 tick 仍登记，另一个实例继续", HasRows(boundary, timed, permanent)
    && Row(boundary, timed).GetProperty("remainingTicks").GetInt32() == 0);
game.tickManager.TicksGame = 111;
var awaitingRemoval = Read();
Check("超期但未退出登记的实例仍可见", HasRows(awaitingRemoval, timed, permanent)
    && Row(awaitingRemoval, timed).GetProperty("remainingTicks").GetInt32() == -1);
local.ActiveConditions.Remove(timed);
var after = Save("after", Read());
Check("同 tick 退出登记仅影响对应实例", after.GetProperty("gameTick").GetInt32() == awaitingRemoval.GetProperty("gameTick").GetInt32()
    && after.GetProperty("gameId").GetString() == gameId && HasRows(after, permanent));
permanent.Scope = _ => throw new InvalidOperationException("地图范围输入不可读");
var unknown = Save("unknownScope", Read());
Check("范围不可读时保留登记并给出未知", HasRows(unknown, permanent) && IsNull(Row(unknown, permanent), "appliesToMap"));
permanent.Scope = _ => { game.tickManager.TicksGame++; return true; };
Reject("采样跨 tick", () => Read());
permanent.Scope = _ => { Current.Game = new Game(); return true; };
Reject("采样跨 Game", () => Read());
Current.Game = game;
permanent.Scope = _ => true;
Reject("未加载的地图", () => Read("Map_999"));
game.Maps.Add(new Map(17));
Reject("地图 ID 歧义", () => Read());
game.Maps.RemoveAt(game.Maps.Count - 1);
Reject("空白 Def 名", () => Read(def: " "));
Reject("带首尾空白的 Def 名", () => Read(def: " SolarFlare "));
Reject("地图简写不属于规范 ID", () => Read("17"));
Reject("超限及零上限之一", () => Read(limit: 1025));
Reject("零上限", () => Read(limit: 0));
Register(local, permanent.uniqueID, "OtherDef");
Reject("筛选也无法掩盖重复实例 ID", () => Read());
local.ActiveConditions.Clear();
permanent.gameConditionManager = local;
Reject("实例的管理器回指不符", () => Read());
permanent.gameConditionManager = world;
var registry = world.ActiveConditions;
world.ActiveConditions = null;
Reject("缺父级登记表不可返回局部零项", () => Read());
world.ActiveConditions = registry;
game.World.gameConditionManager = null;
Reject("缺父级管理器", () => Read());
game.World.gameConditionManager = world;
surface.gameConditionManager = null;
Reject("缺局部管理器", () => Read());
surface.gameConditionManager = local;
game.World.info = null;
Reject("世界身份不可读", () => Read());
game.World.info = new();
game.tickManager = null;
Reject("缺时钟", () => Read());
game.tickManager = new();
LongEventHandler.AnyEventNowOrWaiting = true;
Reject("长事件过渡中", () => Read());
LongEventHandler.AnyEventNowOrWaiting = false;
Current.Game = null;
Reject("没有游戏", () => Read());

// 模拟替换实例后重建相同世界名、地图 ID、条件 ID 与期限，不执行读档。
Current.Game = new Game();
var rebuilt = new Map(17);
Current.Game.Maps.Add(rebuilt);
var restored = Register(rebuilt.gameConditionManager, timed.uniqueID, flare);
restored.quest = new(42);
var replacement = Save("replacementGame", Read());
Check("重建后持久 ID 与期限相同但 Game 身份不同", HasRows(replacement, restored)
    && replacement.GetProperty("gameId").GetString() != gameId && replacement.GetProperty("mapId").GetString() == surfaceId
    && Row(replacement, restored).GetProperty("conditionId").GetString() == timed.GetUniqueLoadID()
    && Row(replacement, restored).GetProperty("remainingTicks").GetInt32() == 10
    && Row(replacement, restored).GetProperty("questId").GetInt32() == 42);

if (args.Length == 1)
{
    using var output = new FileStream(args[0], FileMode.CreateNew, FileAccess.Write);
    JsonSerializer.Serialize(output, new { checks, cases }, new JsonSerializerOptions { WriteIndented = true });
}
Console.WriteLine($"GameConditionsReader: {checks.Count} checks, {cases.Count} samples passed.");
