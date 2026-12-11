using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class ScenarioSemanticService
    {
        private static readonly TimeSpan LoadVisualReadyTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan LoadVisualReadyPollInterval = TimeSpan.FromMilliseconds(50);

        public static async Task<JsonObject> SaveAsync(
            IGameRuntime runtime,
            string saveName,
            CancellationToken cancellationToken,
            bool captureReceipt = false)
        {
            ValidateSaveName(saveName);

            string receiptOperationId = captureReceipt ? Guid.NewGuid().ToString("N") : null;
            JsonObject saveResult = SemanticJson.ResultObject(
                await runtime.SaveGameAsync(saveName, cancellationToken, receiptOperationId),
                "save_game returned a non-object result.");
            string operationId = SemanticJson.GetOperationId(saveResult);

            if (!await SaveExistsAsync(runtime, saveName, cancellationToken))
            {
                JsonObject details = new JsonObject();
                details.Add("saveName", saveName);
                throw new SemanticException(
                    SemanticErrorKind.SaveVerificationFailed,
                    "save_game reported success but the save was not found in list_saves.",
                    details);
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "scenario.save");
            if (captureReceipt)
            {
                output.Add("receipt", ScenarioReceipt.VerifySaveReply(saveResult, saveName, receiptOperationId));
            }
            output.Add("saveName", saveName);
            output.Add("verified", true);
            if (!string.IsNullOrEmpty(operationId))
            {
                output.Add("operationId", operationId);
            }

            return output;
        }

        public static async Task<JsonObject> LoadAsync(
            IGameRuntime runtime,
            string saveName,
            CancellationToken cancellationToken,
            JsonObject expectedReceipt = null)
        {
            ValidateSaveName(saveName);

            string receiptOperationId = null;
            if (expectedReceipt != null)
            {
                ScenarioReceipt.VerifyExpectedSave(expectedReceipt, saveName);
                receiptOperationId = Guid.NewGuid().ToString("N");
            }

            if (!await SaveExistsAsync(runtime, saveName, cancellationToken))
            {
                JsonObject details = new JsonObject();
                details.Add("saveName", saveName);
                throw new SemanticException(
                    SemanticErrorKind.SaveNotFound,
                    "Save '" + saveName + "' does not exist.",
                    details);
            }

            JsonObject loadResult = SemanticJson.ResultObject(
                await runtime.LoadGameReadyAsync(saveName, cancellationToken, receiptOperationId),
                "load_game_ready returned a non-object result.");
            bool loadSucceeded = SemanticJson.GetBool(loadResult, "success") ?? false;
            string reportedSaveName = SemanticJson.GetString(loadResult, "saveName");
            if (!loadSucceeded ||
                !string.Equals(reportedSaveName, saveName, StringComparison.OrdinalIgnoreCase))
            {
                JsonObject details = new JsonObject();
                details.Add("requestedSaveName", saveName);
                details.Add("reportedSaveName", reportedSaveName);
                details.Add("reportedSuccess", loadSucceeded);
                throw new SemanticException(
                    SemanticErrorKind.LoadVerificationFailed,
                    "load_game_ready did not confirm loading the requested save.",
                    details);
            }

            JsonObject loadedReceipt = expectedReceipt == null ? null :
                ScenarioReceipt.VerifyLoadReply(loadResult, expectedReceipt, receiptOperationId);
            // 无渲染进程以刚加载的地图可玩为准，图形模式继续等待淡入结束。
            JsonObject loadedState = SemanticJson.GetObject(loadResult, "state");
            JsonObject visualState = loadedState != null && SemanticJson.GetBool(loadedState, "headless") == true
                ? loadedState
                : await WaitForVisualReadyAsync(runtime, cancellationToken);
            await GameSemanticService.PauseAsync(runtime, true, cancellationToken);

            JsonObject ready = await GameSemanticService.EnsureReadyAsync(runtime, cancellationToken);
            bool playable = SemanticJson.GetBool(ready, "playable") ?? false;
            int mapCount = SemanticJson.GetInt(ready, "mapCount") ?? 0;
            bool paused = await GameSemanticService.ReadPausedAsync(runtime, cancellationToken);
            if (!playable || mapCount < 1 || !paused)
            {
                JsonObject details = new JsonObject();
                details.Add("playable", playable);
                details.Add("mapCount", mapCount);
                details.Add("paused", paused);
                throw new SemanticException(
                    SemanticErrorKind.LoadVerificationFailed,
                    "load_game_ready completed but the game did not return to a stable paused playable map state.",
                    details);
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "scenario.load");
            if (loadedReceipt != null)
            {
                // 将最后一次观测的地图和时钟绑定到同帧的 Game 身份。
                JsonObject gameInfo = SemanticJson.ResultObject(
                    await runtime.GetGameInfoAsync(cancellationToken), "get_game_info returned a non-object result.");
                output.Add("finalSample", ScenarioReceipt.VerifyCurrentGame(loadedReceipt, gameInfo));
                output.Add("receipt", loadedReceipt);
            }
            output.Add("saveName", saveName);
            output.Add("reportedSaveName", reportedSaveName);
            output.Add("verified", true);
            output.Add("visualReady", SemanticJson.GetBool(visualState, "visualReady") ?? false);
            output.Add("paused", paused);
            output.Add("programState", SemanticJson.GetString(ready, "programState"));
            output.Add("playable", playable);
            output.Add("mapId", SemanticJson.GetString(ready, "mapId"));
            output.Add("mapCount", mapCount);
            long? ticks = SemanticJson.GetLong(ready, "ticksGame");
            if (ticks.HasValue)
            {
                output.Add("ticksGame", ticks.Value);
            }

            return output;
        }

        public static long VerifyBaselineLoad(JsonObject load, string saveName, string mapId, int mapCount)
        {
            string reportedSaveName = SemanticJson.GetString(load, "reportedSaveName");
            string reportedMapId = SemanticJson.GetString(load, "mapId");
            int? reportedMapCount = SemanticJson.GetInt(load, "mapCount");
            long? ticks = SemanticJson.GetLong(load, "ticksGame");
            if (SemanticJson.GetBool(load, "verified") != true ||
                !string.Equals(reportedSaveName, saveName, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(reportedMapId, mapId, StringComparison.InvariantCultureIgnoreCase) ||
                reportedMapCount != mapCount || !ticks.HasValue)
            {
                JsonObject details = new JsonObject();
                details.Add("reportedSaveName", reportedSaveName);
                details.Add("mapId", reportedMapId);
                details.Add("mapCount", JsonValue.FromObject(reportedMapCount));
                details.Add("ticksGame", JsonValue.FromObject(ticks));
                details.Add("expectedSaveName", saveName);
                details.Add("expectedMapId", mapId);
                details.Add("expectedMapCount", mapCount);
                throw new SemanticException(
                    SemanticErrorKind.LoadVerificationFailed,
                    "WarmSession baseline reload verification mismatch.",
                    details);
            }

            return ticks.Value;
        }

        private static async Task<JsonObject> WaitForVisualReadyAsync(
            IGameRuntime runtime,
            CancellationToken cancellationToken)
        {
            System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
            JsonObject lastState = null;

            while (elapsed.Elapsed < LoadVisualReadyTimeout)
            {
                cancellationToken.ThrowIfCancellationRequested();

                JsonObject status = SemanticJson.ResultObject(
                    await runtime.GetAgentStatusAsync(cancellationToken),
                    "get_status returned a non-object result while waiting for visual readiness.");
                JsonObject state = SemanticJson.GetObject(status, "state");
                if (state != null)
                {
                    lastState = state;
                    bool? visualReady = SemanticJson.GetBool(state, "visualReady");
                    if (visualReady.HasValue)
                    {
                        if (visualReady.Value)
                        {
                            return state;
                        }
                    }
                    else if (SemanticJson.GetBool(state, "playable") ?? false)
                    {
                        // Older Bridge/fake schemas may not expose visualReady.
                        // Do not invent visual readiness: proceed only to the
                        // independently verified PauseAsync step. If RimWorld is
                        // still in a fade or otherwise rejects pause, that step
                        // fails closed instead of accepting an unpaused load.
                        return state;
                    }
                }

                await Task.Delay(LoadVisualReadyPollInterval, cancellationToken);
            }

            JsonObject details = new JsonObject();
            details.Add("timeoutMs", (long)LoadVisualReadyTimeout.TotalMilliseconds);
            if (lastState != null)
            {
                details.Add("programState", SemanticJson.GetString(lastState, "programState"));
                details.Add("playable", SemanticJson.GetBool(lastState, "playable") ?? false);
                details.Add("visualReady", SemanticJson.GetBool(lastState, "visualReady") ?? false);
                details.Add("screenFading", SemanticJson.GetBool(lastState, "screenFading") ?? false);
                details.Add("screenFadeClear", SemanticJson.GetBool(lastState, "screenFadeClear") ?? false);
            }

            throw new SemanticException(
                SemanticErrorKind.LoadVerificationFailed,
                "Timed out waiting for RimWorld visual readiness after loading the requested save.",
                details);
        }

        private static void ValidateSaveName(string saveName)
        {
            if (!SemanticJson.IsSaveNameSafe(saveName))
            {
                throw new ArgumentException(
                    "--save-name must contain only letters, digits, '_' or '-' (no paths or separators).");
            }
        }

        private static async Task<bool> SaveExistsAsync(
            IGameRuntime runtime,
            string saveName,
            CancellationToken cancellationToken)
        {
            JsonObject result = SemanticJson.ResultObject(
                await runtime.ListSavesAsync(cancellationToken),
                "list_saves returned a non-object result.");

            JsonValue savesValue;
            if (!result.TryGet("saves", out savesValue) || !savesValue.IsArray)
            {
                return false;
            }

            JsonArray saves = savesValue.AsArray();
            for (int i = 0; i < saves.Count; i++)
            {
                if (!saves[i].IsObject)
                {
                    continue;
                }

                JsonObject save = saves[i].AsObject();
                foreach (string field in new[] { "fileName", "name", "saveName", "fileStem", "stem" })
                {
                    string value = SemanticJson.GetString(save, field);
                    if (string.Equals(value, saveName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(value, saveName + ".rws", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
