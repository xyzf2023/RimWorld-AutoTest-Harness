using System;
using System.Collections.Generic;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal sealed class ReservationEvidence
{
    private readonly Dictionary<JsonObject, int> reads = new();
    private readonly Dictionary<JsonObject, JsonObject> matchedRows = new();

    internal void Record(JsonObject sample, string mapId, string thingId, int? x, int? z, string layer, int limit)
    {
        void Require(bool valid, string reason)
        {
            if (!valid) throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                "ReadReservations: " + reason, sample);
        }

        Require(sample != null && sample.FirstDuplicateName() == null && GetBool(sample, "success") == true &&
            GetBool(sample, "readOnly") == true && Guid.TryParseExact(GetString(sample, "gameId"), "N", out var game) &&
            game != Guid.Empty &&
            GetInt(sample, "gameTick") >= 0 && GetString(sample, "mapId") == mapId &&
            NullableStringEquals(sample, "layer", layer) && GetInt(sample, "limit") == limit,
            "missing evidence or different map, layer or limit.");
        var target = GetObject(sample, "target");
        Require(target != null && target.FirstDuplicateName() == null && GetString(target, "mapId") == mapId &&
            GetString(target, "kind") == (thingId == null ? "cell" : "thing") &&
            NullableStringEquals(target, "thingId", thingId) &&
            (thingId == null ? GetInt(target, "x") == x && GetInt(target, "z") == z :
                IsNull(target, "x") && IsNull(target, "z")), "target differs from the requested identity.");

        int? total = GetInt(sample, "totalCount");
        var entries = sample.TryGet("entries", out var raw) ? raw as JsonArray : null;
        Require(total >= 0 && entries != null && entries.Count == Math.Min(total.Value, limit) &&
            GetBool(sample, "complete") == (total <= limit) && GetBool(sample, "truncated") == (total > limit),
            "missing entries or inconsistent counts and coverage.");
        for (int i = 0; i < entries.Count; i++)
        {
            var row = entries[i] as JsonObject;
            Require(row != null && row.FirstDuplicateName() == null &&
                !string.IsNullOrWhiteSpace(GetString(row, "claimantId")) && GetInt(row, "jobId") >= 0 &&
                !string.IsNullOrWhiteSpace(GetString(row, "jobDef")) &&
                GetInt(row, "stackCount").HasValue && GetInt(row, "maxPawns").HasValue &&
                (IsNull(row, "layer") || !string.IsNullOrWhiteSpace(GetString(row, "layer"))) &&
                (layer == null || NullableStringEquals(row, "layer", layer == "@default" ? null : layer)),
                "invalid or out-of-scope reservation at row " + i + ".");
        }
        reads.Add(sample, reads.Count);
    }

    internal JsonArray CompleteEntries(JsonObject sample)
    {
        if (sample == null || !reads.ContainsKey(sample) || GetBool(sample, "complete") != true)
            throw Invalid("AssertReservation requires a complete ReadReservations result from this case.");
        sample.TryGet("entries", out var entries);
        return (JsonArray)entries;
    }

    internal void RecordMatch(JsonObject row, JsonObject sample)
    {
        if (row != null) matchedRows[row] = sample;
    }

    // 引用另一端点的登记行时，只允许在原查询范围内跟踪同一 Pawn 的作业。
    internal string ResolveJobPawn(TestPlanContext ctx, string jobRef, JsonObject sample, string claimant)
    {
        if (jobRef == null || !jobRef.StartsWith("$", StringComparison.Ordinal)) return claimant;
        const string suffix = ".jobId";
        var owner = jobRef.EndsWith(suffix, StringComparison.Ordinal)
            ? ctx.ResolveValue(jobRef.Substring(0, jobRef.Length - suffix.Length)) as JsonObject : null;
        if (owner == null) throw Invalid(jobRef + " requires a verified jobId.");
        string game = GetString(sample, "gameId"), pawn;
        if (matchedRows.TryGetValue(owner, out var previous))
        {
            var previousTarget = GetObject(previous, "target");
            var target = GetObject(sample, "target");
            if (GetString(previous, "gameId") != game || GetString(previous, "mapId") != GetString(sample, "mapId") ||
                GetString(previous, "layer") != GetString(sample, "layer") ||
                GetString(previousTarget, "kind") != GetString(target, "kind") ||
                GetString(previousTarget, "thingId") != GetString(target, "thingId") ||
                GetInt(previousTarget, "x") != GetInt(target, "x") || GetInt(previousTarget, "z") != GetInt(target, "z") ||
                reads[previous] > reads[sample] || GetInt(previous, "gameTick") > GetInt(sample, "gameTick"))
                throw Invalid(jobRef + " belongs to a different reservation scope or a later endpoint.");
            pawn = GetString(owner, "claimantId");
        }
        else
        {
            var scope = ctx.PawnJobs.JobScope(owner);
            if (scope == null || GetString(scope, "gameId") != game)
                throw Invalid(jobRef + " requires a verified job from the sampled Game.");
            pawn = GetString(scope, "pawnId");
        }
        if (claimant != null && pawn != claimant) throw Invalid(jobRef + " belongs to a different claimant.");
        return pawn;
    }

    private static bool NullableStringEquals(JsonObject row, string key, string expected) =>
        expected == null ? IsNull(row, key) : GetString(row, key) == expected;

    private static bool IsNull(JsonObject row, string key) => row.TryGet(key, out var field) && field.IsNull;
    private static TestPlanException Invalid(string message) => new(TestPlanErrorKind.StepError, message);
}
