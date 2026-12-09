using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class ReservationTestPlanSteps
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(new PlanStepSpec("ReadReservations", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("mapId", PlanAttrType.LiteralOrRef).Optional("thingId", PlanAttrType.LiteralOrRef)
            .Optional("x", PlanAttrType.IntOrRef).Optional("z", PlanAttrType.IntOrRef)
            .Optional("layer", PlanAttrType.LiteralOrRef).Optional("limit", PlanAttrType.IntOrRef)
            .WithValidation(ValidateRead).WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Read);
        registry.RegisterExecutable(new PlanStepSpec("AssertReservation", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
            .Required("actual", PlanAttrType.ValueOrRef).Required("expectedCount", PlanAttrType.IntOrRef)
            .Optional("claimantId", PlanAttrType.PawnOrRef).Optional("jobId", PlanAttrType.IntOrRef)
            .Optional("stackCount", PlanAttrType.IntOrRef).Optional("maxPawns", PlanAttrType.IntOrRef)
            .WithValidation(ValidateAssertion).WithMutation(StepMutationMetadata.PureRead), Assert);
    }

    private static bool ValidMap(string mapId) => mapId != null && mapId.StartsWith("Map_", StringComparison.Ordinal) &&
        int.TryParse(mapId.Substring(4), NumberStyles.None, CultureInfo.InvariantCulture, out int id) &&
        mapId == "Map_" + id.ToString(CultureInfo.InvariantCulture);

    private static void ValidateRead(TestPlanStepValidationContext v, TestStepModel step)
    {
        var a = step.Attributes;
        if (a.ContainsKey("x") != a.ContainsKey("z") || a.ContainsKey("x") == a.ContainsKey("thingId"))
            v.Error("<ReadReservations> requires either thingId or both x and z.");
        if (a.TryGetValue("mapId", out var map) && !map.StartsWith("$", StringComparison.Ordinal) && !ValidMap(map))
            v.Error("<ReadReservations mapId> requires a canonical Map_N identity.");
        ValidateRange(v, step, "x", 0, int.MaxValue);
        ValidateRange(v, step, "z", 0, int.MaxValue);
        ValidateRange(v, step, "limit", 1, 1024);
    }

    private static void ValidateAssertion(TestPlanStepValidationContext v, TestStepModel step)
    {
        if (step.Attributes.TryGetValue("actual", out string raw) && !raw.StartsWith("$", StringComparison.Ordinal))
            v.Error("<AssertReservation actual> requires a ReadReservations result reference.");
        ValidateRange(v, step, "jobId", 0, int.MaxValue);
        ValidateRange(v, step, "expectedCount", 0, 1024);
    }

    private static void ValidateRange(TestPlanStepValidationContext v, TestStepModel step, string key, int min, int max)
    {
        if (step.Attributes.TryGetValue(key, out var raw) && TestPlanValidator.TryParseInt(raw, out long value) &&
            (value < min || value > max)) v.Error("<" + step.ElementName + " " + key + "> is out of range.");
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var a = step.Attributes;
        string Text(string raw) => raw.StartsWith("$", StringComparison.Ordinal) ? ctx.ResolveValue(raw) as string : raw;
        string map = Text(a["mapId"]), thing = a.TryGetValue("thingId", out var thingRef) ? ctx.ResolveThingId(thingRef) : null;
        string layer = a.TryGetValue("layer", out var layerRef) ? Text(layerRef) : null;
        int? x = Number(ctx, step, "x"), z = Number(ctx, step, "z");
        int limit = Number(ctx, step, "limit") ?? 128;
        if (!ValidMap(map) || (thingRef != null && string.IsNullOrWhiteSpace(thing)) ||
            (layerRef != null && string.IsNullOrWhiteSpace(layer)) || x.HasValue != z.HasValue ||
            x.HasValue == (thing != null) || x < 0 || z < 0 || limit < 1 || limit > 1024)
            throw new TestPlanException(TestPlanErrorKind.StepError, "Invalid ReadReservations selector or limit.");
        var args = new JsonObject();
        args.Add("mapId", map);
        if (thing != null) args.Add("thingId", thing);
        else
        {
            args.Add("x", x.Value);
            args.Add("z", z.Value);
        }
        if (layer != null) args.Add("layer", layer);
        args.Add("limit", limit);
        var result = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_reservations", args, ct);
        ctx.Reservations.Record(result, map, thing, x, z, layer, limit);
        return result;
    }

    private static Task<object> Assert(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var a = step.Attributes;
        var sample = ctx.ResolveValue(a["actual"]) as JsonObject;
        var entries = ctx.Reservations.CompleteEntries(sample);
        string pawn = a.TryGetValue("claimantId", out var pawnRef) ? ctx.ResolvePawnId(pawnRef) : null;
        if (pawnRef != null && string.IsNullOrWhiteSpace(pawn))
            throw new TestPlanException(TestPlanErrorKind.StepError, "Expected a nonempty claimantId.");
        a.TryGetValue("jobId", out var jobRef);
        pawn = ctx.Reservations.ResolveJobPawn(ctx, jobRef, sample, pawn);
        int expected = ctx.ResolveInt(a["expectedCount"], "expectedCount");
        int? job = Number(ctx, step, "jobId"), stack = Number(ctx, step, "stackCount"), max = Number(ctx, step, "maxPawns");
        if (expected < 0 || expected > 1024 || job < 0)
            throw new TestPlanException(TestPlanErrorKind.StepError, "Invalid expectedCount or jobId.");
        int count = 0;
        JsonObject first = null;
        for (int i = 0; i < entries.Count; i++)
        {
            var row = (JsonObject)entries[i];
            if ((pawn != null && GetString(row, "claimantId") != pawn) || (job.HasValue && GetInt(row, "jobId") != job) ||
                (stack.HasValue && GetInt(row, "stackCount") != stack) || (max.HasValue && GetInt(row, "maxPawns") != max))
                continue;
            first ??= row;
            count++;
        }
        if (expected != count)
            throw new TestPlanException(TestPlanErrorKind.AssertionFailed,
                $"Expected {expected} matching reservation rows for claimant {pawn ?? "*"}, job {job?.ToString() ?? "*"}; found {count}.");
        var result = new JsonObject();
        result.Add("passed", true);
        result.Add("matchedCount", count);
        result.Add("first", (JsonValue)first ?? JsonValue.Null);
        ctx.Reservations.RecordMatch(first, sample);
        return Task.FromResult<object>(result);
    }

    private static int? Number(TestPlanContext ctx, TestStepModel step, string key) =>
        step.Attributes.TryGetValue(key, out string raw) ? ctx.ResolveInt(raw, key) : null;
}
