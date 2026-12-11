using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using RimWorldAutoTestHarness.Controller.RuntimeAgent;
using RimWorldAutoTestHarness.Controller.TestPlans;

namespace RimWorldAutoTestHarness.Controller
{
    internal static class Program
    {
        private const int DefaultDiscoverTimeoutSeconds = 120;
        private const int DefaultConnectTimeoutSeconds = 10;
        private const int DefaultRequestTimeoutSeconds = 60;
        private const int DefaultMaxResultChars = 8192;
        private const int DefaultMaxDetailChars = 32 * 1024;

        private static string activeRedactionSecret;

        private static int Main(string[] args)
        {
            try
            {
                Console.OutputEncoding = Encoding.UTF8;
            }
            catch (IOException)
            {
                // Redirected or exotic console; output still works with the default encoding.
            }

            Options options;
            try
            {
                options = ParseArgs(args);
            }
            catch (ArgumentException ex)
            {
                WriteError("Usage", ex.Message);
                return 2;
            }

            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                ConsoleCancelEventHandler handler = (sender, eventArgs) =>
                {
                    eventArgs.Cancel = true;
                    cts.Cancel();
                };
                Console.CancelKeyPress += handler;

                try
                {
                    return RunAsync(options, cts.Token).GetAwaiter().GetResult();
                }
                catch (ArgumentException ex)
                {
                    WriteError("Usage", ex.Message);
                    return 2;
                }
                catch (SemanticException ex)
                {
                    WriteError(ex.Kind.ToString(), ex.Message, details: ex.Details);
                    if (options.Verbose)
                    {
                        Console.Error.WriteLine(Redact(ex.ToString()));
                    }

                    return 2;
                }
                catch (TestPlanException ex)
                {
                    WriteError(ex.ErrorKindName, ex.Message, details: ex.Details);
                    if (options.Verbose)
                    {
                        Console.Error.WriteLine(Redact(ex.ToString()));
                    }

                    return 2;
                }
                catch (BridgeException ex)
                {
                    WriteError(ex.Kind.ToString(), ex.Message, ex);
                    if (options.Verbose)
                    {
                        Console.Error.WriteLine(Redact(ex.ToString()));
                    }

                    return ex.Kind == BridgeErrorKind.CapabilityMissing ||
                           ex.Kind == BridgeErrorKind.ToolCallFailed ? 1 : 2;
                }
                catch (OperationCanceledException)
                {
                    WriteError("Cancelled", "Operation was cancelled.");
                    return 2;
                }
                catch (Exception ex)
                {
                    WriteError("Unexpected", "Unexpected failure: " + ex.Message);
                    if (options.Verbose)
                    {
                        Console.Error.WriteLine(Redact(ex.ToString()));
                    }

                    return 2;
                }
                finally
                {
                    Console.CancelKeyPress -= handler;
                }
            }
        }

        private static async Task<int> RunAsync(Options options, CancellationToken cancellationToken)
        {
            switch (options.Command)
            {
                case "listen":
                    return await Monitoring.SessionListener.RunAsync(options.RunDirectory, cancellationToken);
                case "listener-status":
                    Console.WriteLine(await Monitoring.SessionListener.StatusAsync(options.RunDirectory, cancellationToken));
                    return 0;
                case "discover":
                    return await RunDiscoverAsync(options, cancellationToken);
                case "status":
                    return await RunStatusAsync(options, cancellationToken);
                case "tools":
                    return await RunToolsAsync(options, cancellationToken);
                case "call":
                    return await RunCallAsync(options, cancellationToken);
                case "profile-save":
                    using (var agent = await OpenSessionAsync(options, cancellationToken))
                    {
                        WriteOutput(await SavePerformance.RunAsync(agent, options.SaveName, options.DeepSaveProfile, cancellationToken));
                        return 0;
                    }
                case "pause":
                    return await RunPauseAsync(options, cancellationToken);
                case "step":
                    return await RunStepAsync(options, cancellationToken);
                case "logs":
                    return await RunLogsAsync(options, cancellationToken);
                case "operations":
                    return await RunOperationsAsync(options, cancellationToken);
                case "debug-ready":
                    return await RunDebugReadyAsync(options, cancellationToken);
                case "wait-loaded":
                    return await RunWaitLoadedAsync(options, cancellationToken);
                case "game-info":
                    return await RunGameInfoAsync(options, cancellationToken);
                case "prepare":
                    return await RunPrepareAsync(options, cancellationToken);
                case "game-ensure-ready":
                    return await RunGameEnsureReadyAsync(options, cancellationToken);
                case "game-pause":
                    return await RunGamePauseAsync(options, cancellationToken);
                case "game-step":
                    return await RunGameStepAsync(options, cancellationToken);
                case "pawn-find":
                    return await RunPawnFindAsync(options, cancellationToken);
                case "pawn-snapshot":
                    return await RunPawnSnapshotAsync(options, cancellationToken);
                case "action-draft":
                    return await RunActionDraftAsync(options, cancellationToken);
                case "action-move":
                    return await RunActionMoveAsync(options, cancellationToken);
                case "evidence-logs":
                    return await RunEvidenceLogsAsync(options, cancellationToken);
                case "evidence-operations":
                    return await RunEvidenceOperationsAsync(options, cancellationToken);
                case "thing-spawn":
                    return await RunThingSpawnAsync(options, cancellationToken);
                case "scene-designate":
                    return await RunSceneDesignateAsync(options, cancellationToken);
                case "mod-settings-get":
                    return await RunModSettingsGetAsync(options, cancellationToken);
                case "mod-settings-set":
                    return await RunModSettingsSetAsync(options, cancellationToken);
                case "scenario-save":
                    return await RunScenarioSaveAsync(options, cancellationToken);
                case "scenario-load":
                    return await RunScenarioLoadAsync(options, cancellationToken);
                case "warm-reset":
                    return await RunWarmResetAsync(options, cancellationToken);
                case "warm-init":
                    return await RunWarmInitAsync(options, cancellationToken);
                case "runtime-agent":
                    return await RunRuntimeAgentAsync(options, cancellationToken);
                case "test-plan":
                    return await RunTestPlanAsync(options, cancellationToken);
                case "test-plan-validate":
                    return await RunTestPlanValidateAsync(options, cancellationToken);
                case "find-step":
                    Console.WriteLine(PlanTools.FindStep(options.StepQuery, options.Limit.Value).Json);
                    return 0;
                default:
                    throw new ArgumentException("Unknown command '" + options.Command + "'.");
            }
        }

        private static async Task<int> RunTestPlanValidateAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(options.TestPlanFile))
            {
                throw new ArgumentException("--file is required for test-plan-validate.");
            }

            PlanToolResult result = PlanTools.Validate(options.TestPlanFile, headlessProbePolicies: options.HeadlessProbePolicies);
            Console.WriteLine(result.Json);
            return result.ExitCode;
        }

        private static async Task<int> RunTestPlanAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(options.TestPlanFile))
            {
                throw new ArgumentException("--file is required for test-plan.");
            }

            TestPlan plan = TestPlanParser.Parse(options.TestPlanFile);
            TestPlanValidator.Validate(plan);

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                TestPlanRunResult runResult = await TestPlanRunner.RunAsync(
                    bridge,
                    plan,
                    options.RunDirectory,
                    cancellationToken);

                JsonObject output = new JsonObject();
                output.Add("ok", runResult.ExitCode == 0);
                output.Add("command", "test-plan");
                output.Add("runId", runResult.RunId);
                output.Add("attemptId", runResult.AttemptId);
                output.Add("source", plan.SourcePath);
                output.Add("summary", SummaryJson(runResult));
                output.Add("resultFile", System.IO.Path.Combine(options.RunDirectory, "TestPlanResult.json"));
                WriteOutput(output);
                return runResult.ExitCode;
            }
        }

        private static JsonObject SummaryJson(TestPlanRunResult runResult)
        {
            JsonObject summary = new JsonObject();
            summary.Add("total", runResult.Total);
            summary.Add("pass", runResult.Pass);
            summary.Add("fail", runResult.Fail);
            summary.Add("error", runResult.Error);
            summary.Add("exitCode", runResult.ExitCode);
            return summary;
        }

        private static async Task<int> RunThingSpawnAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(options.DefName))
            {
                throw new ArgumentException("--def-name is required for thing-spawn.");
            }

            if (!options.TargetX.HasValue || !options.TargetZ.HasValue)
            {
                throw new ArgumentException("--target-x and --target-z are required for thing-spawn.");
            }

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonObject result = await ThingSemanticService.SpawnAsync(
                    bridge,
                    options.DefName,
                    options.TargetX.Value,
                    options.TargetZ.Value,
                    options.StackCount,
                    cancellationToken);
                WriteOutput(result);
            }

            return 0;
        }

        private static async Task<int> RunSceneDesignateAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(options.DesignatorId))
            {
                throw new ArgumentException("--designator is required for scene-designate.");
            }

            if (!options.TargetX.HasValue || !options.TargetZ.HasValue)
            {
                throw new ArgumentException("--target-x and --target-z are required for scene-designate.");
            }

            bool dryRun = options.DryRunSpecified ? options.DryRun : false;

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonObject result = await SceneSemanticService.DesignateAsync(
                    bridge,
                    options.DesignatorId,
                    options.TargetX.Value,
                    options.TargetZ.Value,
                    options.Width ?? 1,
                    options.Height ?? 1,
                    dryRun,
                    cancellationToken);
                WriteOutput(result);
            }

            return 0;
        }

        private static async Task<int> RunModSettingsGetAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(options.ModId))
            {
                throw new ArgumentException("--mod is required for mod-settings-get.");
            }

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonValue value = await SettingsSemanticService.GetAsync(
                    bridge,
                    options.ModId,
                    options.Setting,
                    cancellationToken);

                JsonObject output = new JsonObject();
                output.Add("ok", true);
                output.Add("command", "mod.settings.get");
                output.Add("modId", options.ModId);
                output.Add("setting", options.Setting);
                output.Add("value", value);
                WriteOutput(output);
            }

            return 0;
        }

        private static async Task<int> RunModSettingsSetAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(options.ModId))
            {
                throw new ArgumentException("--mod is required for mod-settings-set.");
            }

            if (string.IsNullOrWhiteSpace(options.Setting))
            {
                throw new ArgumentException("--setting is required for mod-settings-set.");
            }

            if (string.IsNullOrWhiteSpace(options.Value))
            {
                throw new ArgumentException("--value is required for mod-settings-set.");
            }

            JsonValue requested;
            try
            {
                requested = JsonValue.Parse(options.Value);
            }
            catch (FormatException ex)
            {
                throw new ArgumentException("--value is not valid JSON: " + ex.Message);
            }

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonObject result = await SettingsSemanticService.SetAsync(
                    bridge,
                    options.ModId,
                    options.Setting,
                    requested,
                    cancellationToken);
                WriteOutput(result);
            }

            return 0;
        }

        private static async Task<int> RunScenarioSaveAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            string saveName = !string.IsNullOrWhiteSpace(options.SaveName) ? options.SaveName : options.Name;
            if (string.IsNullOrWhiteSpace(saveName))
            {
                throw new ArgumentException("--save-name is required for scenario-save.");
            }

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonObject result = await ScenarioSemanticService.SaveAsync(
                    bridge,
                    saveName,
                    cancellationToken);
                WriteOutput(result);
            }

            return 0;
        }

        private static async Task<int> RunScenarioLoadAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            string saveName = !string.IsNullOrWhiteSpace(options.SaveName) ? options.SaveName : options.Name;
            if (string.IsNullOrWhiteSpace(saveName))
            {
                throw new ArgumentException("--save-name is required for scenario-load.");
            }

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonObject result = await ScenarioSemanticService.LoadAsync(
                    bridge,
                    saveName,
                    cancellationToken);
                WriteOutput(result);
            }

            return 0;
        }

        private static async Task<int> RunWarmInitAsync(Options options, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(options.SaveName))
            {
                throw new ArgumentException("warm-init requires --save-name.");
            }

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonObject ready;
                using (AgentClient preparation = bridge.WithTimeouts(options.ConnectTimeout, TimeSpan.FromSeconds(DefaultRequestTimeoutSeconds)))
                {
                    await GameSemanticService.PauseAsync(preparation, true, cancellationToken);
                    ready = await GameSemanticService.EnsureReadyAsync(preparation, cancellationToken);
                }

                JsonObject output = new JsonObject();
                output.Add("ok", true);
                output.Add("command", "warm.init");
                output.Add("preReady", ready);
                if (options.ReadStartPreset)
                {
                    using (AgentClient preset = bridge.WithTimeouts(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)))
                    {
                        JsonValue report = await preset.CallToolAsync(
                            "rimworld/get_start_preset_result", new JsonObject(), cancellationToken);
                        output.Add("startPresetResult", report);
                    }
                }

                output.Add("saveResult", await ScenarioSemanticService.SaveAsync(bridge, options.SaveName, cancellationToken));
                using (AgentClient postSave = bridge.WithTimeouts(options.ConnectTimeout, TimeSpan.FromSeconds(DefaultRequestTimeoutSeconds)))
                {
                    output.Add("postReady", await GameSemanticService.EnsureReadyAsync(postSave, cancellationToken));
                }
                WriteOutput(output);
            }

            return 0;
        }

        private static async Task<int> RunWarmResetAsync(Options options, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(options.SaveName) ||
                string.IsNullOrWhiteSpace(options.BaselineMapId) || !options.BaselineMapCount.HasValue)
            {
                throw new ArgumentException("warm-reset requires --save-name, --baseline-map-id and --baseline-map-count.");
            }

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonObject loaded = await ScenarioSemanticService.LoadAsync(bridge, options.SaveName, cancellationToken);
                long loadedTicks = ScenarioSemanticService.VerifyBaselineLoad(
                    loaded, options.SaveName, options.BaselineMapId, options.BaselineMapCount.Value);

                JsonObject ready;
                using (AgentClient postLoad = bridge.WithTimeouts(options.ConnectTimeout, TimeSpan.FromSeconds(DefaultRequestTimeoutSeconds)))
                {
                    await GameSemanticService.PauseAsync(postLoad, true, cancellationToken);
                    ready = await GameSemanticService.EnsureReadyAsync(postLoad, cancellationToken);
                }

                JsonObject output = new JsonObject();
                output.Add("ok", true);
                output.Add("command", "warm.reset");
                output.Add("loadedTicksGame", loadedTicks);
                output.Add("postReady", ready);
                if (options.ReadStartPreset)
                {
                    using (AgentClient preset = bridge.WithTimeouts(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)))
                    {
                        JsonValue report = await preset.CallToolAsync(
                            "rimworld/get_start_preset_result", new JsonObject(), cancellationToken);
                        output.Add("startPresetResult", report);
                    }
                }

                WriteOutput(output);
            }

            return 0;
        }

        private static async Task<int> RunGameEnsureReadyAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonObject result = await GameSemanticService.EnsureReadyAsync(bridge, cancellationToken);
                WriteOutput(result);
            }

            return 0;
        }

        private static async Task<int> RunGamePauseAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                bool paused = options.PausedSpecified ? options.Paused : true;
                JsonObject result = await GameSemanticService.PauseAsync(bridge, paused, cancellationToken);
                WriteOutput(result);
            }

            return 0;
        }

        private static async Task<int> RunGameStepAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            if (!options.Ticks.HasValue)
            {
                throw new ArgumentException("--ticks N is required for game-step.");
            }

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonObject result = await GameSemanticService.StepAsync(
                    bridge,
                    options.Ticks.Value,
                    cancellationToken);
                WriteOutput(result);
            }

            return 0;
        }

        private static async Task<int> RunPawnFindAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                PawnSnapshot pawn = await PawnSemanticService.FindAsync(
                    bridge,
                    options.PawnId,
                    options.Name,
                    cancellationToken);

                JsonObject output = new JsonObject();
                output.Add("ok", true);
                output.Add("command", "pawn.find");
                if (!string.IsNullOrWhiteSpace(options.PawnId))
                {
                    output.Add("selector", "pawnId");
                }
                else if (!string.IsNullOrWhiteSpace(options.Name))
                {
                    output.Add("selector", "name");
                }
                else
                {
                    output.Add("selector", "single-pawn");
                }

                output.Add("pawn", pawn.ToJsonObject());
                WriteOutput(output);
            }

            return 0;
        }

        private static async Task<int> RunPawnSnapshotAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(options.PawnId))
            {
                throw new ArgumentException("--pawn-id is required for pawn-snapshot.");
            }

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                PawnSnapshot pawn = await PawnSemanticService.SnapshotAsync(
                    bridge,
                    options.PawnId,
                    cancellationToken);

                JsonObject output = new JsonObject();
                output.Add("ok", true);
                output.Add("command", "pawn.snapshot");
                output.Add("pawn", pawn.ToJsonObject());
                WriteOutput(output);
            }

            return 0;
        }

        private static async Task<int> RunActionDraftAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(options.PawnId))
            {
                throw new ArgumentException("--pawn-id is required for action-draft.");
            }

            bool drafted = options.DraftedSpecified ? options.Drafted : true;

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonObject result = await ActionSemanticService.DraftAsync(
                    bridge,
                    options.PawnId,
                    drafted,
                    cancellationToken);
                WriteOutput(result);
            }

            return 0;
        }

        private static async Task<int> RunActionMoveAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(options.PawnId))
            {
                throw new ArgumentException("--pawn-id is required for action-move.");
            }

            if (!options.TargetX.HasValue || !options.TargetZ.HasValue)
            {
                throw new ArgumentException("--target-x and --target-z are required for action-move.");
            }

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonObject result = await ActionSemanticService.MoveAsync(
                    bridge,
                    options.PawnId,
                    options.TargetX.Value,
                    options.TargetZ.Value,
                    TimeSpan.FromSeconds(options.MoveTimeoutSeconds),
                    cancellationToken);
                WriteOutput(result);
            }

            return 0;
        }

        private static async Task<int> RunEvidenceLogsAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonObject result = await EvidenceSemanticService.LogsAsync(
                    bridge,
                    options.Limit,
                    options.OperationId,
                    options.Severity,
                    cancellationToken);
                WriteOutput(result);
            }

            return 0;
        }

        private static async Task<int> RunEvidenceOperationsAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonObject result = await EvidenceSemanticService.OperationsAsync(
                    bridge,
                    options.Limit,
                    options.OperationId,
                    cancellationToken);
                WriteOutput(result);
            }

            return 0;
        }

        private static async Task<int> RunDiscoverAsync(Options options, CancellationToken cancellationToken)
        {
            AgentEndpoint endpoint = await DiscoverAsync(options, cancellationToken);

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "discover");
            output.Add("processId", endpoint.ProcessId);
            output.Add("transport", "NamedPipe");
            output.Add("source", endpoint.OwnershipPath);
            WriteOutput(output);
            return 0;
        }

        private static async Task<int> RunStatusAsync(Options options, CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                bridge.RequireTools("harness/get_status");

                JsonValue status = await bridge.GetAgentStatusAsync(cancellationToken);

                JsonObject output = new JsonObject();
                output.Add("ok", true);
                output.Add("command", "status");
                output.Add("transport", "NamedPipe");
                output.Add("toolCount", bridge.ToolCount);
                output.Add("status", WrapResult(status, options));
                WriteOutput(output);
            }

            return 0;
        }

        private static async Task<int> RunToolsAsync(Options options, CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {

                JsonObject output = new JsonObject();
                output.Add("ok", true);
                output.Add("command", "tools");
                output.Add("toolCount", bridge.ToolCount);

                JsonArray names = new JsonArray();
                List<string> sortedNames = new List<string>(bridge.ToolNames);
                sortedNames.Sort(StringComparer.Ordinal);
                foreach (string name in sortedNames)
                {
                    names.Add(new JsonString(name));
                }

                output.Add("tools", names);

                if (options.Detail)
                {
                    JsonArray details = new JsonArray();
                    int budget = options.Full ? int.MaxValue : options.MaxDetailChars;
                    int used = 0;
                    bool truncated = false;
                    foreach (string name in sortedNames)
                    {
                        JsonValue descriptor;
                        if (!bridge.TryGetToolDescriptor(name, out descriptor))
                        {
                            continue;
                        }

                        string json = descriptor.ToJsonString();
                        if (!options.Full && used + json.Length > budget)
                        {
                            truncated = true;
                            break;
                        }

                        details.Add(new JsonString(json));
                        used += json.Length;
                    }

                    output.Add("descriptors", details);
                    if (truncated)
                    {
                        output.Add("truncated", true);
                    }
                }

                WriteOutput(output);
            }

            return 0;
        }

        private static async Task<int> RunCallAsync(Options options, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(options.ToolName))
            {
                throw new ArgumentException("--tool NAME is required for the call command.");
            }

            JsonValue arguments;
            try
            {
                arguments = string.IsNullOrWhiteSpace(options.ArgsJson)
                    ? (JsonValue)new JsonObject()
                    : JsonValue.Parse(options.ArgsJson);
            }
            catch (FormatException ex)
            {
                throw new ArgumentException("--args-json is not valid JSON: " + ex.Message);
            }

            if (!arguments.IsObject)
            {
                throw new ArgumentException("--args-json must be a JSON object.");
            }

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonValue result = await bridge.CallToolAsync(
                    options.ToolName,
                    arguments.AsObject(),
                    cancellationToken,
                    options.RequestTimeoutSeconds.HasValue
                        ? TimeSpan.FromSeconds(options.RequestTimeoutSeconds.Value)
                        : (TimeSpan?)null);

                JsonObject output = new JsonObject();
                output.Add("ok", true);
                output.Add("command", "call");
                output.Add("tool", options.ToolName);
                output.Add("result", WrapResult(result, options));
                WriteOutput(output);
            }

            return 0;
        }

        private static async Task<int> RunPauseAsync(Options options, CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                bool pause = options.PauseSpecified ? options.Pause : true;
                JsonValue result = await bridge.PauseGameAsync(pause, cancellationToken);
                WriteToolResult("pause", "rimworld/pause_game", result, options);
            }

            return 0;
        }

        private static async Task<int> RunStepAsync(Options options, CancellationToken cancellationToken)
        {
            if (!options.Ticks.HasValue)
            {
                throw new ArgumentException("--ticks N is required for the step command.");
            }

            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonValue result = await bridge.StepGameTicksAsync(options.Ticks.Value, cancellationToken);
                WriteToolResult("step", "rimworld/step_game_ticks", result, options);
            }

            return 0;
        }

        private static async Task<int> RunLogsAsync(Options options, CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonValue result = await bridge.ListLogsAsync(
                    options.Limit,
                    options.AfterSequence,
                    cancellationToken);
                WriteToolResult("logs", "harness/list_logs", result, options);
            }

            return 0;
        }

        private static async Task<int> RunOperationsAsync(Options options, CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonValue result = await bridge.ListOperationsAsync(
                    options.Limit,
                    options.ExpandResults,
                    cancellationToken);
                WriteToolResult("operations", "harness/list_operations", result, options);
            }

            return 0;
        }

        private static async Task<int> RunDebugReadyAsync(Options options, CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonValue result = await bridge.StartDebugGameReadyAsync(
                    options.Readiness,
                    options.PauseIfNeeded,
                    cancellationToken);
                WriteToolResult("debug-ready", "rimworld/start_debug_game_ready", result, options);
            }

            return 0;
        }

        private static async Task<int> RunWaitLoadedAsync(Options options, CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonValue result = await bridge.WaitForGameLoadedAsync(
                    options.Readiness,
                    cancellationToken);
                WriteToolResult("wait-loaded", "rimworld/wait_for_game_loaded", result, options);
            }

            return 0;
        }

        private static async Task<int> RunGameInfoAsync(Options options, CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {
                JsonValue result = await bridge.GetGameInfoAsync(cancellationToken);
                WriteToolResult("game-info", "rimworld/get_game_info", result, options);
            }

            return 0;
        }

        private static async Task<int> RunPrepareAsync(Options options, CancellationToken cancellationToken)
        {
            using (AgentClient bridge = await OpenSessionAsync(options, cancellationToken))
            {

                List<string> requiredTools = new List<string>
                {
                    "harness/get_status",
                    "rimworld/get_game_info"
                };

                if (options.Pause)
                {
                    requiredTools.Add("rimworld/pause_game");
                }

                if (options.Ticks.HasValue)
                {
                    requiredTools.Add("rimworld/step_game_ticks");
                }

                if (options.DebugReady)
                {
                    requiredTools.Add("rimworld/start_debug_game_ready");
                }

                bridge.RequireTools(requiredTools.ToArray());

                JsonValue status = await bridge.GetAgentStatusAsync(cancellationToken);
                JsonValue gameInfo = await bridge.GetGameInfoAsync(cancellationToken);

                JsonObject actions = new JsonObject();
                if (options.Pause)
                {
                    JsonValue pauseResult = await bridge.PauseGameAsync(true, cancellationToken);
                    actions.Add("pause", pauseResult);
                }

                if (options.Ticks.HasValue)
                {
                    JsonValue stepResult = await bridge.StepGameTicksAsync(options.Ticks.Value, cancellationToken);
                    actions.Add("stepTicks", stepResult);
                }

                if (options.DebugReady)
                {
                    JsonValue readyResult = await bridge.StartDebugGameReadyAsync(
                        options.Readiness,
                        options.PauseIfNeeded,
                        cancellationToken);
                    actions.Add("startDebugGameReady", readyResult);
                }

                JsonObject output = new JsonObject();
                output.Add("ok", true);
                output.Add("command", "prepare");
                output.Add("transport", "NamedPipe");
                output.Add("toolCount", bridge.ToolCount);
                output.Add("status", WrapResult(status, options));
                output.Add("gameInfo", WrapResult(gameInfo, options));
                output.Add("actions", actions);
                WriteOutput(output);
            }

            return 0;
        }

        private static async Task<AgentEndpoint> DiscoverAsync(Options options, CancellationToken cancellationToken)
        {
            AgentEndpoint endpoint = await AgentEndpoint.DiscoverAsync(options.RunDirectory, options.DiscoverTimeout, cancellationToken);
            activeRedactionSecret = endpoint.Token;
            return endpoint;
        }

        private static async Task<AgentClient> OpenSessionAsync(Options options, CancellationToken cancellationToken)
        {
            var endpoint = await DiscoverAsync(options, cancellationToken);
            return await AgentClient.ConnectAsync(endpoint, options.ConnectTimeout, options.RequestTimeout, cancellationToken, options.ViaListener);
        }
        private static void WriteToolResult(
            string command,
            string toolName,
            JsonValue result,
            Options options)
        {
            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", command);
            output.Add("tool", toolName);
            output.Add("result", WrapResult(result, options));
            WriteOutput(output);
        }

        private static JsonValue WrapResult(JsonValue result, Options options)
        {
            if (result == null)
            {
                return JsonValue.Null;
            }

            string json = result.ToJsonString();
            if (options.Full || json.Length <= options.MaxResultChars)
            {
                return result;
            }

            return new JsonString(json.Substring(0, options.MaxResultChars) +
                "... [truncated by harness; use --full to disable]");
        }

        private static void WriteOutput(JsonValue value)
        {
            Console.WriteLine(Redact(value.ToJsonString()));
        }

        private static void WriteError(
            string errorKind,
            string message,
            BridgeException bridgeException = null,
            JsonValue details = null)
        {
            JsonObject output = new JsonObject();
            output.Add("ok", false);
            output.Add("errorKind", errorKind);
            output.Add("message", Redact(message));

            if (details != null)
            {
                output.Add("details", details);
            }

            if (bridgeException != null)
            {
                if (bridgeException.ServerCode.HasValue)
                {
                    output.Add("serverCode", bridgeException.ServerCode.Value);
                }

                if (!string.IsNullOrEmpty(bridgeException.ToolName))
                {
                    output.Add("tool", bridgeException.ToolName);
                }
            }

            // 对整段输出 JSON 统一脱敏，避免 details 字段泄露会话密钥。
            Console.WriteLine(Redact(output.ToJsonString()));
        }

        private static string Redact(string text)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(activeRedactionSecret))
            {
                return text;
            }

            return text.Replace(activeRedactionSecret, "[REDACTED]");
        }

        private static Options ParseArgs(string[] args)
        {
            Options options = new Options();
            List<string> positional = new List<string>();
            int index = 0;

            while (index < args.Length)
            {
                string arg = args[index];
                switch (arg)
                {
                    case "--run-dir":
                        options.RunDirectory = ReadValue(args, ref index, arg);
                        break;
                    case "--agent-pipe":
                        options.AgentPipe = ReadValue(args, ref index, arg);
                        break;
                    case "--via-listener":
                        options.ViaListener = true;
                        break;
                    case "--agent-request":
                        options.AgentRequestJson = ReadValue(args, ref index, arg);
                        break;
                    case "--agent-command":
                        options.AgentCommand = ReadValue(args, ref index, arg);
                        break;
                    case "--agent-expected-pid":
                        options.AgentExpectedPid = ReadInt(args, ref index, arg, 1, int.MaxValue);
                        break;
                    case "--agent-token-file":
                        options.AgentTokenFile = ReadValue(args, ref index, arg);
                        break;
                    case "--agent-timeout":
                        options.AgentTimeoutSeconds = ReadInt(args, ref index, arg, 5, 3600);
                        break;
                    case "--discover-timeout":
                        options.DiscoverTimeoutSeconds = ReadInt(args, ref index, arg, 1, 3600);
                        break;
                    case "--connect-timeout":
                        options.ConnectTimeoutSeconds = ReadInt(args, ref index, arg, 1, 300);
                        break;
                    case "--request-timeout":
                        options.RequestTimeoutSeconds = ReadInt(args, ref index, arg, 1, 3600);
                        break;
                    case "--max-result-chars":
                        options.MaxResultChars = ReadInt(args, ref index, arg, 256, 10 * 1024 * 1024);
                        break;
                    case "--max-detail-chars":
                        options.MaxDetailChars = ReadInt(args, ref index, arg, 1024, 16 * 1024 * 1024);
                        break;
                    case "--pawn-id":
                        options.PawnId = ReadValue(args, ref index, arg);
                        break;
                    case "--name":
                        options.Name = ReadValue(args, ref index, arg);
                        break;
                    case "--drafted":
                        options.Drafted = ReadBool(args, ref index, arg);
                        options.DraftedSpecified = true;
                        break;
                    case "--target-x":
                        options.TargetX = ReadInt(args, ref index, arg, int.MinValue, int.MaxValue);
                        break;
                    case "--target-z":
                        options.TargetZ = ReadInt(args, ref index, arg, int.MinValue, int.MaxValue);
                        break;
                    case "--paused":
                        options.Paused = ReadBool(args, ref index, arg);
                        options.PausedSpecified = true;
                        break;
                    case "--operation-id":
                        options.OperationId = ReadValue(args, ref index, arg);
                        break;
                    case "--severity":
                        options.Severity = ReadValue(args, ref index, arg);
                        break;
                    case "--move-timeout-seconds":
                        options.MoveTimeoutSeconds = ReadInt(args, ref index, arg, 1, 600);
                        break;
                    case "--def-name":
                        options.DefName = ReadValue(args, ref index, arg);
                        break;
                    case "--stack-count":
                        options.StackCount = ReadInt(args, ref index, arg, 1, 100000);
                        break;
                    case "--designator":
                        options.DesignatorId = ReadValue(args, ref index, arg);
                        break;
                    case "--width":
                        options.Width = ReadInt(args, ref index, arg, 1, 100);
                        break;
                    case "--height":
                        options.Height = ReadInt(args, ref index, arg, 1, 100);
                        break;
                    case "--dry-run":
                        options.DryRun = ReadBool(args, ref index, arg);
                        options.DryRunSpecified = true;
                        break;
                    case "--mod":
                        options.ModId = ReadValue(args, ref index, arg);
                        break;
                    case "--setting":
                        options.Setting = ReadValue(args, ref index, arg);
                        break;
                    case "--value":
                        options.Value = ReadValue(args, ref index, arg);
                        break;
                    case "--save-name":
                        options.SaveName = ReadValue(args, ref index, arg);
                        break;
                    case "--deep-save-profile":
                        options.DeepSaveProfile = true;
                        break;
                    case "--baseline-map-id":
                        options.BaselineMapId = ReadValue(args, ref index, arg);
                        break;
                    case "--baseline-map-count":
                        options.BaselineMapCount = ReadInt(args, ref index, arg, 1, int.MaxValue);
                        break;
                    case "--read-start-preset":
                        options.ReadStartPreset = true;
                        break;
                    case "--file":
                        options.TestPlanFile = ReadValue(args, ref index, arg);
                        break;
                    case "--headless-probe-policies":
                        options.HeadlessProbePolicies = ReadValue(args, ref index, arg);
                        break;
                    case "--tool":
                        options.ToolName = ReadValue(args, ref index, arg);
                        break;
                    case "--args-json":
                        options.ArgsJson = ReadValue(args, ref index, arg);
                        break;
                    case "--ticks":
                        options.Ticks = ReadInt(args, ref index, arg, 0, int.MaxValue);
                        break;
                    case "--pause":
                        options.Pause = ReadBool(args, ref index, arg);
                        options.PauseSpecified = true;
                        break;
                    case "--pause-if-needed":
                        options.PauseIfNeeded = ReadBool(args, ref index, arg);
                        break;
                    case "--limit":
                        options.Limit = ReadInt(args, ref index, arg, 1, 10000);
                        break;
                    case "--after-sequence":
                        options.AfterSequence = ReadValue(args, ref index, arg);
                        break;
                    case "--expand-results":
                        options.ExpandResults = ReadBool(args, ref index, arg);
                        break;
                    case "--readiness":
                        options.Readiness = ReadValue(args, ref index, arg);
                        break;
                    case "--debug-ready":
                        options.DebugReady = true;
                        break;
                    case "--detail":
                        options.Detail = true;
                        break;
                    case "--full":
                        options.Full = true;
                        break;
                    case "--verbose":
                        options.Verbose = true;
                        break;
                    default:
                        if (arg.StartsWith("--", StringComparison.Ordinal))
                        {
                            throw new ArgumentException("Unknown option '" + arg + "'.");
                        }

                        positional.Add(arg);
                        break;
                }

                index++;
            }

            if (positional.Count == 0)
            {
                throw new ArgumentException(
                    "A command is required: listen, listener-status, discover, status, tools, call, profile-save, runtime-agent, pause, step, logs, operations, " +
                    "debug-ready, wait-loaded, game-info, prepare, game-ensure-ready, game-pause, game-step, " +
                    "pawn-find, pawn-snapshot, action-draft, action-move, evidence-logs, evidence-operations, " +
                    "thing-spawn, scene-designate, mod-settings-get, mod-settings-set, scenario-save, scenario-load, warm-init, warm-reset, " +
                    "test-plan, test-plan-validate, or find-step.");
            }

            if (string.Equals(positional[0], "run", StringComparison.OrdinalIgnoreCase))
            {
                if (positional.Count < 2 ||
                    !string.Equals(positional[1], "prepare", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("The only supported 'run' subcommand is 'prepare'.");
                }

                options.Command = "prepare";
            }
            else
            {
                options.Command = positional[0].ToLowerInvariant();
            }

            if (options.Command == "find-step")
            {
                if (positional.Count != 2 || string.IsNullOrWhiteSpace(positional[1]))
                    throw new ArgumentException("用法：find-step <步骤名或关键词> [--limit N]");
                options.StepQuery = positional[1].Trim();
            }
            else if (string.IsNullOrWhiteSpace(options.RunDirectory) &&
                !string.Equals(options.Command, "test-plan-validate", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("--run-dir DIR is required (the run directory containing ProcessOwnership.json).");
            }

            if (!string.IsNullOrWhiteSpace(options.RunDirectory))
            {
                options.RunDirectory = System.IO.Path.GetFullPath(options.RunDirectory);
            }
            options.DiscoverTimeout = TimeSpan.FromSeconds(options.DiscoverTimeoutSeconds);
            options.ConnectTimeout = TimeSpan.FromSeconds(options.ConnectTimeoutSeconds);
            options.RequestTimeout = TimeSpan.FromSeconds(
                options.RequestTimeoutSeconds.HasValue
                    ? options.RequestTimeoutSeconds.Value
                    : DefaultRequestTimeoutSeconds);
            return options;
        }

        private static string ReadValue(string[] args, ref int index, string optionName)
        {
            if (index + 1 >= args.Length)
            {
                throw new ArgumentException("Missing value for " + optionName + ".");
            }

            index++;
            return args[index];
        }

        private static int ReadInt(string[] args, ref int index, string optionName, int minimum, int maximum)
        {
            string raw = ReadValue(args, ref index, optionName);
            int value;
            if (!int.TryParse(raw, out value) || value < minimum || value > maximum)
            {
                throw new ArgumentException(
                    optionName + " must be an integer from " + minimum + " to " + maximum + ".");
            }

            return value;
        }

        private static bool ReadBool(string[] args, ref int index, string optionName)
        {
            string raw = ReadValue(args, ref index, optionName);
            bool value;
            if (!bool.TryParse(raw, out value))
            {
                throw new ArgumentException(optionName + " must be true or false.");
            }

            return value;
        }

        private static async Task<int> RunRuntimeAgentAsync(
            Options options,
            CancellationToken cancellationToken)
        {
            // Direct in-process Runtime Agent request. No Agent fallback.
            string pipeName = options.AgentPipe;
            string requestJson = options.AgentRequestJson;
            string requestId = null;
            if (options.AgentCommand != null)
            {
                if (pipeName != null || requestJson != null)
                    throw new ArgumentException("--agent-command cannot be combined with a raw pipe or request.");
                if (string.IsNullOrWhiteSpace(options.RunDirectory) || !options.AgentExpectedPid.HasValue)
                    throw new ArgumentException("--agent-command requires --run-dir and --agent-expected-pid.");
                var endpoint = await DiscoverAsync(options, cancellationToken);
                if (endpoint.ProcessId != options.AgentExpectedPid.Value)
                    throw new ArgumentException("The expected PID does not match the owner of this run.");
                pipeName = RuntimeAgent.RuntimeAgentClient.BuildPipeName(endpoint.ProcessId, endpoint.Token);
                requestId = Guid.NewGuid().ToString("N");
                var request = new JsonObject();
                request.Add("protocolVersion", 1);
                request.Add("requestId", requestId);
                request.Add("sessionId", endpoint.Token);
                request.Add("command", options.AgentCommand);
                requestJson = request.ToJsonString();
            }
            else if (options.AgentExpectedPid.HasValue)
                throw new ArgumentException("--agent-expected-pid requires --agent-command.");
            if (string.IsNullOrWhiteSpace(pipeName))
            {
                throw new ArgumentException("--agent-pipe NAME is required for runtime-agent.");
            }

            if (string.IsNullOrWhiteSpace(requestJson))
            {
                throw new ArgumentException("--agent-request JSON is required for runtime-agent.");
            }

            RuntimeAgent.RuntimeAgentClient client =
                new RuntimeAgent.RuntimeAgentClient(
                    new RuntimeAgent.NamedPipeRuntimeTransport(),
                    "controller-bootstrap-token");
            JsonObject output = new JsonObject();
            try
            {
                await client.ConnectAsync(pipeName, cancellationToken).ConfigureAwait(false);
                string responseJson = await client.TransportRequestAsync(
                    requestJson,
                    options.AgentTimeoutSeconds,
                    cancellationToken).ConfigureAwait(false);
                if (requestId != null)
                {
                    var response = JsonValue.Parse(responseJson).AsObject();
                    if (!response.TryGetInt64("protocolVersion", out long version) || version != 1 ||
                        !response.TryGetString("requestId", out string actualId) || actualId != requestId ||
                        !response.TryGetBool("success", out bool _))
                        throw new FormatException("Unexpected response to the session-bound agent command.");
                }
                output.Add("ok", true);
                output.Add("transport", "DirectRuntimeAgent");
                output.Add("response", JsonValue.FromObject(responseJson));
                WriteOutput(output);
                return 0;
            }
            catch (Exception ex)
            {
                JsonObject error = new JsonObject();
                error.Add("code", "AgentRequestFailed");
                error.Add("message", ex.Message);
                error.Add("stage", ex is OperationCanceledException || ex is TaskCanceledException
                    ? "timeout-or-cancel"
                    : ex.GetType().Name);
                output.Add("ok", false);
                output.Add("error", error);
                WriteOutput(output);
                return 2;
            }
            finally
            {
                client.Disconnect();
            }
        }

        private sealed class Options
        {
            public string Command;
            public string RunDirectory;
            public int DiscoverTimeoutSeconds = DefaultDiscoverTimeoutSeconds;
            public int ConnectTimeoutSeconds = DefaultConnectTimeoutSeconds;
            public int? RequestTimeoutSeconds;
            public int MaxResultChars = DefaultMaxResultChars;
            public int MaxDetailChars = DefaultMaxDetailChars;
            public TimeSpan DiscoverTimeout;
            public TimeSpan ConnectTimeout;
            public TimeSpan RequestTimeout;
            public string ToolName;
            public string ArgsJson;
            public string PawnId;
            public string Name;
            public bool Drafted;
            public bool DraftedSpecified;
            public int? TargetX;
            public int? TargetZ;
            public bool Paused;
            public bool PausedSpecified;
            public string OperationId;
            public string Severity;
            public int MoveTimeoutSeconds = 30;
            public string DefName;
            public int? StackCount;
            public string DesignatorId;
            public int? Width;
            public int? Height;
            public bool DryRun;
            public bool DryRunSpecified;
            public string ModId;
            public string Setting;
            public string Value;
            public string SaveName;
            public bool DeepSaveProfile;
            public string BaselineMapId;
            public int? BaselineMapCount;
            public bool ReadStartPreset;
            public string TestPlanFile;
            public string HeadlessProbePolicies;
            public string StepQuery;
            public string AgentPipe;
            public string AgentRequestJson;
            public string AgentCommand;
            public int? AgentExpectedPid;
            public string AgentTokenFile;
            public int AgentTimeoutSeconds = 120;
            public int? Ticks;
            public bool Pause;
            public bool PauseSpecified;
            public bool PauseIfNeeded = true;
            public int? Limit = 20;
            public string AfterSequence;
            public bool? ExpandResults;
            public string Readiness = "playable";
            public bool DebugReady;
            public bool Detail;
            public bool Full;
            public bool Verbose;
            public bool ViaListener;
        }
    }
}
