using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal interface IStateSurfaceRuntime
    {
        Task<JsonValue> DiscoverStateSurfaceAsync(
            string assembly,
            string scope,
            string query,
            int maxTypes,
            int maxMembers,
            CancellationToken cancellationToken);

        Task<JsonValue> SnapshotStateSurfaceAsync(
            string assembly,
            string scope,
            string query,
            int maxEntries,
            CancellationToken cancellationToken);
    }
}

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    internal sealed class AgentStateSurfaceRuntime : IStateSurfaceRuntime
    {
        private readonly AgentClient client;

        private AgentStateSurfaceRuntime(AgentClient client)
        {
            this.client = client;
        }

        internal static IStateSurfaceRuntime Resolve(IGameRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");
            IStateSurfaceRuntime direct = runtime as IStateSurfaceRuntime;
            if (direct != null) return direct;
            AgentClient client = runtime as AgentClient;
            if (client != null) return new AgentStateSurfaceRuntime(client);
            throw new CapabilityMissingException(
                "The active semantic runtime does not expose adaptive state-surface observation.");
        }

        public Task<JsonValue> DiscoverStateSurfaceAsync(
            string assembly,
            string scope,
            string query,
            int maxTypes,
            int maxMembers,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("assembly", assembly);
            if (!string.IsNullOrWhiteSpace(scope)) arguments.Add("scope", scope.Trim());
            if (!string.IsNullOrWhiteSpace(query)) arguments.Add("query", query.Trim());
            arguments.Add("maxTypes", maxTypes);
            arguments.Add("maxMembers", maxMembers);
            return client.CallToolAsync(
                "rimautotest/discover_state_surface",
                arguments,
                cancellationToken,
                TimeSpan.FromSeconds(10));
        }

        public Task<JsonValue> SnapshotStateSurfaceAsync(
            string assembly,
            string scope,
            string query,
            int maxEntries,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("assembly", assembly);
            if (!string.IsNullOrWhiteSpace(scope)) arguments.Add("scope", scope.Trim());
            if (!string.IsNullOrWhiteSpace(query)) arguments.Add("query", query.Trim());
            arguments.Add("maxEntries", maxEntries);
            return client.CallToolAsync(
                "rimautotest/snapshot_state_surface",
                arguments,
                cancellationToken,
                TimeSpan.FromSeconds(10));
        }
    }
}