using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class ProbeTestPlanSteps
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("ReadProbe", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .Required("root", PlanAttrType.ProbeRoot)
                    .Optional("pawn", PlanAttrType.LiteralOrRef)
                    .Optional("thing", PlanAttrType.LiteralOrRef)
                    .Optional("type", PlanAttrType.TypeLiteral)
                    .Required("path", PlanAttrType.PathLiteral)
                    .Required("policy", PlanAttrType.PolicyLiteral)
                    .WithValidation(TestPlanStepValidation.ValidateProbeShape)
                    .WithMutation(StepMutationMetadata.PureRead),
                ReadProbe);
        }

        internal static async Task<object> ReadProbe(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            string objectId = ResolveObjectId(context, step);
            string type = step.Attributes.ContainsKey("type") ? context.ResolveString(step.Attributes["type"]) : null;
            return await ProbeSemanticService.ReadAsync(
                runtime,
                step.Attributes["root"],
                objectId,
                type,
                step.Attributes["path"],
                step.Attributes["policy"],
                ct);
        }

        internal static string ResolveObjectId(TestPlanContext context, TestStepModel step)
        {
            if (step.Attributes.ContainsKey("pawn")) return context.ResolvePawnId(step.Attributes["pawn"]);
            if (step.Attributes.ContainsKey("thing")) return context.ResolveThingId(step.Attributes["thing"]);
            return null;
        }

        internal static AgentClient.ReadOnlyCall PrepareReadOnlyCall(TestPlanContext context, TestStepModel step)
        {
            string objectId = ResolveObjectId(context, step);
            string type = step.Attributes.ContainsKey("type") ? context.ResolveString(step.Attributes["type"]) : null;
            ProbeSemanticService.ValidateRequest(step.Attributes["root"], type, step.Attributes["path"], step.Attributes["policy"]);
            var args = new JsonObject();
            args.Add("root", step.Attributes["root"]);
            args.Add("path", step.Attributes["path"]);
            args.Add("policy", step.Attributes["policy"]);
            if (!string.IsNullOrEmpty(objectId)) args.Add("objectId", objectId);
            if (!string.IsNullOrEmpty(type)) args.Add("type", type);
            return new AgentClient.ReadOnlyCall("rimautotest/read_probe", args);
        }
    }
}
