using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    internal static class PlanNativeTool
    {
        public static async Task<JsonObject> CallAsync(
            IGameRuntime runtime, string toolName, JsonObject arguments, CancellationToken cancellationToken)
        {
            var client = runtime as AgentClient;
            if (client == null)
                throw new CapabilityMissingException("The active runtime does not expose " + toolName + ".");

            JsonValue reply = await client.CallToolAsync(toolName, arguments, cancellationToken);
            JsonObject result = SemanticJson.ResultObject(reply, toolName + " returned a non-object result.");
            if (SemanticJson.GetBool(result, "success") != true)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    toolName + " did not succeed: " + result.ToJsonString(), result);
            return result;
        }
    }
}
