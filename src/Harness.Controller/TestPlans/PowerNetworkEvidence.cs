using System;
using System.Globalization;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal static class PowerNetworkEvidence
{
    internal static void Verify(JsonObject sample, string mapId, string anchorThingId, int limit)
    {
        void Require(bool valid, string reason)
        {
            if (!valid) throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                "ReadPowerNetwork: " + reason, sample);
        }

        Require(sample != null && sample.FirstDuplicateName() == null &&
            GetBool(sample, "success") == true && GetBool(sample, "readOnly") == true &&
            Guid.TryParseExact(GetString(sample, "gameId"), "N", out var game) && game != Guid.Empty &&
            GetInt(sample, "gameTick") >= 0 && ValidId(mapId) && GetString(sample, "mapId") == mapId &&
            ValidId(anchorThingId) && GetString(sample, "anchorThingId") == anchorThingId &&
            limit >= 1 && limit <= 1024 && GetInt(sample, "limit") == limit, "invalid identity, clock or limit.");
        Require(GetBool(sample, "unlimitedPower").HasValue && GetString(sample, "energyRateUnit") == "Wd/tick" &&
            GetString(sample, "energyUnit") == "Wd" && GetString(sample, "powerUnit") == "W",
            "missing debug state or unexpected units.");

        var members = sample.TryGet("members", out var raw) ? raw as JsonArray : null;
        Require(members != null, "members array is missing.");
        string status = GetString(sample, "status");
        int? pending = GetInt(sample, "pendingActionCount");
        Require(status switch
        {
            "connected" or "disconnected" => pending == 0,
            "rebuildPending" => pending > 0,
            "unobservable" => pending == 0 || IsNull(sample, "pendingActionCount"),
            _ => false
        }, "status is inconsistent with the rebuild queue.");

        if (status != "connected")
        {
            Require(members.Count == 0 && GetBool(sample, "complete") == false &&
                GetBool(sample, "truncated") == false && IsNull(sample, "totalCount") &&
                IsNull(sample, "netEnergyGainPerTick") && IsNull(sample, "hasPowerSource") &&
                IsNull(sample, "hasActivePowerSource") && IsNull(sample, "batteryCount") &&
                IsNull(sample, "storedEnergy"), "unavailable network contains measurements or a coverage claim.");
            return;
        }

        int? total = GetInt(sample, "totalCount"), batteries = GetInt(sample, "batteryCount");
        Require(total >= 1 && members.Count == Math.Min(total.Value, limit) &&
            GetBool(sample, "complete") == (total <= limit) && GetBool(sample, "truncated") == (total > limit) &&
            batteries >= 0 && batteries <= total, "invalid network counts or coverage.");
        var stored = Number(sample, "storedEnergy");
        Require(Number(sample, "netEnergyGainPerTick").HasValue && stored.HasValue && GetBool(sample, "hasPowerSource").HasValue &&
            GetBool(sample, "hasActivePowerSource").HasValue, "invalid network measurements or supply flags.");

        bool foundAnchor = false;
        string previous = null;
        int visibleBatteries = 0;
        int contributingBatteries = 0;
        TestPlanNumber singleCharge = default;
        for (int i = 0; i < members.Count; i++)
        {
            var row = members[i] as JsonObject;
            Require(row != null && row.FirstDuplicateName() == null, "invalid member at row " + i + ".");
            string id = GetString(row, "thingId");
            Require(MatchesThingId(id, GetString(row, "defName")) && string.CompareOrdinal(previous, id) < 0,
                "invalid, duplicate or out-of-order member identity at row " + i + ".");
            previous = id;
            foundAnchor |= id == anchorThingId;

            bool? transmitter = GetBool(row, "transmitter"), connector = GetBool(row, "connector");
            Require(transmitter.HasValue && connector.HasValue && (transmitter.Value || connector.Value),
                "missing physical registration at row " + i + ".");
            Require(GetBool(row, "powerOn").HasValue ? Number(row, "powerOutputWatts").HasValue :
                IsNull(row, "powerOn") && IsNull(row, "powerOutputWatts"), "invalid trader fields at row " + i + ".");

            bool? stunned = GetBool(row, "batteryStunnedByEMP");
            if (stunned.HasValue)
            {
                var charge = Number(row, "batteryStoredEnergy");
                Require(charge.HasValue && Number(row, "batteryCapacity").HasValue,
                    "incomplete battery measurements at row " + i + ".");
                visibleBatteries++;
                if (!stunned.Value && !charge.Value.IsZero)
                {
                    contributingBatteries++;
                    singleCharge = charge.Value;
                }
            }
            else Require(IsNull(row, "batteryStunnedByEMP") && IsNull(row, "batteryStoredEnergy") &&
                IsNull(row, "batteryCapacity"), "invalid battery fields at row " + i + ".");
        }

        // 返回序号最前的成员，截断时缺少的锚点只能排在已返回的最后一项之后。
        Require(foundAnchor || (total > limit && string.CompareOrdinal(anchorThingId, previous) > 0),
            "physical anchor is missing from its network.");
        Require(visibleBatteries <= batteries && batteries - visibleBatteries <= total - members.Count,
            "battery count disagrees with the visible members.");
        // 仅在可用电量完全由零或一项非零读数决定时核对汇总，避免按成员排序重算浮点累加。
        if (visibleBatteries == batteries && contributingBatteries <= 1)
            Require(stored.Value.CompareTo(singleCharge) == 0, "stored energy disagrees with available batteries.");
    }

    private static TestPlanNumber? Number(JsonObject row, string key)
    {
        if (!row.TryGet(key, out var field) || field is not JsonNumber number ||
            !TestPlanNumber.TryParse(number.Raw, out var value) ||
            !float.TryParse(number.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float measurement) ||
            float.IsInfinity(measurement) || (measurement == 0 && !value.IsZero))
            return null;
        return value;
    }

    private static bool MatchesThingId(string id, string defName)
    {
        if (!ValidId(defName) || id == null) return false;
        string prefix = "Thing_" + defName;
        if (!id.StartsWith(prefix, StringComparison.Ordinal)) return false;
        string suffix = id.Substring(prefix.Length);
        return int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
            suffix == number.ToString(CultureInfo.InvariantCulture);
    }

    private static bool IsNull(JsonObject row, string key) => row.TryGet(key, out var field) && field.IsNull;
    private static bool ValidId(string id) => !string.IsNullOrWhiteSpace(id) && id.Trim() == id;
}
