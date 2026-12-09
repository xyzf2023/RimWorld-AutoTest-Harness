using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class DirectPawnRelationsSnapshot
{
    [NativeTool("rimautotest/read_direct_pawn_relations", ReadOnly = true)]
    public static object ReadDirectPawnRelations(string pawnId, string otherPawnId = null, string defName = null, int limit = 128)
    {
        if (limit is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(limit), "limit must be 1..1024.");
        RequireSelector(pawnId, nameof(pawnId));
        if (otherPawnId != null) RequireSelector(otherPawnId, nameof(otherPawnId));
        if (otherPawnId == pawnId) throw new ArgumentException("A direct relation requires two different Pawns.");
        if (defName != null) RequireSelector(defName, nameof(defName));

        PawnObservationTarget.RequireGame();
        if (!PlayDataLoader.Loaded || LongEventHandler.AnyEventNowOrWaiting)
            throw new InvalidOperationException("A loaded game and runtime Def database are required.");
        var game = Current.Game;
        var moment = new SnapshotMoment(game);
        var pawnsById = IndexSpawnedPawns(game);
        Pawn source = ResolveSpawned(pawnId);
        Pawn selectedOther = otherPawnId == null ? null : ResolveSpawned(otherPawnId);
        var sourceMap = source.Map;
        string mapId = sourceMap.GetUniqueLoadID();
        if (!ReferenceEquals(SceneIdentity.FindLoadedMap(mapId, out _), sourceMap))
            throw new InvalidOperationException("The source map has no unique loaded identity.");

        var defs = new Dictionary<string, PawnRelationDef>(StringComparer.Ordinal);
        PawnRelationDef selectedDef = defName == null ? null : DirectDef(defName);
        var relations = source.relations?.DirectRelations ??
            throw new InvalidOperationException("Direct relation records are unavailable for the source Pawn.");
        int count = relations.Count;
        int scannedCount = Math.Min(count, limit);
        var entries = new List<object>();
        var seen = new HashSet<(string OtherId, string DefName)>();
        // 上限约束实际扫描量；前缀内无匹配且仍有后续行时，不能证明关系不存在。
        for (int i = 0; i < scannedCount; i++)
        {
            var relation = relations[i];
            var other = relation?.otherPawn;
            string actualDef = relation?.def?.defName;
            if (!HasIdentity(other) || string.IsNullOrWhiteSpace(actualDef) ||
                !ReferenceEquals(DirectDef(actualDef), relation.def))
                throw new InvalidOperationException("A stored direct relation has an invalid Pawn or Def reference.");
            string actualOtherId = other.GetUniqueLoadID();
            if (actualOtherId == pawnId)
                throw new InvalidOperationException("A direct relation points to its source Pawn ID.");
            pawnsById.TryGetValue(actualOtherId, out var previous);
            pawnsById[actualOtherId] = PawnObservationTarget.VerifyIdentity(actualOtherId, previous, other);
            if (!seen.Add((actualOtherId, actualDef)))
                throw new InvalidOperationException("Duplicate direct relation for the same pair and Def.");
            if ((selectedOther != null && !ReferenceEquals(selectedOther, other)) ||
                (selectedDef != null && !ReferenceEquals(selectedDef, relation.def))) continue;

            // 只输出源 tracker 中的实边；反身标记来自定义，不替对方构造反向行。
            entries.Add(new { pawnId, otherPawnId = actualOtherId, defName = actualDef,
                startTicks = relation.startTicks, direction = "outgoing", reflexive = relation.def.reflexive });
        }
        if (!ReferenceEquals(source.relations?.DirectRelations, relations) || relations.Count != count ||
            !ReferenceEquals(source.Map, sourceMap))
            throw new InvalidOperationException("Direct relation records or source map changed during observation.");
        return new { success = true, readOnly = true, gameId = moment.VerifiedGameId(), gameTick = moment.Tick,
            mapId, pawnId, otherPawnId, defName, limit, scannedCount, complete = count == scannedCount,
            truncated = count > scannedCount, entries };

        Pawn ResolveSpawned(string id) => pawnsById.TryGetValue(id, out var pawn) ? pawn :
            throw new InvalidOperationException("Pawn '" + id + "' is not spawned on a loaded map.");

        PawnRelationDef DirectDef(string name)
        {
            if (defs.TryGetValue(name, out var def)) return def;
            var lookup = LoadedDefSnapshot.Lookup<PawnRelationDef>(name);
            if (lookup.status != "found" || lookup.def is not PawnRelationDef registered || registered.implied)
                throw new InvalidOperationException("Expected a uniquely registered, non-implied PawnRelationDef: " + name);
            return defs[name] = registered;
        }
    }

    private static bool HasIdentity(Pawn pawn) => pawn != null && !pawn.Destroyed &&
        pawn.thingIDNumber >= 0 && pawn.def?.HasThingIDNumber == true && !string.IsNullOrWhiteSpace(pawn.def.defName);

    private static Dictionary<string, Pawn> IndexSpawnedPawns(Game game)
    {
        var result = new Dictionary<string, Pawn>(StringComparer.Ordinal);
        foreach (var map in game.Maps)
        {
            if (map == null || map.Disposed || map.mapPawns?.AllPawnsSpawned == null)
                throw new InvalidOperationException("A loaded map Pawn registry is unavailable.");
            foreach (var pawn in map.mapPawns.AllPawnsSpawned)
            {
                if (!HasIdentity(pawn) || !pawn.Spawned || !ReferenceEquals(pawn.Map, map))
                    throw new InvalidOperationException("Invalid spawned Pawn registration.");
                string id = pawn.GetUniqueLoadID();
                result.TryGetValue(id, out var previous);
                result[id] = PawnObservationTarget.VerifyIdentity(id, previous, pawn);
            }
        }
        return result;
    }

    private static void RequireSelector(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value != value.Trim())
            throw new ArgumentException("Expected an exact nonblank selector.", name);
    }
}
