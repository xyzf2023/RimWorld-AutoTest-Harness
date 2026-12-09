using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    internal sealed class AgentDebugRuntimeStateRuntime : IDebugRuntimeStateRuntime
    {
        private readonly AgentClient client;

        private AgentDebugRuntimeStateRuntime(AgentClient client)
        {
            this.client = client;
        }

        public static IDebugRuntimeStateRuntime Resolve(IGameRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");

            IDebugRuntimeStateRuntime direct = runtime as IDebugRuntimeStateRuntime;
            if (direct != null) return direct;

            AgentClient client = runtime as AgentClient;
            if (client != null) return new AgentDebugRuntimeStateRuntime(client);

            throw new CapabilityMissingException(
                "The active semantic runtime does not expose generic debug runtime-state control.");
        }

        public Task<JsonValue> GetDebugStateAsync(CancellationToken cancellationToken)
        {
            return client.CallToolAsync(
                "rimautotest/get_debug_state",
                new JsonObject(),
                cancellationToken);
        }

        public Task<JsonValue> EnsureDebugStateAsync(
            bool? devMode,
            bool? godMode,
            bool? unlimitedPower,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("setDevMode", devMode.HasValue);
            arguments.Add("devMode", devMode.GetValueOrDefault());
            arguments.Add("setGodMode", godMode.HasValue);
            arguments.Add("godMode", godMode.GetValueOrDefault());
            arguments.Add("setUnlimitedPower", unlimitedPower.HasValue);
            arguments.Add("unlimitedPower", unlimitedPower.GetValueOrDefault());
            return client.CallToolAsync(
                "rimautotest/ensure_debug_state",
                arguments,
                cancellationToken);
        }
    }
}
