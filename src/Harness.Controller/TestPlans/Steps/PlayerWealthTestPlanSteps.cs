using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class PlayerWealthTestPlanSteps
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(
            new PlanStepSpec("ReadPlayerWealth", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .WithSingleGameRequest()
                .Optional("forceRecount", PlanAttrType.BoolOrRef)
                .Optional("mapId", PlanAttrType.LiteralOrRef)
                .WithMutation(new StepMutationMetadata(MutationDomain.GameState, ResidueRisk.Low,
                    RecoveryCapability.None, ResourceEffect.MutatesExisting)),
            Read);
        registry.RegisterExecutable(
            new PlanStepSpec("ArrangePlayerWealth", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .WithSingleGameRequest()
                .Required("mapId", PlanAttrType.LiteralOrRef)
                .Required("defName", PlanAttrType.LiteralOrRef)
                .Required("minWealth", PlanAttrType.ValueOrRef)
                .Required("maxWealth", PlanAttrType.ValueOrRef)
                .Required("x", PlanAttrType.IntOrRef)
                .Required("z", PlanAttrType.IntOrRef)
                .Optional("width", PlanAttrType.IntOrRef)
                .Optional("height", PlanAttrType.IntOrRef)
                .WithValidation(ValidateBounds)
                .WithMutation(new StepMutationMetadata(MutationDomain.GameState | MutationDomain.Thing | MutationDomain.Map,
                    ResidueRisk.High, RecoveryCapability.None, ResourceEffect.CreatesHarnessOwned | ResourceEffect.MutatesExisting)),
            Arrange);
        registry.RegisterExecutable(
            new PlanStepSpec("RemovePlayerWealthFixture", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                .WithSingleGameRequest()
                .Required("fixtureId", PlanAttrType.LiteralOrRef)
                .WithMutation(new StepMutationMetadata(MutationDomain.GameState | MutationDomain.Thing | MutationDomain.Map,
                    ResidueRisk.High, RecoveryCapability.None, ResourceEffect.MutatesExisting)),
            Remove);
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        var args = new JsonObject();
        if (step.Attributes.TryGetValue("forceRecount", out string value))
            args.Add("forceRecount", context.ResolveBool(value, "<ReadPlayerWealth forceRecount>"));
        if (step.Attributes.TryGetValue("mapId", out string mapId))
            args.Add("mapId", context.ResolveString(mapId));
        return await PlanNativeTool.CallAsync(runtime, "rimautotest/read_player_wealth", args, ct);
    }

    private static async Task<object> Arrange(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        var args = new JsonObject();
        args.Add("mapId", context.ResolveString(step.Attributes["mapId"]));
        args.Add("defName", context.ResolveString(step.Attributes["defName"]));
        args.Add("minWealth", ResolveBound(context, step, "minWealth"));
        args.Add("maxWealth", ResolveBound(context, step, "maxWealth"));
        args.Add("x", context.ResolveInt(step.Attributes["x"], "<ArrangePlayerWealth x>"));
        args.Add("z", context.ResolveInt(step.Attributes["z"], "<ArrangePlayerWealth z>"));
        if (step.Attributes.TryGetValue("width", out string width))
            args.Add("width", context.ResolveInt(width, "<ArrangePlayerWealth width>"));
        if (step.Attributes.TryGetValue("height", out string height))
            args.Add("height", context.ResolveInt(height, "<ArrangePlayerWealth height>"));
        return await PlanNativeTool.CallAsync(runtime, "rimautotest/arrange_player_wealth", args, ct);
    }

    private static async Task<object> Remove(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        var args = new JsonObject();
        args.Add("fixtureId", context.ResolveString(step.Attributes["fixtureId"]));
        return await PlanNativeTool.CallAsync(runtime, "rimautotest/remove_player_wealth_fixture", args, ct);
    }

    private static void ValidateBounds(TestPlanStepValidationContext context, TestStepModel step)
    {
        double? min = ValidateBound(context, step, "minWealth");
        double? max = ValidateBound(context, step, "maxWealth");
        if (min.HasValue && max.HasValue && min.Value > max.Value)
            context.Error("<ArrangePlayerWealth> requires minWealth <= maxWealth.");
    }

    private static double? ValidateBound(TestPlanStepValidationContext context, TestStepModel step, string name)
    {
        if (!step.Attributes.TryGetValue(name, out string raw) || raw.StartsWith("$", StringComparison.Ordinal))
            return null;
        if (TestPlanValidator.TryParseFloating(raw, out double value) && value >= 0)
            return value;
        context.Error($"<ArrangePlayerWealth {name}> must be a finite, non-negative number or $variable.");
        return null;
    }

    private static JsonNumber ResolveBound(TestPlanContext context, TestStepModel step, string name)
    {
        object value = context.ResolveValue(step.Attributes[name]);
        if (value is long integer && integer >= 0)
            return new JsonNumber(integer.ToString(CultureInfo.InvariantCulture));
        if (value is double number && !double.IsNaN(number) && !double.IsInfinity(number) && number >= 0)
            return new JsonNumber(number.ToString("R", CultureInfo.InvariantCulture));
        throw new TestPlanException(TestPlanErrorKind.StepError,
            $"<ArrangePlayerWealth {name}> must resolve to a finite, non-negative number.");
    }
}
