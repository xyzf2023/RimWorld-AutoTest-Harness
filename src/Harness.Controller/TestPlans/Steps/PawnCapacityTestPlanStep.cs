using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class PawnCapacityTestPlanStep
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(
            new PlanStepSpec("ReadPawnCapacity", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .Required("pawn", PlanAttrType.PawnOrRef)
                .Required("capacityDef", PlanAttrType.LiteralOrRef)
                .Optional("mapId", PlanAttrType.LiteralOrRef)
                .WithValidation((context, step) =>
                {
                    foreach (string key in new[] { "pawn", "capacityDef", "mapId" })
                        if (step.Attributes.TryGetValue(key, out string value) && !ValidSelector(value))
                            context.Error("<ReadPawnCapacity " + key + "> requires an exact non-empty selector.");
                })
                .WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Read);
    }

    private static bool ValidSelector(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim() == value;

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext context, TestStepModel step,
        CancellationToken ct)
    {
        string Selector(string key)
        {
            string raw = step.Attributes[key];
            string value = key == "pawn" ? context.ResolvePawnId(raw)
                : raw.StartsWith("$", StringComparison.Ordinal) ? context.ResolveValue(raw) as string : raw;
            return ValidSelector(value) ? value : throw new TestPlanException(TestPlanErrorKind.StepError,
                "<ReadPawnCapacity " + key + "> must resolve to an exact non-empty identifier.");
        }

        string pawnId = Selector("pawn");
        string capacityDef = Selector("capacityDef");
        string mapId = step.Attributes.ContainsKey("mapId") ? Selector("mapId") : null;
        var arguments = new JsonObject();
        arguments.Add("pawnId", pawnId);
        arguments.Add("capacityDef", capacityDef);
        if (mapId != null) arguments.Add("mapId", mapId);
        JsonObject sample = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_pawn_capacity", arguments, ct);
        Verify(sample, pawnId, mapId, capacityDef);
        return sample;
    }

    internal static void Verify(JsonObject sample, string pawnId, string mapId, string capacityDef)
    {
        if (sample == null || sample.FirstDuplicateName() != null ||
            GetBool(sample, "success") != true || GetBool(sample, "readOnly") != true ||
            GetString(sample, "state") != "observed" || GetString(sample, "source") != "PawnCapacitiesHandler.GetLevel" ||
            GetString(sample, "pawnId") != pawnId || GetString(sample, "capacityDef") != capacityDef ||
            !sample.TryGet("mapId", out JsonValue actualMap) ||
            (!actualMap.IsNull && !ValidSelector(GetString(sample, "mapId"))) ||
            (mapId != null && GetString(sample, "mapId") != mapId) ||
            !Guid.TryParseExact(GetString(sample, "gameId"), "N", out Guid gameId) || gameId == Guid.Empty ||
            !(GetInt(sample, "gameTick") >= 0))
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                "Pawn capacity sample did not verify the requested pawn, capacity and sampling domain.", sample);

        bool? dead = GetBool(sample, "dead");
        if (!dead.HasValue || !sample.TryGet("level", out JsonValue raw) || !(raw is JsonNumber number) ||
            !TestPlanNumber.TryParse(number.Raw, out TestPlanNumber level) || (dead.Value && !level.IsZero))
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                "Pawn capacity sample requires a finite level and a consistent death state.", sample);
    }
}
