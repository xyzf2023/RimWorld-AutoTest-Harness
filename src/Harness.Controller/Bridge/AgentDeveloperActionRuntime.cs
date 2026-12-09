using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    internal sealed class AgentDeveloperActionRuntime : IDeveloperActionRuntime
    {
        private readonly AgentClient client;

        private AgentDeveloperActionRuntime(AgentClient client)
        {
            this.client = client;
        }

        public static IDeveloperActionRuntime Resolve(IGameRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");

            IDeveloperActionRuntime direct = runtime as IDeveloperActionRuntime;
            if (direct != null) return direct;

            AgentClient client = runtime as AgentClient;
            if (client != null) return new AgentDeveloperActionRuntime(client);

            throw new CapabilityMissingException(
                "The active semantic runtime does not expose the generic developer-action fixture surface.");
        }

        public Task<JsonValue> ListDeveloperActionsAsync(
            string category,
            string label,
            string path,
            int? maxEntries,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            AddSelector(arguments, "category", "categoryEncoded", category);
            AddSelector(arguments, "label", "labelEncoded", label);
            AddSelector(arguments, "path", "pathEncoded", path);
            if (maxEntries.HasValue) arguments.Add("maxEntries", maxEntries.Value);
            return client.CallToolAsync(
                "rimautotest/list_developer_actions",
                arguments,
                cancellationToken);
        }

        public Task<JsonValue> ExecuteDeveloperActionAsync(
            string path,
            string policy,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            AddSelector(arguments, "path", "pathEncoded", path);
            arguments.Add("policy", policy);
            return client.CallToolAsync(
                "rimautotest/execute_developer_action",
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
