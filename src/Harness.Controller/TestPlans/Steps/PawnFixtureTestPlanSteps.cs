using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class PawnFixtureTestPlanSteps
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        var create = new StepMutationMetadata(MutationDomain.Pawn | MutationDomain.Map | MutationDomain.GameState,
            ResidueRisk.High, RecoveryCapability.None, ResourceEffect.CreatesHarnessOwned | ResourceEffect.MutatesExisting);
        registry.RegisterExecutable(
            new PlanStepSpec("PreparePawn", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .WithSingleGameRequest()
                .Required("mapId", PlanAttrType.LiteralOrRef)
                .Required("pawnKindDefName", PlanAttrType.LiteralOrRef)
                .Optional("factionDefName", PlanAttrType.LiteralOrRef)
                .Optional("factionId", PlanAttrType.LiteralOrRef)
                .Optional("factionless", PlanAttrType.BoolOrRef)
                .Optional("hediffsJson", PlanAttrType.LiteralOrRef)
                .Optional("x", PlanAttrType.IntOrRef)
                .Optional("z", PlanAttrType.IntOrRef)
                .WithValidation(ValidatePrepare)
                .WithMutation(create),
            Prepare);
        registry.RegisterExecutable(
            new PlanStepSpec("SpawnPreparedPawn", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .WithSingleGameRequest()
                .Required("mapId", PlanAttrType.LiteralOrRef)
                .Required("pawn", PlanAttrType.PawnOrRef)
                .Optional("lordMode", PlanAttrType.LiteralOrRef)
                .Optional("lordId", PlanAttrType.LiteralOrRef)
                .Optional("x", PlanAttrType.IntOrRef)
                .Optional("z", PlanAttrType.IntOrRef)
                .WithValidation(ValidatePosition)
                .WithMutation(create),
            Spawn);
        registry.RegisterExecutable(
            new PlanStepSpec("ReadPawnFixture", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .WithSingleGameRequest()
                .Required("mapId", PlanAttrType.LiteralOrRef)
                .Required("pawn", PlanAttrType.PawnOrRef)
                .WithMutation(StepMutationMetadata.PureRead),
            async (runtime, context, step, ct) => await PlanNativeTool.CallAsync(runtime,
                "rimautotest/read_pawn_fixture", IdentityArgs(context, step), ct));
        registry.RegisterExecutable(
            new PlanStepSpec("RemovePawnFixture", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                .WithSingleGameRequest()
                .Required("mapId", PlanAttrType.LiteralOrRef)
                .Required("pawn", PlanAttrType.PawnOrRef)
                .WithMutation(new StepMutationMetadata(MutationDomain.Pawn | MutationDomain.Map | MutationDomain.GameState,
                    ResidueRisk.High, RecoveryCapability.None, ResourceEffect.MutatesExisting)),
            async (runtime, context, step, ct) => await PlanNativeTool.CallAsync(runtime,
                "rimautotest/remove_pawn_fixture", IdentityArgs(context, step), ct));
    }

    private static async Task<object> Prepare(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        var args = new JsonObject();
        args.Add("mapId", context.ResolveString(step.Attributes["mapId"]));
        args.Add("pawnKindDefName", context.ResolveString(step.Attributes["pawnKindDefName"]));
        AddOptionalString(args, context, step, "factionDefName");
        AddOptionalString(args, context, step, "factionId");
        if (step.Attributes.TryGetValue("factionless", out string factionless))
            args.Add("factionless", context.ResolveBool(factionless, "<PreparePawn factionless>"));
        if (step.Attributes.TryGetValue("hediffsJson", out string raw))
        {
            try
            {
                args.Add("hediffs", ParseHediffs(context.ResolveValue(raw)));
            }
            catch (FormatException ex)
            {
                throw new TestPlanException(TestPlanErrorKind.StepError, "<PreparePawn hediffsJson> " + ex.Message);
            }
        }
        AddPosition(args, context, step);
        return await PlanNativeTool.CallAsync(runtime, "rimautotest/prepare_pawn", args, ct);
    }

    private static async Task<object> Spawn(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        JsonObject args = IdentityArgs(context, step);
        AddOptionalString(args, context, step, "lordMode");
        AddOptionalString(args, context, step, "lordId");
        AddPosition(args, context, step);
        return await PlanNativeTool.CallAsync(runtime, "rimautotest/spawn_prepared_pawn", args, ct);
    }

    private static JsonObject IdentityArgs(TestPlanContext context, TestStepModel step)
    {
        var args = new JsonObject();
        args.Add("mapId", context.ResolveString(step.Attributes["mapId"]));
        args.Add("pawnId", context.ResolvePawnId(step.Attributes["pawn"]));
        return args;
    }

    private static void AddOptionalString(JsonObject args, TestPlanContext context, TestStepModel step, string name)
    {
        if (step.Attributes.TryGetValue(name, out string value)) args.Add(name, context.ResolveString(value));
    }

    private static void AddPosition(JsonObject args, TestPlanContext context, TestStepModel step)
    {
        if (step.Attributes.TryGetValue("x", out string x))
        {
            args.Add("x", context.ResolveInt(x, $"<{step.ElementName} x>"));
            args.Add("z", context.ResolveInt(step.Attributes["z"], $"<{step.ElementName} z>"));
        }
    }

    private static void ValidatePrepare(TestPlanStepValidationContext context, TestStepModel step)
    {
        ValidatePosition(context, step);
        if (!step.Attributes.ContainsKey("factionDefName") && !step.Attributes.ContainsKey("factionId") &&
            !step.Attributes.ContainsKey("factionless"))
            context.Error("<PreparePawn> requires factionDefName, factionId or factionless=true.");
        if (step.Attributes.TryGetValue("hediffsJson", out string raw) && !raw.StartsWith("$", StringComparison.Ordinal))
        {
            try { ParseHediffs(raw); }
            catch (FormatException ex) { context.Error("<PreparePawn hediffsJson> " + ex.Message); }
        }
    }

    private static void ValidatePosition(TestPlanStepValidationContext context, TestStepModel step)
    {
        if (step.Attributes.ContainsKey("x") != step.Attributes.ContainsKey("z"))
            context.Error($"<{step.ElementName}> requires x and z together.");
    }

    private static JsonArray ParseHediffs(object value)
    {
        if (value is string json)
        {
            // 支持的结构只有外层数组及条目对象。先限制嵌套，再调用通用解析器。
            bool quoted = false;
            int depth = 0;
            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (quoted && ch == '\\') { i++; continue; }
                if (ch == '"') { quoted = !quoted; continue; }
                if (quoted) continue;
                if (ch == '{' || ch == '[') depth++;
                if (ch == '}' || ch == ']') depth--;
                if (depth < 0 || depth > 2)
                    throw new FormatException("Expected a JSON array of Hediff objects with scalar fields.");
            }
            value = JsonValue.Parse(json);
        }
        return value as JsonArray ?? throw new FormatException("Expected a JSON array of Hediff objects.");
    }
}
