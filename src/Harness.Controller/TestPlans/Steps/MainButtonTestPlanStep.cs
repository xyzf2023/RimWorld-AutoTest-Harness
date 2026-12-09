using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class MainButtonTestPlanStep
{
    internal static void Validate(TestPlanStepValidationContext validation, TestStepModel step)
    {
        string Literal(string key) =>
            step.Attributes.TryGetValue(key, out string raw) && !raw.StartsWith("$", StringComparison.Ordinal) ? raw : null;

        string error = ArgumentError(Literal("defName"), Literal("expectedView"), Literal("outcome"), Literal("operationId"));
        if (error != null) validation.Error("<ActivateMainButton> " + error);
        if (TestPlanValidator.TryParseInt(Literal("timeoutMs"), out long timeout) && (timeout < 250 || timeout > 60000))
            validation.Error("<ActivateMainButton timeoutMs> must be between 250 and 60000.");
    }

    internal static async Task<object> Activate(IGameRuntime runtime, TestPlanContext context,
        TestStepModel step, CancellationToken cancellationToken)
    {
        string Resolve(string key)
        {
            string raw = step.Attributes[key];
            if (!raw.StartsWith("$", StringComparison.Ordinal)) return raw;
            return context.ResolveValue(raw) as string ?? throw new TestPlanException(TestPlanErrorKind.StepError,
                "<ActivateMainButton " + key + "> must resolve to a string.");
        }

        string defName = Resolve("defName"), view = Resolve("expectedView"), outcome = Resolve("outcome");
        string operationId = step.Attributes.ContainsKey("operationId") ? Resolve("operationId") : Guid.NewGuid().ToString("N");
        int timeout = step.Attributes.TryGetValue("timeoutMs", out string rawTimeout) ? context.ResolveInt(rawTimeout, "timeoutMs") : 3000;
        string error = ArgumentError(defName, view, outcome, operationId);
        if (error != null || timeout < 250 || timeout > 60000)
            throw new TestPlanException(TestPlanErrorKind.StepError, "<ActivateMainButton> " + (error ?? "timeoutMs is out of range."));

        JsonValue reply = await AgentUiInteractionRuntime.ResolveMainButton(runtime)
            .ActivateMainButtonAsync(defName, operationId, view, outcome, timeout, cancellationToken);
        return MainButtonEvidence.Verify(reply, defName, operationId, view, outcome);
    }

    private static string ArgumentError(string defName, string view, string outcome, string operationId)
    {
        if (defName != null && (string.IsNullOrWhiteSpace(defName) || defName != defName.Trim()))
            return "defName requires an exact MainButtonDef identity.";
        if (operationId != null && !MainButtonEvidence.ValidId(operationId))
            return "operationId requires a nonzero lowercase N-format GUID.";
        if (view != null && view != "world" && view != "map") return "expectedView must be map or world.";
        if (outcome == null) return null;
        switch (outcome)
        {
            case "world":
            case "map":
            case "worldTabClosed":
                if (defName != null && defName != "World") return "A world-view transition requires the World button.";
                if (view != null && view != (outcome == "world" ? "map" : "world")) return "The expected starting view conflicts with the requested outcome.";
                break;
            case "tabOpened":
            case "tabClosed":
            case "workerReturned":
                if (defName == "World") return "World requires an observable world-view or open-tab transition.";
                break;
            default:
                return "Unknown main button outcome.";
        }
        return null;
    }
}
