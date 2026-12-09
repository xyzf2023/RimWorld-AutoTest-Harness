using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    /// <summary>
    /// Adapts only the built-in Agent UI tools. Tool availability and argument
    /// shapes are still checked against the live tools/list contract by the client.
    /// </summary>
    internal sealed class AgentUiInteractionRuntime :
        IUiInteractionRuntime,
        IMainButtonInteractionRuntime,
        IUiTextInteractionRuntime,
        IUiEvidenceRuntime
    {
        private readonly AgentClient client;

        private AgentUiInteractionRuntime(AgentClient client)
        {
            this.client = client;
        }

        internal static IUiInteractionRuntime Resolve(IGameRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");

            IUiInteractionRuntime direct = runtime as IUiInteractionRuntime;
            if (direct != null) return direct;

            AgentClient concrete = runtime as AgentClient;
            if (concrete != null) return new AgentUiInteractionRuntime(concrete);

            throw new CapabilityMissingException(
                "The active semantic runtime does not expose the built-in Agent UI surface.");
        }

        internal static IUiTextInteractionRuntime ResolveText(IGameRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");

            IUiTextInteractionRuntime direct = runtime as IUiTextInteractionRuntime;
            if (direct != null) return direct;

            AgentClient concrete = runtime as AgentClient;
            if (concrete != null) return new AgentUiInteractionRuntime(concrete);

            throw new CapabilityMissingException(
                "The active semantic runtime does not expose generic real-IMGUI text interaction.");
        }

        internal static IUiEvidenceRuntime ResolveEvidence(IGameRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");

            IUiEvidenceRuntime direct = runtime as IUiEvidenceRuntime;
            if (direct != null) return direct;

            AgentClient concrete = runtime as AgentClient;
            if (concrete != null) return new AgentUiInteractionRuntime(concrete);

            throw new CapabilityMissingException(
                "The active semantic runtime does not expose generic UI screenshot evidence.");
        }

        internal static IMainButtonInteractionRuntime ResolveMainButton(IGameRuntime runtime)
        {
            if (runtime is IMainButtonInteractionRuntime direct) return direct;
            if (runtime is AgentClient client) return new AgentUiInteractionRuntime(client);
            throw new CapabilityMissingException("The active runtime does not expose main button actions.");
        }

        public Task<JsonValue> ActivateMainButtonAsync(string defName, string operationId, string expectedView,
            string outcome, int timeoutMilliseconds, CancellationToken cancellationToken)
        {
            var args = new JsonObject();
            args.Add("defName", defName);
            args.Add("operationId", operationId);
            args.Add("expectedView", expectedView);
            args.Add("outcome", outcome);
            args.Add("timeoutMs", timeoutMilliseconds);
            return client.CallToolAsync("rimworld/activate_main_button", args, cancellationToken,
                TimeSpan.FromMilliseconds(timeoutMilliseconds + 1000));
        }

        public Task<JsonValue> GetUiStateAsync(CancellationToken cancellationToken)
        {
            return client.CallToolAsync("rimworld/get_ui_state", new JsonObject(), cancellationToken);
        }

        public Task<JsonValue> GetUiLayoutAsync(
            string surfaceId,
            int timeoutMilliseconds,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            if (!string.IsNullOrWhiteSpace(surfaceId)) arguments.Add("surfaceId", surfaceId.Trim());
            arguments.Add("timeoutMs", timeoutMilliseconds);
            return client.CallToolAsync(
                "rimworld/get_ui_layout",
                arguments,
                cancellationToken,
                TimeSpan.FromMilliseconds(timeoutMilliseconds + 1000));
        }

        public Task<JsonValue> ClickUiTargetAsync(
            string targetId,
            int timeoutMilliseconds,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("targetId", targetId);
            arguments.Add("timeoutMs", timeoutMilliseconds);
            return client.CallToolAsync(
                "rimworld/click_ui_target",
                arguments,
                cancellationToken,
                TimeSpan.FromMilliseconds(timeoutMilliseconds + 1000));
        }

        public Task<JsonValue> ScrollUiTargetAsync(
            string targetId,
            double? deltaX,
            double? deltaY,
            double? targetX,
            double? targetY,
            int timeoutMilliseconds,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("targetId", targetId);
            if (deltaX.HasValue) arguments.Add("deltaX", JsonValue.FromObject(deltaX.Value));
            if (deltaY.HasValue) arguments.Add("deltaY", JsonValue.FromObject(deltaY.Value));
            if (targetX.HasValue) arguments.Add("targetX", JsonValue.FromObject(targetX.Value));
            if (targetY.HasValue) arguments.Add("targetY", JsonValue.FromObject(targetY.Value));
            arguments.Add("timeoutMs", timeoutMilliseconds);
            return client.CallToolAsync(
                "rimworld/scroll_ui_target",
                arguments,
                cancellationToken,
                TimeSpan.FromMilliseconds(timeoutMilliseconds + 1000));
        }

        public Task<JsonValue> PressAcceptAsync(CancellationToken cancellationToken)
        {
            return client.CallToolAsync("rimworld/press_accept", new JsonObject(), cancellationToken);
        }

        public Task<JsonValue> PressCancelAsync(CancellationToken cancellationToken)
        {
            return client.CallToolAsync("rimworld/press_cancel", new JsonObject(), cancellationToken);
        }

        public Task<JsonValue> CloseWindowAsync(string windowType, CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            if (!string.IsNullOrWhiteSpace(windowType)) arguments.Add("windowType", windowType.Trim());
            return client.CallToolAsync("rimworld/close_window", arguments, cancellationToken);
        }

        public Task<JsonValue> TakeScreenshotAsync(
            string fileName,
            bool includeTargets,
            string clipTargetId,
            int clipPadding,
            bool suppressMessage,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("fileName", fileName);
            arguments.Add("includeTargets", includeTargets);
            arguments.Add("clipTargetId", clipTargetId);
            arguments.Add("clipPadding", clipPadding);
            arguments.Add("suppressMessage", suppressMessage);
            return client.CallToolAsync(
                "rimworld/take_screenshot",
                arguments,
                cancellationToken,
                TimeSpan.FromSeconds(15));
        }

        public Task<JsonValue> ReadUiSemanticStateAsync(
            string surfaceTargetId,
            int timeoutMilliseconds,
            CancellationToken cancellationToken)
        {
            JsonValue descriptor;
            if (!client.TryGetToolDescriptor("rimautotest/read_ui_semantic_state", out descriptor))
                return Task.FromResult<JsonValue>(null);

            JsonObject arguments = new JsonObject();
            if (!string.IsNullOrWhiteSpace(surfaceTargetId))
                arguments.Add("surfaceTargetId", surfaceTargetId.Trim());
            arguments.Add("timeoutMs", timeoutMilliseconds);
            return client.CallToolAsync(
                "rimautotest/read_ui_semantic_state",
                arguments,
                cancellationToken,
                TimeSpan.FromMilliseconds(timeoutMilliseconds + 1000));
        }

        public Task<JsonValue> FocusUiAsync(
            string surfaceTargetId,
            string source,
            double screenX,
            double screenY,
            double screenWidth,
            double screenHeight,
            string expectedValue,
            int timeoutMilliseconds,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = TextTargetArguments(
                surfaceTargetId, source, screenX, screenY, screenWidth, screenHeight,
                expectedValue, timeoutMilliseconds);
            return client.CallToolAsync(
                "rimautotest/focus_ui",
                arguments,
                cancellationToken,
                TimeSpan.FromMilliseconds(timeoutMilliseconds + 1000));
        }

        public Task<JsonValue> TypeTextAsync(
            string surfaceTargetId,
            string source,
            double screenX,
            double screenY,
            double screenWidth,
            double screenHeight,
            string expectedValue,
            string text,
            string mode,
            bool pressEnter,
            int timeoutMilliseconds,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = TextTargetArguments(
                surfaceTargetId, source, screenX, screenY, screenWidth, screenHeight,
                expectedValue, timeoutMilliseconds);
            arguments.Add("text", text ?? string.Empty);
            arguments.Add("mode", string.IsNullOrWhiteSpace(mode) ? "replace" : mode.Trim());
            arguments.Add("pressEnter", pressEnter);
            return client.CallToolAsync(
                "rimautotest/type_text",
                arguments,
                cancellationToken,
                TimeSpan.FromMilliseconds(timeoutMilliseconds + 1000));
        }

        private static JsonObject TextTargetArguments(
            string surfaceTargetId,
            string source,
            double screenX,
            double screenY,
            double screenWidth,
            double screenHeight,
            string expectedValue,
            int timeoutMilliseconds)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("surfaceTargetId", surfaceTargetId);
            arguments.Add("source", source);
            arguments.Add("screenX", JsonValue.FromObject(screenX));
            arguments.Add("screenY", JsonValue.FromObject(screenY));
            arguments.Add("screenWidth", JsonValue.FromObject(screenWidth));
            arguments.Add("screenHeight", JsonValue.FromObject(screenHeight));
            // Empty is a meaningful exact freshness guard and must be sent.
            if (expectedValue != null) arguments.Add("expectedValue", expectedValue);
            arguments.Add("timeoutMs", timeoutMilliseconds);
            return arguments;
        }
    }
}
