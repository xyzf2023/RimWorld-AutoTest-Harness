using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RimWorld;
using RimWorld.Planet;
using Verse;
using static Program;

internal static class RelationFixture
{
    private const string Tool = "rimautotest/read_direct_pawn_relations";

    private static T Blank<T>() where T : class
    {
        var value = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(value);
        return value;
    }

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
        ?? throw new MissingFieldException(type.FullName, name);

    private static Map NewGame()
    {
        var game = Current.Game = Blank<Game>();
        Field(typeof(Game), "maps").SetValue(game, new List<Map>());
        game.tickManager = Blank<TickManager>();
        var world = Blank<World>();
        world.info = Blank<WorldInfo>();
        Field(typeof(Game), "worldInt").SetValue(game, world);
        Current.ProgramState = ProgramState.Playing;
        var map = Blank<Map>();
        map.uniqueID = 17;
        map.mapPawns = new MapPawns(map);
        game.Maps.Add(map);
        return map;
    }

    private static void Tick(int tick) => Field(typeof(TickManager), "ticksGameInt").SetValue(Find.TickManager, tick);

    private static Pawn AddPawn(Map map, ThingDef race, int id)
    {
        var pawn = Blank<Pawn>();
        pawn.def = race;
        pawn.thingIDNumber = id;
        pawn.Name = new NameSingle("Alex");
        Field(typeof(Thing), "mapIndexOrState").SetValue(pawn, (sbyte)Find.Maps.IndexOf(map));
        // 建立无伤病、无心情需要的 Pawn；只运行关系写入实际会访问的跟踪器。
        pawn.health = Blank<Pawn_HealthTracker>();
        pawn.health.hediffSet = new HediffSet(pawn);
        pawn.needs = Blank<Pawn_NeedsTracker>();
        pawn.relations = new Pawn_RelationsTracker(pawn);
        ((List<Pawn>)map.mapPawns.AllPawnsSpawned).Add(pawn);
        return pawn;
    }

    private static PawnRelationDef Register(string name, Type worker, bool reflexive = false, bool implied = false)
    {
        // 使用同版合并 Def 的方向标记及 worker，注册到内存数据库；不启动 Def 加载流程。
        var def = new PawnRelationDef { defName = name, workerClass = worker, reflexive = reflexive, implied = implied };
        var named = (Dictionary<string, PawnRelationDef>)Field(typeof(DefDatabase<PawnRelationDef>), "defsByName").GetValue(null);
        named.Add(name, def);
        DefDatabase<PawnRelationDef>.AllDefsListForReading.Add(def);
        return def;
    }

    private static void Reject(string label, Action action)
    {
        try { action(); }
        catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException or InvalidOperationException)
        {
            Rejections.Add(label, ex.InnerException.Message);
            Checks.Add(label);
            return;
        }
        throw new InvalidOperationException("应拒绝：" + label);
    }

    internal static void Run(Assembly core)
    {
        var catalog = core.GetType("RimWorldAutoTestHarness.Tools.NativeToolCatalog", true);
        Check("registeredOnce", ((string[])catalog.GetProperty("Names").GetValue(null)).Count(name => name == Tool) == 1);
        var invoke = catalog.GetMethod("InvokeAsync", [typeof(string), typeof(JsonElement)]);
        JsonElement Read(object args)
        {
            var pending = (Task<object>)invoke.Invoke(null, [Tool, JsonSerializer.SerializeToElement(args)]);
            return JsonSerializer.SerializeToElement(pending.GetAwaiter().GetResult());
        }

        Field(typeof(PlayDataLoader), "loadedInt").SetValue(null, true);
        var spouse = Register("Spouse", typeof(PawnRelationWorker_Spouse), reflexive: true);
        var parent = Register("Parent", typeof(PawnRelationWorker_Parent));
        var child = Register("Child", typeof(PawnRelationWorker_Child), implied: true);
        var map = NewGame();
        var race = Blank<ThingDef>();
        race.defName = "Human";
        race.category = ThingCategory.Pawn;
        race.thingClass = typeof(Pawn);
        var source = AddPawn(map, race, 21);
        var partner = AddPawn(map, race, 22);
        var control = AddPawn(map, race, 23);
        var actualParent = AddPawn(map, race, 24);
        string sourceId = source.GetUniqueLoadID(), partnerId = partner.GetUniqueLoadID(), controlId = control.GetUniqueLoadID();
        string parentId = actualParent.GetUniqueLoadID();
        Check("sameNameSameRaceDistinctIds", partner.Name.ToStringFull == control.Name.ToStringFull &&
            ReferenceEquals(partner.def, control.def) && partnerId != controlId);
        Tick(100);
        source.relations.AddDirectRelation(spouse, partner);
        Tick(101);
        source.relations.AddDirectRelation(parent, actualParent);
        Tick(102);
        Check("vanillaWritesTwoForwardOneReverse", source.relations.DirectRelations.Count == 2 &&
            partner.relations.DirectRelations.Count == 1 && control.relations.DirectRelations.Count == 0 &&
            actualParent.relations.DirectRelations.Count == 0);

        JsonElement Sample(string label, string id, string other = null, string filter = null, int limit = 128)
        {
            var value = Samples[label] = Read(new { pawnId = id, otherPawnId = other, defName = filter, limit });
            Check(label + "Scope", value.GetProperty("success").GetBoolean() && value.GetProperty("readOnly").GetBoolean() &&
                Guid.TryParseExact(value.GetProperty("gameId").GetString(), "N", out var gameId) && gameId != Guid.Empty &&
                value.GetProperty("gameTick").GetInt32() == 102 && value.GetProperty("mapId").GetString() == map.GetUniqueLoadID() &&
                value.GetProperty("pawnId").GetString() == id && value.GetProperty("otherPawnId").GetString() == other &&
                value.GetProperty("defName").GetString() == filter && value.GetProperty("limit").GetInt32() == limit);
            return value;
        }
        bool Complete(JsonElement s, int count) => s.GetProperty("complete").GetBoolean() &&
            !s.GetProperty("truncated").GetBoolean() && s.GetProperty("entries").GetArrayLength() == count;
        bool Row(JsonElement row, string id, string other, PawnRelationDef relation, int tick) =>
            row.GetProperty("pawnId").GetString() == id && row.GetProperty("otherPawnId").GetString() == other &&
            row.GetProperty("defName").GetString() == relation.defName && row.GetProperty("reflexive").GetBoolean() == relation.reflexive &&
            row.GetProperty("direction").GetString() == "outgoing" && row.GetProperty("startTicks").GetInt32() == tick;
        bool Single(JsonElement s, string id, string other, PawnRelationDef relation, int tick) =>
            Complete(s, 1) && Row(s.GetProperty("entries")[0], id, other, relation, tick);

        var all = Sample("all", sourceId);
        Check("storedOrderAndTimestamps", Complete(all, 2) &&
            Row(all.GetProperty("entries")[0], sourceId, partnerId, spouse, 100) &&
            Row(all.GetProperty("entries")[1], sourceId, parentId, parent, 101));
        Check("defaultArguments", JsonElement.DeepEquals(all, Read(new { pawnId = sourceId })));
        Check("spouseForward", Single(Sample("spouseForward", sourceId, partnerId, "Spouse"), sourceId, partnerId, spouse, 100));
        Check("spouseReverse", Single(Sample("spouseReverse", partnerId, sourceId, "Spouse"), partnerId, sourceId, spouse, 100));
        Check("parentForward", Single(Sample("parentForward", sourceId, parentId, "Parent"), sourceId, parentId, parent, 101));
        Check("parentReverse", Complete(Sample("parentReverse", parentId, sourceId, "Parent"), 0));
        Check("sameNameMiss", Complete(Sample("sameNameMiss", sourceId, controlId, "Spouse"), 0));
        Check("empty", Complete(Sample("empty", controlId), 0));
        var truncated = Sample("truncatedMiss", sourceId, parentId, "Parent", limit: 1);
        Check("truncatedFilterMiss", !truncated.GetProperty("complete").GetBoolean() && truncated.GetProperty("truncated").GetBoolean() &&
            truncated.GetProperty("scannedCount").GetInt32() == 1 && truncated.GetProperty("entries").GetArrayLength() == 0);
        Check("exactLimit", Complete(Sample("exactLimit", sourceId, limit: 2), 2));
        Check("repeatReadPreservesRows", JsonElement.DeepEquals(all, Read(new { pawnId = sourceId })) &&
            source.relations.DirectRelations.Count == 2 && partner.relations.DirectRelations.Count == 1);
        Reject("impliedDef", () => Read(new { pawnId = parentId, otherPawnId = sourceId, defName = child.defName }));
        Reject("unknownDef", () => Read(new { pawnId = sourceId, defName = "spouse" }));
        Reject("sourceName", () => Read(new { pawnId = "Alex" }));
        Reject("otherName", () => Read(new { pawnId = sourceId, otherPawnId = "Alex" }));
        Reject("unknownSource", () => Read(new { pawnId = "Thing_Human99" }));
        Reject("unknownOther", () => Read(new { pawnId = sourceId, otherPawnId = "Thing_Human99" }));
        Reject("selfPair", () => Read(new { pawnId = sourceId, otherPawnId = sourceId }));
        Reject("zeroLimit", () => Read(new { pawnId = sourceId, limit = 0 }));
        Reject("oversizeLimit", () => Read(new { pawnId = sourceId, limit = int.MaxValue }));

        var roster = (List<Pawn>)map.mapPawns.AllPawnsSpawned;
        var duplicate = AddPawn(map, race, partner.thingIDNumber);
        Reject("ambiguousOther", () => Read(new { pawnId = sourceId, otherPawnId = partnerId }));
        Reject("ambiguousSource", () => Read(new { pawnId = partnerId }));
        roster.Remove(partner);
        Field(typeof(Thing), "mapIndexOrState").SetValue(partner, (sbyte)-1);
        Reject("storedPartnerCollidesWithSpawnedReplacement", () => Read(new { pawnId = sourceId }));
        roster.Remove(duplicate);
        roster.Add(partner);
        Field(typeof(Thing), "mapIndexOrState").SetValue(partner, (sbyte)Find.Maps.IndexOf(map));
        var mirror = partner.relations.DirectRelations.Single();
        partner.relations.DirectRelations.Clear();
        Check("reflexiveFlagNeverCreatesMissingMirror", Complete(Sample("missingMirror", partnerId, sourceId, "Spouse"), 0));
        partner.relations.DirectRelations.Add(mirror);
        roster.Remove(source);
        Reject("notSpawnedInRoster", () => Read(new { pawnId = sourceId }));
        roster.Add(source);
        var tracker = source.relations;
        source.relations = null;
        Reject("missingTracker", () => Read(new { pawnId = sourceId }));
        source.relations = tracker;
        tracker.DirectRelations.Add(null);
        Reject("brokenStoredRow", () => Read(new { pawnId = sourceId }));
        tracker.DirectRelations.RemoveAt(tracker.DirectRelations.Count - 1);
        tracker.DirectRelations.Add(new DirectPawnRelation(child, control, 101));
        Reject("impliedStoredRow", () => Read(new { pawnId = sourceId }));
        tracker.DirectRelations.RemoveAt(tracker.DirectRelations.Count - 1);
        Field(typeof(PlayDataLoader), "loadedInt").SetValue(null, false);
        Reject("unloadedDefs", () => Read(new { pawnId = sourceId, defName = "Spouse" }));
        Field(typeof(PlayDataLoader), "loadedInt").SetValue(null, true);

        string oldGameId = all.GetProperty("gameId").GetString();
        map = NewGame();
        Tick(102);
        AddPawn(map, race, 21);
        var replacement = Sample("newGame", sourceId);
        Check("sameIdNewGameIsEmpty", Complete(replacement, 0) && replacement.GetProperty("gameId").GetString() != oldGameId);
        Current.Game = null;
        Reject("noGame", () => Read(new { pawnId = sourceId }));
    }
}
