using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class ResearchTestPlanStep
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(new PlanStepSpec("ReadResearch", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("projectDef", PlanAttrType.LiteralOrRef).Optional("expectedGameId", PlanAttrType.LiteralOrRef)
            .WithValidation(Validate).WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Read);
    }

    private static bool ValidProject(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 256 && value == value.Trim();

    private static bool ValidGame(string value) => value?.Length == 32 &&
        Guid.TryParseExact(value, "N", out var game) && game != Guid.Empty;

    private static void Validate(TestPlanStepValidationContext validation, TestStepModel step)
    {
        if (step.Attributes.TryGetValue("projectDef", out var project) && !project.StartsWith("$", StringComparison.Ordinal) && !ValidProject(project))
            validation.Error("<ReadResearch projectDef> 需要精确的科研项目 Def 名称（最长 256 个字符）。");
        if (step.Attributes.TryGetValue("expectedGameId", out var game) && !game.StartsWith("$", StringComparison.Ordinal) && !ValidGame(game))
            validation.Error("<ReadResearch expectedGameId> 需要非空的 N 格式 Game GUID。");
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        string Resolve(string raw) => raw.StartsWith("$", StringComparison.Ordinal) ? context.ResolveValue(raw) as string : raw;
        string project = Resolve(step.Attributes["projectDef"]);
        string game = step.Attributes.TryGetValue("expectedGameId", out var rawGame) ? Resolve(rawGame) : null;
        if (!ValidProject(project) || (rawGame != null && !ValidGame(game)))
            throw new TestPlanException(TestPlanErrorKind.StepError, "读取科研进度需要有效的科研项目名称及 Game 选择条件。");

        var args = new JsonObject();
        args.Add("projectDef", project);
        if (game != null) args.Add("expectedGameId", game);
        var sample = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_research", args, ct);
        Verify(sample, project, game);
        return sample;
    }

    private static void Verify(JsonObject sample, string project, string game)
    {
        string actualGame = GetString(sample, "gameId");
        if (sample == null || sample.FirstDuplicateName() != null || GetBool(sample, "success") != true ||
            GetBool(sample, "readOnly") != true || GetString(sample, "state") != "observed" ||
            GetString(sample, "source") != "ResearchManager.progress" || GetString(sample, "unit") != "researchPoints" ||
            GetString(sample, "projectDef") != project || !ValidGame(actualGame) || (game != null && game != actualGame) ||
            !(GetInt(sample, "gameTick") >= 0) || !GetBool(sample, "isCurrent").HasValue)
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "科研采样的项目、Game、单位或来源无效。", sample);

        var recorded = GetBool(sample, "recorded");
        var finished = GetBool(sample, "finished");
        if (!recorded.HasValue || !TryPoints(sample, "progress", out var progress) || !TryPoints(sample, "baseCost", out var cost) ||
            cost.CompareTo(default) <= 0 || progress.CompareTo(default) < 0 || progress.CompareTo(cost) > 0 ||
            (!recorded.Value && !progress.IsZero) || finished != (progress.CompareTo(cost) == 0))
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "科研采样的字典记录、实际点数、成本或完成状态不一致。", sample);
    }

    private static bool TryPoints(JsonObject sample, string key, out TestPlanNumber points)
    {
        points = default;
        return sample.TryGet(key, out var raw) && raw is JsonNumber number && TestPlanNumber.TryParse(number.Raw, out points) &&
            float.TryParse(number.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float single) &&
            !float.IsInfinity(single) && (single != 0 || points.IsZero);
    }
}
