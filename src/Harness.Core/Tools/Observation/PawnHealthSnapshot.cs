using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    /// <summary>按健康状态 Def 和身体部位聚合的角色健康记录。</summary>
    /// <param name="DefName">健康状态的 Hediff Def 名称。</param>
    /// <param name="BodyPartIndex">BodyDef 中的身体部位索引；空值表示全身。</param>
    /// <param name="BodyPartDefName">身体部位的 Def 名称；全身状态时为空。</param>
    /// <param name="BodyPartLabel">身体部位的显示名称。</param>
    /// <param name="Count">同一 Def 与身体部位上的实例数量。</param>
    public sealed record PawnHealthEntry(
        [property: JsonPropertyName("defName")] string DefName,
        [property: JsonPropertyName("bodyPartIndex")] int? BodyPartIndex,
        [property: JsonPropertyName("bodyPartDefName")] string BodyPartDefName,
        [property: JsonPropertyName("bodyPartLabel")] string BodyPartLabel,
        [property: JsonPropertyName("count")] int Count)
    {
        /// <summary>该健康状态是否作用于全身。</summary>
        [JsonPropertyName("wholeBody")]
        public bool WholeBody => !BodyPartIndex.HasValue;

        internal (string DefName, int? PartIndex) Key => (DefName, BodyPartIndex);
    }

    /// <summary>同一游戏 tick 采样的角色身份与健康状态，供 C# 用例和原生工具共用。</summary>
    /// <param name="PawnId">角色实例的稳定标识。</param>
    /// <param name="MapId">采样地图的稳定标识。</param>
    /// <param name="RaceDefName">角色种族的 ThingDef 名称。</param>
    /// <param name="PawnKindDefName">角色种类的 Def 名称。</param>
    /// <param name="BodyDefName">角色身体结构的 Def 名称。</param>
    /// <param name="FactionId">所属派系实例的稳定标识。</param>
    /// <param name="FactionDefName">所属派系类型的 Def 名称。</param>
    /// <param name="HostileToPlayer">角色所属派系是否敌对玩家。</param>
    /// <param name="LordId">所属领主组的稳定标识；不存在时为空。</param>
    /// <param name="Spawned">采样时角色是否位于地图中。</param>
    /// <param name="Dead">采样时角色是否死亡。</param>
    /// <param name="GameTick">采样时的游戏 tick。</param>
    /// <param name="WorldSeed">采样世界的种子字符串。</param>
    /// <param name="WorldPersistentRandomValue">采样世界的持久随机标识值。</param>
    /// <param name="TotalCount">筛选前健康状态实例的总数。</param>
    /// <param name="Hediffs">按 Def 与身体部位聚合的健康状态记录。</param>
    public sealed record PawnHealthSnapshot(
        [property: JsonPropertyName("pawnId")] string PawnId,
        [property: JsonPropertyName("mapId")] string MapId,
        [property: JsonPropertyName("raceDefName")] string RaceDefName,
        [property: JsonPropertyName("pawnKindDefName")] string PawnKindDefName,
        [property: JsonPropertyName("bodyDefName")] string BodyDefName,
        [property: JsonPropertyName("factionId")] string FactionId,
        [property: JsonPropertyName("factionDefName")] string FactionDefName,
        [property: JsonPropertyName("hostileToPlayer")] bool HostileToPlayer,
        [property: JsonPropertyName("lordId")] string LordId,
        [property: JsonPropertyName("spawned")] bool Spawned,
        [property: JsonPropertyName("dead")] bool Dead,
        [property: JsonPropertyName("gameTick")] int GameTick,
        [property: JsonPropertyName("worldSeed")] string WorldSeed,
        [property: JsonPropertyName("worldPersistentRandomValue")] int WorldPersistentRandomValue,
        [property: JsonPropertyName("totalCount")] int TotalCount,
        [property: JsonPropertyName("hediffs")] IReadOnlyList<PawnHealthEntry> Hediffs)
    {
        /// <summary>聚合记录数与可选实例明细数的默认返回上限。</summary>
        public const int DefaultMaxEntries = 256;
        /// <summary>聚合记录数与可选实例明细数允许请求的最大上限。</summary>
        public const int MaximumEntries = 1024;

        /// <summary>采样时游戏实例的身份标识。</summary>
        [JsonPropertyName("gameId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string GameId { get; init; }

        /// <summary>可选的逐实例健康证据；未请求实例明细时为空。</summary>
        [JsonPropertyName("instances"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<PawnHediffInstance> Instances { get; init; }

        /// <summary>实例明细是否截断；未请求实例明细时为空。</summary>
        [JsonPropertyName("instancesTruncated"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? InstancesTruncated => Instances == null ? null : Instances.Count < TotalCount;

        /// <summary>表示健康快照已成功取得。</summary>
        [JsonPropertyName("success")]
        public bool Success => true;

        /// <summary>该操作只读取健康状态，不修改角色。</summary>
        [JsonPropertyName("readOnly")]
        public bool ReadOnly => true;

        /// <summary>实际返回的聚合记录所代表的实例数量。</summary>
        [JsonPropertyName("returnedCount")]
        public int ReturnedCount => Hediffs.Sum(entry => entry.Count);

        /// <summary>聚合证据是否因返回上限而截断。</summary>
        [JsonPropertyName("truncated")]
        public bool Truncated => TotalCount > ReturnedCount;

        /// <summary>按稳定标识重新查找角色并采样聚合证据，支持夹具中尚未入图的角色，可限定所属地图。</summary>
        public static PawnHealthSnapshot Capture(string pawnId, string mapId = null, int maxEntries = DefaultMaxEntries)
            => Capture(pawnId, mapId, maxEntries, false);

        /// <summary>按角色稳定标识采样健康证据，并显式选择是否包含逐实例明细。</summary>
        public static PawnHealthSnapshot Capture(string pawnId, string mapId, int maxEntries, bool includeInstances)
        {
            var moment = new SnapshotMoment(Current.Game);
            return CaptureResolved(PawnObservationTarget.Resolve(pawnId, mapId), maxEntries, includeInstances, moment);
        }

        /// <summary>对指定角色采样健康聚合证据，限制不同 Hediff 与身体部位组合的记录数。</summary>
        public static PawnHealthSnapshot Capture(Pawn pawn, int maxEntries = DefaultMaxEntries)
            => Capture(pawn, maxEntries, false);

        /// <summary>对指定角色采样健康证据，并显式选择是否包含逐实例明细。</summary>
        public static PawnHealthSnapshot Capture(Pawn pawn, int maxEntries, bool includeInstances)
        {
            ArgumentNullException.ThrowIfNull(pawn);
            var moment = new SnapshotMoment(Current.Game);
            if (!ReferenceEquals(PawnObservationTarget.Resolve(pawn.GetUniqueLoadID(), null), pawn))
                throw new InvalidOperationException("Pawn reference does not belong to the active Game.");
            return CaptureResolved(pawn, maxEntries, includeInstances, moment);
        }

        private static PawnHealthSnapshot CaptureResolved(Pawn pawn, int maxEntries, bool includeInstances, SnapshotMoment moment)
        {
            if (maxEntries < 1 || maxEntries > MaximumEntries)
                throw new ArgumentOutOfRangeException(nameof(maxEntries), "maxEntries must be 1.." + MaximumEntries + ".");

            List<Hediff> hediffs = ReadHediffs(pawn);
            BodyDef body = pawn.RaceProps?.body;
            if (body == null)
                throw new InvalidOperationException("Pawn '" + pawn.GetUniqueLoadID() + "' has no BodyDef.");
            Faction player = Faction.OfPlayer;
            if (player == null)
                throw new InvalidOperationException("The current game has no player faction.");

            var rows = new Dictionary<(string DefName, int? PartIndex), PawnHealthEntry>();
            var instances = includeInstances ? new List<PawnHediffInstance>() : null;
            string pawnId = pawn.GetUniqueLoadID();
            int tick = moment.Tick;
            foreach (Hediff hediff in hediffs)
            {
                var key = ReadKey(hediff, body);
                if (instances != null && instances.Count < maxEntries)
                    instances.Add(PawnHediffInstance.Read(pawn, pawnId, hediff, key.PartIndex, tick));
                if (rows.TryGetValue(key, out PawnHealthEntry row))
                    rows[key] = row with { Count = row.Count + 1 };
                else if (rows.Count < maxEntries)
                    rows.Add(key, new PawnHealthEntry(key.DefName, key.PartIndex, hediff.Part?.def.defName, hediff.Part?.Label, 1));
            }

            return new PawnHealthSnapshot(
                pawnId, pawn.MapHeld?.GetUniqueLoadID(), pawn.def.defName, pawn.kindDef?.defName,
                body.defName, pawn.Faction?.GetUniqueLoadID(), pawn.Faction?.def.defName,
                pawn.HostileTo(player), pawn.GetLord()?.GetUniqueLoadID(), pawn.Spawned, pawn.Dead,
                tick, Find.World.info.seedString, Find.World.info.persistentRandomValue,
                hediffs.Count, Sorted(rows.Values))
            {
                Instances = instances?.AsReadOnly(),
                GameId = moment.VerifiedGameId()
            };
        }

        /// <summary>从完整快照筛选健康状态实例；要求唯一时，缺失或多义结果均抛出异常。</summary>
        public PawnHediffSelection ReadInstances(string defName = null, string part = null, string hediffId = null,
            bool requireUnique = false)
        {
            RequireComplete();
            if ((defName != null && string.IsNullOrWhiteSpace(defName)) ||
                (hediffId != null && string.IsNullOrWhiteSpace(hediffId)))
                throw new ArgumentException("Hediff selectors must not be blank.");
            int? partIndex = PawnHealthEvidence.ParsePart(part);
            var matches = RequireInstances().Where(row => (defName == null || row.DefName == defName) &&
                (part == null || row.BodyPartIndex == partIndex) && (hediffId == null || row.HediffId == hediffId)).ToArray();
            if (requireUnique && matches.Length != 1)
                throw new InvalidOperationException(matches.Length == 0 ? "Hediff instance missing on " + PawnId + "."
                    : "Ambiguous Hediff instances on " + PawnId + ": " + string.Join(", ", matches.Select(row => row.HediffId)));
            return new PawnHediffSelection(PawnId, GameTick, matches);
        }

        internal IReadOnlyList<PawnHediffInstance> RequireInstances()
        {
            if (Instances == null)
                throw new InvalidOperationException("Hediff instance details were not requested.");
            if (Instances.Count != TotalCount || Instances.Count > MaximumEntries)
                throw new InvalidOperationException("Incomplete Hediff instance details for " + PawnId + ".");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var counts = Hediffs.ToDictionary(row => (row.DefName, row.BodyPartIndex, row.BodyPartDefName), row => row.Count);
            foreach (PawnHediffInstance row in Instances)
            {
                if (row == null || row.PawnId != PawnId || row.GameTick != GameTick || string.IsNullOrWhiteSpace(row.HediffId)
                    || !ids.Add(row.HediffId) || !float.IsFinite(row.Severity) ||
                    (row.TimerType != null && string.IsNullOrWhiteSpace(row.TimerType)) ||
                    row.HasDisappearTimer != row.TotalTicks.HasValue || row.HasDisappearTimer != row.RemainingTicks.HasValue)
                    throw new ArgumentException("Invalid or duplicate Hediff instance evidence for " + PawnId + ".");
                var key = (row.DefName, row.BodyPartIndex, row.BodyPartDefName);
                if (!counts.TryGetValue(key, out int count) || count <= 0)
                    throw new ArgumentException("Hediff instance differs from aggregate evidence for " + PawnId + ".");
                counts[key] = count - 1;
            }
            return Instances;
        }

        /// <summary>按 Def、身体部位、数量及唯一性条件检查完整快照。</summary>
        public PawnHealthCheck Check(
            IReadOnlyList<string> defNames = null, string part = null,
            IReadOnlyList<string> include = null, IReadOnlyList<string> exclude = null,
            string uniqueBy = null, int? minCount = null, int? maxCount = null)
        {
            RequireComplete();
            return PawnHealthEvidence.Check(
                PawnId, "current", Hediffs, defNames, part, include, exclude, uniqueBy, minCount, maxCount);
        }

        internal void RequireComplete()
        {
            if (string.IsNullOrWhiteSpace(PawnId) || string.IsNullOrWhiteSpace(WorldSeed) ||
                string.IsNullOrWhiteSpace(RaceDefName) || string.IsNullOrWhiteSpace(BodyDefName))
                throw new ArgumentException("Pawn health snapshot is missing identity.");
            if (ValidateRows(Hediffs) != TotalCount)
                throw new InvalidOperationException("Pawn health snapshot is incomplete for '" + PawnId + "'.");
        }

        internal static long ValidateRows(IReadOnlyList<PawnHealthEntry> rows)
        {
            if (rows == null || rows.Count > MaximumEntries)
                throw new ArgumentException("Pawn health evidence has an invalid number of Hediff entries.");
            var keys = new HashSet<(string DefName, int? PartIndex)>();
            long count = 0;
            foreach (PawnHealthEntry entry in rows)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.DefName) || entry.Count <= 0 || !keys.Add(entry.Key))
                    throw new ArgumentException("Pawn health evidence has an invalid or repeated Hediff entry.");
                if (entry.WholeBody ? entry.BodyPartDefName != null :
                    entry.BodyPartIndex < 0 || string.IsNullOrWhiteSpace(entry.BodyPartDefName))
                    throw new ArgumentException("Pawn health evidence has an invalid body part.");
                count += entry.Count;
            }
            if (count > int.MaxValue)
                throw new ArgumentException("Pawn health evidence has too many Hediff occurrences.");
            return count;
        }

        internal static IReadOnlyList<PawnHealthEntry> Sorted(IEnumerable<PawnHealthEntry> entries)
        {
            return Array.AsReadOnly(entries.OrderBy(entry => entry.DefName, StringComparer.Ordinal)
                .ThenBy(entry => entry.BodyPartIndex).ToArray());
        }

        internal static List<Hediff> ReadHediffs(Pawn pawn)
        {
            List<Hediff> hediffs = pawn?.health?.hediffSet?.hediffs;
            if (hediffs == null || pawn.Destroyed)
                throw new InvalidOperationException("Pawn health is unavailable for '" + pawn?.GetUniqueLoadID() + "'.");
            return hediffs;
        }

        internal static (string DefName, int? PartIndex) ReadKey(Hediff hediff, BodyDef body)
        {
            string defName = hediff?.def?.defName;
            if (string.IsNullOrEmpty(defName))
                throw new InvalidOperationException("A Hediff has no Def identity.");
            BodyPartRecord part = hediff.Part;
            if (part == null)
                return (defName, null);
            int partIndex = part.body == body && body != null ? part.Index : -1;
            if (partIndex < 0 || string.IsNullOrEmpty(part.def?.defName))
                throw new InvalidOperationException("Hediff '" + defName + "' has no valid part index in the pawn's BodyDef.");
            return (defName, partIndex);
        }
    }
}
