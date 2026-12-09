using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RimWorld;
using RimWorld.Planet;
using Verse;
using static Program;

internal static class FactionFixture
{
    private const string Tool = "rimautotest/read_faction_relation";
    private static MethodInfo invoke;

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(type.FullName, name);

    private static T Blank<T>() where T : class
    {
        var value = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(value);
        return value;
    }

    private static void NewGame()
    {
        var game = Current.Game = Blank<Game>();
        Field(typeof(Game), "maps").SetValue(game, new List<Map>());
        var world = Blank<World>();
        world.info = Blank<WorldInfo>();
        world.factionManager = new FactionManager();
        world.worldObjects = new WorldObjectsHolder();
        Field(typeof(Game), "worldInt").SetValue(game, world);
        game.tickManager = Blank<TickManager>();
        game.questManager = new QuestManager();
        Current.ProgramState = ProgramState.Playing;
        Field(typeof(TickManager), "ticksGameInt").SetValue(game.tickManager, 123);
    }

    private static Faction AddFaction(int id, FactionDef def)
    {
        var faction = new Faction { loadID = id, def = def, Name = "相同名称" };
        Find.FactionManager.AllFactionsListForReading.Add(faction);
        return faction;
    }

    private static List<FactionRelation> Relations(Faction faction) =>
        (List<FactionRelation>)Field(typeof(Faction), "relations").GetValue(faction);

    private static FactionRelation Edge(Faction from, Faction to, int value, FactionRelationKind kind)
    {
        var edge = new FactionRelation { other = to, baseGoodwill = value, kind = kind };
        Relations(from).Add(edge);
        return edge;
    }

    private static JsonElement Read(string fromId, string toId)
    {
        var task = (Task<object>)invoke.Invoke(null, [Tool, JsonSerializer.SerializeToElement(new { fromId, toId })]);
        return JsonSerializer.SerializeToElement(task.GetAwaiter().GetResult());
    }

    private static JsonElement Sample(string label, Faction from, Faction to, string kind, int baseGoodwill,
        int? effective, bool increase = true, bool decrease = true)
    {
        string fromId = from.GetUniqueLoadID(), toId = to.GetUniqueLoadID();
        var sample = Samples[label] = Read(fromId, toId);
        Check(label + "Scope", sample.GetProperty("success").GetBoolean() && sample.GetProperty("readOnly").GetBoolean() &&
            sample.GetProperty("state").GetString() == "observed" && sample.GetProperty("direction").GetString() == "outgoing" &&
            sample.GetProperty("fromId").GetString() == fromId && sample.GetProperty("toId").GetString() == toId &&
            sample.GetProperty("gameTick").GetInt32() == Find.TickManager.TicksGame &&
            Guid.TryParseExact(sample.GetProperty("gameId").GetString(), "N", out var gameId) && gameId != Guid.Empty);
        Check(label + "Values", sample.GetProperty("kind").GetString() == kind &&
            sample.GetProperty("baseGoodwill").GetInt32() == baseGoodwill &&
            sample.GetProperty("goodwill").Deserialize<int?>() == effective &&
            sample.GetProperty("goodwillState").GetString() == (effective.HasValue ? "known" : "uncached") &&
            sample.GetProperty("canIncrease").GetBoolean() == increase && sample.GetProperty("canDecrease").GetBoolean() == decrease);
        return sample;
    }

    private static void Reject(string label, string fromId, string toId)
    {
        try { Read(fromId, toId); }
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
        Check("registeredOnce", ((string[])catalog.GetProperty("Names").GetValue(null)).Count(x => x == Tool) == 1);
        invoke = catalog.GetMethod("InvokeAsync", [typeof(string), typeof(JsonElement)]);
        NewGame();
        var sharedDef = new FactionDef { defName = "N11Shared" };
        var player = AddFaction(1, new FactionDef { defName = "N11Player", isPlayer = true });
        Field(typeof(FactionManager), "ofPlayer").SetValue(Find.FactionManager, player);
        var first = AddFaction(2, sharedDef);
        var second = AddFaction(3, sharedDef);
        var locked = AddFaction(4, new FactionDef { defName = "N11Permanent", permanentEnemy = true });
        Check("sameNameAndDefDistinctInstances", ReferenceEquals(first.def, second.def) && first.Name == second.Name &&
            first.GetUniqueLoadID() != second.GetUniqueLoadID());
        _ = Edge(player, first, 60, FactionRelationKind.Neutral);
        var reverse = Edge(first, player, 57, FactionRelationKind.Neutral);
        _ = Edge(player, second, -85, FactionRelationKind.Hostile);
        _ = Edge(second, player, -85, FactionRelationKind.Hostile);
        _ = Edge(first, second, 60, FactionRelationKind.Neutral);
        _ = Edge(second, first, 60, FactionRelationKind.Neutral);
        _ = Edge(locked, player, -100, FactionRelationKind.Hostile);

        var cache = (Dictionary<Faction, List<GoodwillSituationManager.CachedSituation>>)Field(
            typeof(GoodwillSituationManager), "cachedData").GetValue(Find.FactionManager.goodwillSituationManager);
        cache[first] = new();
        cache[second] = new();
        cache[locked] = new();
        var initial = Sample("playerToFirst", player, first, "Neutral", 60, 60);
        var back = Sample("firstToPlayer", first, player, "Neutral", 57, 57);
        _ = Sample("playerToSecond", player, second, "Hostile", -85, -85);
        Check("reverseIsNotMirrored", back.GetProperty("baseGoodwill").GetInt32() != initial.GetProperty("baseGoodwill").GetInt32());
        _ = Sample("permanent", locked, player, "Hostile", -100, -100, increase: false, decrease: false);

        // 第三方关系从原版调整入口写入。两步跨过结盟阈值，随后再验证饱和与对照。
        _ = Sample("thirdPartyBefore", first, second, "Neutral", 60, 60);
        Check("vanillaIncreaseUnderThreshold", first.TryAffectGoodwillWith(second, 10, false, false));
        _ = Sample("thirdPartyIncrease", first, second, "Neutral", 70, 70);
        Check("vanillaThreshold", first.TryAffectGoodwillWith(second, 5, false, false));
        _ = Sample("atThreshold", first, second, "Ally", 75, 75);
        _ = Sample("thirdPartyAfter", second, first, "Ally", 75, 75);
        Check("vanillaClamp", first.TryAffectGoodwillWith(second, 60, false, false));
        _ = Sample("atCap", first, second, "Ally", 100, 100);
        var control = Sample("unaffected", player, second, "Hostile", -85, -85);
        Check("differentPairUnchanged", JsonElement.DeepEquals(control, Samples["playerToSecond"]));
        Check("independentReadsOfOriginalPair", JsonElement.DeepEquals(initial, Read("Faction_1", "Faction_2")));

        cache[first] = [new GoodwillSituationManager.CachedSituation { maxGoodwill = 40 }];
        _ = Sample("limited", player, first, "Neutral", 60, 40);
        cache.Remove(first);
        _ = Sample("uncached", player, first, "Neutral", 60, null);
        Check("unknownNeverPopulatesSituationCache", !cache.ContainsKey(first));
        cache[first] = new();

        string playerId = player.GetUniqueLoadID(), firstId = first.GetUniqueLoadID();
        // 只把第二派系聚落放进已载入地图；第一派系的同 Def 和同名不能导致误判。
        var settlement = Blank<Settlement>();
        Field(typeof(WorldObject), "factionInt").SetValue(settlement, second);
        var map = Blank<Map>();
        map.info = new MapInfo { parent = settlement };
        Current.Game.Maps.Add(map);
        _ = Sample("attackedSettlement", player, second, "Hostile", -85, -85, increase: false);
        _ = Sample("attackedSettlementReverse", second, player, "Hostile", -85, -85, increase: false);
        _ = Sample("unrelatedSettlement", player, first, "Neutral", 60, 60);
        var settlementRelation = Relations(second).Single(row => row.other == player);
        settlementRelation.kind = FactionRelationKind.Neutral;
        _ = Sample("settlementReverseNowNeutral", player, second, "Hostile", -85, -85);
        Check("neutralSettlementMatchesVanillaPermission", player.CanChangeGoodwillFor(second, 1));
        Relations(second).Remove(settlementRelation);
        Reject("attackedSettlementMissingReverse", playerId, second.GetUniqueLoadID());
        Check("missingSettlementReverseNotAdded", Relations(second).All(row => row.other != player));
        Relations(second).Add(settlementRelation);
        settlementRelation.kind = FactionRelationKind.Hostile;
        Check("attackedSettlementMatchesVanillaPermission", !player.CanChangeGoodwillFor(second, 1) &&
            player.CanChangeGoodwillFor(second, -1));
        Current.Game.Maps.Remove(map);
        Reject("sourceName", first.Name, playerId);
        Reject("targetDefName", playerId, sharedDef.defName);
        Reject("leadingZero", "Faction_01", firstId);
        Reject("selfPair", firstId, firstId);
        Reject("missingFrom", "Faction_666", firstId);
        Reject("missingTo", playerId, "Faction_666");
        var duplicate = AddFaction(2, sharedDef);
        Reject("ambiguousFrom", firstId, playerId);
        Reject("ambiguousTo", playerId, firstId);
        Find.FactionManager.AllFactionsListForReading.Remove(duplicate);
        var stale = Edge(player, duplicate, 60, FactionRelationKind.Neutral);
        Reject("staleTargetReference", playerId, firstId);
        Relations(player).Remove(stale);
        reverse.kind = (FactionRelationKind)99;
        Reject("unknownKind", firstId, playerId);
        reverse.kind = FactionRelationKind.Neutral;
        Relations(first).Add(reverse);
        Reject("duplicateEdge", firstId, playerId);
        Relations(first).Remove(reverse);
        Relations(first).Remove(reverse);
        int count = Relations(first).Count;
        Reject("missingEdge", firstId, playerId);
        Reject("missingEdgeRepeat", firstId, playerId);
        Check("missingEdgeNeverCreatesOrBorrowsMirror", Relations(first).Count == count &&
            JsonElement.DeepEquals(initial, Read(playerId, firstId)));
        Relations(first).Add(reverse);

        // 通过玩家外交调整入口施加同额增益，验证尚未结盟；真实赠礼仍待实机。
        Check("vanillaPlayerIncreaseUnderThreshold", player.TryAffectGoodwillWith(first, 10, false, false));
        _ = Sample("afterGift", player, first, "Neutral", 70, 70);
        Check("playerChangePreservesOtherPair", JsonElement.DeepEquals(control, Read(playerId, second.GetUniqueLoadID())));
        Current.Game = null;
        Reject("noGame", playerId, firstId);
    }
}
