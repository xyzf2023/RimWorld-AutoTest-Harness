using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class BillTestPlanSteps
{
    private const int MaxBills = 1024;

    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(new PlanStepSpec("ReadBills", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("mapId", PlanAttrType.LiteralOrRef).Required("giverId", PlanAttrType.LiteralOrRef)
            .Optional("limit", PlanAttrType.IntOrRef).WithValidation(ValidateRead)
            .WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Read);
        registry.RegisterExecutable(new PlanStepSpec("SelectBill", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("actual", PlanAttrType.ValueOrRef).Required("index", PlanAttrType.IntOrRef)
            .WithValidation(ValidateSelect).WithMutation(StepMutationMetadata.PureRead), Select);
    }

    private static bool ValidMapId(string id) => id != null && id.StartsWith("Map_", StringComparison.Ordinal) &&
        int.TryParse(id.Substring(4), NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
        id == "Map_" + number.ToString(CultureInfo.InvariantCulture);

    private static bool ExactText(string value) => !string.IsNullOrWhiteSpace(value) && value == value.Trim();

    private static bool ValidGiverId(string id) => ExactText(id) && id.StartsWith("Thing_", StringComparison.Ordinal) &&
        id.Length > 6;

    private static void ValidateRead(TestPlanStepValidationContext validation, TestStepModel step)
    {
        var attrs = step.Attributes;
        if (attrs.TryGetValue("mapId", out string map) && !map.StartsWith("$", StringComparison.Ordinal) && !ValidMapId(map))
            validation.Error("<ReadBills mapId> requires a canonical Map_N identity.");
        if (attrs.TryGetValue("giverId", out string giver) && !giver.StartsWith("$", StringComparison.Ordinal) && !ValidGiverId(giver))
            validation.Error("<ReadBills giverId> requires an exact Thing load ID.");
        if (attrs.TryGetValue("limit", out string raw) && TestPlanValidator.TryParseInt(raw, out long limit) &&
            (limit < 1 || limit > MaxBills))
            validation.Error("<ReadBills limit> requires 1..1024.");
    }

    private static void ValidateSelect(TestPlanStepValidationContext validation, TestStepModel step)
    {
        if (step.Attributes.TryGetValue("actual", out string raw) && !raw.StartsWith("$", StringComparison.Ordinal))
            validation.Error("<SelectBill actual> requires a ReadBills result reference.");
        if (step.Attributes.TryGetValue("index", out string value) && TestPlanValidator.TryParseInt(value, out long index) &&
            (index < 0 || index >= MaxBills))
            validation.Error("<SelectBill index> requires 0..1023.");
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        string map = context.ResolveValue(step.Attributes["mapId"]) as string;
        string giver = context.ResolveThingId(step.Attributes["giverId"]);
        int limit = step.Attributes.TryGetValue("limit", out string raw) ? context.ResolveInt(raw, "limit") : 128;
        if (!ValidMapId(map) || !ValidGiverId(giver) || limit < 1 || limit > MaxBills)
            throw new TestPlanException(TestPlanErrorKind.StepError, "Invalid ReadBills mapId, giverId or limit.");

        var args = new JsonObject();
        args.Add("mapId", map);
        args.Add("giverId", giver);
        args.Add("limit", limit);
        var sample = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_bills", args, ct);
        Verify(sample, map, giver, limit);
        return sample;
    }

    private static void Verify(JsonObject sample, string map, string giver, int limit)
    {
        void Require(bool valid, string message)
        {
            if (!valid) throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "ReadBills: " + message, sample);
        }

        string game = GetString(sample, "gameId");
        Require(sample != null && sample.FirstDuplicateName() == null &&
            GetBool(sample, "success") == true && GetBool(sample, "readOnly") == true &&
            game?.Length == 32 && Guid.TryParseExact(game, "N", out var id) && id != Guid.Empty && GetInt(sample, "gameTick") >= 0 &&
            GetString(sample, "mapId") == map && GetString(sample, "giverId") == giver && GetInt(sample, "limit") == limit,
            "invalid identity or selector.");

        int? total = GetInt(sample, "totalCount");
        var bills = sample.TryGet("bills", out var raw) ? raw as JsonArray : null;
        Require(total >= 0 && bills != null && bills.Count == Math.Min(limit, total.Value) &&
            GetBool(sample, "complete") == (total <= limit) && GetBool(sample, "truncated") == (total > limit),
            "inconsistent count or coverage.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < bills.Count; i++)
        {
            var bill = bills[i] as JsonObject;
            string billId = GetString(bill, "billId");
            Require(bill != null && bill.FirstDuplicateName() == null && GetInt(bill, "index") == i &&
                ExactText(billId) && ids.Add(billId) && ExactText(GetString(bill, "recipe")) && GetBool(bill, "suspended").HasValue,
                "invalid or duplicate bill identity, order or fields at row " + i + ".");
            string mode = GetString(bill, "repeatMode");
            Require((ExactText(mode) || IsNull(bill, "repeatMode")) &&
                (mode == "RepeatCount" ? GetInt(bill, "repeatCount") >= 0 : IsNull(bill, "repeatCount")),
                "invalid repeat mode or count at row " + i + ".");
        }
    }

    private static bool IsNull(JsonObject row, string key) => row.TryGet(key, out var value) && value.IsNull;

    private static Task<object> Select(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        var sample = context.ResolveValue(step.Attributes["actual"]) as JsonObject;
        context.SnapshotDomain.RequireCompleteBills(sample);
        int index = context.ResolveInt(step.Attributes["index"], "index");
        sample.TryGet("bills", out var raw);
        var bills = (JsonArray)raw;
        if (index < 0 || index >= bills.Count)
            throw new TestPlanException(TestPlanErrorKind.StepError, "SelectBill index is outside the sampled stack.");
        return Task.FromResult<object>(bills[index]);
    }
}
