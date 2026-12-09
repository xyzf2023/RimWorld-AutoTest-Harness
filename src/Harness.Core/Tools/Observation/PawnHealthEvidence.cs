using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    internal sealed record PawnHealthDiff(
        string PawnId,
        string BeforeMapId,
        string AfterMapId,
        string BeforeLordId,
        string AfterLordId,
        int BeforeGameTick,
        int AfterGameTick,
        IReadOnlyList<PawnHealthEntry> Added,
        IReadOnlyList<PawnHealthEntry> Removed)
    {
        public bool Success => true;
        public bool ReadOnly => true;
        public bool Truncated => false;
        public int AddedCount => Added.Sum(row => row.Count);
        public int RemovedCount => Removed.Sum(row => row.Count);
        public string ComparisonBasis { get; private init; }
        public string BeforeGameId { get; private init; }
        public string AfterGameId { get; private init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public PawnHediffChanges InstanceChanges { get; init; }

        /// <summary>按 Hediff Def 与实际身体部位计算净增减，同一组合可能增减多次。</summary>
        public static PawnHealthDiff Compare(PawnHealthSnapshot before, PawnHealthSnapshot after)
        {
            ArgumentNullException.ThrowIfNull(before);
            ArgumentNullException.ThrowIfNull(after);
            if (!Guid.TryParseExact(before.GameId, "N", out Guid beforeId) || beforeId == Guid.Empty ||
                !Guid.TryParseExact(after.GameId, "N", out Guid afterId) || afterId == Guid.Empty)
                throw new ArgumentException("Insufficient identity evidence: both health snapshots require a gameId.");
            if (before.GameId != after.GameId)
                throw new ArgumentException("Different Game instances: use a verified reload comparison.");
            if (before.GameTick < 0 || after.GameTick < before.GameTick)
                throw new ArgumentException("Invalid same-Game health sample order.");
            return CompareRecordedValues(before, after) with { ComparisonBasis = "matchingGameFields" };
        }

        /// <summary>比较已记录的业务值。此入口允许读取旧样本，来源及存读档身份由调用方另行核验。</summary>
        public static PawnHealthDiff CompareRecordedValues(PawnHealthSnapshot before, PawnHealthSnapshot after)
        {
            ArgumentNullException.ThrowIfNull(before);
            ArgumentNullException.ThrowIfNull(after);
            before.RequireComplete();
            after.RequireComplete();
            if (before.PawnId != after.PawnId || before.RaceDefName != after.RaceDefName ||
                before.BodyDefName != after.BodyDefName || before.WorldSeed != after.WorldSeed ||
                before.WorldPersistentRandomValue != after.WorldPersistentRandomValue)
                throw new ArgumentException("Pawn health comparison requires snapshots of the same pawn, body and world.");

            var beforeRows = before.Hediffs.ToDictionary(row => row.Key);
            var afterRows = after.Hediffs.ToDictionary(row => row.Key);
            return new PawnHealthDiff(before.PawnId, before.MapId, after.MapId, before.LordId, after.LordId,
                before.GameTick, after.GameTick, PositiveDeltas(after.Hediffs, beforeRows),
                PositiveDeltas(before.Hediffs, afterRows))
            {
                ComparisonBasis = "recordedValues",
                BeforeGameId = before.GameId,
                AfterGameId = after.GameId,
                InstanceChanges = before.Instances != null && after.Instances != null
                    ? PawnHediffChanges.Compare(before, after) : null
            };
        }

        public PawnHealthCheck Check(
            string scope = "added", IReadOnlyList<string> defNames = null, string part = null,
            IReadOnlyList<string> include = null, IReadOnlyList<string> exclude = null,
            string uniqueBy = null, int? minCount = null, int? maxCount = null)
        {
            if (string.IsNullOrWhiteSpace(PawnId))
                throw new ArgumentException("Pawn health diff is missing pawnId.");
            PawnHealthSnapshot.ValidateRows(Added);
            PawnHealthSnapshot.ValidateRows(Removed);
            if (Added.Select(row => row.Key).Intersect(Removed.Select(row => row.Key)).Any())
                throw new ArgumentException("Pawn health diff contains the same Hediff and part in both directions.");

            IReadOnlyList<PawnHealthEntry> rows = scope switch
            {
                "added" => Added,
                "removed" => Removed,
                _ => throw new ArgumentException("Diff scope must be added or removed.", nameof(scope))
            };
            return PawnHealthEvidence.Check(PawnId, scope, rows, defNames, part, include, exclude, uniqueBy, minCount, maxCount);
        }

        private static IReadOnlyList<PawnHealthEntry> PositiveDeltas(
            IReadOnlyList<PawnHealthEntry> observed,
            Dictionary<(string DefName, int? PartIndex), PawnHealthEntry> reference)
        {
            var deltas = new List<PawnHealthEntry>();
            foreach (PawnHealthEntry row in observed)
            {
                int previous = reference.TryGetValue(row.Key, out PawnHealthEntry entry) ? entry.Count : 0;
                if (entry != null && entry.BodyPartDefName != row.BodyPartDefName)
                    throw new ArgumentException("The BodyDef layout differs between the two pawn health snapshots.");
                if (row.Count > previous)
                    deltas.Add(row with { Count = row.Count - previous });
            }
            return PawnHealthSnapshot.Sorted(deltas);
        }
    }

    /// <summary>健康状态检查的结构化结果，保留匹配、缺失、排除和重复证据。</summary>
    /// <param name="PawnId">角色实例的稳定标识。</param>
    /// <param name="Scope">检查的数据范围，例如 current、added 或 removed。</param>
    /// <param name="Part">身体部位筛选条件，whole 表示全身，数字表示部位索引。</param>
    /// <param name="MatchedEntries">满足筛选条件的聚合记录。</param>
    /// <param name="MatchedCount">匹配记录所代表的实例总数。</param>
    /// <param name="MissingDefNames">要求出现但未出现的 Hediff Def 名称。</param>
    /// <param name="ExcludedDefNames">要求排除但实际出现的 Hediff Def 名称。</param>
    /// <param name="DuplicateEntries">违反唯一性要求的聚合记录。</param>
    /// <param name="UniqueBy">唯一性口径：def 或 part；未要求时为空。</param>
    /// <param name="MinCount">允许的匹配实例数下限；未限制时为空。</param>
    /// <param name="MaxCount">允许的匹配实例数上限；未限制时为空。</param>
    /// <param name="Passed">所有声明的检查条件是否通过。</param>
    public sealed record PawnHealthCheck(
        string PawnId,
        string Scope,
        string Part,
        IReadOnlyList<PawnHealthEntry> MatchedEntries,
        int MatchedCount,
        IReadOnlyList<string> MissingDefNames,
        IReadOnlyList<string> ExcludedDefNames,
        IReadOnlyList<PawnHealthEntry> DuplicateEntries,
        string UniqueBy,
        int? MinCount,
        int? MaxCount,
        bool Passed)
    {
        /// <summary>表示检查过程已成功完成；断言是否通过由 Passed 表示。</summary>
        public bool Success => true;
        /// <summary>该检查只读取已记录证据，不修改游戏状态。</summary>
        public bool ReadOnly => true;
    }

    internal static class PawnHealthEvidence
    {
        internal const int MaxDefNames = 128;

        internal static PawnHealthCheck Check(
            string pawnId, string scope, IReadOnlyList<PawnHealthEntry> rows,
            IReadOnlyList<string> defNames, string part, IReadOnlyList<string> include, IReadOnlyList<string> exclude,
            string uniqueBy, int? minCount, int? maxCount)
        {
            if (include == null && exclude == null && uniqueBy == null && !minCount.HasValue && !maxCount.HasValue)
                throw new ArgumentException("A health check needs at least one assertion.");
            if (minCount < 0 || maxCount < 0 || minCount > maxCount)
                throw new ArgumentException("Health count bounds must be non-negative and minCount must not exceed maxCount.");
            if (uniqueBy != null && uniqueBy != "def" && uniqueBy != "part")
                throw new ArgumentException("uniqueBy must be def or part.", nameof(uniqueBy));

            HashSet<string> selectedDefs = DefSet(defNames, nameof(defNames));
            HashSet<string> requiredDefs = DefSet(include, nameof(include));
            HashSet<string> forbiddenDefs = DefSet(exclude, nameof(exclude));
            int? partIndex = ParsePart(part);
            if (selectedDefs != null &&
                ((requiredDefs != null && !requiredDefs.IsSubsetOf(selectedDefs)) ||
                 (forbiddenDefs != null && !forbiddenDefs.IsSubsetOf(selectedDefs))))
                throw new ArgumentException("include and exclude must refer to Defs within defNames when a Def filter is given.");
            if (requiredDefs != null && forbiddenDefs != null && requiredDefs.Overlaps(forbiddenDefs))
                throw new ArgumentException("include and exclude overlap.");

            PawnHealthEntry[] matches = rows.Where(row => Matches(row.Key, selectedDefs, part, partIndex)).ToArray();
            int count = matches.Sum(row => row.Count);
            var observed = new HashSet<string>(matches.Select(row => row.DefName), StringComparer.Ordinal);
            string[] missing = include?.Where(defName => !observed.Contains(defName)).ToArray() ?? Array.Empty<string>();
            string[] excluded = exclude?.Where(observed.Contains).ToArray() ?? Array.Empty<string>();
            IEnumerable<PawnHealthEntry> duplicates = Enumerable.Empty<PawnHealthEntry>();
            if (uniqueBy == "def")
                duplicates = matches.GroupBy(row => row.DefName, StringComparer.Ordinal)
                    .Where(group => group.Sum(row => row.Count) > 1).SelectMany(group => group);
            else if (uniqueBy == "part")
                duplicates = matches.Where(row => row.Count > 1);
            PawnHealthEntry[] duplicateRows = duplicates.ToArray();
            bool withinCount = (!minCount.HasValue || count >= minCount.Value) &&
                (!maxCount.HasValue || count <= maxCount.Value);
            return new PawnHealthCheck(pawnId, scope, part, Array.AsReadOnly(matches), count, Array.AsReadOnly(missing),
                Array.AsReadOnly(excluded), Array.AsReadOnly(duplicateRows), uniqueBy, minCount, maxCount,
                withinCount && missing.Length == 0 && excluded.Length == 0 && duplicateRows.Length == 0);
        }

        internal static HashSet<string> DefSet(IReadOnlyList<string> names, string parameter)
        {
            if (names == null)
                return null;
            if (names.Count < 1 || names.Count > MaxDefNames)
                throw new ArgumentException("Def name lists must contain 1.." + MaxDefNames + " entries.", parameter);

            var defs = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in names)
            {
                if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || !defs.Add(name))
                    throw new ArgumentException("A Def name is blank, padded or repeated.", parameter);
            }
            return defs;
        }

        internal static int? ParsePart(string part)
        {
            if (part == null || part == "whole")
                return null;
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
                throw new ArgumentException("part must be whole or a non-negative BodyDef part index.", nameof(part));
            return parsed;
        }

        internal static bool Matches(
            (string DefName, int? PartIndex) key, HashSet<string> defNames, string part, int? partIndex)
        {
            return (defNames == null || defNames.Contains(key.DefName)) && (part == null || key.PartIndex == partIndex);
        }
    }
}
