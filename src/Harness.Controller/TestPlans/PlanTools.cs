using System;
using System.IO;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    // CLI 与 Automation 共用完整规格、解析、校验与输出，调用方负责各自的路径权限。
    public sealed class PlanToolResult
    {
        public int ExitCode { get; }
        public string Json { get; }
        internal PlanToolResult(int exitCode, string json) { ExitCode = exitCode; Json = json; }
    }

    public static class PlanTools
    {
        public static PlanToolResult FindStep(string query, int limit) =>
            new PlanToolResult(0, TestPlanStepLookup.Search(query, limit).ToJsonString());

        public static PlanToolResult Validate(string source, string xml = null, string headlessProbePolicies = null)
        {
            TestPlan plan;
            TestPlanValidationReport report;
            try
            {
                plan = xml == null ? TestPlanParser.Parse(source) : TestPlanParser.ParseText(xml, source);
                report = TestPlanValidator.CollectErrors(plan);
            }
            catch (TestPlanException ex) when (ex.Kind == TestPlanErrorKind.ValidationError)
            {
                return ValidationFailure(ex.Message, source, "TestPlan");
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return ValidationFailure(ex.Message, source, "TestPlan");
            }
            if (report.TotalErrorCount > 0)
            {
                return ValidationErrors(report, plan.SourcePath);
            }

            TestPlanLaunchRecommendation requirement;
            try
            {
                requirement = TestPlanLaunchRequirements.Evaluate(plan, headlessProbePolicies);
            }
            catch (TestPlanException ex) when (ex.Kind == TestPlanErrorKind.ValidationError)
            {
                return ValidationFailure(ex.Message, plan.SourcePath, "HeadlessProbePolicies");
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return ValidationFailure(ex.Message, plan.SourcePath, "HeadlessProbePolicies");
            }

            int stepCount = 0;
            foreach (TestCaseModel testCase in plan.Cases)
            {
                stepCount += testCase.Arrange.Count + testCase.Act.Count +
                    testCase.Assert.Count + testCase.Cleanup.Count;
            }

            JsonArray runtimeChecks = new JsonArray();
            runtimeChecks.Add(JsonValue.FromObject("静态校验仅验证 XML 语法、步骤规格、变量名与启动模式，不证明游戏内行为通过。"));
            runtimeChecks.Add(JsonValue.FromObject("被测 MOD 实际加载、DefName/ThingDef 存在性及 Harmony 补丁生效需在游戏运行时核对。"));
            runtimeChecks.Add(JsonValue.FromObject("小人寻路、战斗/工作 AI、tick 推进与存读档状态需以实机运行证据为准。"));

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "test-plan-validate");
            output.Add("source", plan.SourcePath);
            output.Add("testCaseCount", plan.Cases.Count);
            output.Add("stepCount", stepCount);
            output.Add("recommendedLaunchMode", requirement.RecommendedLaunchMode);
            output.Add("graphicsRequirement", requirement.GraphicsRequirement);
            output.Add("runtimeChecks", runtimeChecks);
            return new PlanToolResult(0, output.ToJsonString());
        }

        private static PlanToolResult ValidationErrors(TestPlanValidationReport report, string source)
        {
            JsonObject output = report.ToJson();
            output.Add("command", "test-plan-validate");
            output.Add("source", source);
            return new PlanToolResult(2, output.ToJsonString());
        }

        private static PlanToolResult ValidationFailure(string message, string source, string element)
        {
            var report = new TestPlanValidationReport();
            report.Add(null, null, null, element, message);
            return ValidationErrors(report, source);
        }
    }
}
