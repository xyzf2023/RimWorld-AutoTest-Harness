using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    internal sealed class AgentPawnReachabilityRuntime : IPawnReachabilityRuntime
    {
        private readonly AgentClient client;

        private AgentPawnReachabilityRuntime(AgentClient client)
        {
            this.client = client;
        }

        public static IPawnReachabilityRuntime Resolve(IGameRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");

            IPawnReachabilityRuntime direct = runtime as IPawnReachabilityRuntime;
            if (direct != null) return direct;

            AgentClient client = runtime as AgentClient;
            if (client != null) return new AgentPawnReachabilityRuntime(client);

            throw new CapabilityMissingException(
                "The active semantic runtime does not expose generic pawn reachability observation.");
        }

        public Task<JsonValue> CheckPawnReachabilityAsync(
            string pawnId,
            int x,
            int z,
            string pathEndMode,
            string danger,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("pawnId", pawnId);
            arguments.Add("x", x);
            arguments.Add("z", z);
            arguments.Add("pathEndMode", pathEndMode);
            arguments.Add("danger", danger);
            return client.CallToolAsync(
                "rimautotest/check_pawn_reachability",
                arguments,
                cancellationToken);
        }
    }
}
