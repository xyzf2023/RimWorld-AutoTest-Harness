using System;
using System.Globalization;
using RimWorld;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class BillIdentity
{
    internal static string Read(Bill bill)
    {
        if (string.IsNullOrWhiteSpace(bill?.recipe?.defName)) return null;
        // 原版将配方名和私有 loadID 拼入持久标识，尚未分配的负编号不能作为实例证据。
        string id = bill.GetUniqueLoadID();
        int separator = id.LastIndexOf('_');
        return separator >= 0 && int.TryParse(id.AsSpan(separator + 1), NumberStyles.None,
            CultureInfo.InvariantCulture, out _) ? id : null;
    }
}
