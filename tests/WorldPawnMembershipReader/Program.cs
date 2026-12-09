using System.Text.Json;
using RimWorld.Planet;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;

if (args.Length > 1) throw new ArgumentException("可选参数为新建 JSON 报告路径。");
var checks = new List<string>();
var cases = new Dictionary<string, JsonElement>();
var game = Current.Game = new Game();
var map = new Map();
game.Maps.Add(map);
var roster = game.World.worldPawns;
var visitor = new Pawn(42);
var substitute = new Pawn(43);
string id = visitor.GetUniqueLoadID();

JsonElement Read(string expectedGame = null, string pawnId = null) =>
    JsonSerializer.SerializeToElement(WorldPawnMembershipSnapshot.ReadWorldPawnMembership(pawnId ?? id, expectedGame));
JsonElement Save(string label)
{
    var sample = Read();
    cases.Add(label, sample);
    return sample;
}
void Check(string label, bool result)
{
    if (!result) throw new InvalidOperationException("校验失败：" + label);
    checks.Add(label);
}
void Reject(string label, Action action)
{
    try { action(); }
    catch (Exception e) when (e is InvalidOperationException or ArgumentException)
    {
        checks.Add(label);
        return;
    }
    throw new InvalidOperationException("本应拒绝：" + label);
}
bool? Flag(JsonElement sample, string key) =>
    sample.GetProperty(key).ValueKind == JsonValueKind.Null ? null : sample.GetProperty(key).GetBoolean();
bool Matches(JsonElement sample, string membership, string group, bool? dead, bool? spawned, bool truncated = false)
{
    bool? contains = membership switch { "present" => true, "absent" => false, _ => null };
    return sample.GetProperty("pawnId").GetString() == id && sample.GetProperty("readOnly").GetBoolean() && Flag(sample, "success") == true
        && sample.GetProperty("scanLimit").GetInt32() == 65536
        && (!truncated || sample.GetProperty("scannedCount").GetInt32() == 65536)
        && sample.GetProperty("membership").GetString() == membership && Flag(sample, "contains") == contains
        && Flag(sample, "complete") == contains.HasValue && Flag(sample, "truncated") == truncated
        && sample.GetProperty("group").GetString() == group
        && Flag(sample, "dead") == dead && Flag(sample, "spawned") == spawned;
}
bool Unknown(JsonElement sample, bool truncated = false) => Matches(sample, "unknown", null, null, null, truncated)
    && !string.IsNullOrWhiteSpace(sample.GetProperty("reason").GetString());

var empty = Save("empty");
var gameId = empty.GetProperty("gameId").GetString();
Check("完整空名册保留采样域", Matches(empty, "absent", null, null, null) &&
    Guid.TryParseExact(gameId, "N", out _) && empty.GetProperty("worldId").GetString() == game.World.info.name
    && empty.GetProperty("gameTick").GetInt32() == 100);
map.mapPawns.AllPawnsSpawned.Add(visitor);
visitor.Spawned = true;
visitor.Map = map;
Check("仅地图中存在时保留实际 spawned", Matches(Save("mapOnly"), "absent", null, false, true));
map.mapPawns.AllPawnsSpawned.Clear();
visitor.Spawned = false;
visitor.Map = null;
roster.Alive.Add(visitor);
Check("原 Pawn 离图进入活体名册", Matches(Save("present"), "present", "alive", false, false));
Check("显式绑定同一 Game", Matches(Read(gameId), "present", "alive", false, false));
visitor.Map = map;
Check("离图后仍指向地图时不可仅凭 Spawned 判定归属", Unknown(Save("staleMap")));
visitor.Map = null;
roster.Alive.Remove(visitor);
roster.Mothballed.Add(visitor);
Check("休眠组可和活体组区分", Matches(Save("mothballed"), "present", "mothballed", false, false));
roster.Mothballed.Remove(visitor);
roster.Dead.Add(visitor);
visitor.Dead = true;
var dead = Save("dead");
Check("死亡组携带真实 dead", Matches(dead, "present", "dead", true, false));
Check("重复读取同一死者没有改动登记或采样域", JsonElement.DeepEquals(dead, Read(gameId))
    && roster.Dead.SetEquals([visitor]) && roster.Alive.Count == 0 && roster.Mothballed.Count == 0);
roster.Dead.Remove(visitor);
visitor.Dead = false;
roster.Alive.Add(substitute);
Check("同名同种替身不能证明原 Pawn 被保留", visitor.Name == substitute.Name && visitor.Kind == substitute.Kind
    && Matches(Read(), "absent", null, null, null));
map.mapPawns.AllPawnsSpawned.Add(visitor);
visitor.Spawned = true;
visitor.Map = map;
Check("原 Pawn 回图可按原 ID 查且不占世界名册", Matches(Read(), "absent", null, false, true));
roster.Alive.Add(visitor);
Check("地图与世界出现同一引用时只认该人", Matches(Save("sameReference"), "present", "alive", false, true));
var conflicting = new Pawn(42) { Spawned = true, Map = map };
map.mapPawns.AllPawnsSpawned.Clear();
map.mapPawns.AllPawnsSpawned.Add(conflicting);
Check("地图和世界出现两个同号对象时禁止合并", Unknown(Save("ambiguous")));
map.mapPawns.AllPawnsSpawned.Clear();
visitor.Spawned = false;
visitor.Map = null;
roster.Dead.Add(visitor);
Check("同引用在两个名册组时不猜归属", Unknown(Read()));
roster.Dead.Clear();
roster.Alive.Add(conflicting);
Check("名册同组内不同对象同号时不挑第一条", Unknown(Read()));
roster.Alive.Remove(conflicting);

visitor.OnReadId = () => game.tickManager.TicksGame++;
Reject("采样期间 tick 已变", () => Read());
visitor.OnReadId = () => Current.Game = new Game();
Reject("采样期间 Game 被替换", () => Read());
Current.Game = game;
visitor.OnReadId = null;
Reject("空白 Pawn 身份无效", () => Read(pawnId: "  "));
LongEventHandler.AnyEventNowOrWaiting = true;
Reject("长事件进行中", () => Read());
LongEventHandler.AnyEventNowOrWaiting = false;

roster.LoseMothballedGroup();
Check("目标存在但未覆盖一组时仍为未知", Unknown(Save("missingGroup")));
roster.Alive.Clear();
Check("未覆盖的空名册不给出 false", Unknown(Read()));
game.World.worldPawns = new WorldPawns();
game.World.worldPawns.Dead.Add(null);
Check("不可辨认的登记行阻止零命中", Unknown(Read()));
game.World.worldPawns = new WorldPawns();
map.mapPawns = null;
Check("缺少地图列表无法排除同号冲突", Unknown(Read()));

// 重建一个世界名、时钟及 Pawn ID 相同的游戏，验证 Game 约束，并不加载存档。
Current.Game = new Game();
Current.Game.World.worldPawns.Alive.Add(new Pawn(42));
var replacement = Save("replacementGame");
Check("同一世界名同号 Pawn 具有新的 Game 身份", Matches(replacement, "present", "alive", false, false)
    && replacement.GetProperty("worldId").GetString() == empty.GetProperty("worldId").GetString()
    && replacement.GetProperty("gameId").GetString() != gameId);
Reject("旧 Game 约束不能读取新 Game 同号 Pawn", () => Read(gameId));

var budgetGame = Current.Game = new Game();
var budgetMap = new Map();
budgetGame.Maps.Add(budgetMap);
var budgetRoster = budgetGame.World.worldPawns;
budgetRoster.Alive.Add(visitor);
const int budget = 65536;
for (int index = 0; index < budget - 1; index++)
    budgetRoster.Mothballed.Add(new Pawn(1000 + index));
var exact = Save("exactLimit");
Check("刚好 65536 项且目标在首组仍可确证", Matches(exact, "present", "alive", false, false)
    && exact.GetProperty("scannedCount").GetInt32() == budget);
var lastMapPawn = new Pawn(70) { Map = budgetMap, Spawned = true };
budgetMap.mapPawns.AllPawnsSpawned.Add(lastMapPawn);
Check("已见首组目标但地图多一项必须截断", Unknown(Save("truncated"), truncated: true));
budgetRoster.Alive.Clear();
Check("地图和名册合计恰好触及预算时可以证明未命中", Matches(Read(), "absent", null, null, null));
budgetRoster.Alive.Add(substitute);
Check("65537 项全部未命中也不可判缺席", Unknown(Save("truncatedMiss"), truncated: true));
// 唯一目标设在最后读到的地图中，检查上限外的行不会调用身份 getter。
var lateReads = 0;
budgetMap.mapPawns.AllPawnsSpawned.Clear();
budgetMap.mapPawns.AllPawnsSpawned.Add(new Pawn(42) { Map = budgetMap, Spawned = true, OnReadId = () => lateReads++ });
Check("只在预算外出现目标也要报告截断", Unknown(Save("truncatedLateHit"), truncated: true) && lateReads == 0);

if (args.Length == 1)
{
    using var output = new FileStream(args[0], FileMode.CreateNew, FileAccess.Write);
    JsonSerializer.Serialize(output, new { checks, cases }, new JsonSerializerOptions { WriteIndented = true });
}
Console.WriteLine($"WorldPawnMembershipReader: {checks.Count} checks, {cases.Count} samples passed.");
