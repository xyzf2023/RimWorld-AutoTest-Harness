using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.RuntimeAgent;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Monitoring
{
    /// <summary>
    /// Always-on, read-only health observer for one Controller TestPlan run.
    /// Findings affect run health, never business Case facts or isolation proof.
    /// </summary>
    internal sealed class RuntimeSessionMonitor : IDisposable
    {
        private static readonly Regex Numbers = new Regex(@"\d+", RegexOptions.Compiled);
        private static readonly Regex Spaces = new Regex(@"\s+", RegexOptions.Compiled);
        private static readonly Regex Exceptions = new Regex(
            @"\b(NullReferenceException|StackOverflowException|InvalidOperationException|ArgumentException|MissingMethodException|TypeLoadException|IndexOutOfRangeException|OutOfMemoryException|AccessViolationException|Exception)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly IGameRuntime runtime;
        private readonly string runDirectory;
        private readonly RuntimeMonitorOptions options;
        private readonly object sync = new object();
        private readonly SemaphoreSlim logReads = new SemaphoreSlim(1);
        private readonly Dictionary<string, RuntimeMonitorFinding> findings = new Dictionary<string, RuntimeMonitorFinding>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> warnings = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly HashSet<string> operations = new HashSet<string>(StringComparer.Ordinal);
        private readonly CancellationTokenSource fatalCts = new CancellationTokenSource();

        private StreamWriter telemetryWriter;
        private bool disposed;
        private CancellationTokenSource loopCts;
        private Task loopTask;
        private string caseId;
        private string phase;
        private string element;
        private long lastLogSequence;
        private long latestLogSequence;
        private long? lastTicks;
        private DateTime lastTickProgressUtc;
        private int heartbeatFailures;
        private bool statusAvailable = true;
        private bool infoAvailable = true;
        private bool logsAvailable = true;
        private bool operationsAvailable = true;
        private AgentEndpoint processEndpoint;
        private int? processId;
        private long? workingSet;
        private long? privateMemory;
        private long heartbeatMs;
        private bool? paused;
        private bool? playable;
        private string programState;
        private bool started;
        private bool stopped;

        public RuntimeSessionMonitor(IGameRuntime runtime, string runDirectory, RuntimeMonitorOptions options = null)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");
            if (string.IsNullOrWhiteSpace(runDirectory)) throw new ArgumentException("runDirectory is required.", "runDirectory");
            this.runtime = runtime;
            this.runDirectory = Path.GetFullPath(runDirectory);
            this.options = options ?? RuntimeMonitorOptions.Default;
            Result = new RuntimeMonitorResult();
        }

        public RuntimeMonitorResult Result { get; private set; }
        public JsonObject InitialGameInfo { get; private set; }
        public bool? Headless { get; private set; }
        public CancellationToken FatalCancellationToken { get { return fatalCts.Token; } }
        public bool HasFatal { get { lock (sync) return Result.Status == RuntimeHealthStatus.Fatal; } }
        public long LastLogSequence { get { lock (sync) return Result.LastLogSequence; } }

        // 边界只取一条增量及日志尾序号；监控游标只推进已处理记录，积压仍由后续轮询读取。
        public async Task<long?> SynchronizeLogBaselineAsync(CancellationToken ct)
        {
            await logReads.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!logsAvailable || lastLogSequence <= 0) return null;
                string after = lastLogSequence.ToString(CultureInfo.InvariantCulture);
                JsonObject result = await TimedObjectAsync(x => runtime.ListLogsAsync(1, after, x), "list_logs", ct);
                long? latest = SemanticJson.GetLong(result, "latestSequence");
                if (!latest.HasValue || latest.Value < lastLogSequence ||
                    !result.TryGet("logs", out JsonValue logs) || !logs.IsArray) return null;
                long previous = lastLogSequence;
                JsonArray entries = logs.AsArray();
                for (int i = 0; i < entries.Count; i++)
                {
                    JsonValue entry = entries[i];
                    if (!entry.IsObject) return null;
                    long? sequence = SemanticJson.GetLong(entry.AsObject(), "Sequence");
                    if (!sequence.HasValue || sequence.Value <= previous || sequence.Value > latest.Value) return null;
                    previous = sequence.Value;
                }
                ProcessLogs(result);
                return latest;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { return null; }
            finally { logReads.Release(); }
        }

        public string FatalSummary
        {
            get
            {
                lock (sync)
                {
                    for (int i = Result.Findings.Count - 1; i >= 0; i--)
                        if (Result.Findings[i].Severity == RuntimeMonitorSeverity.Fatal)
                            return Result.Findings[i].Code + ": " + Result.Findings[i].Message;
                }
                return "Runtime monitor reported a fatal health failure.";
            }
        }

        public void SetExecutionContext(string currentCaseId, string currentPhase, string currentElement)
        {
            lock (sync) { caseId = currentCaseId; phase = currentPhase; element = currentElement; }
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            lock (sync)
            {
                if (started) return;
                started = true;
                Result.StartedAtUtc = DateTime.UtcNow.ToString("o");
            }
            Directory.CreateDirectory(runDirectory);
            InitializeProcess();

            // Prime tools synchronously before the monitor loop and business runner
            // can issue concurrent requests on the same correlation-safe Runtime Agent session.
            await InitializeLogsAsync(cancellationToken);
            await InitializeOperationsAsync(cancellationToken);
            if (runtime is AgentClient client)
            {
                // 能力目录已随连接加载，缺少状态诊断能力时无需再发管道请求。
                try { client.RequireTools("harness/get_status"); }
                catch (CapabilityMissingException ex) { statusAvailable = false; CapabilityMissing("harness/get_status", ex.Message); }
            }
            await PollHeartbeatAsync(cancellationToken, false);
            SampleProcess();
            WriteTelemetry("start");

            loopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            loopTask = LoopAsync(loopCts.Token);
        }

        public async Task<RuntimeMonitorResult> StopAsync()
        {
            lock (sync) { if (stopped) return Result; stopped = true; }
            if (loopCts != null) loopCts.Cancel();
            if (loopTask != null)
            {
                try { await loopTask; }
                catch (OperationCanceledException) { }
                catch (Exception ex) { AddFinding("MonitorLoopFailure", RuntimeMonitorSeverity.Error, "monitor-loop", ex.Message, null); }
            }

            try
            {
                await FinalPollAsync();
                SampleProcess();
                lock (sync) Result.EndedAtUtc = DateTime.UtcNow.ToString("o");
                WriteTelemetry("stop");
            }
            finally { CloseTelemetryWriter(); }
            Result.WriteToFile(Path.Combine(runDirectory, "RuntimeHealth.json"));
            return Result;
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
            }
            if (loopCts != null)
            {
                try { loopCts.Cancel(); } catch (ObjectDisposedException) { }
            }
            // 等待后台监控循环在短超时内退出，避免并发访问 fatalCts 和 logReads。
            try { loopTask?.Wait(TimeSpan.FromSeconds(2)); } catch { }
            CloseTelemetryWriter();
            if (loopCts != null) { loopCts.Dispose(); loopCts = null; }
            try { fatalCts.Dispose(); } catch { }
            try { logReads.Dispose(); } catch { }
        }

        private async Task LoopAsync(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    DateTime cycle = DateTime.UtcNow;
                    SampleProcess();
                    if (HasFatal) { WriteTelemetry("fatal"); return; }

                    await PollHeartbeatAsync(ct, true);
                    if (!ct.IsCancellationRequested) await PollLogsAsync(ct);
                    int sampleCount;
                    lock (sync) sampleCount = Result.SampleCount;
                    if (!ct.IsCancellationRequested && sampleCount % 2 == 0) await PollOperationsAsync(ct);
                    WriteTelemetry("sample");
                    if (HasFatal) return;

                    int spent = (int)Math.Max(0, (DateTime.UtcNow - cycle).TotalMilliseconds);
                    await Task.Delay(Math.Max(50, options.SampleIntervalMilliseconds - spent), ct);
                }
            }
            finally { CloseTelemetryWriter(); }
        }

        private async Task PollHeartbeatAsync(CancellationToken ct, bool countSample)
        {
            if (!statusAvailable && !infoAvailable) return;
            Stopwatch sw = Stopwatch.StartNew();
            JsonObject status = null;
            JsonObject info = null;
            bool success = true;

            if (infoAvailable)
            {
                try { info = await TimedObjectAsync(x => runtime.GetGameInfoAsync(x), "get_game_info", ct); }
                catch (CapabilityMissingException ex) { infoAvailable = false; CapabilityMissing("rimworld/get_game_info", ex.Message); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { success = false; HeartbeatFailure("get_game_info", ex); }
            }

            // 原生两个工具共用同一状态实现。字段缺失或 game-info 请求失败时，继续用状态工具诊断。
            // 未进入可玩地图时，原生状态允许没有暂停值。
            JsonObject infoState = SemanticJson.GetObject(info, "state");
            long? ticks = SemanticJson.GetLong(info, "ticksGame");
            string infoProgramState = SemanticJson.GetString(infoState, "programState");
            bool? infoPlayable = SemanticJson.GetBool(infoState, "playable");
            bool? infoPaused = SemanticJson.GetBool(infoState, "paused");
            bool? infoHeadless = countSample ? null : SemanticJson.GetBool(infoState, "headless");
            if (statusAvailable && (!ticks.HasValue || string.IsNullOrEmpty(infoProgramState) ||
                !infoPlayable.HasValue || (infoPlayable == true && !infoPaused.HasValue) ||
                (!countSample && !infoHeadless.HasValue)))
            {
                try { status = await TimedObjectAsync(x => runtime.GetAgentStatusAsync(x), "get_status", ct); }
                catch (CapabilityMissingException ex) { statusAvailable = false; CapabilityMissing("harness/get_status", ex.Message); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { success = false; HeartbeatFailure("get_status", ex); }
            }

            JsonObject statusState = SemanticJson.GetObject(status, "state");
            if (!countSample)
            {
                InitialGameInfo = info;
                Headless = SemanticJson.GetBool(statusState, "headless") ?? infoHeadless;
            }

            sw.Stop();
            heartbeatMs = sw.ElapsedMilliseconds;
            lock (sync)
            {
                if (countSample) Result.SampleCount++;
                if (heartbeatMs > Result.MaxHeartbeatMilliseconds) Result.MaxHeartbeatMilliseconds = heartbeatMs;
            }
            if (status == null && info == null && success) return;

            if (!success)
            {
                lock (sync) Result.HeartbeatFailureCount++;
                if (IsExpectedBlockingContext()) { heartbeatFailures = 0; return; }
                heartbeatFailures++;
                if (heartbeatFailures >= options.ConsecutiveHeartbeatFailuresFatal)
                {
                    JsonObject d = new JsonObject(); d.Add("consecutiveFailures", heartbeatFailures); d.Add("fatalThreshold", options.ConsecutiveHeartbeatFailuresFatal);
                    AddFinding("GameUnresponsive", RuntimeMonitorSeverity.Fatal, "heartbeat-unresponsive",
                        "RimWorld/Agent heartbeat failed " + heartbeatFailures + " consecutive times.", d);
                }
                return;
            }

            heartbeatFailures = 0;
            lock (sync) Result.HeartbeatSuccessCount++;
            if (heartbeatMs >= options.SlowHeartbeatMilliseconds)
            {
                JsonObject d = new JsonObject(); d.Add("durationMs", heartbeatMs); d.Add("thresholdMs", options.SlowHeartbeatMilliseconds);
                AddFinding("SlowHeartbeat", IsExpectedBlockingContext() ? RuntimeMonitorSeverity.Evidence : RuntimeMonitorSeverity.Anomaly,
                    "heartbeat", "Runtime heartbeat completed slowly (" + heartbeatMs + " ms).", d);
            }
            programState = statusState == null ? infoProgramState : SemanticJson.GetString(statusState, "programState");
            playable = statusState == null ? infoPlayable : SemanticJson.GetBool(statusState, "playable");
            paused = statusState == null ? infoPaused : SemanticJson.GetBool(statusState, "paused");
            ObserveTicks(ticks);
        }

        private void ObserveTicks(long? ticks)
        {
            if (!ticks.HasValue) return;
            DateTime now = DateTime.UtcNow;
            lock (sync)
            {
                if (!Result.FirstTicksGame.HasValue) Result.FirstTicksGame = ticks;
                Result.LastTicksGame = ticks;
            }
            if (!lastTicks.HasValue || ticks.Value != lastTicks.Value)
            {
                if (lastTicks.HasValue && ticks.Value > lastTicks.Value) lock (sync) Result.TickProgressObserved = true;
                lastTicks = ticks;
                lastTickProgressUtc = now;
                return;
            }

            bool shouldAdvance = !IsExpectedBlockingContext() &&
                string.Equals(programState, "Playing", StringComparison.OrdinalIgnoreCase) &&
                playable == true && paused == false;
            if (!shouldAdvance) { lastTickProgressUtc = now; return; }
            if (lastTickProgressUtc == default(DateTime)) { lastTickProgressUtc = now; return; }

            double stalled = (now - lastTickProgressUtc).TotalSeconds;
            if (stalled >= options.TickStallSeconds)
            {
                JsonObject d = new JsonObject(); d.Add("ticksGame", ticks.Value); d.Add("stalledSeconds", RuntimeMonitorResult.Number(stalled)); d.Add("thresholdSeconds", options.TickStallSeconds);
                AddFinding("GameTickStalled", RuntimeMonitorSeverity.Fatal, "tick-stall",
                    "Game is playable and unpaused but ticksGame has not advanced for " + stalled.ToString("0.0", CultureInfo.InvariantCulture) + " seconds.", d);
            }
        }

        private async Task InitializeLogsAsync(CancellationToken ct)
        {
            try
            {
                JsonObject o = await TimedObjectAsync(x => runtime.ListLogsAsync(options.LogLimit, null, x), "list_logs", ct);
                if (!o.TryGet("logs", out JsonValue logs) || !logs.IsArray)
                    throw new InvalidDataException("list_logs did not return a log array.");
                lastLogSequence = SemanticJson.GetLong(o, "latestSequence") ?? MaxLogSequence(o);
                latestLogSequence = lastLogSequence;
                lock (sync)
                {
                    Result.LogSummaryAvailable = true;
                    Result.LogBaselineSequence = lastLogSequence;
                    Result.LastLogSequence = lastLogSequence;
                }
            }
            catch (CapabilityMissingException ex) { logsAvailable = false; CapabilityMissing("harness/list_logs", ex.Message); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                logsAvailable = false;
                AddFinding("MonitoringReadUnavailable", RuntimeMonitorSeverity.Anomaly, "logs-baseline",
                    "Could not establish a safe log baseline; log monitoring was disabled: " + ex.Message, null);
            }
        }

        private async Task<bool> PollLogsAsync(CancellationToken ct)
        {
            await logReads.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!logsAvailable) return false;
                string after = lastLogSequence.ToString(CultureInfo.InvariantCulture);
                ProcessLogs(await TimedObjectAsync(x => runtime.ListLogsAsync(options.LogLimit, after, x), "list_logs", ct));
                return true;
            }
            catch (CapabilityMissingException ex) { logsAvailable = false; CapabilityMissing("harness/list_logs", ex.Message); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { AddFinding("MonitoringReadFailure", RuntimeMonitorSeverity.Anomaly, "logs-read", "Incremental log monitoring failed: " + ex.Message, null); }
            finally { logReads.Release(); }
            return false;
        }

        private void ProcessLogs(JsonObject result)
        {
            JsonValue v;
            if (result == null || !result.TryGet("logs", out v) || !v.IsArray)
                throw new InvalidDataException("list_logs did not return a log array.");
            latestLogSequence = Math.Max(latestLogSequence, SemanticJson.GetLong(result, "latestSequence") ?? 0);
            JsonArray entries = v.AsArray();
            for (int i = 0; i < entries.Count; i++)
            {
                if (!entries[i].IsObject) continue;
                EvidenceLogEntry e = EvidenceLogEntry.Parse(entries[i].AsObject());
                if (e == null || e.Sequence <= lastLogSequence) continue;
                bool gap = e.Sequence - lastLogSequence > 1;
                lastLogSequence = e.Sequence;
                lock (sync)
                {
                    Result.LogSummaryTruncated |= gap;
                    Result.LastLogSequence = e.Sequence;
                    Result.NewLogCount++;
                }
                string fp = Fingerprint(e.Message);
                bool isException = !string.IsNullOrWhiteSpace(e.Message) && Exceptions.IsMatch(e.Message);
                if (isException || string.Equals(e.Level, "Error", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(e.Level, "Fatal", StringComparison.OrdinalIgnoreCase))
                {
                    lock (sync)
                    {
                        Result.NewErrorLogCount++;
                        if (isException) Result.NewExceptionLogCount++;
                        if (Result.LogErrorSamples.Count < 8 && !string.IsNullOrWhiteSpace(e.Message))
                            Result.LogErrorSamples.Add(Short(e.Message, 240));
                    }
                    JsonObject d = new JsonObject(); d.Add("level", e.Level); d.Add("sequence", e.Sequence); d.Add("operationId", e.OperationId); d.Add("source", e.Source);
                    AddFinding("RuntimeErrorLog", RuntimeMonitorSeverity.Error, fp, Short(e.Message, 800), d);
                }
                else if (string.Equals(e.Level, "Warning", StringComparison.OrdinalIgnoreCase))
                {
                    int count;
                    lock (sync)
                    {
                        Result.NewWarningLogCount++;
                        warnings.TryGetValue(fp, out count);
                        count++;
                        warnings[fp] = count;
                    }
                    if (count >= options.WarningBurstThreshold)
                    {
                        JsonObject d = new JsonObject(); d.Add("warningCount", count); d.Add("threshold", options.WarningBurstThreshold);
                        AddFinding("WarningBurst", RuntimeMonitorSeverity.Anomaly, fp,
                            "Repeated warning observed " + count + " times: " + Short(e.Message, 500), d,
                            count == options.WarningBurstThreshold ? options.WarningBurstThreshold : 1);
                    }
                }
            }
        }

        private async Task InitializeOperationsAsync(CancellationToken ct)
        {
            try { AddOperations(await TimedObjectAsync(x => runtime.ListOperationsAsync(options.OperationLimit, false, x), "list_operations", ct), false); }
            catch (CapabilityMissingException ex) { operationsAvailable = false; CapabilityMissing("harness/list_operations", ex.Message); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                operationsAvailable = false;
                AddFinding("MonitoringReadUnavailable", RuntimeMonitorSeverity.Anomaly, "operations-baseline",
                    "Could not establish an operation baseline; operation monitoring was disabled: " + ex.Message, null);
            }
        }

        private async Task PollOperationsAsync(CancellationToken ct)
        {
            if (!operationsAvailable) return;
            try { AddOperations(await TimedObjectAsync(x => runtime.ListOperationsAsync(options.OperationLimit, false, x), "list_operations", ct), true); }
            catch (CapabilityMissingException ex) { operationsAvailable = false; CapabilityMissing("harness/list_operations", ex.Message); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { AddFinding("MonitoringReadFailure", RuntimeMonitorSeverity.Anomaly, "operations-read", "Operation monitoring failed: " + ex.Message, null); }
        }

        private void AddOperations(JsonObject result, bool evaluate)
        {
            JsonValue v;
            if (result == null || !result.TryGet("operations", out v) || !v.IsArray) return;
            JsonArray entries = v.AsArray();
            for (int i = 0; i < entries.Count; i++)
            {
                if (!entries[i].IsObject) continue;
                EvidenceOperation op = EvidenceOperation.Parse(entries[i].AsObject());
                if (op == null || string.IsNullOrEmpty(op.OperationId)) continue;
                bool isNew; lock (sync) isNew = operations.Add(op.OperationId);
                if (!isNew || !evaluate || IsMonitorOperation(op.CapabilityId)) continue;
                lock (sync) Result.ObservedOperationCount++;
                if (op.DurationMs.HasValue && op.DurationMs.Value >= options.SlowOperationMilliseconds)
                {
                    lock (sync) Result.SlowOperationCount++;
                    JsonObject d = new JsonObject(); d.Add("operationId", op.OperationId); d.Add("capabilityId", op.CapabilityId); d.Add("durationMs", op.DurationMs.Value); d.Add("thresholdMs", options.SlowOperationMilliseconds);
                    AddFinding("SlowOperation", RuntimeMonitorSeverity.Anomaly, op.CapabilityId ?? "unknown-operation",
                        "Operation '" + (op.CapabilityId ?? "unknown") + "' took " + op.DurationMs.Value + " ms.", d);
                }
            }
        }

        private void InitializeProcess()
        {
            processEndpoint = (runtime as AgentClient)?.Endpoint;
            if (processEndpoint == null) return;
            try
            {
                using (Process p = processEndpoint.OpenOwnedProcess())
                {
                    processId = p.Id;
                    lock (sync) Result.RimWorldProcessId = p.Id;
                    SampleProcessMetrics(p);
                }
            }
            catch (Exception ex)
            {
                AddFinding("ProcessIdentityUnavailable", RuntimeMonitorSeverity.Anomaly, "rimworld-process-query",
                    "Could not initialize RimWorld process telemetry: " + ex.Message, null);
            }
        }

        private void SampleProcess()
        {
            if (processEndpoint == null || !processId.HasValue) return;
            try
            {
                using (Process p = processEndpoint.OpenOwnedProcess())
                {
                    if (p.HasExited) { ProcessExited(); return; }
                    SampleProcessMetrics(p);
                }
            }
            catch (BridgeConnectionFailedException) { ProcessExited(); }
            catch (Exception ex) { AddFinding("ProcessTelemetryFailure", RuntimeMonitorSeverity.Anomaly, "rimworld-process-sample", ex.Message, null); }
        }

        private void ProcessExited()
        {
            AddFinding("RimWorldProcessExited", RuntimeMonitorSeverity.Fatal, "rimworld-process-exited",
                "The launcher-owned RimWorld process exited while the TestPlan was still running.", null);
        }

        private void SampleProcessMetrics(Process process)
        {
            workingSet = ReadOptionalMetric(() => process.WorkingSet64);
            privateMemory = ReadOptionalMetric(() => process.PrivateMemorySize64);
            double? cpu = ReadOptionalMetric(() => process.TotalProcessorTime.TotalSeconds);
            lock (sync)
            {
                Result.BaselineWorkingSetBytes ??= workingSet;
                Result.BaselinePrivateMemoryBytes ??= privateMemory;
                if (workingSet > (Result.MaxWorkingSetBytes ?? -1)) Result.MaxWorkingSetBytes = workingSet;
                if (privateMemory > (Result.MaxPrivateMemoryBytes ?? -1)) Result.MaxPrivateMemoryBytes = privateMemory;
                if (cpu > (Result.MaxTotalProcessorTimeSeconds ?? -1)) Result.MaxTotalProcessorTimeSeconds = cpu;
            }
        }

        // 每项计数器都可单独缺失；取值失败不参与进程存活与用例健康判定。
        private static T? ReadOptionalMetric<T>(Func<T> read) where T : struct
        {
            try { return read(); }
            catch (Exception) { return null; }
        }

        private async Task FinalPollAsync()
        {
            const int maxFinalPages = 16;
            bool completeLogPoll = false;
            long targetSequence = 0;
            using (CancellationTokenSource c = new CancellationTokenSource(options.RequestTimeoutMilliseconds))
            {
                try
                {
                    // 在有界页数和超时预算内追平首次收尾读取时的日志上界，避免剩余超过一页的错误日志被漏读。
                    for (int page = 0; page < maxFinalPages; page++)
                    {
                        long before = Volatile.Read(ref lastLogSequence);
                        completeLogPoll = await PollLogsAsync(c.Token);
                        if (!completeLogPoll) break;
                        if (page == 0) targetSequence = Volatile.Read(ref latestLogSequence);
                        long after = Volatile.Read(ref lastLogSequence);
                        if (after >= targetSequence || after <= before) break;
                    }
                }
                catch (OperationCanceledException)
                {
                    AddFinding("MonitoringTailPollTimeout", RuntimeMonitorSeverity.Anomaly, "logs-tail-timeout", "Final log monitor poll timed out.", null);
                }
            }

            bool truncated = false;
            lock (sync)
            {
                if (Result.LogSummaryAvailable && (!completeLogPoll || Volatile.Read(ref lastLogSequence) < targetSequence))
                    Result.LogSummaryTruncated = true;
                truncated = Result.LogSummaryAvailable && Result.LogSummaryTruncated;
            }
            if (truncated)
            {
                JsonObject d = new JsonObject();
                d.Add("lastReadSequence", Volatile.Read(ref lastLogSequence));
                d.Add("targetSequence", targetSequence);
                AddFinding("MonitoringLogTruncated", RuntimeMonitorSeverity.Error, "logs-truncated",
                    "Runtime log monitoring did not observe the complete log range before shutdown.", d);
            }

            using (CancellationTokenSource c = new CancellationTokenSource(options.RequestTimeoutMilliseconds))
                try { await PollOperationsAsync(c.Token); } catch (OperationCanceledException) { AddFinding("MonitoringTailPollTimeout", RuntimeMonitorSeverity.Anomaly, "operations-tail-timeout", "Final operation monitor poll timed out.", null); }
        }

        private async Task<JsonObject> TimedObjectAsync(Func<CancellationToken, Task<JsonValue>> call, string name, CancellationToken outer)
        {
            using (CancellationTokenSource c = CancellationTokenSource.CreateLinkedTokenSource(outer))
            {
                c.CancelAfter(options.RequestTimeoutMilliseconds);
                try { return SemanticJson.ResultObject(await call(c.Token), name + " returned a non-object result."); }
                catch (OperationCanceledException) when (!outer.IsCancellationRequested)
                { throw new TimeoutException(name + " exceeded the runtime-monitor request budget of " + options.RequestTimeoutMilliseconds + " ms."); }
            }
        }

        private void HeartbeatFailure(string source, Exception ex)
        {
            JsonObject d = new JsonObject(); d.Add("source", source); d.Add("exceptionType", ex.GetType().Name);
            AddFinding("HeartbeatFailure", IsExpectedBlockingContext() ? RuntimeMonitorSeverity.Evidence : RuntimeMonitorSeverity.Anomaly,
                source + ":" + ex.GetType().Name, source + " heartbeat failed: " + ex.Message, d);
        }

        private void CapabilityMissing(string capability, string message)
        {
            JsonObject d = new JsonObject(); d.Add("capability", capability);
            AddFinding("MonitoringCapabilityMissing", RuntimeMonitorSeverity.Anomaly, capability,
                "Optional runtime-monitor capability is unavailable: " + capability + ". " + message, d);
        }

        private void AddFinding(string code, RuntimeMonitorSeverity severity, string fingerprint, string message, JsonObject details, int increment = 1)
        {
            string key = code + "|" + (fingerprint ?? ""); string now = DateTime.UtcNow.ToString("o"); bool fatal;
            lock (sync)
            {
                RuntimeMonitorFinding f;
                if (findings.TryGetValue(key, out f))
                {
                    f.Count += Math.Max(1, increment); f.LastSeenAtUtc = now; f.LastCaseId = caseId; f.LastPhase = phase; f.LastElement = element;
                    if (details != null) f.Details = details; if (!string.IsNullOrWhiteSpace(message)) f.Message = message;
                    if ((int)severity > (int)f.Severity) f.Severity = severity;
                }
                else
                {
                    f = new RuntimeMonitorFinding
                    {
                        Code = code, Severity = severity, Fingerprint = fingerprint, Message = message, Count = Math.Max(1, increment),
                        FirstSeenAtUtc = now, LastSeenAtUtc = now, FirstCaseId = caseId, FirstPhase = phase, FirstElement = element,
                        LastCaseId = caseId, LastPhase = phase, LastElement = element, Details = details
                    };
                    findings.Add(key, f); Result.Findings.Add(f);
                }
                RuntimeHealthStatus h = HealthFor(severity); if ((int)h > (int)Result.Status) Result.Status = h;
                fatal = Result.Status == RuntimeHealthStatus.Fatal;
            }
            if (fatal)
            {
                try { if (!fatalCts.IsCancellationRequested) fatalCts.Cancel(); }
                catch (ObjectDisposedException) { }
            }
        }

        private void WriteTelemetry(string kind)
        {
            try
            {
                JsonObject o = new JsonObject(); string c; string p; string e; RuntimeHealthStatus health; int sample; long? ticks;
                lock (sync) { c = caseId; p = phase; e = element; health = Result.Status; sample = Result.SampleCount; ticks = Result.LastTicksGame; }
                o.Add("timestampUtc", DateTime.UtcNow.ToString("o")); o.Add("kind", kind); o.Add("sample", sample);
                o.Add("runtimeHealth", health.ToString().ToUpperInvariant()); o.Add("caseId", c); o.Add("phase", p); o.Add("element", e);
                o.Add("heartbeatMs", heartbeatMs); if (ticks.HasValue) o.Add("ticksGame", ticks.Value); else o.Add("ticksGame", JsonValue.Null);
                if (paused.HasValue) o.Add("paused", paused.Value); else o.Add("paused", JsonValue.Null); o.Add("programState", programState);
                if (playable.HasValue) o.Add("playable", playable.Value); else o.Add("playable", JsonValue.Null);
                if (processId.HasValue) o.Add("rimWorldProcessId", processId.Value); else o.Add("rimWorldProcessId", JsonValue.Null);
                if (workingSet.HasValue) o.Add("workingSetBytes", workingSet.Value); else o.Add("workingSetBytes", JsonValue.Null);
                if (privateMemory.HasValue) o.Add("privateMemoryBytes", privateMemory.Value); else o.Add("privateMemoryBytes", JsonValue.Null);
                o.Add("lastLogSequence", Volatile.Read(ref lastLogSequence));
                lock (sync)
                {
                    if (disposed) return;
                    try
                    {
                        if (telemetryWriter == null)
                        {
                            telemetryWriter = new StreamWriter(new FileStream(Path.Combine(runDirectory, "RuntimeTelemetry.jsonl"),
                                FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false));
                            telemetryWriter.AutoFlush = true;
                        }
                        telemetryWriter.WriteLine(o.ToJsonString());
                    }
                    catch (IOException)
                    {
                        CloseTelemetryWriter();
                        throw;
                    }
                }
            }
            catch (Exception ex) { ReportTelemetryWriteFailure(ex); }
        }

        private void CloseTelemetryWriter()
        {
            lock (sync)
            {
                StreamWriter writer = telemetryWriter;
                telemetryWriter = null;
                try { writer?.Dispose(); }
                catch (IOException ex) { ReportTelemetryWriteFailure(ex); }
            }
        }

        private void ReportTelemetryWriteFailure(Exception ex)
        {
            string fp = ex.GetType().Name; lock (sync) if (findings.ContainsKey("TelemetryWriteFailure|" + fp)) return;
            AddFinding("TelemetryWriteFailure", RuntimeMonitorSeverity.Anomaly, fp, "Could not append RuntimeTelemetry.jsonl: " + ex.Message, null);
        }

        private bool IsExpectedBlockingContext()
        {
            string e; lock (sync) e = element;
            return string.Equals(e, "LoadScenario", StringComparison.Ordinal) ||
                string.Equals(e, "SaveScenario", StringComparison.Ordinal) ||
                string.Equals(e, "EnsureGameReady", StringComparison.Ordinal);
        }

        private static RuntimeHealthStatus HealthFor(RuntimeMonitorSeverity s)
        {
            if (s == RuntimeMonitorSeverity.Fatal) return RuntimeHealthStatus.Fatal;
            if (s == RuntimeMonitorSeverity.Error) return RuntimeHealthStatus.Error;
            if (s == RuntimeMonitorSeverity.Anomaly) return RuntimeHealthStatus.Degraded;
            return RuntimeHealthStatus.Healthy;
        }

        private static long MaxLogSequence(JsonObject o)
        {
            long max = 0; JsonValue v; if (o == null || !o.TryGet("logs", out v) || !v.IsArray) return max;
            JsonArray a = v.AsArray(); for (int i = 0; i < a.Count; i++) if (a[i].IsObject)
            { EvidenceLogEntry e = EvidenceLogEntry.Parse(a[i].AsObject()); if (e != null && e.Sequence > max) max = e.Sequence; }
            return max;
        }

        private static bool IsMonitorOperation(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            return string.Equals(id, "rimworld/frame_profiler", StringComparison.Ordinal) ||
                id.IndexOf("list_logs", StringComparison.OrdinalIgnoreCase) >= 0 || id.IndexOf("list_operations", StringComparison.OrdinalIgnoreCase) >= 0 ||
                id.IndexOf("get_status", StringComparison.OrdinalIgnoreCase) >= 0 || id.IndexOf("get_game_info", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string Fingerprint(string message)
        {
            string s = string.IsNullOrWhiteSpace(message) ? "<empty>" : message; if (s.Length > 600) s = s.Substring(0, 600);
            return Spaces.Replace(Numbers.Replace(s, "#"), " ").Trim().ToLowerInvariant();
        }

        private static string Short(string s, int max)
        { return string.IsNullOrEmpty(s) || s.Length <= max ? s : s.Substring(0, max) + "..."; }
    }
}
