using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class BillSnapshot
{
    [NativeTool("rimautotest/read_bills", ReadOnly = true)]
    public static object ReadBills(string mapId, string giverId, int limit = 128)
    {
        if (limit is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(limit), "limit must be 1..1024.");
        if (string.IsNullOrWhiteSpace(giverId)) throw new ArgumentException("Expected an exact giverId.");
        if (Current.ProgramState != ProgramState.Playing) throw new InvalidOperationException("A loaded game is required.");
        var moment = new SnapshotMoment(Current.Game);
        var map = SceneIdentity.FindLoadedMap(mapId, out _);
        if (map == null || map.GetUniqueLoadID() != mapId) throw new ArgumentException("Expected one exact loaded map ID.");

        Thing match = null;
        foreach (var thing in SceneIdentity.LiveMapThings(map))
        {
            if (thing.Map != map || thing.thingIDNumber < 0 || thing.def?.HasThingIDNumber != true ||
                string.IsNullOrWhiteSpace(thing.def.defName) || thing.GetUniqueLoadID() != giverId) continue;
            if (match != null) throw new InvalidOperationException("Ambiguous bill giver ID: " + giverId);
            match = thing;
        }
        if (match is not IBillGiver giver) throw new InvalidOperationException("Bill giver is missing on the requested map: " + giverId);
        var stack = giver.BillStack;
        if (stack?.Bills == null || !ReferenceEquals(stack.billGiver, giver))
            throw new InvalidOperationException("Bill stack is missing or belongs to another giver.");

        var bills = new List<object>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int totalCount = stack.Bills.Count;
        // 限量只影响返回行数。整栈的归属和实例唯一性仍须校验，避免遗漏截断尾部的同 ID 行。
        for (int index = 0; index < totalCount; index++)
        {
            var bill = stack.Bills[index];
            if (bill == null || bill.deleted || !ReferenceEquals(bill.billStack, stack))
                throw new InvalidOperationException("Invalid bill stack membership at index " + index + ".");
            string billId = BillIdentity.Read(bill) ?? throw new InvalidOperationException("Invalid bill ID at index " + index + ".");
            if (!seen.Add(billId)) throw new InvalidOperationException("Duplicate bill ID: " + billId);

            string repeatMode = null;
            int? repeatCount = null;
            if (bill is Bill_Production production)
            {
                repeatMode = production.repeatMode?.defName;
                if (string.IsNullOrWhiteSpace(repeatMode) || BillRepeatModeDefOf.RepeatCount == null ||
                    (repeatMode == "RepeatCount") != ReferenceEquals(production.repeatMode, BillRepeatModeDefOf.RepeatCount))
                    throw new InvalidOperationException("Unidentified or inconsistent repeat mode: " + billId);
                if (ReferenceEquals(production.repeatMode, BillRepeatModeDefOf.RepeatCount))
                {
                    if (production.repeatCount < 0) throw new InvalidOperationException("Invalid finite repeat count: " + billId);
                    repeatCount = production.repeatCount;
                }
            }
            if (index < limit)
                bills.Add(new { index, billId, recipe = bill.recipe.defName, bill.suspended, repeatMode, repeatCount });
        }

        return new { success = true, readOnly = true, gameId = moment.VerifiedGameId(), gameTick = moment.Tick,
            mapId, giverId, limit, totalCount, complete = bills.Count == totalCount, truncated = bills.Count < totalCount, bills };
    }
}
