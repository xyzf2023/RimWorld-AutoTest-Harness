using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    internal sealed class AgentMapPawnQueryRuntime : IMapPawnQueryRuntime
    {
        private readonly AgentClient client;

        private AgentMapPawnQueryRuntime(AgentClient client)
        {
            this.client = client;
        }

        public static IMapPawnQueryRuntime Resolve(IGameRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");

            IMapPawnQueryRuntime direct = runtime as IMapPawnQueryRuntime;
            if (direct != null) return direct;

            AgentClient client = runtime as AgentClient;
            if (client != null) return new AgentMapPawnQueryRuntime(client);

            throw new CapabilityMissingException(
                "The active semantic runtime does not expose current-map PawnKind observation.");
        }

        public Task<JsonValue> FindMapPawnsAsync(
            string pawnKindDefName,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("pawnKindDefName", pawnKindDefName);
            return client.CallToolAsync("rimautotest/find_map_pawns", arguments, cancellationToken);
        }
    }
}
