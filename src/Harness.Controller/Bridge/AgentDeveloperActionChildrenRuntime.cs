using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    internal sealed class AgentDeveloperActionChildrenRuntime : IDeveloperActionChildrenRuntime
    {
        private readonly AgentClient client;

        private AgentDeveloperActionChildrenRuntime(AgentClient client)
        {
            this.client = client;
        }

        public static IDeveloperActionChildrenRuntime Resolve(IGameRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");

            IDeveloperActionChildrenRuntime direct = runtime as IDeveloperActionChildrenRuntime;
            if (direct != null) return direct;

            AgentClient client = runtime as AgentClient;
            if (client != null) return new AgentDeveloperActionChildrenRuntime(client);

            throw new CapabilityMissingException(
                "The active semantic runtime does not expose directed developer-action child discovery.");
        }

        public Task<JsonValue> ListDeveloperActionChildrenAsync(
            string parentPath,
            string category,
            string label,
            int? maxEntries,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            AddSelector(arguments, "parentPath", "parentPathEncoded", parentPath);
            AddSelector(arguments, "category", "categoryEncoded", category);
            AddSelector(arguments, "label", "labelEncoded", label);
            if (maxEntries.HasValue) arguments.Add("maxEntries", maxEntries.Value);
            return client.CallToolAsync(
                "rimautotest/list_developer_action_children",
                arguments,
                cancellationToken);
        }

        private static void AddSelector(JsonObject arguments, string plainName, string encodedName, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            if (DeveloperActionPathCodec.IsAscii(value))
            {
                arguments.Add(plainName, value);
            }
            else
            {
                arguments.Add(encodedName, DeveloperActionPathCodec.Base64Utf8(value));
            }
        }
    }
}
