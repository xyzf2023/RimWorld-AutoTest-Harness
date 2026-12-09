using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class GameConditionTestPlanStep
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(new PlanStepSpec("ReadGameConditions", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("mapId", PlanAttrType.LiteralOrRef).Optional("defName", PlanAttrType.LiteralOrRef)
            .Optional("limit", PlanAttrType.IntOrRef).WithValidation(Validate)
            .WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Read);
    }

    private static bool ExactMapId(string id) => id != null && id.StartsWith("Map_", StringComparison.Ordinal) &&
        int.TryParse(id.Substring(4), NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
        id == "Map_" + number.ToString(CultureInfo.InvariantCulture);

    private static bool ExactDefName(string name) => !string.IsNullOrWhiteSpace(name) && name == name.Trim();

    private static void Validate(TestPlanStepValidationContext validation, TestStepModel step)
    {
        if (step.Attributes.TryGetValue("mapId", out var map) && !map.StartsWith("$", StringComparison.Ordinal) && !ExactMapId(map))
            validation.Error("<ReadGameConditions mapId> 需要规范的 Map_N 标识。");
        if (step.Attributes.TryGetValue("defName", out var def) && !def.StartsWith("$", StringComparison.Ordinal) && !ExactDefName(def))
            validation.Error("<ReadGameConditions defName> 需要精确的 Def 名称。");
        if (step.Attributes.TryGetValue("limit", out var raw) && TestPlanValidator.TryParseInt(raw, out long limit) &&
            (limit < 1 || limit > 1024)) validation.Error("<ReadGameConditions limit> 需要 1..1024。");
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        string Selector(string raw) => raw.StartsWith("$", StringComparison.Ordinal) ? ctx.ResolveValue(raw) as string : raw;
        string map = Selector(step.Attributes["mapId"]);
        string def = step.Attributes.TryGetValue("defName", out var rawDef) ? Selector(rawDef) : null;
        int limit = step.Attributes.TryGetValue("limit", out var rawLimit) ? ctx.ResolveInt(rawLimit, "limit") : 128;
        if (!ExactMapId(map) || (rawDef != null && !ExactDefName(def)) || limit < 1 || limit > 1024)
            throw new TestPlanException(TestPlanErrorKind.StepError, "游戏条件的地图、Def 或读取上限无效。");
        var args = new JsonObject();
        args.Add("mapId", map);
        if (def != null) args.Add("defName", def);
        args.Add("limit", limit);
        var sample = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_game_conditions", args, ct);
        GameConditionEvidence.Verify(sample, map, def, limit);
        return sample;
    }
}
