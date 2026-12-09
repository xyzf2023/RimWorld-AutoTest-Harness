using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    internal sealed class AgentSceneObservationRuntime : ISceneObservationRuntime
    {
        private readonly AgentClient client;

        private AgentSceneObservationRuntime(AgentClient client)
        {
            this.client = client;
        }

        internal static ISceneObservationRuntime Resolve(IGameRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");
            ISceneObservationRuntime direct = runtime as ISceneObservationRuntime;
            if (direct != null) return direct;
            AgentClient client = runtime as AgentClient;
            if (client != null) return new AgentSceneObservationRuntime(client);
            throw new CapabilityMissingException(
                "The active semantic runtime does not expose generic scene snapshots.");
        }

        public Task<JsonValue> ReadHeldThingsAsync(string anchorId, string mapId, string holderSlot,
            int maxDepth, int maxMembers, CancellationToken cancellationToken)
        {
            var arguments = new JsonObject();
            arguments.Add("anchorId", anchorId);
            if (mapId != null) arguments.Add("mapId", mapId);
            if (holderSlot != null) arguments.Add("holderSlot", holderSlot);
            arguments.Add("maxDepth", maxDepth);
            arguments.Add("maxMembers", maxMembers);
            return client.CallToolAsync("rimautotest/read_held_things", arguments, cancellationToken, TimeSpan.FromSeconds(10));
        }

        public Task<JsonValue> SnapshotSceneAsync(
            string scope,
            string category,
            string factionDefName,
            int? centerX,
            int? centerZ,
            int? radius,
            int maxEntries,
            string mapId,
            string entityId,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            if (!string.IsNullOrWhiteSpace(scope)) arguments.Add("scope", scope.Trim());
            if (!string.IsNullOrWhiteSpace(category)) arguments.Add("category", category.Trim());
            if (!string.IsNullOrWhiteSpace(factionDefName))
                arguments.Add("factionDefName", factionDefName.Trim());
            if (centerX.HasValue) arguments.Add("centerX", centerX.Value);
            if (centerZ.HasValue) arguments.Add("centerZ", centerZ.Value);
            if (radius.HasValue) arguments.Add("radius", radius.Value);
            arguments.Add("maxEntries", maxEntries);
            if (mapId != null) arguments.Add("mapId", mapId);
            if (entityId != null) arguments.Add("entityId", entityId);
            return client.CallToolAsync(
                "rimautotest/snapshot_scene", arguments, cancellationToken, TimeSpan.FromSeconds(10));
        }
    }
}
