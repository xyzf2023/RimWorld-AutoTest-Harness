using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.RuntimeAgent;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    internal sealed class AgentClient : IGameRuntime, IDisposable
    {
        private const string FrameStepField = "frameStepJson";
        private readonly AgentEndpoint endpoint;
        private readonly TimeSpan connectTimeout;
        private readonly TimeSpan requestTimeout;
        private readonly string pipeName;
        private sealed class ConnectionState
        {
            internal readonly SemaphoreSlim Requests = new SemaphoreSlim(1);
            internal NamedPipeRuntimeTransport Transport;
            internal volatile bool ReuseSupported;
            internal volatile bool BatchReadSupported;
            internal int References = 1;
        }

        private readonly ConnectionState connection;
        private readonly bool persistent;
        private bool disposed;
        private readonly AsyncLocal<FrameStepScope> frameStep = new AsyncLocal<FrameStepScope>();
        private readonly Dictionary<string, JsonValue> tools;

        private AgentClient(AgentEndpoint endpoint, string pipeName, TimeSpan connectTimeout, TimeSpan requestTimeout,
            Dictionary<string, JsonValue> tools, bool persistent, ConnectionState connection = null)
        {
            this.endpoint = endpoint;
            this.pipeName = pipeName;
            this.connectTimeout = connectTimeout;
            this.requestTimeout = requestTimeout;
            this.tools = tools;
            this.persistent = persistent;
            this.connection = connection ?? new ConnectionState();
        }

        public static async Task<AgentClient> ConnectAsync(AgentEndpoint endpoint, TimeSpan connectTimeout,
            TimeSpan requestTimeout, CancellationToken cancellationToken, bool viaListener = false)
        {
            string pipeName = RuntimeAgentClient.BuildPipeName(endpoint.ProcessId, endpoint.Token) + (viaListener ? ".listener" : "");
            var session = new AgentClient(endpoint, pipeName, connectTimeout, requestTimeout,
                new Dictionary<string, JsonValue>(StringComparer.Ordinal), !viaListener);
            try
            {
                JsonValue listing = await session.RequestAsync("tools.list", null, requestTimeout, cancellationToken);
                if (!listing.IsArray) throw new BridgeProtocolErrorException("Runtime Agent tool list must be an array.");
                for (int i = 0; i < listing.AsArray().Count; i++)
                {
                    JsonValue item = listing.AsArray()[i];
                    JsonObject descriptor;
                    if (item.IsString)
                    {
                        descriptor = new JsonObject();
                        descriptor.Add("name", item);
                    }
                    else if (item.IsObject) descriptor = item.AsObject();
                    else throw new BridgeProtocolErrorException("Invalid Runtime Agent tool descriptor.");

                    string name;
                    JsonValue schema;
                    if (!descriptor.TryGetString("name", out name) || string.IsNullOrWhiteSpace(name) || session.tools.ContainsKey(name))
                        throw new BridgeProtocolErrorException("Invalid or duplicate Runtime Agent tool name.");
                    if ((descriptor.TryGet("inputSchema", out schema) && !schema.IsObject) ||
                        (descriptor.TryGet("outputSchema", out schema) && !schema.IsObject))
                        throw new BridgeProtocolErrorException("Invalid schema for Runtime Agent tool '" + name + "'.");
                    session.tools.Add(name, descriptor);
                }
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        // 超时视图共享连接和串行队列；引用计数保证释放视图不会关闭父会话。
        public AgentClient WithTimeouts(TimeSpan connectTimeout, TimeSpan requestTimeout)
        {
            lock (connection)
            {
                if (disposed) throw new ObjectDisposedException(nameof(AgentClient));
                connection.References++;
                return new AgentClient(endpoint, pipeName, connectTimeout, requestTimeout, tools, persistent, connection);
            }
        }

        public AgentEndpoint Endpoint { get { return endpoint; } }
        internal AgentRequestTimings PlanTimings { get; set; }
        public int ToolCount { get { return tools.Count; } }
        public IEnumerable<string> ToolNames { get { return tools.Keys; } }
        public bool BatchReadSupported => connection.BatchReadSupported && frameStep.Value == null;

        internal sealed class ReadOnlyCall
        {
            public string ToolName { get; }
            public JsonObject Arguments { get; }
            public ReadOnlyCall(string toolName, JsonObject arguments)
            { ToolName = toolName; Arguments = arguments; }
        }

        internal sealed class ReadOnlyResult
        {
            public JsonValue Value { get; }
            public BridgeException Error { get; }
            internal ReadOnlyResult(JsonValue value, BridgeException error = null) { Value = value; Error = error; }
            public JsonValue GetValue()
            {
                if (Error != null) throw Error;
                return Value;
            }
        }

        public async Task<IReadOnlyList<ReadOnlyResult>> CallReadOnlyBatchAsync(IReadOnlyList<ReadOnlyCall> calls,
            CancellationToken ct, TimeSpan? timeoutOverride = null)
        {
            if (calls == null || calls.Count < 1 || calls.Count > 64)
                throw new ArgumentException("Expected 1..64 read-only calls.", nameof(calls));
            foreach (var call in calls)
                if (call == null || call.Arguments == null || string.IsNullOrWhiteSpace(call.ToolName))
                    throw new ArgumentException("Every read-only call needs a tool name and arguments.", nameof(calls));
            var results = new List<ReadOnlyResult>(calls.Count);
            if (!BatchReadSupported || calls.Count < 2)
            {
                foreach (var call in calls)
                {
                    ct.ThrowIfCancellationRequested();
                    try { results.Add(new ReadOnlyResult(await CallToolAsync(call.ToolName, call.Arguments, ct, timeoutOverride))); }
                    catch (ToolCallFailedException ex) { results.Add(new ReadOnlyResult(null, ex)); }
                    catch (CapabilityMissingException ex) { results.Add(new ReadOnlyResult(null, ex)); }
                }
                return results;
            }
            var items = new JsonArray();
            foreach (var call in calls)
            {
                RequireTools(call.ToolName);
                var item = new JsonObject();
                item.Add("toolName", call.ToolName);
                item.Add("argumentsJson", call.Arguments.ToJsonString());
                items.Add(item);
            }
            var args = new JsonObject();
            args.Add("calls", items);
            // 传输失败直接传给调用方，绝不逐条重放已发出的批次。
            var payload = await RequestAsync("tools.batch_read", args, timeoutOverride ?? requestTimeout, ct);
            if (!payload.IsArray || payload.AsArray().Count != calls.Count)
                throw new BridgeProtocolErrorException("Invalid read-only batch result count.");
            for (int i = 0; i < calls.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                try { results.Add(new ReadOnlyResult(ReadToolResponse(payload.AsArray()[i], calls[i].ToolName))); }
                catch (ToolCallFailedException ex) { results.Add(new ReadOnlyResult(null, ex)); }
                catch (CapabilityMissingException ex) { results.Add(new ReadOnlyResult(null, ex)); }
            }
            return results;
        }

        public bool TryGetToolDescriptor(string name, out JsonValue descriptor)
        {
            return tools.TryGetValue(name, out descriptor);
        }

        internal FrameStepScope TrackFrameStep(JsonObject arguments)
        {
            var scope = new FrameStepScope(this, frameStep.Value, arguments.ToJsonString());
            frameStep.Value = scope;
            return scope;
        }

        internal sealed class FrameStepScope : IDisposable
        {
            private readonly AgentClient client;
            private readonly FrameStepScope previous;
            private readonly string argumentsJson;
            private int requestCount;
            private volatile bool disposed;

            internal FrameStepScope(AgentClient client, FrameStepScope previous, string argumentsJson)
            {
                this.client = client;
                this.previous = previous;
                this.argumentsJson = argumentsJson;
            }

            internal int RequestCount => Volatile.Read(ref requestCount);

            internal string ClaimRequest() =>
                !disposed && Interlocked.Increment(ref requestCount) == 1 ? argumentsJson : null;

            public void Dispose()
            {
                disposed = true;
                client.frameStep.Value = previous;
            }
        }

        public void RequireTools(params string[] names)
        {
            foreach (string name in names)
                if (!tools.ContainsKey(name))
                    throw new CapabilityMissingException("Runtime Agent does not implement '" + name + "'.");
        }

        public Task<JsonValue> CallToolAsync(string toolName, JsonObject arguments,
            CancellationToken cancellationToken, TimeSpan? timeoutOverride = null)
        {
            RequireTools(toolName);
            var args = new JsonObject();
            args.Add("toolName", toolName);
            args.Add("argumentsJson", arguments.ToJsonString());
            string frameArguments = frameStep.Value?.ClaimRequest();
            if (frameArguments != null) args.Add(FrameStepField, frameArguments);
            return RequestAsync("tools.call", args, timeoutOverride ?? requestTimeout, cancellationToken);
        }

        private async Task<JsonValue> RequestAsync(string command, JsonObject args, TimeSpan timeout, CancellationToken ct)
        {
            // 业务和监控共享请求队列；计时从排队前起算，取消在入队前的请求不计入汇总。
            var timings = PlanTimings;
            long started = timings == null ? 0 : Stopwatch.GetTimestamp();
            var requests = connection.Requests;
            await requests.WaitAsync(ct).ConfigureAwait(false);
            long admitted = timings == null ? 0 : Stopwatch.GetTimestamp();
            JsonObject agentTiming = null;
            try
            {
                lock (connection) if (disposed) throw new ObjectDisposedException(nameof(AgentClient));
                using (endpoint.OpenOwnedProcess())
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    string id = Guid.NewGuid().ToString("N");
                    var request = new JsonObject();
                    request.Add("protocolVersion", 1);
                    request.Add("requestId", id);
                    request.Add("sessionId", endpoint.Token);
                    request.Add("command", command);
                    if (args != null) request.Add("args", args);
                    var transport = connection.Transport;
                    try
                    {
                        if (transport == null || !transport.IsConnected)
                        {
                            transport?.Disconnect();
                            connection.Transport = transport = new NamedPipeRuntimeTransport((int)connectTimeout.TotalMilliseconds);
                            await transport.ConnectAsync(pipeName, ct).ConfigureAwait(false);
                        }
                        deadline.CancelAfter(timeout);
                        string requestJson = request.ToJsonString();
                        // UTF-8 每个 UTF-16 代码单元最多占三个字节。只有可能超过上限时才精确计数。
                        int payloadLimit = NamedPipeRuntimeTransport.MaxRequestPayloadBytes;
                        if (requestJson.Length > payloadLimit / 3 &&
                            args?.TryGet(FrameStepField, out _) == true &&
                            Encoding.UTF8.GetByteCount(requestJson) > payloadLimit)
                        {
                            args.Remove(FrameStepField);
                            requestJson = request.ToJsonString();
                        }
                        string raw = await transport.RequestAsync(requestJson, (int)Math.Ceiling(timeout.TotalSeconds),
                            deadline.Token).ConfigureAwait(false);
                        var result = ReadResponse(raw, id, args, out agentTiming, out bool reuseSupported, out bool batchReadSupported);
                        connection.ReuseSupported = reuseSupported;
                        connection.BatchReadSupported = batchReadSupported;
                        return result;
                    }
                    catch
                    {
                        transport?.Disconnect();
                        throw;
                    }
                    // 旧端没有长连接能力声明时保持原来的短连接，避免与其关闭时机竞态。
                    finally { if (!persistent || !connection.ReuseSupported) transport?.Disconnect(); }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { throw new BridgeRequestTimeoutException("Runtime Agent request timed out: " + command); }
            catch (TimeoutException ex)
            { throw new BridgeConnectionFailedException("Timed out connecting to the recorded Runtime Agent.", ex); }
            catch (InvalidDataException ex)
            { throw new BridgeProtocolErrorException(ex.Message, ex); }
            catch (IOException ex)
            { throw new BridgeDisconnectedException("Runtime Agent disconnected during " + command + ".", ex); }
            catch (FormatException ex)
            { throw new BridgeProtocolErrorException("Runtime Agent returned malformed JSON.", ex); }
            finally
            {
                try
                {
                    timings?.Record(SemanticJson.GetString(args, "toolName") ?? command,
                        started, admitted, Stopwatch.GetTimestamp(), agentTiming);
                }
                finally { requests.Release(); }
            }
        }

        private static JsonValue ReadResponse(string raw, string id, JsonObject args, out JsonObject agentTiming,
            out bool reuseSupported, out bool batchReadSupported)
        {
            JsonValue response = JsonValue.Parse(raw);
            long version;
            string actualId;
            bool success;
            if (!response.IsObject || !response.AsObject().TryGetInt64("protocolVersion", out version) || version != 1 ||
                !response.AsObject().TryGetString("requestId", out actualId) || actualId != id ||
                !response.AsObject().TryGetBool("success", out success))
                throw new BridgeProtocolErrorException("Invalid Runtime Agent response version, request ID or status.");
            agentTiming = SemanticJson.GetObject(response.AsObject(), "timing");
            reuseSupported = SemanticJson.GetBool(response.AsObject(), "persistentConnection") == true;
            batchReadSupported = SemanticJson.GetBool(response.AsObject(), "batchReadSupported") == true;
            return ReadToolResponse(response, SemanticJson.GetString(args, "toolName"));
        }

        private static JsonValue ReadToolResponse(JsonValue response, string toolName)
        {
            if (!response.IsObject || !response.AsObject().TryGetBool("success", out bool success))
                throw new BridgeProtocolErrorException("Invalid Runtime Agent tool result status.");
            if (!success)
            {
                JsonObject error = SemanticJson.GetObject(response.AsObject(), "error");
                string code = SemanticJson.GetString(error, "errorCode");
                string message = SemanticJson.GetString(error, "message");
                if (string.IsNullOrWhiteSpace(code) || message == null)
                    throw new BridgeProtocolErrorException("Runtime Agent omitted required error details.");
                if (code == "CapabilityMissing") throw new CapabilityMissingException(message);
                throw new ToolCallFailedException(code + ": " + message)
                    { ToolName = toolName };
            }
            string payload = SemanticJson.GetString(SemanticJson.GetObject(response.AsObject(), "result"), "payloadJson");
            if (payload == null) throw new BridgeProtocolErrorException("Runtime Agent omitted the tool payload.");
            return JsonValue.Parse(payload);
        }

        public Task<JsonValue> GetAgentStatusAsync(CancellationToken cancellationToken)
        {
            return CallToolAsync("harness/get_status", new JsonObject(), cancellationToken);
        }

        public Task<JsonValue> GetGameInfoAsync(CancellationToken cancellationToken)
        {
            return CallToolAsync("rimworld/get_game_info", new JsonObject(), cancellationToken);
        }

        public Task<JsonValue> PauseGameAsync(bool pause, CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("pause", pause);
            return CallToolAsync("rimworld/pause_game", arguments, cancellationToken);
        }

        public Task<JsonValue> StepGameTicksAsync(int ticks, CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("ticks", ticks);
            return CallToolAsync("rimworld/step_game_ticks", arguments, cancellationToken);
        }

        public Task<JsonValue> ListLogsAsync(
            int? limit,
            string afterSequence,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            if (limit.HasValue)
            {
                arguments.Add("limit", limit.Value);
            }

            if (!string.IsNullOrEmpty(afterSequence))
            {
                arguments.Add("afterSequence", afterSequence);
            }

            return CallToolAsync("harness/list_logs", arguments, cancellationToken);
        }

        public Task<JsonValue> ListOperationsAsync(
            int? limit,
            bool? expandResults,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            if (limit.HasValue)
            {
                arguments.Add("limit", limit.Value);
            }

            if (expandResults.HasValue)
            {
                arguments.Add("expandResults", expandResults.Value);
            }

            return CallToolAsync("harness/list_operations", arguments, cancellationToken);
        }

        public Task<JsonValue> ReadProbeAsync(
            string root,
            string objectId,
            string type,
            string path,
            string policy,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("root", root);
            if (!string.IsNullOrEmpty(objectId))
            {
                arguments.Add("objectId", objectId);
            }

            if (!string.IsNullOrEmpty(type))
            {
                arguments.Add("type", type);
            }

            if (!string.IsNullOrEmpty(path))
            {
                arguments.Add("path", path);
            }

            arguments.Add("policy", policy);

            // Single-Probe request deadline. This is a Controller request
            // timeout, NOT a hard RimWorld main-thread freeze watchdog (that
            // belongs to a later milestone). It maps to ProbeTimeout on the
            // semantic layer if exceeded.
            return CallToolAsync(
                "rimautotest/read_probe",
                arguments,
                cancellationToken,
                TimeSpan.FromSeconds(5));
        }

        public Task<JsonValue> StartDebugGameReadyAsync(
            string readiness,
            bool pauseIfNeeded,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            if (!string.IsNullOrEmpty(readiness))
            {
                arguments.Add("readiness", readiness);
            }

            arguments.Add("pauseIfNeeded", pauseIfNeeded);
            return CallToolAsync("rimworld/start_debug_game_ready", arguments, cancellationToken);
        }

        public Task<JsonValue> WaitForGameLoadedAsync(
            string readiness,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            if (!string.IsNullOrEmpty(readiness))
            {
                arguments.Add("readiness", readiness);
            }

            return CallToolAsync("rimworld/wait_for_game_loaded", arguments, cancellationToken);
        }

        public Task<JsonValue> ListColonistsAsync(
            bool currentMapOnly,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("currentMapOnly", currentMapOnly);
            return CallToolAsync("rimworld/list_colonists", arguments, cancellationToken);
        }

        public Task<JsonValue> GetMapTargetInfoAsync(
            string pawnId,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("pawnId", pawnId);
            return CallToolAsync("rimworld/get_map_target_info", arguments, cancellationToken);
        }

        public Task<JsonValue> GetCellInfoAsync(
            int x,
            int z,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("x", x);
            arguments.Add("z", z);
            return CallToolAsync("rimworld/get_cell_info", arguments, cancellationToken);
        }

        public Task<JsonValue> SelectPawnAsync(
            string pawnId,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("pawnId", pawnId);
            return CallToolAsync("rimworld/select_pawn", arguments, cancellationToken);
        }

        public Task<JsonValue> SetDraftAsync(
            string pawnId,
            bool drafted,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("pawnId", pawnId);
            arguments.Add("drafted", drafted);
            return CallToolAsync("rimworld/set_draft", arguments, cancellationToken);
        }

        public Task<JsonValue> OpenContextMenuAtCellAsync(
            int x,
            int z,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("x", x);
            arguments.Add("z", z);
            arguments.Add("button", "right");
            return CallToolAsync("rimworld/open_context_menu", arguments, cancellationToken);
        }

        public Task<JsonValue> SpawnThingAsync(
            string defName,
            int x,
            int z,
            int? stackCount,
            CancellationToken cancellationToken)
            => SpawnThingAsync(defName, x, z, stackCount, false, cancellationToken);

        internal Task<JsonValue> SpawnThingAsync(
            string defName, int x, int z, int? stackCount, bool factionless, CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("defName", defName);
            arguments.Add("x", x);
            arguments.Add("z", z);
            if (factionless) arguments.Add("factionless", true);
            if (stackCount.HasValue)
            {
                arguments.Add("stackCount", stackCount.Value);
            }

            return CallToolAsync("rimworld/spawn_thing", arguments, cancellationToken);
        }

        public Task<JsonValue> DestroyOwnedThingAsync(
            string thingId,
            string expectedDefName,
            CancellationToken cancellationToken)
            => DestroyOwnedThingAsync(thingId, expectedDefName, null, cancellationToken);

        internal Task<JsonValue> DestroyOwnedThingAsync(
            string thingId, string expectedDefName, string expectedGameId, CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("thingId", thingId);
            arguments.Add("expectedDefName", expectedDefName);
            if (expectedGameId != null) arguments.Add("expectedGameId", expectedGameId);
            return CallToolAsync(
                "rimautotest/destroy_owned_thing",
                arguments,
                cancellationToken,
                TimeSpan.FromSeconds(5));
        }

        public Task<JsonValue> ApplyArchitectDesignatorAsync(
            string designatorId,
            int x,
            int z,
            int width,
            int height,
            bool dryRun,
            bool keepSelected,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("designatorId", designatorId);
            arguments.Add("x", x);
            arguments.Add("z", z);
            arguments.Add("width", width);
            arguments.Add("height", height);
            arguments.Add("dryRun", dryRun);
            arguments.Add("keepSelected", keepSelected);
            return CallToolAsync("rimworld/apply_architect_designator", arguments, cancellationToken);
        }

        public Task<JsonValue> ListArchitectDesignatorsAsync(
            string categoryId,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("categoryId", categoryId);
            return CallToolAsync("rimworld/list_architect_designators", arguments, cancellationToken);
        }

        public Task<JsonValue> GetModSettingsAsync(
            string modId,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("modId", modId);
            return CallToolAsync("rimworld/get_mod_settings", arguments, cancellationToken);
        }

        public Task<JsonValue> UpdateModSettingsAsync(
            string modId,
            JsonObject values,
            CancellationToken cancellationToken)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("modId", modId);
            arguments.Add("values", values);
            arguments.Add("write", true);
            return CallToolAsync("rimworld/update_mod_settings", arguments, cancellationToken);
        }

        public Task<JsonValue> SaveGameAsync(
            string saveName,
            CancellationToken cancellationToken,
            string receiptOperationId = null)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("saveName", saveName);
            if (receiptOperationId != null) arguments.Add("receiptOperationId", receiptOperationId);
            return CallToolAsync("rimworld/save_game", arguments, cancellationToken);
        }

        public Task<JsonValue> ListSavesAsync(CancellationToken cancellationToken)
        {
            return CallToolAsync("rimworld/list_saves", new JsonObject(), cancellationToken);
        }

        public Task<JsonValue> LoadGameReadyAsync(
            string saveName,
            CancellationToken cancellationToken,
            string receiptOperationId = null)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("saveName", saveName);
            arguments.Add("readiness", "playable");
            arguments.Add("timeoutMs", 120000);
            arguments.Add("pauseIfNeeded", true);
            if (receiptOperationId != null) arguments.Add("receiptOperationId", receiptOperationId);
            return CallToolAsync("rimworld/load_game_ready", arguments, cancellationToken);
        }

        public void Dispose()
        {
            lock (connection)
            {
                if (disposed) return;
                disposed = true;
                if (--connection.References != 0) return;
            }
            // 优先在可控超时内等待在途请求退出；超时后直接断开传输，避免释放线程被 120s 长请求永久阻塞。
            if (connection.Requests.Wait(TimeSpan.FromSeconds(2)))
            {
                try { connection.Transport?.Disconnect(); }
                finally { connection.Requests.Release(); }
            }
            else
            {
                connection.Transport?.Disconnect();
            }
        }
    }
}
