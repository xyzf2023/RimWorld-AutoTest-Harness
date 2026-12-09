using System;
using System.Collections.Generic;
using Verse;
using Verse.AI.Group;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class LordMembershipMembers
{
    internal const int MaximumMembers = 1024;

    internal static Lord FindLord(Map map, string lordId)
    {
        Lord match = null;
        foreach (Lord lord in map.lordManager.lords)
        {
            if (lord.GetUniqueLoadID() != lordId) continue;
            if (match != null)
                throw new InvalidOperationException("More than one Lord has the ID '" + lordId + "'.");
            match = lord;
        }
        return match;
    }

    // 两个读口共用成员表、反向引用和稳定身份的完整性检查。
    internal static IReadOnlyList<Pawn> VerifiedMembers(Lord lord, int maxMembers)
    {
        if (lord.ownedPawns.Count > maxMembers)
            throw new InvalidOperationException("Lord '" + lord.GetUniqueLoadID() + "' has " + lord.ownedPawns.Count +
                " members, exceeding maxMembers=" + maxMembers + ". No complete count is available.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pawn in lord.ownedPawns)
        {
            string id = pawn?.GetUniqueLoadID();
            if (string.IsNullOrWhiteSpace(id) || pawn.GetLord() != lord || !ids.Add(id))
                throw new InvalidOperationException("Lord '" + lord.GetUniqueLoadID() + "' has inconsistent pawn membership.");
        }
        return lord.ownedPawns;
    }
}
