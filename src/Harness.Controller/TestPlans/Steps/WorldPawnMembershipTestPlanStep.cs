using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class WorldPawnMembershipTestPlanStep
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(new PlanStepSpec("ReadWorldPawnMembership", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("pawnId", PlanAttrType.LiteralOrRef).Optional("expectedGameId", PlanAttrType.LiteralOrRef)
            .WithValidation(Validate).WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Read);
    }

    internal static bool ValidPawnId(string value) =>
        value != null && value.StartsWith("Thing_", StringComparison.Ordinal) && value.Length > 7 &&
        value.Trim() == value && value[value.Length - 1] >= '0' && value[value.Length - 1] <= '9';

    private static bool ValidGameId(string value) => value?.Length == 32 &&
        Guid.TryParseExact(value, "N", out Guid game) && game != Guid.Empty;

    private static void Validate(TestPlanStepValidationContext validation, TestStepModel step)
    {
        if (step.Attributes.TryGetValue("pawnId", out var pawn) && !pawn.StartsWith("$", StringComparison.Ordinal) && !ValidPawnId(pawn))
            validation.Error("<ReadWorldPawnMembership pawnId> 需要 Pawn 的精确 Thing 加载标识。");
        if (step.Attributes.TryGetValue("expectedGameId", out var game) && !game.StartsWith("$", StringComparison.Ordinal) && !ValidGameId(game))
            validation.Error("<ReadWorldPawnMembership expectedGameId> 需要非空的 N 格式 Game GUID。");
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken cancellationToken)
    {
        string Resolve(string raw) => raw.StartsWith("$", StringComparison.Ordinal) ? context.ResolveValue(raw) as string : raw;
        string pawn = Resolve(step.Attributes["pawnId"]);
        string expectedGame = step.Attributes.TryGetValue("expectedGameId", out var rawGame) ? Resolve(rawGame) : null;
        if (!ValidPawnId(pawn) || (rawGame != null && !ValidGameId(expectedGame)))
            throw new TestPlanException(TestPlanErrorKind.StepError, "世界名册查询需要精确的 Pawn 与 Game 标识。");

        var args = new JsonObject();
        args.Add("pawnId", pawn);
        if (expectedGame != null) args.Add("expectedGameId", expectedGame);
        var sample = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_world_pawn_membership", args, cancellationToken);
        Verify(sample, pawn, expectedGame);
        return sample;
    }

    private static void Verify(JsonObject sample, string pawn, string expectedGame)
    {
        void Require(bool valid, string reason)
        {
            if (!valid) throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "ReadWorldPawnMembership: " + reason, sample);
        }
        bool IsNull(string key) => sample.TryGet(key, out var value) && value.IsNull;

        string game = GetString(sample, "gameId");
        Require(sample != null && sample.FirstDuplicateName() == null && GetBool(sample, "success") == true &&
            GetBool(sample, "readOnly") == true && ValidGameId(game) && (expectedGame == null || game == expectedGame) &&
            !string.IsNullOrWhiteSpace(GetString(sample, "worldId")) && GetInt(sample, "gameTick") >= 0 &&
            GetString(sample, "pawnId") == pawn, "采样域或 Pawn 与请求不符。");

        bool? complete = GetBool(sample, "complete"), truncated = GetBool(sample, "truncated");
        int? scanned = GetInt(sample, "scannedCount"), limit = GetInt(sample, "scanLimit");
        Require(limit == 65536 && scanned >= 0 && scanned <= limit && truncated.HasValue &&
            (truncated == false || scanned == limit), "名册扫描计数与预算或截断标志不一致。");
        bool? contains = GetBool(sample, "contains"), dead = GetBool(sample, "dead"), spawned = GetBool(sample, "spawned");
        string group = GetString(sample, "group");
        if (GetString(sample, "membership") == "unknown")
        {
            Require(complete == false && !string.IsNullOrWhiteSpace(GetString(sample, "reason")) &&
                IsNull("contains") && IsNull("group") && IsNull("dead") && IsNull("spawned"), "未知名册结果须说明原因并保留空值。");
            return;
        }

        Require(complete == true && truncated == false && IsNull("reason"), "判定名册归属需要完整的无截断采样。");
        switch (GetString(sample, "membership"))
        {
            case "present":
                Require(contains == true && (group == "alive" || group == "mothballed" || group == "dead") &&
                    dead.HasValue && spawned.HasValue && scanned >= (spawned == true ? 2 : 1), "在册证据缺少实际登记或 Pawn 状态。");
                break;
            case "absent":
                Require(contains == false && IsNull("group") && ((scanned >= 1 && dead.HasValue && spawned == true) ||
                    (IsNull("dead") && IsNull("spawned"))), "不在册证据的分组或 Pawn 状态不一致。");
                break;
            default:
                Require(false, "未识别的名册结果。");
                break;
        }
    }
}
