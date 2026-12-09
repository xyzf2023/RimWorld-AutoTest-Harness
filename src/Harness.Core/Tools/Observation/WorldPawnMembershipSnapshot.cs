using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorld.Planet;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class WorldPawnMembershipSnapshot
{
    private const int ScanLimit = 65536;
    // 原版 Contains 检查这三份登记。合并属性会改写缓存，还会抹去封存分组。
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly FieldInfo Alive = typeof(WorldPawns).GetField("pawnsAlive", PrivateInstance);
    private static readonly FieldInfo Mothballed = typeof(WorldPawns).GetField("pawnsMothballed", PrivateInstance);
    private static readonly FieldInfo Dead = typeof(WorldPawns).GetField("pawnsDead", PrivateInstance);

    [NativeTool("rimautotest/read_world_pawn_membership", ReadOnly = true)]
    public static object ReadWorldPawnMembership(string pawnId, string expectedGameId = null)
    {
        if (string.IsNullOrWhiteSpace(pawnId) || pawnId != pawnId.Trim() ||
            !pawnId.StartsWith("Thing_", StringComparison.Ordinal) || pawnId.Length <= 7 ||
            pawnId[pawnId.Length - 1] is < '0' or > '9')
            throw new ArgumentException("An exact Pawn load ID is required.", nameof(pawnId));
        var game = Current.Game;
        var world = game?.World;
        string worldId = world?.info?.name;
        if (Current.ProgramState != ProgramState.Playing || string.IsNullOrWhiteSpace(worldId) || LongEventHandler.AnyEventNowOrWaiting)
            throw new InvalidOperationException("A loaded game and world are required.");
        var moment = new SnapshotMoment(game);
        if (expectedGameId != null && expectedGameId != moment.VerifiedGameId())
            throw new InvalidOperationException("The supplied Game identity does not match the current Game.");

        var roster = world.worldPawns;
        Pawn target = null;
        Map targetMap = null;
        string group = null;
        string reason = null;
        int scannedCount = 0;
        bool truncated = false;
        bool? dead = null, spawned = null;
        try
        {
            ReadGroup(Alive, "alive");
            ReadGroup(Mothballed, "mothballed");
            ReadGroup(Dead, "dead");
            // 地图只用于定位同号和读取状态。即使找到同一引用，也不增加世界名册的命中数。
            foreach (var map in game.Maps)
            {
                var mapPawns = map?.mapPawns?.AllPawnsSpawned;
                if (mapPawns == null || map.Disposed)
                    throw new InvalidOperationException("A loaded map Pawn registry is unavailable.");
                foreach (var pawn in mapPawns)
                {
                    if (!Match(pawn)) continue;
                    if (targetMap != null || !ReferenceEquals(pawn.Map, map))
                        throw new InvalidOperationException("The target's spawned map registration is inconsistent.");
                    targetMap = map;
                }
            }
            if (target != null)
            {
                // 先查地图引用；非法地图下标会中止读取，避免 Spawned 报错并把它折算为 false。
                if (!ReferenceEquals(target.Map, targetMap))
                    throw new InvalidOperationException("The target's map and its registration disagree.");
                spawned = target.Spawned;
                if (spawned != (targetMap != null))
                    throw new InvalidOperationException("The target's spawned status and map registration disagree.");
                dead = target.Dead;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 缺少任一数据源或发现身份冲突时，不能将已经看过的条目当成完整结果。
            reason = "Incomplete Pawn observation: " + ex.Message;
        }
        if (!ReferenceEquals(game.World, world) || !ReferenceEquals(world.worldPawns, roster) ||
            world.info?.name != worldId || Current.ProgramState != ProgramState.Playing || LongEventHandler.AnyEventNowOrWaiting)
            throw new InvalidOperationException("The World changed during the observation.");
        bool complete = reason == null;
        bool? contains = complete ? group != null : null;
        return new { success = true, readOnly = true, gameId = moment.VerifiedGameId(), worldId, gameTick = moment.Tick,
            pawnId, scanLimit = ScanLimit, scannedCount, complete, truncated,
            membership = complete ? (group == null ? "absent" : "present") : "unknown",
            contains, group = complete ? group : null, dead = complete ? dead : null, spawned = complete ? spawned : null, reason };

        void ReadGroup(FieldInfo field, string source)
        {
            if (roster == null || field?.GetValue(roster) is not HashSet<Pawn> members)
                throw new InvalidOperationException("World Pawn group unavailable: " + source);
            foreach (var pawn in members)
            {
                if (!Match(pawn)) continue;
                if (group != null)
                    throw new InvalidOperationException("The target is registered in multiple World Pawn groups.");
                group = source;
            }
        }

        bool Match(Pawn pawn)
        {
            // 只有确实还有下一条登记时才算截断。即使先前已命中，仍需排除后续同号替身。
            if (scannedCount == ScanLimit)
            {
                truncated = true;
                throw new InvalidOperationException("The Pawn registration scan limit was exceeded.");
            }
            ++scannedCount;
            if (pawn?.def == null || !pawn.def.HasThingIDNumber || string.IsNullOrWhiteSpace(pawn.def.defName) || pawn.thingIDNumber < 0)
                throw new InvalidOperationException("A Pawn registration has no stable load ID.");
            if (pawn.GetUniqueLoadID() != pawnId) return false;
            if (target != null && !ReferenceEquals(pawn, target))
                throw new InvalidOperationException("Different Pawns share the requested load ID.");
            target = pawn;
            return true;
        }
    }
}
