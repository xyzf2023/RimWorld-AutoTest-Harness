using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class GasDensityTestPlanStep
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(new PlanStepSpec("ReadGasDensity", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("mapId", PlanAttrType.LiteralOrRef).Required("gasType", PlanAttrType.LiteralOrRef)
            .Required("x", PlanAttrType.IntOrRef).Required("z", PlanAttrType.IntOrRef)
            .Optional("width", PlanAttrType.IntOrRef).Optional("height", PlanAttrType.IntOrRef)
            .WithValidation(Validate).WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Read);
    }

    private static bool ValidMapId(string id) => id != null && id.StartsWith("Map_", StringComparison.Ordinal) &&
        int.TryParse(id.Substring(4), NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
        id == "Map_" + number.ToString(CultureInfo.InvariantCulture);

    private static bool ValidGas(string gas) => gas is "BlindSmoke" or "RotStink" or "ToxGas" or "DeadlifeDust";

    private static bool ValidRect(long x, long z, long width, long height) =>
        width is >= 1 and <= 4096 && height is >= 1 and <= 4096 && width * height <= 4096 &&
        x >= 0 && z >= 0 && x <= int.MaxValue - width && z <= int.MaxValue - height;

    private static void Validate(TestPlanStepValidationContext validation, TestStepModel step)
    {
        bool Literal(string key, out string raw) => step.Attributes.TryGetValue(key, out raw) &&
            !raw.StartsWith("$", StringComparison.Ordinal);
        long Number(string key, long minimum) =>
            Literal(key, out var raw) && TestPlanValidator.TryParseInt(raw, out long value) ? value : minimum;

        if (Literal("mapId", out var map) && !ValidMapId(map))
            validation.Error("<ReadGasDensity mapId> 需要规范的 Map_N 标识。");
        if (Literal("gasType", out var gas) && !ValidGas(gas))
            validation.Error("<ReadGasDensity gasType> 需要精确的原版气体名称。");
        if (!ValidRect(Number("x", 0), Number("z", 0), Number("width", 1), Number("height", 1)))
            validation.Error("<ReadGasDensity> 需要非负坐标和 1 至 4096 格的有效矩形。");
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        string map = context.ResolveValue(step.Attributes["mapId"]) as string;
        string gas = context.ResolveValue(step.Attributes["gasType"]) as string;
        int Number(string key)
        {
            if (!step.Attributes.TryGetValue(key, out var raw)) return 1;
            object value = context.ResolveValue(raw);
            if (value is int i) return i;
            if (value is long n && n >= int.MinValue && n <= int.MaxValue) return (int)n;
            throw new TestPlanException(TestPlanErrorKind.StepError, "<ReadGasDensity " + key + "> 需要整数。");
        }
        int x = Number("x"), z = Number("z"), width = Number("width"), height = Number("height");
        if (!ValidMapId(map) || !ValidGas(gas) || !ValidRect(x, z, width, height))
            throw new TestPlanException(TestPlanErrorKind.StepError, "<ReadGasDensity> 地图、气体种类或矩形无效。");

        var args = new JsonObject();
        args.Add("mapId", map);
        args.Add("gasType", gas);
        args.Add("x", x);
        args.Add("z", z);
        args.Add("width", width);
        args.Add("height", height);
        var sample = await PlanNativeTool.CallAsync(runtime, "rimworld/get_cells_info", args, ct);
        Verify(sample, map, gas, x, z, width, height);
        return sample;
    }

    private static void Verify(JsonObject sample, string map, string gas, int x, int z, int width, int height)
    {
        SemanticException Invalid(string reason) => new(SemanticErrorKind.SemanticVerificationFailed,
            "ReadGasDensity " + reason, sample);
        string game = GetString(sample, "gameId");
        if (sample.FirstDuplicateName() != null || game?.Length != 32 ||
            !Guid.TryParseExact(game, "N", out var gameId) || gameId == Guid.Empty ||
            !(GetInt(sample, "gameTick") >= 0) || GetBool(sample, "readOnly") != true ||
            GetString(sample, "source") != "GasGrid.DensityAt" || GetBool(sample, "truncated") != false)
            throw Invalid("回执缺少有效的采样来源、时钟或完整性标志。");
        if (GetString(sample, "mapId") != map || GetString(sample, "gasType") != gas ||
            GetInt(sample, "x") != x || GetInt(sample, "z") != z ||
            GetInt(sample, "width") != width || GetInt(sample, "height") != height)
            throw Invalid("回执的地图、气体或矩形与请求不一致。");

        string dlc = gas switch { "ToxGas" => "Biotech", "DeadlifeDust" => "Anomaly", _ => null };
        if (!sample.TryGet("requiredDlc", out var required) ||
            !(dlc == null ? required.IsNull : required.IsString && required.AsString() == dlc) ||
            !sample.TryGet("cells", out var rawCells) || rawCells is not JsonArray cells ||
            !sample.TryGet("density", out var scalar))
            throw Invalid("回执缺少格明细、密度字段或正确的 DLC 归属。");

        string state = GetString(sample, "state");
        if (state == "dlcUnavailable" && dlc != null && cells.Count == 0 && scalar.IsNull) return;
        if (state != "sampled" || cells.Count != width * height || (cells.Count != 1 && !scalar.IsNull))
            throw Invalid("采样状态、明细数量或单格密度字段不一致。");
        var seen = new HashSet<(int, int)>();
        for (int i = 0; i < cells.Count; ++i)
        {
            var row = cells[i] as JsonObject;
            if (row == null || row.FirstDuplicateName() != null ||
                GetInt(row, "x") is not int cx || GetInt(row, "z") is not int cz ||
                cx < x || cx >= x + width || cz < z || cz >= z + height || !seen.Add((cx, cz)) ||
                GetInt(row, "density") is not int density || density < 0 || density > byte.MaxValue ||
                (cells.Count == 1 && GetInt(sample, "density") != density))
                throw Invalid("格坐标超界或重复、密度超出字节范围，或单格投影与明细不一致。");
        }
    }
}
