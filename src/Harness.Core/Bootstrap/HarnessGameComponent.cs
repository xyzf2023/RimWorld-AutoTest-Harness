using System;
using System.IO;
using System.Text.Json;
using Verse;
using RimWorldAutoTestHarness.Results;
using RimWorldAutoTestHarness.Runtime;
using RimWorldAutoTestHarness.Runtime.RuntimeAgent;
using RimWorldAutoTestHarness.Tools;

namespace RimWorldAutoTestHarness.Bootstrap
{
    /// <summary>承载 Harness 生命周期的游戏组件，由原版自动创建；公开游戏实例身份供 C# 用例关联证据。</summary>
    public sealed class HarnessGameComponent : GameComponent
    {
        private bool initializationAttempted;
        private bool gameReadyWritten;
        private bool exitOnNextUpdate;
        private bool fatalExitOnNextUpdate;

        private string requestPath;
        private HarnessRequest request;
        private RunStateWriter stateWriter;
        private HarnessRunner runner;
        private string presetGenerationId;

        internal JsonElement? PresetResult { get; private set; }
        private readonly Game owner;
        internal string ReceiptRunId => request?.RunId;
        internal string PendingSaveOperationId { get; set; }
        /// <summary>当前组件所属游戏实例的稳定身份标识。</summary>
        public string GameInstanceId => ScenarioIdentity.GameId(owner);

        /// <summary>将组件绑定到指定游戏实例，供原版反射构造调用。</summary>
        public HarnessGameComponent(Game game)
        {
            owner = game;
        }

        /// <summary>在新游戏完成开局后初始化 Harness；预设尚未完成时等待预设回调。</summary>
        public override void StartedNewGame()
        {
            // 预设资源可能由排在本组件之后的 StartedNewGame 回调应用。
            if (!PresetBootstrap.IsPendingFor(Current.Game))
                TryInitialize();
        }

        /// <summary>记录读档见证并恢复本轮 Harness 运行上下文。</summary>
        public override void LoadedGame()
        {
            ScenarioLoadWitness.Active?.ObserveLoaded(owner, this);
            TryInitialize();
        }

        /// <summary>存取预设身份与本次保存操作戳。</summary>
        public override void ExposeData()
        {
            Scribe_Values.Look(ref presetGenerationId, "presetGenerationId");
            // 只向请求回执的存档写入本次操作戳；普通保存不继承上次读入的戳。
            if (Scribe.mode == LoadSaveMode.Saving && PendingSaveOperationId != null)
            {
                string stamp = PendingSaveOperationId;
                Scribe_Values.Look(ref stamp, ScenarioIdentity.StampElement);
            }
            else if (Scribe.mode == LoadSaveMode.LoadingVars && ScenarioLoadWitness.Active is { } witness)
            {
                string stamp = null;
                Scribe_Values.Look(ref stamp, ScenarioIdentity.StampElement);
                witness.ObserveComponent(this, Scribe.loader.curXmlParent?.OwnerDocument, stamp);
            }
        }

        internal void StartAfterPreset(HarnessRequest preparedRequest, string generationId, JsonElement result)
        {
            presetGenerationId = generationId;
            PresetResult = result;
            TryInitialize(preparedRequest);
        }

        /// <summary>逐帧推进运行代理、测试用例和受控退出。</summary>
        public override void GameComponentUpdate()
        {
            if (fatalExitOnNextUpdate)
            {
                fatalExitOnNextUpdate = false;
                FrameProfilerTool.StopForShutdown();
                Root.Shutdown();
                return;
            }

            if (RuntimeAgentProcessHost.ConsumeGracefulShutdownRequest())
            {
                // A Harness-owned graceful shutdown request (agent
                // game.shutdown) was accepted; leave one update so the agent
                // response is written back before the game exits.
                exitOnNextUpdate = true;
            }

            if (exitOnNextUpdate)
            {
                exitOnNextUpdate = false;
                FrameProfilerTool.StopForShutdown();
                Root.Shutdown();
                return;
            }

            RuntimeAgentProcessHost.OnMainThreadUpdate();

            if (runner == null || !runner.Started || runner.Completed)
            {
                return;
            }

            try
            {
                runner.Update();
                if (runner.Completed && runner.AutoExit)
                {
                    // Leave one update between the completion marker and Application.Quit().
                    exitOnNextUpdate = true;
                }
            }
            catch (Exception ex)
            {
                HandleRuntimeFailure(ex);
            }
        }

        private void TryInitialize(HarnessRequest preparedRequest = null)
        {
            if (initializationAttempted)
            {
                return;
            }

            if (!HarnessPaths.TryGetRequestPath(out requestPath))
            {
                initializationAttempted = true;
                return;
            }

            initializationAttempted = true;
            string fallbackOutputDirectory = HarnessPaths.GetFallbackOutputDirectory(requestPath);

            try
            {
                request = preparedRequest ?? HarnessRequestLoader.Load(requestPath);
                Directory.CreateDirectory(request.OutputDirectory);

                stateWriter = new RunStateWriter(request.OutputDirectory, request.RunId);
                if (!request.UsesPreset)
                    stateWriter.Write(HarnessRunState.REQUEST_ACCEPTED);

                if (Current.ProgramState != ProgramState.Playing)
                {
                    throw new InvalidOperationException(
                        "Harness was started before ProgramState.Playing. Actual: " + Current.ProgramState + ".");
                }

                if (Current.Game == null)
                {
                    throw new InvalidOperationException("Current.Game was null when Harness initialized.");
                }

                if (Find.CurrentMap == null)
                {
                    throw new InvalidOperationException("Find.CurrentMap was null when Harness initialized.");
                }

                string runCompletePath = Path.Combine(request.OutputDirectory, "RunComplete.json");
                bool runAlreadyCompleted = File.Exists(runCompletePath);
                if (request.UsesPreset && preparedRequest == null)
                {
                    if (!runAlreadyCompleted)
                        throw new InvalidOperationException("The game was opened before the requested start preset finished.");

                    // Warm 基线可恢复同次开局的结果，新世界或其他存档没有匹配的标记。
                    PresetResult = PresetBootstrap.FindPublishedResult(request, presetGenerationId);
                }

                TryStartRuntimeAgent();

                if (runAlreadyCompleted)
                {
                    // A Fresh Game Epoch replaced Current.Game after this run
                    // completed; the new component must not restart the runner.
                    Log.Message(
                        "[RimWorldAutoTestHarness] Run already completed (" + request.RunId +
                        "); keeping the process-scoped Runtime Agent alive without restarting the runner.");
                }
                else
                {
                    stateWriter.Write(HarnessRunState.GAME_READY);
                    gameReadyWritten = true;

                    runner = new HarnessRunner(request, stateWriter);
                    runner.Start();
                    Log.Message("[RimWorldAutoTestHarness] Run started: " + request.RunId);
                }
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] Initialization failed:\n" + ex);

                string outputDirectory = request == null
                    ? fallbackOutputDirectory
                    : request.OutputDirectory;

                if (stateWriter == null && !string.IsNullOrWhiteSpace(outputDirectory))
                {
                    try
                    {
                        stateWriter = new RunStateWriter(
                            outputDirectory,
                            request == null ? "unknown" : request.RunId);
                    }
                    catch
                    {
                        stateWriter = null;
                    }
                }

                if (stateWriter != null)
                {
                    try
                    {
                        stateWriter.Write(
                            gameReadyWritten ? HarnessRunState.RUN_ERROR : HarnessRunState.BOOT_ERROR,
                            null,
                            ex.ToString());
                    }
                    catch
                    {
                    }
                }

                HarnessPaths.WriteFatalText(outputDirectory, "HarnessFatalError.txt", ex);
                fatalExitOnNextUpdate = true;
            }
        }

        private void TryStartRuntimeAgent()
        {
            if (request == null || string.IsNullOrWhiteSpace(request.OutputDirectory))
            {
                return;
            }

            string token = RuntimeAgentProcessHost.ReadSessionToken(request.OutputDirectory);
            if (token != null && RuntimeAgentProcessHost.EnsureStarted(request.OutputDirectory, token) == null)
                throw new InvalidOperationException("Could not initialize the requested Harness agent session.");
        }

        private void HandleRuntimeFailure(Exception ex)
        {
            Log.Error("[RimWorldAutoTestHarness] Runtime failure:\n" + ex);

            if (stateWriter != null)
            {
                try
                {
                    stateWriter.Write(HarnessRunState.RUN_ERROR, runner == null ? null : runner.CurrentCaseId, ex.ToString());
                }
                catch
                {
                }
            }

            string outputDirectory = request == null
                ? HarnessPaths.GetFallbackOutputDirectory(requestPath)
                : request.OutputDirectory;

            HarnessPaths.WriteFatalText(outputDirectory, "HarnessFatalError.txt", ex);
            fatalExitOnNextUpdate = true;
        }
    }
}
