using System.Text.Json;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;

var output = Directory.CreateDirectory(args.Single());
var json = new JsonSerializerOptions { WriteIndented = true };
var checks = new List<string>();
var map = new Map("Map_7");
var otherMap = new Map("Map_8");
Find.Maps.AddRange([otherMap, map]);
Find.TickManager.TicksGame = 700;
var marks = map.designationManager;

static IntVec3 At(int x, int z) => new(x, 0, z);
JsonElement Read(string mapId = "Map_7", int x = 10, int z = 10, int width = 4, int height = 3,
    string defName = null, int limit = 128) =>
    JsonSerializer.SerializeToElement(DesignationSnapshot.ReadDesignations(mapId, x, z, width, height, defName, limit));
void Save(string name, object sample) =>
    File.WriteAllText(Path.Combine(output.FullName, name + ".json"), JsonSerializer.Serialize(sample, json));
void Check(string name, bool pass)
{
    if (!pass) throw new InvalidOperationException(name);
    checks.Add(name);
}
static bool Rejected(Func<JsonElement> read)
{
    try { return !read().GetProperty("success").GetBoolean(); }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return true; }
}
static IEnumerable<(string Def, string Kind, int X, int Z, string Id)> Entries(JsonElement s) =>
    s.GetProperty("entries").EnumerateArray().Select(row => (
        row.GetProperty("defName").GetString(), row.GetProperty("targetKind").GetString(),
        row.GetProperty("x").GetInt32(), row.GetProperty("z").GetInt32(),
        row.TryGetProperty("thingId", out var id) ? id.GetString() : null));
static int Total(JsonElement s) => s.GetProperty("totalCount").GetInt32();
static bool Complete(JsonElement s) =>
    s.GetProperty("complete").GetBoolean() && !s.GetProperty("truncated").GetBoolean();

otherMap.designationManager.Mark("MineVein", At(10, 10));
marks.Mark("MineVein", At(14, 10));
map.Spawn(new Blueprint("Thing_Blueprint", map, At(12, 10)));
map.Spawn(new Thing("Thing_UnmarkedOre", map, At(13, 10)));
var empty = Read();
Save("empty", empty);
Check("complete zero despite marks on another map and just outside the rectangle",
    empty.GetProperty("success").GetBoolean() && empty.GetProperty("readOnly").GetBoolean() &&
    Complete(empty) && !Entries(empty).Any() && Total(empty) == 0);
var rect = empty.GetProperty("rect");
Check("requested map, rectangle and tick", empty.GetProperty("mapId").GetString() == "Map_7" &&
    rect.GetProperty("x").GetInt32() == 10 && rect.GetProperty("z").GetInt32() == 10 &&
    rect.GetProperty("width").GetInt32() == 4 && rect.GetProperty("height").GetInt32() == 3 &&
    empty.GetProperty("gameTick").GetInt32() == 700);
Check("same coordinates on a different loaded map", Total(Read("Map_8")) == 1);
Check("an unmarked blueprint and an unmarked ore Thing are not designations",
    map.ThingsAt(At(12, 10)).Single() is Blueprint && map.ThingsAt(At(13, 10)).Any() &&
    Total(Read(x: 12, z: 10, width: 2, height: 1)) == 0);
Check("missing map rejected", Rejected(() => Read("Map_404")));
Check("missing map selector rejected", Rejected(() => Read(" ")));
Check("rectangle crossing map edge rejected", Rejected(() => Read(x: 95)));
Check("rectangle crossing 4096-cell budget rejected", Rejected(() => Read(x: 0, z: 0, width: 65, height: 64)));
Check("zero and excessive result limits rejected", Rejected(() => Read(limit: 0)) && Rejected(() => Read(limit: int.MaxValue)));

// 夹具直接写入标记集合，模拟操作前后状态；不调用业务按钮或拖拽逻辑。
marks.Mark("MineVein", At(10, 10));
var veinBefore = Read();
Save("vein-before", veinBefore);
Check("old vein mark alone does not cover the new cells",
    Entries(veinBefore).Single() == ("MineVein", "cell", 10, 10, null));
marks.Mark("MineVein", At(11, 10));
marks.Mark("MineVein", At(12, 10));
Find.TickManager.TicksGame++;
var veinAfter = Read();
Save("vein-after", veinAfter);
Check("only the two expected cells gained vein marks",
    Entries(veinAfter).Except(Entries(veinBefore)).ToHashSet().SetEquals([
        ("MineVein", "cell", 11, 10, (string)null), ("MineVein", "cell", 12, 10, (string)null)]) &&
    Total(veinAfter) == 3 && Entries(veinAfter).All(row => row.X != 13));
Find.TickManager.TicksGame++;
var veinRepeat = Read();
Save("vein-repeat", veinRepeat);
Check("second sample has no net additions or removals",
    Entries(veinAfter).SequenceEqual(Entries(veinRepeat)) && veinRepeat.GetProperty("gameTick").GetInt32() == 702);

marks.Clear();
marks.Mark("SmoothWall", At(11, 11));
marks.Mark("SmoothWall", At(13, 11));
var stripBefore = Read();
Save("strip-before", stripBefore);
marks.Remove("SmoothWall", At(11, 11));
marks.Mark("Mine", At(11, 11));
Find.TickManager.TicksGame++;
var stripAfter = Read();
Save("strip-after", stripAfter);
Check("replacement at unchanged count and untouched control cell",
    Total(stripBefore) == 2 && Total(stripAfter) == 2 &&
    Entries(stripAfter).Except(Entries(stripBefore)).Single() == ("Mine", "cell", 11, 11, null) &&
    Entries(stripBefore).Except(Entries(stripAfter)).Single() == ("SmoothWall", "cell", 11, 11, null) &&
    Entries(stripAfter).Contains(("SmoothWall", "cell", 13, 11, null)));

marks.Clear();
var target = new Thing("Thing_21", map, At(12, 12));
var neighbour = new Thing("Thing_22", map, At(12, 12));
map.Spawn(target, At(13, 12));
map.Spawn(neighbour);
marks.Mark("Haul", neighbour.Position, neighbour);
var haulBefore = Read();
Save("haul-before", haulBefore);
marks.Mark("Haul", target.Position, target);
const string urgent = "xyzf_HaulUrgentlyDesignation";
marks.Mark(urgent, target.Position, target);
Find.TickManager.TicksGame++;
var haulAfter = Read();
Save("haul-after", haulAfter);
Check("two distinct marks bind to the same Thing and keep the same-cell bystander",
    Entries(haulAfter).ToHashSet().SetEquals([("Haul", "thing", 12, 12, "Thing_21"),
        (urgent, "thing", 12, 12, "Thing_21"), ("Haul", "thing", 12, 12, "Thing_22")]));
Check("multi-cell target is counted once per mark and only at its position",
    Total(haulAfter) == 3 && Total(Read(x: 13, z: 12, width: 1, height: 1)) == 0);
var filtered = Read(defName: "Haul");
Save("filtered", filtered);
Check("exact Def filter retains both distinct targets",
    Complete(filtered) && Total(filtered) == 2 && Entries(filtered).All(row => row.Def == "Haul") &&
    Entries(filtered).Select(row => row.Id).ToHashSet().SetEquals(["Thing_21", "Thing_22"]));
var limited = Read(limit: 1);
Save("truncated", limited);
Check("truncation retains the true filtered total", !limited.GetProperty("complete").GetBoolean() &&
    limited.GetProperty("truncated").GetBoolean() && Entries(limited).Count() == 1 && Total(limited) == 3 &&
    Total(Read(defName: "Haul", limit: 1)) == 2);
Check("result exactly at limit is complete", Complete(Read(limit: 3)));
marks.Remove(urgent, target.Position);
marks.Mark(urgent, neighbour.Position, neighbour);
var wrong = Read();
Save("haul-wrong-target", wrong);
Check("wrong object at same coordinates is distinguishable at equal count", Total(wrong) == Total(haulAfter) &&
    Entries(wrong).Except(Entries(haulAfter)).Single() == (urgent, "thing", 12, 12, "Thing_22") &&
    Entries(haulAfter).Except(Entries(wrong)).Single() == (urgent, "thing", 12, 12, "Thing_21"));
marks.Mark("Haul", target.Position);
var mixed = Read(defName: "Haul");
Check("cell mark and Thing mark with the same Def and coordinates remain distinct", Total(mixed) == 3 &&
    Entries(mixed).Contains(("Haul", "cell", 12, 12, null)) && Entries(mixed).Contains(("Haul", "thing", 12, 12, target.Id)));
string oldGameId = empty.GetProperty("gameId").GetString();
Check("repeated map sample keeps game identity", Guid.TryParseExact(oldGameId, "N", out _) &&
    mixed.GetProperty("gameId").GetString() == oldGameId);
Current.Game = new Game();
Find.Maps.Add(new Map("Map_7"));
Find.TickManager.TicksGame = empty.GetProperty("gameTick").GetInt32();
var reloaded = Read();
Check("identical empty rectangle, map and tick in another game", Total(reloaded) == Total(empty) &&
    reloaded.GetProperty("gameId").GetString() != oldGameId);
Save("reloaded-empty", reloaded);
Save("checks", new { source = "Production designation reader, in-memory Verse and map/rectangle fixtures", checks });
Console.WriteLine($"{checks.Count} checks passed.");
