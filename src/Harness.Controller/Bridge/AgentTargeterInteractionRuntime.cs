using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    internal sealed class AgentTargeterInteractionRuntime : ITargeterInteractionRuntime
    {
        private readonly AgentClient client;

        private AgentTargeterInteractionRuntime(AgentClient client)
        {
            this.client = client;
        }

        internal static ITargeterInteractionRuntime Resolve(IGameRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");
            ITargeterInteractionRuntime direct = runtime as ITargeterInteractionRuntime;
            if (direct != null) return direct;
            AgentClient agentClient = runtime as AgentClient;
            if (agentClient != null)
                return new AgentTargeterInteractionRuntime(agentClient);
            throw new CapabilityMissingException(
                "The active semantic runtime does not expose the generic targeter surface.");
        }

        public Task<JsonValue> GetTargeterStateAsync(CancellationToken cancellationToken)
        {
            return client.CallToolAsync(
                "rimautotest/get_targeter_state",
                new JsonObject(),
                cancellationToken,
                TimeSpan.FromSeconds(5));
        }

        public Task<JsonValue> ChooseLoadedWorldMapAsync(
            string worldObjectId, string sessionId,
            int timeoutMs,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("worldObjectId", worldObjectId);
            arguments.Add("sessionId", sessionId);
            arguments.Add("timeoutMs", timeoutMs);
            return client.CallToolAsync(
                "rimautotest/choose_loaded_world_map",
                arguments,
                cancellationToken,
                TimeSpan.FromMilliseconds(timeoutMs + 5000));
        }

        public Task<JsonValue> ClickMapTargetCellAsync(
            string mapId, string sessionId, int? x, int? z, string entityId,
            int timeoutMs, CancellationToken cancellationToken)
        {
            var arguments = new JsonObject();
            arguments.Add("mapId", mapId);
            arguments.Add("sessionId", sessionId);
            arguments.Add("timeoutMs", timeoutMs);
            if (entityId != null)
            {
                arguments.Add("entityId", entityId);
            }
            else
            {
                arguments.Add("x", x.Value);
                arguments.Add("z", z.Value);
            }
            return client.CallToolAsync(
                "rimautotest/click_map_target_cell", arguments, cancellationToken,
                TimeSpan.FromMilliseconds(timeoutMs + 5000));
        }

        public Task<JsonValue> ClickWorldTargetAsync(
            string sessionId, int? tileId, int? layerId, string worldObjectId,
            int timeoutMs, CancellationToken cancellationToken)
        {
            var arguments = new JsonObject();
            arguments.Add("sessionId", sessionId);
            arguments.Add("timeoutMs", timeoutMs);
            if (worldObjectId != null)
                arguments.Add("worldObjectId", worldObjectId);
            else
            {
                arguments.Add("tileId", tileId.Value);
                arguments.Add("layerId", layerId.Value);
            }
            return client.CallToolAsync(
                "rimautotest/click_world_target", arguments, cancellationToken,
                TimeSpan.FromMilliseconds(timeoutMs + 5000));
        }

        public Task<JsonValue> CancelCurrentTargeterAsync(
            string expectedOwner, string mapId, string sessionId, CancellationToken cancellationToken)
        {
            var arguments = new JsonObject();
            arguments.Add("expectedOwner", expectedOwner);
            if (mapId != null) arguments.Add("mapId", mapId);
            if (sessionId != null) arguments.Add("sessionId", sessionId);
            return client.CallToolAsync(
                "rimautotest/cancel_current_targeter",
                arguments,
                cancellationToken,
                TimeSpan.FromSeconds(5));
        }
    }
}
