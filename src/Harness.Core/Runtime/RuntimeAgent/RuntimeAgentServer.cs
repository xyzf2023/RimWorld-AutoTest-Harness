using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Tools;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using RimWorldAutoTestHarness.Bootstrap;
using RimWorldAutoTestHarness.Runtime.Developer;
using RimWorldAutoTestHarness.Runtime.Environment;
using UnityEngine;
using Verse;

namespace RimWorldAutoTestHarness.Runtime.RuntimeAgent
{
    /// <summary>
    /// In-process Harness Runtime Agent host. The IPC worker thread only reads
    /// requests into a queue and writes responses back; every command executes
    /// on the RimWorld main thread through GameComponentUpdate. All RimWorld and
    /// Unity object access stays on the main thread.
    /// </summary>
    internal sealed class RuntimeAgentServer
    {
        private sealed class PendingRequest
        {
            public AgentRequest Request;
            public DateTime EnqueuedUtc;
            public CancellationToken Cancellation;
            public readonly TaskCompletionSource<string> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private const int MaxClients = 8;
        private const int MaxRequestsPerFrame = 16;
        private const double DrainBudgetMilliseconds = 4;
        private readonly ConcurrentQueue<PendingRequest> waiting = new();
        private readonly CancellationTokenSource shutdown = new();
        private static readonly JsonSerializerOptions ToolJson = new() { IncludeFields = true };
        [ThreadStatic] private static DataContractJsonSerializer responseSerializer;
        [ThreadStatic] private static DataContractJsonSerializer requestSerializer;
        private PendingRequest activeRequest;
        private Task<object> activeTool;
        private Action<bool> stopFrameStep;
        private int stepStartFrame;
        private bool operationStarted;
        private string toolFailure;
        private DateTime activeStartedUtc;
        private Thread serverThread;
        private readonly string sessionToken;
        private volatile bool started;
        private volatile string currentCommand;
        private long lastHeartbeatTicksUtc;
        private volatile bool mainThreadResponsive;
        private long lastGameTick;

        public string SessionToken => sessionToken;
        public DateTime LastHeartbeatUtc => new DateTime(Volatile.Read(ref lastHeartbeatTicksUtc), DateTimeKind.Utc);
        public string CurrentCommand => currentCommand;
        public bool MainThreadResponsive => mainThreadResponsive;
        public bool Started => started;

        private RuntimeAgentServer(string sessionToken)
        {
            this.sessionToken = sessionToken;
        }

        public static RuntimeAgentServer TryStart(string sessionToken)
        {
            if (string.IsNullOrWhiteSpace(sessionToken))
            {
                return null;
            }

            try
            {
                RuntimeAgentServer server = new RuntimeAgentServer(sessionToken);
                server.Start();
                return server;
            }
            catch (Exception ex)
            {
                Log.Warning(
                    "[RimWorldAutoTestHarness] Runtime Agent could not start: " + ex.Message);
                return null;
            }
        }

        private void Start()
        {
            serverThread = new Thread(ServerLoop)
            {
                IsBackground = true,
                Name = "HarnessRuntimeAgentPipe"
            };
            serverThread.Start();
            started = true;
            Log.Message(
                "[RimWorldAutoTestHarness] Runtime Agent listening on pipe for pid " +
                Process.GetCurrentProcess().Id + " (token hash " +
                RuntimeAgentProcessHost.TokenHash(sessionToken) + ").");
        }

        private string PipeName
        {
            get
            {
                int pid = Process.GetCurrentProcess().Id;
                return "RimWorldAutoTestHarness." + pid + "." + sessionToken;
            }
        }

        private void ServerLoop()
        {
            var clients = new List<Task>();
            while (!shutdown.IsCancellationRequested)
            {
                try
                {
                    clients.RemoveAll(client => client.IsCompleted);
                    if (clients.Count >= MaxClients)
                    {
                        Task.WhenAny(clients).GetAwaiter().GetResult();
                        continue;
                    }
                    NamedPipeServerStream serverPipe =
                        new NamedPipeServerStream(
                            PipeName,
                            PipeDirection.InOut,
                            MaxClients,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    try
                    {
                        serverPipe.WaitForConnectionAsync(shutdown.Token).GetAwaiter().GetResult();
                        if (shutdown.IsCancellationRequested)
                        {
                            serverPipe.Dispose();
                            break;
                        }
                        clients.Add(ServeClientAsync(serverPipe));
                    }
                    catch { serverPipe.Dispose(); throw; }
                }
                catch (OperationCanceledException) { }
                catch (EndOfStreamException) { }
                catch (Exception ex)
                {
                    // 后台管道线程不可调用非线程安全的 Verse.Log，改用线程安全的 UnityEngine.Debug。
                    UnityEngine.Debug.LogWarning(
                        "[RimWorldAutoTestHarness] Runtime Agent pipe error: " + ex.Message);
                    if (shutdown.IsCancellationRequested)
                    {
                        break;
                    }

                    Thread.Sleep(250);
                }
            }
        }

        private async Task ServeClientAsync(NamedPipeServerStream stream)
        {
            using (stream)
            {
                try { await HandleClientAsync(stream).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException || ex is OperationCanceledException ||
                    ex is System.Runtime.Serialization.SerializationException || ex is ArgumentException) { }
            }
        }

        private async Task HandleClientAsync(NamedPipeServerStream stream)
        {
            while (!shutdown.IsCancellationRequested)
            {
                // 每条请求单独计时；空闲连接不消耗下一条请求的执行期限。
                var header = new byte[4];
                int first = await stream.ReadAsync(header.AsMemory(0, 1), shutdown.Token).ConfigureAwait(false);
                if (first == 0) return;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(120));
                try
                {
                    await stream.ReadExactlyAsync(header.AsMemory(1), deadline.Token).ConfigureAwait(false);
                    int length = BitConverter.ToInt32(header, 0);
                    if (length <= 0 || length > AgentProtocol.MaxPayloadBytes) return;
                    var bytes = new byte[length];
                    await stream.ReadExactlyAsync(bytes, deadline.Token).ConfigureAwait(false);
                    var request = Deserialize(Encoding.UTF8.GetString(bytes));
                    if (request == null || string.IsNullOrWhiteSpace(request.RequestId) ||
                        request.SessionId == null || !CryptographicOperations.FixedTimeEquals(
                            Encoding.UTF8.GetBytes(request.SessionId), Encoding.UTF8.GetBytes(sessionToken))) return;

                    var pending = new PendingRequest { Request = request, EnqueuedUtc = DateTime.UtcNow, Cancellation = deadline.Token };
                    // 每连接只挂起一条请求，连接名额限制队列容量；主线程停顿时也不会无限入队。
                    lock (waiting)
                    {
                        DiscardCancelledRequests();
                        if (waiting.Count >= MaxClients) return;
                        waiting.Enqueue(pending);
                    }
                    using var probe = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                    var disconnected = stream.ReadAsync(new byte[1], 0, 1, probe.Token);
                    await Task.WhenAny(disconnected, pending.Completion.Task).ConfigureAwait(false);
                    // 回包前撤销并等待探测退出，绝不让旧探测偷读下一帧的首字节。
                    probe.Cancel();
                    try
                    {
                        await disconnected.ConfigureAwait(false);
                        // 0 是断开，正数是未等回包就发送下一帧的协议违约，均终止本连接。
                        return;
                    }
                    catch (OperationCanceledException) when (!deadline.IsCancellationRequested) { }
                    deadline.Token.ThrowIfCancellationRequested();
                    string raw = await pending.Completion.Task.ConfigureAwait(false);
                    if (Encoding.UTF8.GetByteCount(raw) > AgentProtocol.MaxResponseBytes)
                        raw = ErrorResponseRaw(request, "ResultTooLarge", "Tool result exceeds the pipe frame limit. Narrow the query.");
                    var payload = Encoding.UTF8.GetBytes(raw);
                    await stream.WriteAsync(BitConverter.GetBytes(payload.Length), deadline.Token).ConfigureAwait(false);
                    await stream.WriteAsync(payload, deadline.Token).ConfigureAwait(false);
                    await stream.FlushAsync(deadline.Token).ConfigureAwait(false);
                }
                finally { deadline.Cancel(); }
            }
        }

        /// <summary>
        /// 主线程泵。只连续处理已就绪的同步只读请求，不等待管道或后续帧。
        /// </summary>
        public void Update()
        {
            mainThreadResponsive = true;
            lastGameTick = Current.Game != null && Find.TickManager != null
                ? Find.TickManager.TicksGame
                : -1;
            Volatile.Write(ref lastHeartbeatTicksUtc, DateTime.UtcNow.Ticks);

            NativeToolCatalog.Update();
            VanillaToolCatalog.Update();
            long started = Stopwatch.GetTimestamp();
            for (int processed = 0; processed < MaxRequestsPerFrame; processed++)
            {
                bool resumed = activeRequest != null;
                if (activeRequest == null && !TryBeginRequest(processed > 0)) return;
                var request = activeRequest.Request;
                ProcessRequest();
                if (activeRequest != null || resumed || request == null || !IsReadOnly(request) ||
                    Stopwatch.GetElapsedTime(started).TotalMilliseconds >= DrainBudgetMilliseconds) return;
            }
        }

        // 调用方持有队列锁；过滤全部取消项，保留有效请求的先后顺序。
        private void DiscardCancelledRequests()
        {
            int count = waiting.Count;
            for (int i = 0; i < count; i++)
            {
                waiting.TryDequeue(out var pending);
                if (!pending.Cancellation.IsCancellationRequested) waiting.Enqueue(pending);
            }
        }

        private bool TryBeginRequest(bool readOnlyOnly)
        {
            lock (waiting)
            {
                DiscardCancelledRequests();
                if (!waiting.TryPeek(out var pending) || (readOnlyOnly && !IsReadOnly(pending.Request))) return false;
                waiting.TryDequeue(out activeRequest);
            }
            activeStartedUtc = DateTime.UtcNow;
            currentCommand = activeRequest.Request.Command;
            return true;
        }

        private static bool IsReadOnly(AgentRequest request)
        {
            if (request.Args?.FrameStepJson != null) return false;
            return request.Command switch
            {
                AgentProtocol.CommandPing or AgentProtocol.CommandStatus or AgentProtocol.CommandListTools => true,
                AgentProtocol.CommandBatchRead => request.Args?.Calls is { Length: > 0 and <= AgentProtocol.MaxBatchReadCalls } calls &&
                    calls.All(call => call != null && call.Calls == null && IsReadOnly(ToolRequest(request, call))),
                AgentProtocol.CommandCallTool => NativeToolCatalog.IsReadOnly(request.Args?.ToolName) || request.Args?.ToolName is
                    "harness/get_status" or "harness/list_logs" or "harness/list_operations" or
                    "rimworld/get_game_info" or "rimworld/list_colonists" or "rimworld/get_map_target_info" or
                    "rimworld/get_cell_info" or "rimworld/get_cells_info",
                _ => false
            };
        }

        private void ProcessRequest()
        {
            var request = activeRequest.Request;
            try
            {
                activeRequest.Cancellation.ThrowIfCancellationRequested();
                var response = activeTool == null ? CheckCommand(request) : null;
                if (response == null && request.Command == AgentProtocol.CommandCallTool)
                {
                    if (activeTool == null)
                    {
                        string name = request.Args?.ToolName;
                        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("toolName is required.");
                        if (stopFrameStep == null && request.Args.FrameStepJson != null && name != FrameProfilerTool.Name)
                        {
                            stopFrameStep = FrameProfilerTool.TryStartRequestStep(request.Args.FrameStepJson);
                            stepStartFrame = Waylith.Time.FrameCount;
                        }
                        // 开窗所在帧不计入样本，业务从下一帧开始。
                        if (stopFrameStep != null && stepStartFrame == Waylith.Time.FrameCount) return;
                        using var document = JsonDocument.Parse(request.Args.ArgumentsJson ?? "{}");
                        if (document.RootElement.ValueKind != JsonValueKind.Object)
                            throw new ArgumentException("Tool arguments must be an object.");
                        var args = document.RootElement.Clone();
                        VanillaToolCatalog.BeginOperation(request.RequestId, name);
                        operationStarted = true;
                        activeTool = name.StartsWith("rimautotest/", StringComparison.Ordinal)
                            ? NativeToolCatalog.InvokeAsync(name, args, activeRequest.Cancellation)
                            : VanillaToolCatalog.InvokeAsync(name, args, activeRequest.Cancellation);
                    }
                    if (!activeTool.IsCompleted) return;
                    response = ToolResult(request, activeTool.GetAwaiter().GetResult());
                }
                Complete(response ?? ExecuteCommand(request));
            }
            catch (Exception ex)
            {
                Complete(ErrorResponseObject(request, ex is OperationCanceledException ? "RequestCancelled" : "CommandFailed", ex.Message));
            }
        }

        private void Complete(AgentResponse response)
        {
            response.PersistentConnection = true;
            response.BatchReadSupported = true;
            var pending = activeRequest;
            stopFrameStep?.Invoke(!operationStarted || response.Error?.ErrorCode == "RequestCancelled");
            stopFrameStep = null;
            var now = DateTime.UtcNow;
            response.Timing = new AgentTiming {
                QueueMs = (long)(activeStartedUtc - pending.EnqueuedUtc).TotalMilliseconds,
                ExecuteMs = (long)(now - activeStartedUtc).TotalMilliseconds,
                TotalMs = (long)(now - pending.EnqueuedUtc).TotalMilliseconds
            };
            if (operationStarted)
            {
                VanillaToolCatalog.EndOperation(pending.Request.RequestId, response.Success && toolFailure == null,
                    response.Error?.Message ?? toolFailure);
                toolFailure = null;
                operationStarted = false;
            }
            string raw = Serialize(response);
            if (Encoding.UTF8.GetByteCount(raw) > AgentProtocol.MaxResponseBytes)
                raw = ErrorResponseRaw(pending.Request, "ResultTooLarge", "Tool result exceeds the pipe frame limit. Narrow the query.");
            activeRequest = null;
            if (activeTool != null && pending.Cancellation.IsCancellationRequested)
                _ = activeTool.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            activeTool = null;
            currentCommand = null;
            pending.Completion.TrySetResult(raw);
        }

        private AgentResponse ToolResult(AgentRequest request, object result)
        {
            var payload = JsonSerializer.SerializeToElement(result, ToolJson);
            if (operationStarted && payload.ValueKind == JsonValueKind.Object &&
                payload.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False)
            {
                toolFailure = payload.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String
                    ? error.GetString() : "Tool reported success=false.";
            }
            return new AgentResponse { RequestId = request.RequestId, ProtocolVersion = AgentProtocol.CurrentProtocolVersion,
                Success = true, Result = new AgentResult { PayloadJson = payload.GetRawText() } };
        }

        private AgentResponse CheckCommand(AgentRequest request)
        {
            if (request.ProtocolVersion != AgentProtocol.CurrentProtocolVersion)
            {
                return ErrorResponseObject(request, "ProtocolVersionMismatch",
                    "Unsupported protocolVersion " + request.ProtocolVersion + ".");
            }

            // Central taint fail-closed gate. A destructive Fresh Game failure
            // permanently taints this RimWorld process: RequiresFreshProcess.
            // While tainted, only pure diagnostics are allowed; every mutation
            // (including game.fresh_epoch) is rejected so taint can never be
            // "washed away" by a second in-process Fresh Game.
            if (HarnessGameEpochService.IsTainted)
            {
                switch (request.Command)
                {
                    case AgentProtocol.CommandCallTool when request.Args?.ToolName is "harness/get_status" or "harness/list_logs" or "harness/list_operations":
                    case AgentProtocol.CommandListTools:
                    case AgentProtocol.CommandPing:
                    case AgentProtocol.CommandStatus:
                    case AgentProtocol.CommandEnvironmentStatus:
                    case AgentProtocol.CommandMapContextStatus:
                    case AgentProtocol.CommandDeveloperSearchActions:
                    case AgentProtocol.CommandDeveloperGetAction:
                        break;
                    default:
                        return ErrorResponseObject(request, "RuntimeTaintedRequiresFreshProcess",
                            "Runtime is tainted after a failed Fresh Game replacement; " +
                            "only read-only diagnostics are allowed. RequiresFreshProcess=true; " +
                            "restart RimWorld before any further test commands.");
                }
            }

            return null;
        }

        private AgentResponse ExecuteCommand(AgentRequest request)
        {
            switch (request.Command)
            {
                case AgentProtocol.CommandBatchRead:
                    return ExecuteReadOnlyBatch(request);
                case AgentProtocol.CommandListTools:
                    return ToolResult(request, NativeToolCatalog.Names.Concat(VanillaToolCatalog.Names)
                        .OrderBy(n => n, StringComparer.Ordinal).Select(VanillaToolCatalog.Describe).ToArray());
                case AgentProtocol.CommandPing:
                    return PingResponse(request);
                case AgentProtocol.CommandStatus:
                    return StatusResponse(request);
                case AgentProtocol.CommandEnsureBuildingFixture:
                    return BuildingFixtureCommand.Ensure(request);
                case AgentProtocol.CommandCleanupFixture:
                    return BuildingFixtureCommand.Cleanup(request);
                case AgentProtocol.CommandCreatePocketMap:
                    return HarnessPocketMapCommand.CreatePocketMap(request);
                case AgentProtocol.CommandDestroyPocketMap:
                    return HarnessPocketMapCommand.DestroyPocketMap(request);
                case AgentProtocol.CommandEnvironmentStatus:
                    return HarnessPocketMapCommand.Status(request);
                case AgentProtocol.CommandDiscardStaleEnvironments:
                    return HarnessPocketMapCommand.DiscardStale(request);
                case AgentProtocol.CommandFreshGameEpoch:
                    return HarnessGameEpochCommand.CreateFreshGameEpoch(request);
                case AgentProtocol.CommandEnsurePawnFixture:
                    return HarnessPlayerSemanticCommand.EnsurePawn(request);
                case AgentProtocol.CommandFloatMenuProbe:
                    return HarnessPlayerSemanticCommand.FloatMenuProbe(request);
                case AgentProtocol.CommandPawnGizmos:
                    return HarnessPlayerSemanticCommand.PawnGizmos(request);
                case AgentProtocol.CommandGameShutdown:
                    return ShutdownResponse(request);
                case AgentProtocol.CommandWindowProbe:
                    return HarnessPlayerSemanticCommand.WindowProbe(request);
                case AgentProtocol.CommandActivateMapContext:
                    return HarnessMapContextCommand.ActivateMapContext(request);
                case AgentProtocol.CommandRestoreMapContext:
                    return HarnessMapContextCommand.RestoreMapContext(request);
                case AgentProtocol.CommandMapContextStatus:
                    return HarnessMapContextCommand.MapContextStatus(request);
                case AgentProtocol.CommandDeveloperSearchActions:
                    return Developer.HarnessDeveloperActionCommand.SearchActions(request);
                case AgentProtocol.CommandDeveloperGetAction:
                    return Developer.HarnessDeveloperActionCommand.GetAction(request);
                case AgentProtocol.CommandDeveloperExecuteAction:
                    return Developer.HarnessDeveloperActionCommand.ExecuteAction(request);
                default:
                    return ErrorResponseObject(request, "UnknownCommand",
                        "Unknown command '" + request.Command + "'.");
            }
        }

        private static AgentRequest ToolRequest(AgentRequest batch, AgentArgs call) => new()
        {
            ProtocolVersion = batch.ProtocolVersion, SessionId = batch.SessionId,
            RequestId = batch.RequestId, Command = AgentProtocol.CommandCallTool, Args = call
        };

        private AgentResponse ExecuteReadOnlyBatch(AgentRequest request)
        {
            var calls = request.Args?.Calls;
            if (request.Args?.FrameStepJson != null || calls == null || calls.Length < 1 ||
                calls.Length > AgentProtocol.MaxBatchReadCalls)
                return ErrorResponseObject(request, "InvalidReadOnlyBatch", "Expected 1..64 calls without frameStepJson.");

            // 先验证完整批次，拒绝项之前的合法查询也不执行；tainted 门禁不复用只读白名单。
            foreach (var call in calls)
            {
                if (call == null || call.Calls != null || !IsReadOnly(ToolRequest(request, call)))
                    return ErrorResponseObject(request, "InvalidReadOnlyBatch", "Every batch item must be a synchronous read-only tool without frameStepJson.");
                var rejected = CheckCommand(ToolRequest(request, call));
                if (rejected != null) return rejected;
            }

            var results = new List<string>(calls.Length);
            int payloadBytes = 2;
            foreach (var call in calls)
            {
                activeRequest.Cancellation.ThrowIfCancellationRequested();
                if (DateTime.UtcNow - activeStartedUtc >= TimeSpan.FromSeconds(120))
                    throw new OperationCanceledException("Read-only batch exceeded its execution deadline.");
                var item = ToolRequest(request, call);
                item.RequestId = request.RequestId + "." + results.Count;
                AgentResponse response = null;
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(activeRequest.Cancellation);
                VanillaToolCatalog.BeginOperation(item.RequestId, call.ToolName);
                operationStarted = true;
                try
                {
                    using var document = JsonDocument.Parse(call.ArgumentsJson ?? "{}");
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                        throw new ArgumentException("Tool arguments must be an object.");
                    var task = call.ToolName.StartsWith("rimautotest/", StringComparison.Ordinal)
                        ? NativeToolCatalog.InvokeAsync(call.ToolName, document.RootElement.Clone(), cancellation.Token)
                        : VanillaToolCatalog.InvokeAsync(call.ToolName, document.RootElement.Clone(), cancellation.Token);
                    if (!task.IsCompleted)
                    {
                        // 声明被破坏时取消并隔离整批，绝不等待下一帧或继续调度其余工具。
                        cancellation.Cancel();
                        _ = task.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                        return ErrorResponseObject(request, "BatchReadNotSynchronous", "Read-only tool returned an incomplete Task: " + call.ToolName);
                    }
                    response = ToolResult(item, task.GetAwaiter().GetResult());
                    activeRequest.Cancellation.ThrowIfCancellationRequested();
                    if (DateTime.UtcNow - activeStartedUtc >= TimeSpan.FromSeconds(120))
                        throw new OperationCanceledException("Read-only batch exceeded its execution deadline.");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { response = ErrorResponseObject(item, "CommandFailed", ex.Message); }
                finally
                {
                    VanillaToolCatalog.EndOperation(item.RequestId, response?.Success == true && toolFailure == null,
                        response?.Error?.Message ?? toolFailure ?? (response == null ? "Batch interrupted." : null));
                    operationStarted = false;
                    toolFailure = null;
                }
                string raw = Serialize(response);
                payloadBytes += Encoding.UTF8.GetByteCount(raw) + (results.Count > 0 ? 1 : 0);
                if (payloadBytes > AgentProtocol.MaxResponseBytes)
                    return ErrorResponseObject(request, "ResultTooLarge", "Batch result exceeds the pipe frame limit. Narrow the queries.");
                results.Add(raw);
            }
            return new AgentResponse { RequestId = request.RequestId, ProtocolVersion = AgentProtocol.CurrentProtocolVersion,
                Success = true, Result = new AgentResult { PayloadJson = "[" + string.Join(",", results) + "]" } };
        }

        private AgentResponse PingResponse(AgentRequest request)
        {
            AgentResponse response = new AgentResponse
            {
                ProtocolVersion = AgentProtocol.CurrentProtocolVersion,
                RequestId = request.RequestId,
                Success = true,
                Result = new AgentResult
                {
                    RuntimeReady = true,
                    MainThreadResponsive = true,
                    GameTick = lastGameTick,
                    SessionTokenHash = RuntimeAgentProcessHost.TokenHash(sessionToken),
                    RimWorldPid = Process.GetCurrentProcess().Id
                }
            };
            return response;
        }

        private AgentResponse StatusResponse(AgentRequest request)
        {
            bool gameReady = Current.Game != null && Find.CurrentMap != null &&
                Current.ProgramState == ProgramState.Playing;
            AgentResponse response = new AgentResponse
            {
                ProtocolVersion = AgentProtocol.CurrentProtocolVersion,
                RequestId = request.RequestId,
                Success = true,
                Result = new AgentResult
                {
                    RuntimeReady = true,
                    RuntimeVersion = "M3-B5",
                    ProtocolVersion = AgentProtocol.CurrentProtocolVersion,
                    RimWorldPid = Process.GetCurrentProcess().Id,
                    SessionTokenHash = RuntimeAgentProcessHost.TokenHash(sessionToken),
                    MainThreadResponsive = true,
                    GameTick = lastGameTick,
                    GameReady = gameReady,
                    Paused = IsGamePaused(),
                    LastHeartbeatAtUtc = LastHeartbeatUtc.ToString("o"),
                    CurrentCommand = currentCommand,
                    RuntimeTainted = HarnessGameEpochService.IsTainted,
                    RequiresFreshProcess = HarnessGameEpochService.IsTainted,
                    ApplicationRunInBackground = Application.runInBackground,
                    ScreenWidth = Screen.width,
                    ScreenHeight = Screen.height,
                    ScreenFullScreen = Screen.fullScreen
                }
            };
            return response;
        }

        private AgentResponse ShutdownResponse(AgentRequest request)
        {
            RuntimeAgentProcessHost.RequestGracefulShutdown();
            AgentResponse response = new AgentResponse
            {
                ProtocolVersion = AgentProtocol.CurrentProtocolVersion,
                RequestId = request.RequestId,
                Success = true,
                Result = new AgentResult
                {
                    ShutdownRequested = true,
                    State = "ShutdownRequested"
                }
            };
            return response;
        }

        private static bool IsGamePaused()
        {
            try
            {
                if (Current.Game == null || Find.TickManager == null)
                {
                    return false;
                }

                return Find.TickManager.CurTimeSpeed == TimeSpeed.Paused;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string ErrorResponseRaw(AgentRequest request, string code, string message)
        {
            return Serialize(ErrorResponseObject(request, code, message));
        }

        private static AgentResponse ErrorResponseObject(AgentRequest request, string code, string message)
        {
            return new AgentResponse
            {
                ProtocolVersion = AgentProtocol.CurrentProtocolVersion,
                RequestId = request == null ? null : request.RequestId,
                Success = false,
                Error = new AgentError
                {
                    ErrorCode = code,
                    Message = message,
                    Stage = "agent"
                }
            };
        }

        public void Stop()
        {
            started = false;
            shutdown.Cancel();
        }

        private static string Serialize(AgentResponse value)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                DataContractJsonSerializer serializer = responseSerializer ??= new DataContractJsonSerializer(typeof(AgentResponse));
                serializer.WriteObject(stream, value);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static AgentRequest Deserialize(string raw)
        {
            using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(raw)))
            {
                DataContractJsonSerializer serializer = requestSerializer ??= new DataContractJsonSerializer(typeof(AgentRequest));
                return (AgentRequest)serializer.ReadObject(stream);
            }
        }
    }
}
