using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class GameSemanticService
    {
        public static async Task<JsonObject> EnsureReadyAsync(
            IGameRuntime runtime,
            CancellationToken cancellationToken)
        {
            bool startedDebugGame = false;
            while (true)
            {
                JsonObject info = SemanticJson.ResultObject(
                    await runtime.GetGameInfoAsync(cancellationToken),
                    "get_game_info returned a non-object result.");
                JsonObject state = SemanticJson.GetObject(info, "state");
                string programState = SemanticJson.GetString(state, "programState");
                bool? playable = SemanticJson.GetBool(state, "playable");
                int? mapCount = SemanticJson.GetInt(state, "mapCount");
                long ticks = RequireTicks(info);
                if (string.IsNullOrEmpty(programState) || !playable.HasValue || !mapCount.HasValue)
                {
                    throw new SemanticException(
                        SemanticErrorKind.GameNotReady,
                        "get_game_info did not return the required map readiness fields.");
                }

                bool playing = string.Equals(programState, "Playing", StringComparison.OrdinalIgnoreCase);
                if (playing && playable.Value && mapCount.Value > 0)
                {
                    JsonObject output = new JsonObject();
                    output.Add("ok", true);
                    output.Add("command", "game.ensure_ready");
                    output.Add("alreadyReady", !startedDebugGame);
                    output.Add("programState", programState);
                    output.Add("playable", playable.Value);
                    output.Add("mapId", SemanticJson.GetString(state, "currentMapId"));
                    output.Add("mapCount", mapCount.Value);
                    output.Add("ticksGame", ticks);
                    return output;
                }

                if (startedDebugGame)
                {
                    throw new SemanticException(
                        SemanticErrorKind.GameNotReady,
                        "start_debug_game_ready completed but the game is still not in a playable map state.");
                }

                if (playing)
                {
                    throw new SemanticException(
                        SemanticErrorKind.GameNotReady,
                        "Game is Playing but not playable/map-ready; refusing start_debug_game_ready to avoid the entry-scene hang.");
                }

                await runtime.StartDebugGameReadyAsync("playable", true, cancellationToken);
                startedDebugGame = true;
            }
        }

        public static async Task<JsonObject> PauseAsync(
            IGameRuntime runtime,
            bool paused,
            CancellationToken cancellationToken)
        {
            JsonObject result = SemanticJson.ResultObject(
                await runtime.PauseGameAsync(paused, cancellationToken),
                "pause_game returned a non-object result.");
            bool? actual = SemanticJson.GetBool(result, "paused");

            if (!actual.HasValue || actual.Value != paused)
            {
                JsonObject details = new JsonObject();
                details.Add("requestedPaused", paused);
                details.Add(
                    "reportedPaused",
                    actual.HasValue ? (actual.Value ? JsonValue.True : JsonValue.False) : JsonValue.Null);
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "pause_game did not confirm the requested pause state.",
                    details);
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "game.pause");
            output.Add("paused", actual.Value);
            return output;
        }

        public static async Task<JsonObject> StepAsync(
            IGameRuntime runtime,
            int ticks,
            CancellationToken cancellationToken)
        {
            if (ticks <= 0 || ticks > 10000)
            {
                throw new ArgumentException("--ticks must be between 1 and 10000 for game-step.");
            }

            await runtime.PauseGameAsync(true, cancellationToken);

            long startTicks = await ReadTicksAsync(runtime, cancellationToken);

            JsonObject stepResult = SemanticJson.ResultObject(
                await runtime.StepGameTicksAsync(ticks, cancellationToken),
                "step_game_ticks returned a non-object result.");
            long? reportedAdvanced = SemanticJson.GetLong(stepResult, "advancedTicks");

            long endTicks = await ReadTicksAsync(runtime, cancellationToken);
            long delta = endTicks - startTicks;

            if (delta != ticks ||
                (reportedAdvanced.HasValue && reportedAdvanced.Value != ticks))
            {
                JsonObject details = new JsonObject();
                details.Add("requestedTicks", ticks);
                details.Add("startTicksGame", startTicks);
                details.Add("endTicksGame", endTicks);
                details.Add("delta", delta);
                if (reportedAdvanced.HasValue)
                {
                    details.Add("reportedAdvancedTicks", reportedAdvanced.Value);
                }

                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "game tick delta did not match the requested tick count.",
                    details);
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "game.step");
            output.Add("requestedTicks", ticks);
            output.Add("startTicksGame", startTicks);
            output.Add("endTicksGame", endTicks);
            output.Add("advancedTicks", reportedAdvanced.HasValue ? reportedAdvanced.Value : delta);
            output.Add("verified", true);
            return output;
        }

        internal static async Task<long> ReadTicksAsync(
            IGameRuntime runtime,
            CancellationToken cancellationToken)
        {
            JsonObject info = SemanticJson.ResultObject(
                await runtime.GetGameInfoAsync(cancellationToken),
                "get_game_info returned a non-object result.");
            return RequireTicks(info);
        }

        private static long RequireTicks(JsonObject info)
        {
            long? ticks = SemanticJson.GetLong(info, "ticksGame");
            if (!ticks.HasValue)
            {
                throw new SemanticException(
                    SemanticErrorKind.GameNotReady,
                    "get_game_info did not return ticksGame.");
            }

            return ticks.Value;
        }

        internal static async Task<bool> ReadPausedAsync(
            IGameRuntime runtime,
            CancellationToken cancellationToken)
        {
            JsonObject status = SemanticJson.ResultObject(
                await runtime.GetAgentStatusAsync(cancellationToken),
                "get_status returned a non-object result.");
            JsonObject state = SemanticJson.GetObject(status, "state");
            bool? paused = SemanticJson.GetBool(state, "paused");
            if (!paused.HasValue)
            {
                throw new SemanticException(
                    SemanticErrorKind.GameNotReady,
                    "get_status did not return paused state.");
            }

            return paused.Value;
        }
    }
}
