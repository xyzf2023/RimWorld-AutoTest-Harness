using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using RimWorld.Planet;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;

namespace HeldThingsReaderFixture
{
    internal static partial class Program
    {
        private static readonly List<object> results = new List<object>();
        private static Dictionary<string, JsonElement> captures;
        private static Map map;
        private static Container root;
        private static int failures;

        private sealed class SwitchingGameParent : MapParent
        {
            public override string GetUniqueLoadID()
            {
                // 在最后一个地图 getter 中切换到同 tick 的另一局。
                var replacement = new Game();
                replacement.tickManager.TicksGame = Current.Game.tickManager.TicksGame;
                Current.Game = replacement;
                return base.GetUniqueLoadID();
            }
        }

        private static int Main(string[] args)
        {
            if (args.Length != 1)
                throw new ArgumentException("请指定离线夹具证据 JSON 的输出路径。");

            Case("two-layer-and-game-replacement", () =>
            {
                TwoStages("Pawn_1");
                JsonElement before = Read("before");
                JsonElement beforeScene = Scene("before-scene", "Pawn_1");
                string gameId = before.GetProperty("gameId").GetString();
                Require(Guid.TryParseExact(gameId, "N", out _) && before.GetProperty("gameTick").GetInt32() == 123);
                Require(beforeScene.GetProperty("gameId").GetString() == gameId &&
                    beforeScene.GetProperty("gameTick").GetInt32() == 123);
                Require(Complete(before) && EdgeCount(before) == 2);
                Require(before.GetProperty("mapId").GetString() == "Map_7" && before.GetProperty("tick").GetInt32() == 123);
                Require(Edge(before, root.Id, "Box_1").GetProperty("depth").GetInt32() == 1);
                JsonElement nested = Edge(before, "Box_1", "Pawn_1");
                Require(nested.GetProperty("depth").GetInt32() == 2 && Reverse(nested));
                Require(nested.GetProperty("defName").GetString() == "Passenger" &&
                    nested.GetProperty("stackCount").GetInt32() == 1 && !nested.GetProperty("spawned").GetBoolean());
                Reset();
                TwoStages("Pawn_2");
                JsonElement after = Read("new-game");
                JsonElement afterScene = Scene("after-scene", "Pawn_1");
                Require(after.GetProperty("gameId").GetString() != gameId &&
                    after.GetProperty("gameId").GetString() == afterScene.GetProperty("gameId").GetString() &&
                    after.GetProperty("gameTick").GetInt32() == before.GetProperty("gameTick").GetInt32());
                Require(Complete(after) && EdgeCount(after) == 2 && Reverse(Edge(after, "Box_1", "Pawn_2")));
                Require(!HasEdge(after, "Box_1", "Pawn_1"));
            });
            Case("game-changed-during-last-scene-getter", () =>
            {
                map.Parent = new SwitchingGameParent { Id = "Parent_1" };
                try { Scene("mixed", "Pawn_1"); }
                catch (InvalidOperationException error) when (error.Message == "Game instance or tick changed during observation.")
                {
                    return;
                }
                throw new InvalidOperationException("Scene accepted samples spanning two Game instances.");
            });
            Case("same-def-swapped-between-two-anchors", () =>
            {
                Container second = Spawn(Box("Drop_2"));
                Thing a = Passenger("Pawn_A");
                Thing b = Passenger("Pawn_B");
                root.Contents.Hold(a);
                second.Contents.Hold(b);
                Require(Reverse(Edge(Read("beforeA"), root.Id, a.Id)));
                Require(Reverse(Edge(Read("beforeB", second.Id), second.Id, b.Id)));
                root.Contents.Clear();
                second.Contents.Clear();
                root.Contents.Hold(b);
                second.Contents.Hold(a);
                var afterA = Read("afterA");
                var afterB = Read("afterB", second.Id);
                Require(Complete(afterA) && Complete(afterB) && EdgeCount(afterA) == 1 && EdgeCount(afterB) == 1);
                Require(!HasEdge(afterA, root.Id, a.Id) && Reverse(Edge(afterA, root.Id, b.Id)));
                Require(!HasEdge(afterB, second.Id, b.Id) && Reverse(Edge(afterB, second.Id, a.Id)));
            });
            Case("business-reference-is-not-membership", () =>
            {
                root.BusinessReference = Passenger("Pawn_ref");
                JsonElement empty = Read();
                Require(Complete(empty) && EdgeCount(empty) == 0);
            });
            Case("missing-anchor", () => Require(Unresolved(Read(id: "Absent_1"), "AnchorNotFound")));
            Case("ambiguous-anchor", () =>
            {
                Spawn(Box(root.Id));
                Require(Unresolved(Read(), "AmbiguousAnchor"));
            });
            Case("wrong-map", () =>
            {
                Current.Game.Maps.Add(new Map { uniqueID = 11 });
                Require(Unresolved(Read(mapId: "Map_11"), "AnchorNotFound"));
            });
            Case("ambiguous-map", () =>
            {
                Current.Game.Maps.Add(new Map { uniqueID = map.uniqueID });
                Require(Unresolved(Read(), "AmbiguousMap"));
            });
            Case("reverse-owner-mismatch", () =>
            {
                Thing a = Passenger("Pawn_A");
                root.Contents.Add(a);
                JsonElement result = Read();
                Require(!Complete(result) && !Reverse(Edge(result, root.Id, a.Id)));
                Require(HasIssue(result, "ReverseMismatch", root.Id, a.Id));
            });
            Case("child-in-two-parents", () =>
            {
                Container a = Box("Box_A");
                Container b = Box("Box_B");
                root.Contents.Hold(a);
                root.Contents.Hold(b);
                Thing pawn = Passenger("Pawn_double");
                a.Contents.Hold(pawn);
                b.Contents.Add(pawn);
                JsonElement result = Read();
                Require(!Complete(result) && HasIssue(result, "DuplicateMember", b.Id, pawn.Id));
                Require(HasIssue(result, "ReverseMismatch", b.Id, pawn.Id));
                Require(Edge(result, b.Id, pawn.Id).GetProperty("reverseParentId").GetString() == a.Id);
            });
            Case("duplicate-edge", () =>
            {
                Thing pawn = Passenger("Pawn_duplicate");
                root.Contents.Hold(pawn);
                root.Contents.Add(pawn);
                JsonElement result = Read();
                Require(!Complete(result) && HasIssue(result, "DuplicateMember", root.Id, pawn.Id));
            });
            Case("cycle", () =>
            {
                Container inner = Box("Box_1");
                root.Contents.Hold(inner);
                inner.Contents.Hold(root);
                JsonElement result = Read();
                Require(!Complete(result) && HasIssue(result, "Cycle", inner.Id, root.Id));
            });
            Case("depth-limit", () =>
            {
                TwoStages("Pawn_1");
                JsonElement result = Read(depth: 1);
                Require(Truncated(result) && HasIssue(result, "DepthLimit") && EdgeCount(result) == 1);
            });
            Case("member-limit", () =>
            {
                root.Contents.Hold(Passenger("Pawn_A"));
                root.Contents.Hold(Passenger("Pawn_B"));
                JsonElement result = Read(max: 1);
                Require(Truncated(result) && HasIssue(result, "MemberLimit") && EdgeCount(result) == 1);
            });
            Case("exact-limits-with-no-omissions", () =>
            {
                root.Contents.Hold(Box("Empty_1"));
                JsonElement result = Read(depth: 1, max: 1);
                Require(Complete(result) && EdgeCount(result) == 1);
            });
            Case("named-slot", () =>
            {
                string slot = "comp:" + typeof(CargoComp).FullName;
                var comp = new CargoComp { parent = root };
                root.AllComps.Add(comp);
                comp.Contents.Hold(Passenger("Pawn_named"));
                root.Contents.Hold(Passenger("Pawn_direct"));
                JsonElement result = Read(slot: slot);
                var edge = Edge(result, root.Id, "Pawn_named");
                Require(Complete(result) && EdgeCount(result) == 1 && Reverse(edge));
                Require(edge.GetProperty("holderSlot").GetString() == slot);
            });
            Case("missing-slot", () => Require(Unresolved(Read(slot: "comp:Missing.Container"), "SlotNotFound")));
            Case("ambiguous-default-slot", () =>
            {
                root.AllComps.Add(new CargoComp { parent = root });
                Require(Unresolved(Read(), "AmbiguousSlot"));
            });
            Case("ambiguous-slot", () =>
            {
                root.AllComps.Add(new CargoComp { parent = root });
                root.AllComps.Add(new CargoComp { parent = root });
                Require(Unresolved(Read(slot: "comp:" + typeof(CargoComp).FullName), "AmbiguousSlot"));
            });
            Case("world-only-anchor", () =>
            {
                var anchor = new WorldContainer { Id = "WorldObject_8" };
                Find.World.pocketMaps.Add(anchor);
                Find.WorldObjects.AllWorldObjects.Add(anchor);
                anchor.Contents.Hold(Passenger("Pawn_world"));
                JsonElement result = Read(id: anchor.Id, mapId: null);
                Require(Complete(result) && Reverse(Edge(result, anchor.Id, "Pawn_world")));
            });
            Case("released-original-member", () =>
            {
                Thing pawn = Passenger("Pawn_landed");
                root.Contents.Hold(pawn);
                Require(Reverse(Edge(Read("held"), root.Id, pawn.Id)));
                Require(Scene("in-flight", pawn.Id).GetProperty("totalCount").GetInt32() == 0);
                root.Contents.Remove(pawn);
                pawn.holdingOwner = null;
                Spawn(pawn);
                JsonElement after = Read("after");
                Require(Complete(after) && EdgeCount(after) == 0);
                JsonElement landed = Scene("landed", pawn.Id).GetProperty("firstEntity");
                Require(landed.GetProperty("entityId").GetString() == pawn.Id && landed.GetProperty("mapId").GetString() == "Map_7");
                Require(landed.GetProperty("independentOnMap").GetBoolean() && !landed.GetProperty("hasHoldingOwner").GetBoolean());
                Current.Game.Maps.Add(new Map { uniqueID = 8 });
                Require(Scene("wrong-map", pawn.Id, "Map_8").GetProperty("totalCount").GetInt32() == 0);
            });
            Case("landed-listing-with-stale-container-owner", () =>
            {
                Thing pawn = Passenger("Pawn_landed");
                root.Contents.Hold(pawn);
                root.Contents.Clear();
                Spawn(pawn);
                Require(Complete(Read()) && !Scene("stale", pawn.Id).GetProperty("firstEntity").GetProperty("independentOnMap").GetBoolean());
            });
            Case("map-owner-requires-both-directions", () =>
            {
                Pawn pawn = Spawn(Passenger("Pawn_map"));
                map.Contents = new ThingOwner(map);
                map.Contents.Hold(pawn);
                JsonElement landed = Scene("landed", pawn.Id).GetProperty("firstEntity");
                Require(landed.GetProperty("heldByMap").GetBoolean() && landed.GetProperty("independentOnMap").GetBoolean());
                map.Contents.Remove(pawn);
                Require(!Scene("missing-forward", pawn.Id).GetProperty("firstEntity").GetProperty("independentOnMap").GetBoolean());
                map.Contents.Add(pawn);
                pawn.holdingOwner = null;
                Require(!Scene("missing-reverse", pawn.Id).GetProperty("firstEntity").GetProperty("independentOnMap").GetBoolean());
            });
            Case("map-pawn-register-missing", () =>
            {
                Pawn pawn = Spawn(Passenger("Pawn_map"));
                map.mapPawns.AllPawnsSpawned.Remove(pawn);
                Require(!Scene("missing-register", pawn.Id).GetProperty("firstEntity").GetProperty("independentOnMap").GetBoolean());
            });
            Case("scene-category-and-equal-count-replacement", () =>
            {
                Thing oldItem = Spawn(Box("Thing_A"));
                oldItem.def.category = ThingCategory.Item;
                Thing building = Spawn(Box("Wall_1"));
                building.def.category = ThingCategory.Building;
                Pawn pawn = Spawn(Passenger("Pawn_1"));
                JsonElement all = MapScene("all-map-things", category: "thing");
                var categories = all.GetProperty("entities").EnumerateArray().ToDictionary(
                    row => row.GetProperty("entityId").GetString(), row => row.GetProperty("category").GetString());
                Require(categories.Count == 4 && categories[root.Id] == "thing" && categories[pawn.Id] == "pawn" &&
                    categories[building.Id] == "building" && categories[oldItem.Id] == "item");
                JsonElement before = MapScene("before", category: "item");
                map.listerThings.AllThings.Remove(oldItem);
                oldItem.Map = null;
                Thing newItem = Spawn(Box("Thing_B"));
                newItem.def = oldItem.def;
                JsonElement after = MapScene("after", category: "item");
                foreach (JsonElement sample in new[] { before, after })
                {
                    Require(sample.GetProperty("totalCount").GetInt32() == 1 && !sample.GetProperty("truncated").GetBoolean());
                    Require(sample.GetProperty("countsByDef").GetProperty("Box").GetInt32() == 1);
                }
                Require(before.GetProperty("entities")[0].GetProperty("entityId").GetString() == oldItem.Id);
                Require(after.GetProperty("entities")[0].GetProperty("entityId").GetString() == newItem.Id);
                Require(before.GetProperty("gameId").GetString() == after.GetProperty("gameId").GetString());
            });
            Case("scene-region-corner-and-overflow", () =>
            {
                root.Position = new IntVec3 { x = 11, z = 9 };
                Thing outside = Spawn(Box("Outside"));
                outside.Position = new IntVec3 { x = 12, z = 10 };
                JsonElement region = MapScene("square-corner", centerX: 10, centerZ: 10, radius: 1);
                Require(region.GetProperty("totalCount").GetInt32() == 1 &&
                    region.GetProperty("entities")[0].GetProperty("entityId").GetString() == root.Id);
                root.Position = new IntVec3 { x = int.MaxValue, z = 0 };
                JsonElement extreme = MapScene("far-coordinate", centerX: int.MinValue, centerZ: 0, radius: 1);
                Require(extreme.GetProperty("totalCount").GetInt32() == 0);
            });
            Case("scene-duplicate-even-beyond-limit", () =>
            {
                Spawn(Box("Z"));
                Spawn(Box("Z"));
                JsonElement invalid = MapScene("duplicate", max: 1);
                Require(!invalid.GetProperty("success").GetBoolean() &&
                    invalid.GetProperty("error").GetProperty("code").GetString() == "AmbiguousMatch");
            });
            Case("scene-missing-id", () =>
            {
                root.Id = " ";
                JsonElement invalid = MapScene("missing");
                Require(!invalid.GetProperty("success").GetBoolean() &&
                    invalid.GetProperty("error").GetProperty("code").GetString() == "MissingEntityId");
            });
            Case("scene-wrong-map-back-reference", () =>
            {
                root.Map = new Map { uniqueID = map.uniqueID };
                JsonElement invalid = MapScene("wrong-map");
                Require(!invalid.GetProperty("success").GetBoolean() &&
                    invalid.GetProperty("error").GetProperty("code").GetString() == "MapMismatch");
            });

            PawnSlotCases();

            var evidence = new { source = "offline-production-reader-with-verse-stubs", cases = results,
                total = results.Count, failed = failures };
            File.WriteAllText(args[0], JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"{results.Count - failures}/{results.Count} passed. {args[0]}");
            return failures == 0 ? 0 : 1;
        }

        private static void Reset()
        {
            Current.Game = new Game();
            Find.World = new World();
            Find.WorldObjects = new WorldObjectsHolder();
            Find.TickManager.TicksGame = 123;
            map = new Map { uniqueID = 7 };
            Find.CurrentMap = map;
            Current.Game.Maps.Add(map);
            root = Spawn(Box("Drop_1"));
        }

        private static void Case(string name, Action test)
        {
            Reset();
            captures = new Dictionary<string, JsonElement>();
            string error = null;
            try { test(); }
            catch (Exception ex) { error = ex.ToString(); failures++; Console.Error.WriteLine(name + " " + ex.Message); }
            results.Add(new { name, passed = error == null, error, captures });
        }

        private static Container Box(string id) => new Container { Id = id, def = new ThingDef { defName = "Box" } };
        private static Pawn Passenger(string id) => new Pawn { Id = id, def = new ThingDef { defName = "Passenger" } };

        private static T Spawn<T>(T item) where T : Thing
        {
            item.Map = map;
            map.listerThings.AllThings.Add(item);
            if (item is Pawn pawn) map.mapPawns.AllPawnsSpawned.Add(pawn);
            return item;
        }

        private static void TwoStages(string pawnId)
        {
            Container inner = Box("Box_1");
            root.Contents.Hold(inner);
            inner.Contents.Hold(Passenger(pawnId));
        }

        private static JsonElement Read(string label = "observed", string id = "Drop_1", string mapId = "Map_7",
            string slot = null, int depth = 2, int max = 16)
        {
            object observation = HeldThingsSnapshot.Capture(id, mapId, slot, depth, max);
            JsonElement json = JsonSerializer.SerializeToElement(observation);
            captures.Add(label, json);
            return json;
        }

        private static JsonElement Scene(string label, string id, string mapId = "Map_7")
        {
            JsonElement json = JsonSerializer.SerializeToElement(
                SceneSnapshot.Capture("map", "pawn", null, null, null, null, 1, mapId, id));
            captures.Add(label, json);
            Require(json.GetProperty("success").GetBoolean() && !json.GetProperty("truncated").GetBoolean());
            return json;
        }

        private static JsonElement MapScene(string label, string category = "all", int? centerX = null,
            int? centerZ = null, int? radius = null, int max = 16)
        {
            JsonElement sample = JsonSerializer.SerializeToElement(
                SceneSnapshot.Capture("map", category, null, centerX, centerZ, radius, max, "Map_7", null));
            captures.Add(label, sample);
            return sample;
        }

        private static bool Complete(JsonElement r) => r.GetProperty("success").GetBoolean() &&
            r.GetProperty("complete").GetBoolean() && !r.GetProperty("truncated").GetBoolean();
        private static bool Unresolved(JsonElement r, string code) => !r.GetProperty("success").GetBoolean() &&
            !r.GetProperty("complete").GetBoolean() && HasIssue(r, code);
        private static bool Truncated(JsonElement r) => !Complete(r) && r.GetProperty("truncated").GetBoolean();
        private static int EdgeCount(JsonElement r) => r.GetProperty("edges").GetArrayLength();
        private static bool Reverse(JsonElement edge) => edge.GetProperty("reverseMatches").GetBoolean() &&
            edge.GetProperty("reverseParentId").GetString() == edge.GetProperty("parentId").GetString();
        private static bool Match(JsonElement edge, string parent, string child) =>
            edge.GetProperty("parentId").GetString() == parent && edge.GetProperty("childId").GetString() == child;
        private static JsonElement Edge(JsonElement r, string parent, string child) =>
            r.GetProperty("edges").EnumerateArray().Single(e => Match(e, parent, child));
        private static bool HasEdge(JsonElement r, string parent, string child) =>
            r.GetProperty("edges").EnumerateArray().Any(e => Match(e, parent, child));
        private static bool HasIssue(JsonElement r, string code, string parent = null, string child = null) =>
            r.GetProperty("issues").EnumerateArray().Any(e => e.GetProperty("code").GetString() == code &&
                (parent == null || e.GetProperty("parentId").GetString() == parent) &&
                (child == null || e.GetProperty("childId").GetString() == child));
        private static void Require(bool condition, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            if (!condition) throw new InvalidOperationException("夹具断言失败，行 " + line);
        }
    }
}
