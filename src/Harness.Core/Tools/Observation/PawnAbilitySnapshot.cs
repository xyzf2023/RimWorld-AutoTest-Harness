using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    internal sealed record PawnAbilityInstance(string AbilityId, string DefName, string Source,
        bool? InCooldown, int CooldownTotalTicks, int CooldownRemainingTicks, int? CooldownEndTick);

    internal sealed class PawnAbilitySnapshot
    {
        public const int DefaultLimit = 128;
        public const int MaximumLimit = 1024;
        private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly FieldInfo CacheDirty = typeof(Pawn_AbilityTracker).GetField("allAbilitiesCachedDirty", PrivateInstance);
        private static readonly FieldInfo VisibleCache = typeof(Pawn_AbilityTracker).GetField("allAbilitiesCached", PrivateInstance);
        private static readonly FieldInfo CooldownFlag = typeof(Ability).GetField("inCooldown", PrivateInstance);
        private static readonly FieldInfo CooldownEnd = typeof(Ability).GetField("cooldownEndTick", PrivateInstance);
        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        private readonly List<PawnAbilityInstance> instances = new();
        public bool Success => true;
        public bool ReadOnly => true;
        public string PawnId { get; private init; }
        public string MapId { get; private init; }
        public string GameId { get; private set; }
        public int GameTick { get; private init; }
        public string DefName { get; private init; }
        public string AbilityId { get; private init; }
        public int Limit { get; private init; }
        public bool TrackerPresent { get; private init; }
        public bool Complete => Issue == null && !Truncated;
        public bool Truncated { get; private set; }
        public string Issue { get; private set; }
        public int? OwnedCount { get; private set; }
        public int? TemporaryCount { get; private set; }
        public int ReturnedCount => instances.Count;
        public IReadOnlyList<PawnAbilityInstance> Instances => instances.AsReadOnly();
        public PawnAbilityInstance SingleOwned => OwnedCount == 1 ? instances[0] : null;
        public string State
        {
            get
            {
                if (!TrackerPresent) return "noTracker";
                if (OwnedCount > 1) return "multipleOwned";
                if (OwnedCount == 1) return "owned";
                if (!Complete) return "unknown";
                return TemporaryCount > 0 ? "temporaryOnly" : "missing";
            }
        }

        private PawnAbilitySnapshot() { }

        [NativeTool("rimautotest/snapshot_pawn_abilities", ReadOnly = true)]
        public static object SnapshotPawnAbilities(string pawnId, string mapId = null, string defName = null,
            int limit = DefaultLimit, string abilityId = null)
        {
            try
            {
                return JsonSerializer.SerializeToElement(Capture(pawnId, mapId, defName, limit, abilityId), Json);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return new { success = false, readOnly = true, complete = false, state = "unknown", error = ex.Message };
            }
        }

        public static PawnAbilitySnapshot Capture(string pawnId, string mapId = null, string defName = null,
            int limit = DefaultLimit, string abilityId = null)
        {
            if (limit < 1 || limit > MaximumLimit)
                throw new ArgumentOutOfRangeException(nameof(limit), "limit must be 1..1024.");
            if ((defName != null && string.IsNullOrWhiteSpace(defName)) ||
                (abilityId != null && string.IsNullOrWhiteSpace(abilityId)))
                throw new ArgumentException("Ability selectors must not be blank.");
            var moment = new SnapshotMoment(Current.Game);
            Pawn pawn = PawnObservationTarget.Resolve(pawnId, mapId);
            var sample = new PawnAbilitySnapshot
            {
                PawnId = pawn.GetUniqueLoadID(), MapId = pawn.MapHeld?.GetUniqueLoadID(), GameTick = moment.Tick,
                DefName = defName, AbilityId = abilityId, Limit = limit, TrackerPresent = pawn.abilities != null
            };
            if (sample.TrackerPresent)
                sample.ReadTracker(pawn);
            sample.GameId = moment.VerifiedGameId();
            return sample;
        }

        private void ReadTracker(Pawn pawn)
        {
            var tracker = pawn.abilities;
            if (tracker.pawn != pawn || tracker.abilities == null)
            {
                Issue = "InvalidTracker";
                return;
            }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var owned = new HashSet<Ability>(ReferenceEqualityComparer.Instance);
            foreach (Ability ability in tracker.abilities)
            {
                if (!Add(ability, pawn, "owned", ids)) return;
                owned.Add(ability);
            }
            OwnedCount = instances.Count;

            // 临时来源的 getter 可能创建实例；只观察游戏已生成且仍有效的缓存。
            if (CacheDirty?.GetValue(tracker) is not false || VisibleCache?.GetValue(tracker) is not List<Ability> visible)
            {
                Issue = "TemporarySourcesUnknown";
                return;
            }
            foreach (Ability ability in visible)
            {
                if (!owned.Contains(ability) && !Add(ability, pawn, "temporary", ids))
                {
                    OwnedCount = null;
                    return;
                }
            }
            TemporaryCount = instances.Count - OwnedCount;
            if (instances.Exists(row => row.InCooldown == null || row.CooldownEndTick == null))
                Issue = "CooldownFieldsUnknown";
        }

        private bool Add(Ability ability, Pawn pawn, string source, HashSet<string> ids)
        {
            if (ability == null || ability.pawn != pawn || ability.Id < 0 || string.IsNullOrWhiteSpace(ability.def?.defName))
            {
                Issue = "InvalidAbilityIdentity";
                return false;
            }
            string id = ability.GetUniqueLoadID();
            if (!ids.Add(id))
            {
                Issue = "DuplicateAbilityId";
                return false;
            }
            if ((DefName != null && ability.def.defName != DefName) || (AbilityId != null && id != AbilityId))
                return true;
            if (instances.Count >= Limit)
            {
                Truncated = true;
                return false;
            }
            instances.Add(new PawnAbilityInstance(id, ability.def.defName, source, CooldownFlag?.GetValue(ability) as bool?,
                ability.CooldownTicksTotal, ability.CooldownTicksRemaining, CooldownEnd?.GetValue(ability) as int?));
            return true;
        }
    }
}
