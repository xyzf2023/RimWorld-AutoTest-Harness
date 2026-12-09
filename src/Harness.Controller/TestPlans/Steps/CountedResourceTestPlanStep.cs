using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class CountedResourceTestPlanStep
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(new PlanStepSpec("ReadCountedResource", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("mapId", PlanAttrType.LiteralOrRef).Required("thingDef", PlanAttrType.LiteralOrRef)
            .WithValidation(Validate).WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Read);
    }

    private static bool ValidMapId(string id) => id != null && id.StartsWith("Map_", StringComparison.Ordinal) &&
        int.TryParse(id.Substring(4), NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
        id == "Map_" + number.ToString(CultureInfo.InvariantCulture);

    private static bool ValidDefName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 256 && name == name.Trim();

    private static void Validate(TestPlanStepValidationContext validation, TestStepModel step)
    {
        if (step.Attributes.TryGetValue("mapId", out string map) && !map.StartsWith("$", StringComparison.Ordinal) && !ValidMapId(map))
            validation.Error("<ReadCountedResource mapId> 需要规范的 Map_N 标识。");
        if (step.Attributes.TryGetValue("thingDef", out string def) && !def.StartsWith("$", StringComparison.Ordinal) && !ValidDefName(def))
            validation.Error("<ReadCountedResource thingDef> 需要精确的 ThingDef 名称（最长 256 个字符）。");
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        string Resolve(string raw) => raw.StartsWith("$", StringComparison.Ordinal) ? context.ResolveValue(raw) as string : raw;
        string map = Resolve(step.Attributes["mapId"]);
        string def = Resolve(step.Attributes["thingDef"]);
        if (!ValidMapId(map) || !ValidDefName(def))
            throw new TestPlanException(TestPlanErrorKind.StepError, "读取资源栏需要有效的地图标识和精确的 ThingDef 名称。");

        var args = new JsonObject();
        args.Add("mapId", map);
        args.Add("thingDef", def);
        JsonObject sample = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_counted_resource", args, ct);
        Verify(sample, map, def);
        return sample;
    }

    private static void Verify(JsonObject sample, string map, string def)
    {
        string game = GetString(sample, "gameId");
        if (sample.FirstDuplicateName() != null || GetBool(sample, "readOnly") != true ||
            game?.Length != 32 || !Guid.TryParseExact(game, "N", out var id) || id == Guid.Empty ||
            !(GetInt(sample, "gameTick") >= 0) || GetString(sample, "mapId") != map || GetString(sample, "thingDef") != def)
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "资源栏采样的身份、选择条件或只读标志无效。", sample);

        string source = GetString(sample, "source");
        bool nullCount = sample.TryGet("count", out var count) && count.IsNull;
        bool valid = GetString(sample, "state") switch
        {
            "recorded" => source == "ResourceCounter.AllCountedAmounts" && GetInt(sample, "count") >= 0,
            "cacheUnknown" => source == "ResourceCounter.AllCountedAmounts" && nullCount,
            "notCounted" => source == "ThingDef.CountAsResource" && nullCount,
            "unknownDef" => source == "DefDatabase<ThingDef>" && nullCount,
            _ => false
        };
        if (!valid)
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "资源栏采样的状态、来源或计数不一致。", sample);
    }
}
