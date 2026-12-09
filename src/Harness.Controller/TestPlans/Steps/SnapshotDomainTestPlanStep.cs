using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class SnapshotDomainTestPlanStep
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(
            new PlanStepSpec("AssertSnapshotDomain", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                .Required("before", PlanAttrType.ValueOrRef)
                .Required("after", PlanAttrType.ValueOrRef)
                .Optional("mode", PlanAttrType.LiteralOrRef)
                .Optional("load", PlanAttrType.ValueOrRef)
                .WithMutation(StepMutationMetadata.PureRead), Execute);
    }

    internal static JsonObject Check(TestPlanContext context, TestStepModel step, JsonObject before, JsonObject after)
    {
        string mode = step.Attributes.TryGetValue("mode", out string rawMode)
            ? context.ResolveString(rawMode) : "strictSameGame";
        JsonObject load = null;
        if (step.Attributes.TryGetValue("load", out string rawLoad))
        {
            load = context.ResolveValue(rawLoad) as JsonObject ??
                throw SnapshotComparisonDomain.Insufficient("load", "需要完整的 LoadScenario 结果");
        }
        return context.SnapshotDomain.Verify(before, after, mode, load);
    }

    private static Task<object> Execute(IGameRuntime runtime, TestPlanContext context, TestStepModel step,
        CancellationToken cancellationToken)
    {
        var before = context.ResolveValue(step.Attributes["before"]) as JsonObject;
        var after = context.ResolveValue(step.Attributes["after"]) as JsonObject;
        return Task.FromResult<object>(Check(context, step, before, after));
    }
}
