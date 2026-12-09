using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    /// <summary>
    /// Narrow adapter for the player-like interaction tool surface. A test runtime
    /// may implement IInteractionRuntime directly; production uses the validated
    /// generic CallToolAsync path and therefore remains bound to the live schema.
    /// </summary>
    internal sealed class AgentInteractionRuntime : IInteractionRuntime
    {
        private readonly AgentClient client;

        private AgentInteractionRuntime(AgentClient client)
        {
            this.client = client;
        }

        public static IInteractionRuntime Resolve(IGameRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");

            IInteractionRuntime direct = runtime as IInteractionRuntime;
            if (direct != null) return direct;

            AgentClient agentClient = runtime as AgentClient;
            if (agentClient != null) return new AgentInteractionRuntime(agentClient);

            throw new CapabilityMissingException(
                "The active semantic runtime does not expose the player-interaction surface.");
        }

        public Task<JsonValue> GetThingMapTargetInfoAsync(
            string thingId,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("thingId", thingId);
            return client.CallToolAsync(
                "rimworld/get_map_target_info",
                arguments,
                cancellationToken);
        }

        public Task<JsonValue> JumpCameraToCellAsync(
            int x,
            int z,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("x", x);
            arguments.Add("z", z);
            return client.CallToolAsync(
                "rimworld/jump_camera_to_cell",
                arguments,
                cancellationToken);
        }

        public Task<JsonValue> ClickCellAsync(
            int x,
            int z,
            string button,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("x", x);
            arguments.Add("z", z);
            arguments.Add("button", string.IsNullOrEmpty(button) ? "left" : button);
            return client.CallToolAsync(
                "rimworld/click_cell",
                arguments,
                cancellationToken);
        }

        public Task<JsonValue> ListSelectedGizmosAsync(CancellationToken cancellationToken)
        {
            return client.CallToolAsync(
                "rimworld/list_selected_gizmos",
                new JsonObject(),
                cancellationToken);
        }

        public Task<JsonValue> ExecuteGizmoAsync(
            string gizmoId,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("gizmoId", gizmoId);
            return client.CallToolAsync(
                "rimworld/execute_gizmo",
                arguments,
                cancellationToken);
        }

        public Task<JsonValue> GetContextMenuOptionsAsync(CancellationToken cancellationToken)
        {
            return client.CallToolAsync(
                "rimworld/get_context_menu_options",
                new JsonObject(),
                cancellationToken);
        }

        public Task<JsonValue> ExecuteContextMenuOptionAsync(
            int optionIndex,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("optionIndex", optionIndex);
            return client.CallToolAsync(
                "rimworld/execute_context_menu_option",
                arguments,
                cancellationToken);
        }

        public Task<JsonValue> CloseContextMenuAsync(CancellationToken cancellationToken)
        {
            return client.CallToolAsync(
                "rimworld/close_context_menu",
                new JsonObject(),
                cancellationToken);
        }
    }
}
