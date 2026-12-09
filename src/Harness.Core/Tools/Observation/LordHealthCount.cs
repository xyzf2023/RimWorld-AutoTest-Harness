using System;
using System.Collections.Generic;
using System.Linq;
using Verse;
using Verse.AI.Group;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    internal sealed record LordHealthMember(string PawnId, int EffectCount);

    internal sealed record LordHealthCount(
        string LordId,
        string MapId,
        string LordJobType,
        int GameTick,
        IReadOnlyList<string> DefNames,
        string Part,
        IReadOnlyList<LordHealthMember> Members)
    {
        public const int DefaultMaxMembers = 256;
        public const int MaximumMembers = LordMembershipMembers.MaximumMembers;

        public bool Success => true;
        public bool ReadOnly => true;
        public int MemberCount => Members.Count;
        public int MatchedMemberCount => Members.Count(member => member.EffectCount > 0);

        /// <summary>以当前编队的实际成员表为准，统计持有指定效果的不同角色。</summary>
        public static LordHealthCount Capture(
            string lordId, IReadOnlyList<string> defNames, string part = null, string mapId = null,
            int maxMembers = DefaultMaxMembers)
        {
            PawnObservationTarget.RequireGame();
            if (string.IsNullOrWhiteSpace(lordId))
                throw new ArgumentException("An exact lordId is required.", nameof(lordId));
            if (maxMembers < 1 || maxMembers > MaximumMembers)
                throw new ArgumentOutOfRangeException(nameof(maxMembers), "maxMembers must be 1.." + MaximumMembers + ".");
            HashSet<string> selectedDefs = PawnHealthEvidence.DefSet(defNames, nameof(defNames))
                ?? throw new ArgumentNullException(nameof(defNames));
            int? partIndex = PawnHealthEvidence.ParsePart(part);

            Map owner = null;
            Lord match = null;
            foreach (Map map in Find.Maps)
            {
                if (mapId != null && map.GetUniqueLoadID() != mapId)
                    continue;
                var lord = LordMembershipMembers.FindLord(map, lordId);
                if (lord == null) continue;
                if (match != null)
                    throw new InvalidOperationException("More than one Lord has the ID '" + lordId + "'.");
                match = lord;
                owner = map;
            }
            if (match == null)
                throw new InvalidOperationException("Lord '" + lordId + "' was not found on " +
                    (mapId == null ? "any loaded map." : "map '" + mapId + "'."));
            var verified = LordMembershipMembers.VerifiedMembers(match, maxMembers);
            var members = new List<LordHealthMember>(match.ownedPawns.Count);
            foreach (Pawn pawn in verified)
            {
                List<Hediff> hediffs = PawnHealthSnapshot.ReadHediffs(pawn);
                BodyDef body = pawn.RaceProps?.body;
                int effects = hediffs.Count(hediff => PawnHealthEvidence.Matches(
                    PawnHealthSnapshot.ReadKey(hediff, body), selectedDefs, part, partIndex));
                members.Add(new LordHealthMember(pawn.GetUniqueLoadID(), effects));
            }

            return new LordHealthCount(lordId, owner.GetUniqueLoadID(), match.LordJob?.GetType().FullName,
                Find.TickManager.TicksGame, Array.AsReadOnly(defNames.ToArray()), part,
                Array.AsReadOnly(members.OrderBy(member => member.PawnId, StringComparer.Ordinal).ToArray()));
        }
    }
}
