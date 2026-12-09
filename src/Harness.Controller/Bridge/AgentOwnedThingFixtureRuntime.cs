using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    internal sealed class AgentOwnedThingFixtureRuntime : IOwnedThingFixtureRuntime
    {
        private readonly AgentClient client;

        private AgentOwnedThingFixtureRuntime(AgentClient client)
        {
            this.client = client;
        }

        public static IOwnedThingFixtureRuntime Resolve(IGameRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");

            IOwnedThingFixtureRuntime direct = runtime as IOwnedThingFixtureRuntime;
            if (direct != null) return direct;

            AgentClient client = runtime as AgentClient;
            if (client != null) return new AgentOwnedThingFixtureRuntime(client);

            throw new CapabilityMissingException(
                "The active semantic runtime does not expose Harness-owned Thing fixture setup.");
        }

        public Task<JsonValue> SetOwnedThingPlayerFactionAsync(
            string thingId,
            string expectedDefName,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("thingId", thingId);
            arguments.Add("expectedDefName", expectedDefName);
            return client.CallToolAsync(
                "rimautotest/set_owned_thing_player_faction",
                arguments,
                cancellationToken);
        }
    }
}
