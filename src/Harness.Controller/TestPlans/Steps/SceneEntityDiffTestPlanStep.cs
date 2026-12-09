using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class SceneEntityDiffTestPlanStep
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(
            new PlanStepSpec("DiffScene", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .Required("before", PlanAttrType.ValueOrRef).Required("after", PlanAttrType.ValueOrRef)
                .Optional("defName", PlanAttrType.LiteralOrRef).Optional("category", PlanAttrType.LiteralOrRef)
                .Optional("requireSingleAdded", PlanAttrType.BoolOrRef)
                .WithMutation(StepMutationMetadata.PureRead), Execute);
    }

    private static Task<object> Execute(IGameRuntime runtime, TestPlanContext context, TestStepModel step,
        CancellationToken cancellationToken)
    {
        var before = context.ResolveValue(step.Attributes["before"]) as JsonObject;
        var after = context.ResolveValue(step.Attributes["after"]) as JsonObject;
        string Selector(string name)
        {
            if (!step.Attributes.TryGetValue(name, out string raw)) return null;
            string value = raw.StartsWith("$", System.StringComparison.Ordinal)
                ? context.ResolveValue(raw) as string : raw;
            return !string.IsNullOrWhiteSpace(value) ? value.Trim() :
                throw SnapshotComparisonDomain.Insufficient(name, "筛选条件需要非空文本");
        }
        bool single = step.Attributes.TryGetValue("requireSingleAdded", out string require) &&
            context.ResolveBool(require, "<DiffScene requireSingleAdded>");
        return Task.FromResult<object>(
            SceneEntityDiff.Compare(context.SnapshotDomain, before, after, Selector("defName"), Selector("category"), single));
    }
}
