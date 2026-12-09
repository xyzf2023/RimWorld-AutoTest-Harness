using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Cases;

/// <summary>单个玩家家园的财富样本。</summary>
/// <param name="MapId">所属地图的稳定标识。</param>
/// <param name="Wealth">该家园地图的财富值。</param>
public sealed record PlayerHomeWealth(string MapId, double Wealth);

/// <summary>玩家总财富及逐家园明细的同次采样结果。</summary>
/// <param name="TicksGame">采样时的游戏 tick。</param>
/// <param name="PlayerWealth">原版汇总的玩家总财富。</param>
/// <param name="ForcedRecount">是否在采样前强制重计家园财富。</param>
/// <param name="Maps">逐家园地图的财富明细。</param>
/// <param name="MapId">所属地图的稳定标识。</param>
/// <param name="MapWealth">指定地图的财富；未指定地图时为空。</param>
public sealed record PlayerWealthSnapshot(
    int TicksGame, double PlayerWealth, bool ForcedRecount, PlayerHomeWealth[] Maps,
    string MapId, double? MapWealth)
{
    /// <summary>表示采样或移除已成功完成。</summary>
    public bool Success => true;
}

/// <summary>测试拥有的物资堆叠及其位置。</summary>
/// <param name="ThingId">物品实例的稳定标识。</param>
/// <param name="X">地图格子的横坐标。</param>
/// <param name="Z">地图格子的纵坐标。</param>
/// <param name="StackCount">堆叠数量。</param>
public sealed record PlayerWealthStack(string ThingId, int X, int Z, int StackCount);

/// <summary>将玩家总财富布置到目标区间的结果，保留最接近目标的尝试证据。</summary>
/// <param name="FixtureId">测试资源布置的唯一标识，用于精确移除。</param>
/// <param name="MapId">所属地图的稳定标识。</param>
/// <param name="DefName">使用的 Def 名称。</param>
/// <param name="MinWealth">玩家总财富目标闭区间的下限。</param>
/// <param name="MaxWealth">玩家总财富目标闭区间的上限。</param>
/// <param name="Before">操作前的财富快照。</param>
/// <param name="After">操作后的财富快照。</param>
/// <param name="ClosestQuantity">搜索过程中最接近目标区间的物资数量。</param>
/// <param name="ClosestWealth">搜索过程中最接近目标区间的玩家财富。</param>
/// <param name="ClosestTargetDelta">最接近目标值到目标闭区间的有符号距离。</param>
/// <param name="Stacks">本次布置拥有的物资堆叠。</param>
/// <param name="Error">失败原因；成功时为空。</param>
public sealed record PlayerWealthFixtureResult(
    string FixtureId, string MapId, string DefName, double MinWealth, double MaxWealth,
    PlayerWealthSnapshot Before, PlayerWealthSnapshot After,
    long ClosestQuantity, double ClosestWealth, double ClosestTargetDelta,
    PlayerWealthStack[] Stacks, string Error)
{
    /// <summary>布置是否成功，成功时没有错误说明。</summary>
    public bool Success => Error == null;
    /// <summary>操作后减去操作前的玩家总财富差值。</summary>
    public double WealthDelta => After.PlayerWealth - Before.PlayerWealth;
    /// <summary>操作后财富到目标闭区间的有符号距离，区间内为零。</summary>
    public double TargetDelta => After.PlayerWealth - Math.Clamp(After.PlayerWealth, MinWealth, MaxWealth);
}

/// <summary>移除测试财富物资后的结果。</summary>
/// <param name="FixtureId">测试资源布置的唯一标识，用于精确移除。</param>
/// <param name="MapId">所属地图的稳定标识。</param>
/// <param name="DefName">使用的 Def 名称。</param>
/// <param name="RemovedStacks">本次实际移除的测试物资堆叠。</param>
/// <param name="Before">操作前的财富快照。</param>
/// <param name="After">操作后的财富快照。</param>
public sealed record PlayerWealthRemovalResult(
    string FixtureId, string MapId, string DefName, PlayerWealthStack[] RemovedStacks,
    PlayerWealthSnapshot Before, PlayerWealthSnapshot After)
{
    /// <summary>表示采样或移除已成功完成。</summary>
    public bool Success => true;
    /// <summary>操作后减去操作前的玩家总财富差值。</summary>
    public double WealthDelta => After.PlayerWealth - Before.PlayerWealth;
}

/// <summary>在游戏主线程查询原版玩家财富，或用测试拥有的物资布置财富边界。</summary>
public static class PlayerWealthFixture
{
    private const int MaxCells = 4096;

    private sealed record OwnedStack(Thing Thing, PlayerWealthStack Snapshot)
    {
        public bool Removed { get; set; }
    }
    private sealed record Fixture(Map Map, string MapId, string DefName, OwnedStack[] Stacks);

    private static readonly ConditionalWeakTable<Game, Dictionary<string, Fixture>> Fixtures = new();

    /// <summary>读取已加载家园的原版财富，不推进游戏时间。</summary>
    public static PlayerWealthSnapshot Read(bool forceRecount = false, string mapId = null)
    {
        RequireGame();
        Map[] homes = Find.Maps.Where(map => map.IsPlayerHome).ToArray();
        int selected = mapId == null ? -1 : Array.FindIndex(homes, map => map.GetUniqueLoadID() == mapId);
        if (mapId != null && selected < 0)
            throw new ArgumentException($"'{mapId}' is not a loaded player home map.", nameof(mapId));
        if (forceRecount)
        {
            // 原版会由来源家园归集附属地图的财富，按家园重计即可。
            foreach (Map home in homes)
                home.wealthWatcher.ForceRecount();
        }

        float total = WealthUtility.PlayerWealth;
        var maps = homes.Select(map => new PlayerHomeWealth(map.GetUniqueLoadID(), map.wealthWatcher.WealthTotal)).ToArray();
        if (!float.IsFinite(total) || maps.Any(map => !double.IsFinite(map.Wealth)))
            throw new InvalidOperationException("The game returned a non-finite wealth value.");
        return new PlayerWealthSnapshot(Find.TickManager.TicksGame, total, forceRecount, maps,
            mapId, selected >= 0 ? maps[selected].Wealth : null);
    }

    /// <summary>在显式指定的家园矩形内添加物资，使玩家总财富进入闭区间。</summary>
    public static PlayerWealthFixtureResult Arrange(
        string mapId, string defName, double minWealth, double maxWealth,
        int x, int z, int width = 1, int height = 1,
        AutoTestCaseContext caseContext = null, CancellationToken cancellationToken = default)
    {
        Game game = RequireGame(paused: true);
        if (!double.IsFinite(minWealth) || !double.IsFinite(maxWealth) || minWealth < 0 || maxWealth < minWealth)
            throw new ArgumentException("Expected finite wealth bounds with 0 <= minWealth <= maxWealth.");
        if (string.IsNullOrWhiteSpace(mapId) || string.IsNullOrWhiteSpace(defName))
            throw new ArgumentException("mapId and defName are required.");

        Map map = Find.Maps.FirstOrDefault(candidate => candidate.GetUniqueLoadID() == mapId);
        if (map == null || !map.IsPlayerHome)
            throw new ArgumentException($"'{mapId}' is not a loaded player home map.", nameof(mapId));

        ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
        if (def == null || def.category != ThingCategory.Item || !def.EverHaulable || !def.destroyable ||
            def.size.x != 1 || def.size.z != 1 || def.stackLimit < 1)
        {
            throw new ArgumentException(
                $"'{defName}' must be the defName of a destroyable, haulable single-cell item with a positive stack limit.", nameof(defName));
        }

        if (width < 1 || height < 1 || (long)width * height > MaxCells ||
            x < 0 || z < 0 || (long)x + width > map.Size.x || (long)z + height > map.Size.z)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"Expected an in-bounds rectangle of 1 to {MaxCells} cells.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        PlayerWealthSnapshot before = Read(forceRecount: true, mapId: mapId);
        double closestWealth = before.PlayerWealth;
        long closestQuantity = 0;
        double closestDelta = TargetDelta(closestWealth, minWealth, maxWealth);
        if (closestDelta == 0)
            return Register(game, map, defName, minWealth, maxWealth, before, before,
                closestQuantity, Array.Empty<Thing>(), caseContext);
        if (closestDelta > 0)
            return new PlayerWealthFixtureResult(null, mapId, defName, minWealth, maxWealth,
                before, before, closestQuantity, closestWealth, closestDelta, Array.Empty<PlayerWealthStack>(),
                "The baseline exceeds maxWealth. Remove a prior wealth fixture or restore a lower baseline before arranging.");

        var cells = new List<IntVec3>();
        foreach (IntVec3 cell in new CellRect(x, z, width, height).Cells)
        {
            if (cell.GetThingList(map).Count == 0 && cell.Standable(map) && !cell.Fogged(map) &&
                def.CanSpawnAt(cell, Rot4.North, map))
                cells.Add(cell);
        }

        var spawned = new List<Thing>();
        var stuff = def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null;
        if (def.MadeFromStuff && stuff == null)
            throw new InvalidOperationException($"No default stuff is available for '{defName}'.");

        try
        {
            long low = 1;
            long high = (long)cells.Count * def.stackLimit;
            // 单价只用于估算首次尝试数量，后续取舍和成功条件都使用原版实际读数。
            float estimate = def.GetStatValueAbstract(StatDefOf.MarketValue, stuff);
            long quantity = float.IsFinite(estimate) && estimate > 0f && high > 0
                ? (long)Math.Clamp(Math.Ceiling((minWealth - before.PlayerWealth) / estimate), 1d, high)
                : low;
            while (low <= high)
            {
                ApplyQuantity(quantity, def, stuff, map, cells, spawned, cancellationToken);
                PlayerWealthSnapshot observed = Read(forceRecount: true, mapId: mapId);
                double delta = TargetDelta(observed.PlayerWealth, minWealth, maxWealth);
                if (Math.Abs(delta) < Math.Abs(closestDelta))
                {
                    closestQuantity = quantity;
                    closestWealth = observed.PlayerWealth;
                    closestDelta = delta;
                }

                if (delta == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return Register(game, map, defName, minWealth, maxWealth, before, observed,
                        quantity, spawned, caseContext);
                }

                if (delta < 0)
                    low = quantity + 1;
                else
                    high = quantity - 1;
                quantity = low + (high - low) / 2;
            }
        }
        catch (Exception failure)
        {
            try
            {
                ClearAttempt(spawned, mapId);
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("Wealth arrangement and rollback both failed.", failure, cleanupFailure);
            }
            throw;
        }

        PlayerWealthSnapshot after = ClearAttempt(spawned, mapId) ?? before;
        return new PlayerWealthFixtureResult(null, mapId, defName, minWealth, maxWealth,
            before, after, closestQuantity, closestWealth, closestDelta, Array.Empty<PlayerWealthStack>(),
            "The available cells and item quantities could not produce an observed wealth inside the requested range.");
    }

    /// <summary>撤回当前游戏内仍保持原位置和数量的同一批造景物品。</summary>
    public static PlayerWealthRemovalResult Remove(string fixtureId)
    {
        Game game = RequireGame(paused: true);
        if (string.IsNullOrWhiteSpace(fixtureId) || !Fixtures.TryGetValue(game, out var ledger) ||
            !ledger.TryGetValue(fixtureId, out Fixture fixture))
            throw new ArgumentException("Unknown player wealth fixture in the current game.", nameof(fixtureId));
        return RemoveRegistered(fixtureId, ledger, fixture);
    }

    private static PlayerWealthFixtureResult Register(Game game, Map map, string defName, double minWealth, double maxWealth,
        PlayerWealthSnapshot before, PlayerWealthSnapshot after, long quantity, IEnumerable<Thing> things, AutoTestCaseContext caseContext)
    {
        string fixtureId = Guid.NewGuid().ToString("N");
        string mapId = map.GetUniqueLoadID();
        var owned = things.Select(thing => new OwnedStack(thing,
            new PlayerWealthStack(thing.GetUniqueLoadID(), thing.Position.x, thing.Position.z, thing.stackCount))).ToArray();
        var result = new PlayerWealthFixtureResult(fixtureId, mapId, defName, minWealth, maxWealth, before, after,
            quantity, after.PlayerWealth, 0, owned.Select(stack => stack.Snapshot).ToArray(), null);
        var ledger = Fixtures.GetOrCreateValue(game);
        var fixture = new Fixture(map, mapId, defName, owned);
        ledger.Add(fixtureId, fixture);
        try
        {
            caseContext?.RegisterCleanup(() =>
            {
                if (ReferenceEquals(Current.Game, game) && ledger.ContainsKey(fixtureId))
                    RemoveRegistered(fixtureId, ledger, fixture);
            });
        }
        catch
        {
            ledger.Remove(fixtureId);
            throw;
        }
        return result;
    }

    private static PlayerWealthRemovalResult RemoveRegistered(string fixtureId, Dictionary<string, Fixture> ledger, Fixture fixture)
    {
        if (!Find.Maps.Contains(fixture.Map))
            throw new InvalidOperationException($"Wealth fixture map '{fixture.MapId}' is no longer loaded.");

        foreach (OwnedStack stack in fixture.Stacks)
        {
            if (!stack.Removed) VerifyOwnedStack(fixture, stack);
        }

        PlayerWealthSnapshot before = Read(forceRecount: true, mapId: fixture.MapId);
        foreach (OwnedStack stack in fixture.Stacks)
        {
            if (stack.Removed) continue;
            VerifyOwnedStack(fixture, stack);
            try
            {
                Destroy(stack.Thing);
            }
            finally
            {
                stack.Removed = stack.Thing.Destroyed;
            }
        }
        PlayerWealthSnapshot after = fixture.Stacks.Length == 0 ? before : Read(forceRecount: true, mapId: fixture.MapId);
        ledger.Remove(fixtureId);
        return new PlayerWealthRemovalResult(fixtureId, fixture.MapId, fixture.DefName,
            fixture.Stacks.Select(stack => stack.Snapshot).ToArray(), before, after);
    }

    private static void VerifyOwnedStack(Fixture fixture, OwnedStack stack)
    {
        Thing thing = stack.Thing;
        if (!thing.Spawned || thing.Map != fixture.Map || thing.Position.x != stack.Snapshot.X ||
            thing.Position.z != stack.Snapshot.Z || thing.stackCount != stack.Snapshot.StackCount ||
            thing.def.defName != fixture.DefName)
        {
            throw new InvalidOperationException($"Wealth fixture stack '{stack.Snapshot.ThingId}' is missing, moved, or changed quantity.");
        }
    }

    private static void ApplyQuantity(long quantity, ThingDef def, ThingDef stuff, Map map,
        List<IntVec3> cells, List<Thing> spawned, CancellationToken cancellationToken)
    {
        int stackLimit = def.stackLimit;
        int needed = (int)((quantity + stackLimit - 1) / stackLimit);
        for (int i = spawned.Count - 1; i >= needed; i--)
        {
            Destroy(spawned[i]);
            spawned.RemoveAt(i);
        }

        for (int i = 0; i < needed; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = (int)Math.Min(stackLimit, quantity - (long)i * stackLimit);
            if (i < spawned.Count)
            {
                spawned[i].stackCount = count;
                continue;
            }

            IntVec3 cell = cells[i];
            // 原版生成物品可能把同格物品移走。落地前重查空格，避免触碰现有对象。
            if (cell.GetThingList(map).Count != 0)
                throw new InvalidOperationException($"Wealth fixture cell {cell} became occupied.");
            Thing thing = ThingMaker.MakeThing(def, stuff);
            spawned.Add(thing);
            thing.stackCount = count;
            Thing placed = GenSpawn.Spawn(thing, cell, map);
            if (placed != thing || !thing.Spawned || thing.Map != map || thing.Position != cell || thing.stackCount != count)
                throw new InvalidOperationException($"Could not place and verify wealth fixture stack at {cell}.");
            // 造景物料只用于计价，尽可能避免测试推进期间被殖民者搬运或合并。
            thing.TrySetForbidden(true);
        }
    }

    private static PlayerWealthSnapshot ClearAttempt(List<Thing> spawned, string mapId)
    {
        if (spawned.Count == 0) return null;
        List<Exception> failures = null;
        for (int i = spawned.Count - 1; i >= 0; i--)
        {
            try
            {
                Destroy(spawned[i]);
            }
            catch (Exception ex)
            {
                (failures ??= new List<Exception>()).Add(ex);
            }
        }
        if (failures != null)
            throw new AggregateException("Could not roll back all wealth fixture stacks.", failures);
        return Read(forceRecount: true, mapId: mapId);
    }

    private static void Destroy(Thing thing)
    {
        if (!thing.Destroyed) thing.Destroy(DestroyMode.Vanish);
        if (!thing.Destroyed)
            throw new InvalidOperationException($"Could not destroy wealth fixture stack '{thing.GetUniqueLoadID()}'.");
    }

    private static Game RequireGame(bool paused = false)
    {
        Game game = Current.Game;
        if (game == null || Current.ProgramState != ProgramState.Playing || Find.TickManager == null)
            throw new InvalidOperationException("Player wealth requires a running game.");
        if (paused && !Find.TickManager.Paused)
            throw new InvalidOperationException("Pause the game before changing a player wealth fixture.");
        return game;
    }

    private static double TargetDelta(double wealth, double minWealth, double maxWealth) =>
        wealth - Math.Clamp(wealth, minWealth, maxWealth);
}
