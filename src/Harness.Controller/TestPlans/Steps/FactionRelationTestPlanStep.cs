using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class FactionRelationTestPlanStep
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(new PlanStepSpec("ReadFactionRelation", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("fromId", PlanAttrType.LiteralOrRef).Required("toId", PlanAttrType.LiteralOrRef)
            .WithValidation(Validate).WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Read);
    }

    private static void Validate(TestPlanStepValidationContext validation, TestStepModel step)
    {
        foreach (string key in new[] { "fromId", "toId" })
            if (step.Attributes.TryGetValue(key, out string raw) && !raw.StartsWith("$", StringComparison.Ordinal) &&
                !LetterIntervalEvidence.IsFactionId(raw))
                validation.Error("<ReadFactionRelation " + key + "> 需要规范的派系实例 ID，例如 Faction_1。");
        if (step.Attributes.TryGetValue("fromId", out string from) && step.Attributes.TryGetValue("toId", out string to) && from == to)
            validation.Error("<ReadFactionRelation> 需要两个不同的派系实例。");
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        string from = context.ResolveValue(step.Attributes["fromId"]) as string;
        string to = context.ResolveValue(step.Attributes["toId"]) as string;
        if (!LetterIntervalEvidence.IsFactionId(from) || !LetterIntervalEvidence.IsFactionId(to))
            throw new TestPlanException(TestPlanErrorKind.StepError, "读取外交关系需要两个规范的派系实例 ID。");
        if (from == to)
            throw new TestPlanException(TestPlanErrorKind.StepError, "无法读取派系对自身的外交关系：" + from);

        var args = new JsonObject();
        args.Add("fromId", from);
        args.Add("toId", to);
        var sample = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_faction_relation", args, ct);
        Verify(sample, from, to);
        return sample;
    }

    private static void Verify(JsonObject sample, string from, string to)
    {
        string game = GetString(sample, "gameId");
        if (sample == null || sample.FirstDuplicateName() != null || GetBool(sample, "success") != true ||
            GetBool(sample, "readOnly") != true || GetString(sample, "state") != "observed" ||
            game?.Length != 32 || !Guid.TryParseExact(game, "N", out Guid id) || id == Guid.Empty ||
            !(GetInt(sample, "gameTick") >= 0) || GetString(sample, "fromId") != from ||
            GetString(sample, "toId") != to || GetString(sample, "direction") != "outgoing")
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "外交采样的局、派系实例或方向与请求不符。", sample);

        string kind = GetString(sample, "kind");
        int? baseGoodwill = GetInt(sample, "baseGoodwill");
        int? goodwill = GetInt(sample, "goodwill");
        bool validGoodwill = GetString(sample, "goodwillState") switch
        {
            "known" => InGoodwillRange(goodwill) && goodwill <= baseGoodwill,
            "uncached" => sample.TryGet("goodwill", out var value) && value.IsNull,
            _ => false
        };
        bool? canIncrease = GetBool(sample, "canIncrease");
        bool? canDecrease = GetBool(sample, "canDecrease");
        if ((kind != "Hostile" && kind != "Neutral" && kind != "Ally") ||
            !InGoodwillRange(baseGoodwill) || !validGoodwill || !canIncrease.HasValue ||
            !canDecrease.HasValue || (canIncrease.Value && !canDecrease.Value))
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "外交采样的关系种类、好感数值或调整许可无效。", sample);
    }

    private static bool InGoodwillRange(int? value) => value >= -100 && value <= 100;
}
