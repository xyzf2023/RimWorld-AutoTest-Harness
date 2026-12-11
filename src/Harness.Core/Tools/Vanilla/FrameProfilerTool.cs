using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Runtime.Environment;
using Waylith.Profiling;

namespace RimWorldAutoTestHarness.Tools;

internal static partial class FrameProfilerTool
{
    internal const string Name = "rimworld/frame_profiler";
    private const int MaxWindows = 2048;
    private const int MaxSamples = 65536;
    private static readonly TimeSpan OwnerCheckInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PublicationTimeout = TimeSpan.FromSeconds(2);
    private static readonly object SpikeCriterion = new
    {
        source = "Waylith.FrameSnapshot.isSpike",
        warmupFrames = 8,
        absoluteMs = 25,
        relativeToSmoothedMs = 1.75,
        aboveSmoothedMs = 8,
        smoothingAlpha = 0.04
    };

    private static Capture active;
    private static (string Id, object Report) completed;

    internal static object Describe() => new
    {
        name = Name,
        requestStepWindows = true,
        inputSchema = new
        {
            type = "object",
            properties = new
            {
                action = new { type = "string", @enum = new[] { "begin", "mark", "inspect_save", "sample_save", "end" } },
                captureId = new { type = "string", maxLength = 128 },
                controllerPid = new { type = "integer", minimum = 1 },
                saveProfile = new { type = "boolean" },
                methodProfile = new { type = "boolean" },
                speed = new { type = "string", @enum = new[] { "Paused", "Normal", "Superfast" } },
                edge = new { type = "string", @enum = new[] { "start", "stop" } },
                caseId = new { type = "string", maxLength = 128 },
                phase = new { type = "string", maxLength = 128 },
                stepIndex = new { type = "integer", minimum = 1 },
                stepType = new { type = "string", maxLength = 128 }
            },
            required = new[] { "action", "captureId" },
            additionalProperties = false
        }
    };

    internal static Task<object> InvokeAsync(JsonElement args, CancellationToken cancellation)
    {
        var action = ReadText(args, "action");
        var captureId = ReadText(args, "captureId");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var arg in args.EnumerateObject())
        {
            bool allowed = arg.Name is "action" or "captureId" ||
                (action == "begin" && arg.Name is "controllerPid" or "saveProfile" or "methodProfile") ||
                (action == "sample_save" && arg.Name == "speed") ||
                (action == "mark" && arg.Name is ("edge" or "caseId" or "phase" or "stepIndex" or "stepType"));
            if (!allowed || !seen.Add(arg.Name))
                throw new ArgumentException("Unexpected or duplicate frame profiler argument '" + arg.Name + "'.");
        }

        if (action == "inspect_save")
        {
            if (active != null) throw new InvalidOperationException("Inspect the save before starting the frame capture.");
            return Task.FromResult(SavePerformanceInventory.Inspect());
        }

        if (action == "sample_save")
        {
            RequireOwner(captureId);
            return active.StartSaveStage(ReadText(args, "speed"), cancellation);
        }

        if (action == "end")
        {
            if (active == null)
                return Task.FromResult(completed.Id == captureId ? completed.Report : Unavailable(captureId, "capture_not_found"));
            RequireOwner(captureId);
            active.StopSaveStage("capture_ended");
            active.EndCancellation = cancellation;
            active.Seal();
            return active.Reply.Task;
        }

        if (action == "begin")
        {
            if (active != null || FrameProfiler.Enabled || FrameProfiler.Paused)
                throw new InvalidOperationException("The game frame profiler is already in use.");
            if (!args.TryGetProperty("controllerPid", out var pid) ||
                pid.ValueKind != JsonValueKind.Number || !pid.TryGetInt32(out int controllerPid) || controllerPid < 1)
                throw new ArgumentException("controllerPid must be a positive integer.");
            var engine = typeof(FrameProfiler).Assembly;
            var capture = new Capture(captureId,
                engine.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? engine.ManifestModule.ModuleVersionId.ToString("D"),
                Verse.LoadedModManager.RunningModsListForReading.Select(mod => mod.PackageId).ToArray());
            var controller = Process.GetProcessById(controllerPid);
            try
            {
                // 固定进程句柄，避免结束后同一个 PID 被复用时误认新进程。
                _ = controller.SafeHandle;
                if (controller.HasExited)
                    throw new InvalidOperationException("The frame profiler controller has already exited.");
                bool methodProfile = args.TryGetProperty("methodProfile", out var method) && method.GetBoolean();
                if (args.TryGetProperty("saveProfile", out var saveProfile) && saveProfile.GetBoolean())
                    capture.ConfigureSaveProfile(methodProfile);
                else if (methodProfile) throw new ArgumentException("Method profiling requires a save capture.");
                FrameProfiler.SetEnabled(true);
                if (!FrameProfiler.IsCapturing)
                    throw new InvalidOperationException("The game frame profiler did not start capturing.");
                capture.MainThreadOnly = FrameProfiler.MainThreadOnly;
                capture.IgnoreThrottle = FrameProfiler.IgnoreThrottle;
                capture.AllocationTracking = FrameProfiler.AllocationTracking;
                FrameProfiler.EnabledChanged += capture.OnProfilerEnabledChanged;
                capture.Reader = Task.Run(() => capture.ReadAsync(controller));
                completed = default;
                active = capture;
            }
            catch
            {
                controller.Dispose();
                Release(capture);
                throw;
            }
        }
        else if (action == "mark")
        {
            RequireOwner(captureId);
            if (active.IsSaveProfile) throw new InvalidOperationException("Save profiling uses sample_save windows.");
            active.Mark(ReadText(args, "edge"), ReadStep(args));
        }
        else
        {
            throw new ArgumentException("Unknown frame profiler action '" + action + "'.");
        }

        return Task.FromResult<object>(new { success = true, captureId });
    }

    internal static Action<bool> TryStartRequestStep(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            var args = document.RootElement;
            if (args.ValueKind != JsonValueKind.Object) return null;
            RequireOwner(ReadText(args, "captureId"));
            var capture = active;
            if (capture.IsSaveProfile) return null;
            var window = capture.OpenWindow(ReadStep(args), requestStep: true);
            return interrupted => capture.ScheduleRequestStop(window, interrupted);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            // 观测参数或采集状态异常时照常执行业务。控制器在采集报告中核对缺失的窗口。
            return null;
        }
    }

    internal static void Update()
    {
        var capture = active;
        if (capture == null) return;

        if (capture.OwnershipLost || !FrameProfiler.Enabled || FrameProfiler.Paused ||
            FrameProfiler.MainThreadOnly != capture.MainThreadOnly || FrameProfiler.IgnoreThrottle != capture.IgnoreThrottle ||
            FrameProfiler.AllocationTracking != capture.AllocationTracking || capture.SaveInstrumentationChanged)
        {
            capture.OwnershipLost = true;
            capture.Seal("profiler_changed_externally");
        }
        else if (HarnessGameEpochService.IsTainted)
            capture.Seal("runtime_tainted");
        else if (capture.EndCancellation.IsCancellationRequested)
            capture.Seal("end_cancelled");
        else if (capture.ControllerExited)
            capture.Seal("controller_exited");
        else
        {
            capture.FinishRequestStep();
            capture.UpdateSaveStage();
        }

        if (!capture.Reader.IsCompleted) return;
        active = null;
        try
        {
            capture.StopSaveStage("capture_closed");
            Release(capture);
            var report = capture.Reader.IsCompletedSuccessfully
                ? capture.Reader.Result
                : Unavailable(capture.Id, "capture_reader_failed", capture.Reader.Exception?.GetBaseException().Message);
            completed = (capture.Id, report);
            capture.Reply.TrySetResult(report);
        }
        catch (Exception error)
        {
            completed = (capture.Id, Unavailable(capture.Id, "profiler_restore_failed", error.Message));
            capture.Reply.TrySetResult(completed.Report);
        }
    }

    internal static void StopForShutdown()
    {
        var capture = active;
        if (capture == null) return;
        active = null;
        capture.StopSaveStage("game_shutdown");
        capture.Seal("game_shutdown");
        // 等待后台采样读取任务在有限时间内退出，避免与卸载方法插桩及关闭 Profiler 并发竞争。
        try
        {
            capture.Reader?.Wait(TimeSpan.FromMilliseconds(500));
        }
        catch (Exception error)
        {
            Verse.Log.Warning("[RimWorldAutoTestHarness] Frame profiler reader wait on shutdown: " + error.Message);
        }
        try
        {
            Release(capture);
        }
        catch (Exception error)
        {
            Verse.Log.Warning("[RimWorldAutoTestHarness] Frame profiler shutdown: " + error.Message);
        }
    }

    private static void Release(Capture capture)
    {
        FrameProfiler.EnabledChanged -= capture.OnProfilerEnabledChanged;
        if (!capture.OwnershipLost && FrameProfiler.Enabled)
            FrameProfiler.SetEnabled(false);
        capture.RestoreSaveProfile();
    }

    private static void RequireOwner(string captureId)
    {
        if (active == null || !string.Equals(active.Id, captureId, StringComparison.Ordinal))
            throw new InvalidOperationException("No active frame profiler capture matches captureId.");
    }

    private static string ReadText(JsonElement args, string name)
    {
        string value = args.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
            throw new ArgumentException(name + " must be a non-blank string of at most 128 characters.");
        return value;
    }

    private static Step ReadStep(JsonElement args)
    {
        if (!args.TryGetProperty("stepIndex", out var index) ||
            index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out int stepIndex) || stepIndex < 1)
            throw new ArgumentException("stepIndex must be a positive integer.");
        return new Step(ReadText(args, "caseId"), ReadText(args, "phase"), stepIndex, ReadText(args, "stepType"));
    }

    private static object Unavailable(string captureId, string reason, string detail = null) => new
    {
        success = true, captureId, status = "unavailable", reason, detail,
        steps = Array.Empty<object>(), summary = Summarize(Array.Empty<Frame>()),
        slowestFrames = Array.Empty<object>(), spikeCriterion = SpikeCriterion
    };

    private sealed record Step(string CaseId, string Phase, int Index, string Type);

    private readonly record struct Frame(int Index, int Ordinal, float Ms, bool IsSpike, int TickStart, int TickEnd,
        float PauseMs, long AllocatedBytes, long DroppedEvents, int OverflowedScopes, int UnbalancedEnds,
        long BeginNs, long EndNs);

    private sealed class Window(Step step, bool requestStep)
    {
        internal readonly Step Step = step;
        internal readonly bool RequestStep = requestStep;
        internal readonly long StartNs = ClockNanoseconds();
        internal readonly int StartFrame = Waylith.Time.FrameCount;
        internal long EndNs = long.MaxValue;
        internal int EndFrame;
        internal bool Interrupted;
        internal readonly List<Frame> Samples = new();
        internal SaveSnapshotTotals SaveTotals;
    }

    private sealed record SealRequest(long ThroughNs, long Requested, string Reason);

    private sealed partial class Capture(string id, string waylithVersion, string[] activeModPackageIds)
    {
        internal readonly string Id = id;
        internal readonly TaskCompletionSource<object> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<object> Reader;
        internal CancellationToken EndCancellation;
        internal volatile bool OwnershipLost;
        internal volatile bool ControllerExited;
        internal bool MainThreadOnly;
        internal bool IgnoreThrottle;
        internal bool AllocationTracking;
        private readonly List<Window> windows = new();
        private readonly ConcurrentQueue<Window> pending = new();
        private Window open;
        private int? requestCompletedFrame;
        private bool requestInterrupted;
        private long lastTrustedEndNs;
        private volatile SealRequest seal;

        internal void OnProfilerEnabledChanged(bool enabled)
        {
            if (!enabled) OwnershipLost = true;
        }

        internal void Mark(string edge, Step step)
        {
            if (seal != null) throw new InvalidOperationException("The frame profiler capture is closing.");
            if (edge == "start")
            {
                OpenWindow(step, requestStep: false);
            }
            else if (edge == "stop" && open?.Step == step && !open.RequestStep)
            {
                CloseWindow(interrupted: false);
            }
            else
            {
                throw new ArgumentException("The frame profiler edge must start a window or stop the matching open window.");
            }
        }

        internal Window OpenWindow(Step step, bool requestStep)
        {
            if (seal != null) throw new InvalidOperationException("The frame profiler capture is closing.");
            if (open != null) throw new InvalidOperationException("A frame profiler step window is already open.");
            if (windows.Count >= MaxWindows) throw new InvalidOperationException("The frame profiler step window limit was reached.");
            open = new Window(step, requestStep);
            windows.Add(open);
            pending.Enqueue(open);
            return open;
        }

        internal void ScheduleRequestStop(Window window, bool interrupted)
        {
            if (open != window) return;
            requestInterrupted = interrupted;
            requestCompletedFrame = Waylith.Time.FrameCount;
        }

        internal void FinishRequestStep()
        {
            // 业务完成所在帧全部计入。下一帧先关窗，再处理新请求。
            if (requestCompletedFrame.HasValue && requestCompletedFrame != Waylith.Time.FrameCount)
                CloseWindow(requestInterrupted);
        }

        internal void Seal(string reason = null)
        {
            if (seal != null && (reason == null || seal.Reason != null)) return;
            StopSaveStage(reason ?? "capture_ended");
            if (open != null) CloseWindow(interrupted: true);
            seal = new SealRequest(lastTrustedEndNs, Stopwatch.GetTimestamp(), reason);
        }

        private void CloseWindow(bool interrupted)
        {
            long now = ClockNanoseconds();
            open.Interrupted = interrupted;
            open.EndFrame = Waylith.Time.FrameCount;
            if (!interrupted) lastTrustedEndNs = now;
            Volatile.Write(ref open.EndNs, now);
            open = null;
            requestCompletedFrame = null;
        }

        internal async Task<object> ReadAsync(Process controller)
        {
            using var owner = controller;
            int nextOrdinal = 1;
            int skippedFrames = 0;
            int invalidFrames = 0;
            int sampleCount = 0;
            long latestEndNs = 0;
            long lastOwnerCheck = Stopwatch.GetTimestamp();
            Window current = null;
            bool atLimit = false;
            while (true)
            {
                if (!ControllerExited && Stopwatch.GetElapsedTime(lastOwnerCheck) >= OwnerCheckInterval)
                {
                    ControllerExited = owner.HasExited;
                    lastOwnerCheck = Stopwatch.GetTimestamp();
                }
                // 按发布序号读取，防止读取期间环形历史前移造成重复或错位。
                var ending = seal;
                using (FrameProfiler.BeginRead())
                {
                    for (int i = 0; i < 256; i++)
                    {
                        int completedCount = FrameProfiler.CompletedFrameCount;
                        if (completedCount < nextOrdinal) break;
                        int oldest = completedCount - FrameProfiler.HistoryCount + 1;
                        if (oldest > nextOrdinal)
                        {
                            skippedFrames += oldest - nextOrdinal;
                            nextOrdinal = oldest;
                        }
                        if (!FrameProfiler.TryGetHistorySnapshot(completedCount - nextOrdinal, out var snapshot)
                            || snapshot.captureOrdinal != nextOrdinal)
                            break;
                        nextOrdinal++;
                        latestEndNs = snapshot.endTimeNanoseconds;
                        while ((current == null || snapshot.beginTimeNanoseconds >= Volatile.Read(ref current.EndNs))
                            && pending.TryPeek(out var next) && next.StartNs < latestEndNs)
                            pending.TryDequeue(out current);

                        // 两端指令所在帧都按完整落窗条件排除。
                        if (current == null || snapshot.beginTimeNanoseconds < current.StartNs ||
                            latestEndNs > Volatile.Read(ref current.EndNs)) continue;
                        if ((IsSaveProfile && !snapshot.valid) || !float.IsFinite(snapshot.totalMs) || snapshot.totalMs <= 0)
                        {
                            invalidFrames++;
                            continue;
                        }
                        if (sampleCount >= MaxSamples)
                        {
                            atLimit = true;
                            continue;
                        }
                        if (IsSaveProfile)
                            (current.SaveTotals ??= new SaveSnapshotTotals()).Add(snapshot, MethodProfile != null);
                        current.Samples.Add(new Frame(snapshot.frameIndex, snapshot.captureOrdinal, snapshot.totalMs,
                            snapshot.isSpike, snapshot.tickStart, snapshot.tickEnd, snapshot.pauseMs,
                            snapshot.allocatedBytes, snapshot.droppedEvents, snapshot.overflowedScopes, snapshot.unbalancedEnds,
                            snapshot.beginTimeNanoseconds, snapshot.endTimeNanoseconds));
                        sampleCount++;
                    }
                }

                if (ending != null)
                {
                    string reason = ending.Reason;
                    if (reason == null && latestEndNs < ending.ThroughNs &&
                        Stopwatch.GetElapsedTime(ending.Requested) >= PublicationTimeout)
                        reason = "frame_publication_timeout";
                    if (reason != null || latestEndNs >= ending.ThroughNs)
                    {
                        reason ??= atLimit ? "sample_limit" : skippedFrames != 0 ? "history_overrun" :
                            invalidFrames != 0 ? "invalid_frame_samples" : null;
                        return BuildReport(reason, skippedFrames, invalidFrames);
                    }
                }
                await Task.Delay(20).ConfigureAwait(false);
            }
        }

        private object BuildReport(string reason, int skippedFrames, int invalidFrames)
        {
            var steps = new List<object>(windows.Count);
            var allFrames = new List<Frame>();
            var candidates = new List<(Step Step, Frame Frame)>();
            foreach (var window in windows)
            {
                var step = window.Step;
                // 缺少结束标记时无法区分步骤帧和随后执行的其他操作。
                IReadOnlyList<Frame> samples = window.Interrupted ? Array.Empty<Frame>() : window.Samples;
                var slowest = Slowest(samples).Take(3).ToArray();
                string stepReason = window.Interrupted ? "unclosed_step_window" : reason;
                steps.Add(new
                {
                    caseId = step.CaseId, phase = step.Phase, stepIndex = step.Index, stepType = step.Type,
                    boundaryMode = window.RequestStep ? "tool_request" : "separate_marks",
                    status = Status(samples.Count, stepReason), reason = stepReason,
                    windowStartFrame = window.StartFrame, windowEndFrame = window.Interrupted ? (int?)null : window.EndFrame,
                    windowStartNs = window.StartNs, windowEndNs = window.Interrupted ? (long?)null : window.EndNs,
                    summary = Summarize(samples), slowestFrames = slowest.Select(frame => DescribeFrame(frame)).ToArray(),
                    saveMetrics = IsSaveProfile && samples.Count > 0 ? window.SaveTotals.Describe(samples, MethodProfile) : null
                });
                allFrames.AddRange(samples);
                candidates.AddRange(slowest.Select(frame => (step, frame)));
            }
            reason ??= windows.Exists(window => window.Interrupted) ? "unclosed_step_window" : null;
            var slowestFrames = candidates.OrderByDescending(entry => entry.Frame.Ms).ThenBy(entry => entry.Frame.Ordinal)
                .Take(3).Select(entry => DescribeFrame(entry.Frame, entry.Step)).ToArray();
            return new
            {
                success = true, captureId = Id, status = Status(allFrames.Count, reason), reason, steps,
                summary = Summarize(allFrames), slowestFrames, spikeCriterion = SpikeCriterion,
                windowFrameSource = "Waylith.Time.FrameCount at the step marks",
                waylithVersion, activeModPackageIds, mainThreadOnly = MainThreadOnly, ignoreThrottle = IgnoreThrottle,
                allocationTracking = AllocationTracking, skippedFrames, invalidFrames,
                methodProfiling = MethodProfile?.Describe()
            };
        }
    }

    private static long ClockNanoseconds() => (long)(ProfilerClock.GetTimestamp() * (1_000_000_000.0 / ProfilerClock.Frequency));

    private static string Status(int count, string reason) => reason != null ? "partial" : count > 0 ? "complete" : "no_samples";

    private static IOrderedEnumerable<Frame> Slowest(IEnumerable<Frame> frames) =>
        frames.OrderByDescending(frame => frame.Ms).ThenBy(frame => frame.Ordinal);

    private static object Summarize(IReadOnlyList<Frame> frames)
    {
        var ordered = frames.Select(frame => frame.Ms).Order().ToArray();
        int count = ordered.Length;
        return new
        {
            sampleCount = count,
            minMs = count > 0 ? ordered[0] : (double?)null,
            medianMs = count > 0 ? ((double)ordered[(count - 1) / 2] + ordered[count / 2]) * 0.5 : (double?)null,
            p95Ms = count > 0 ? ordered[(int)Math.Ceiling(count * 0.95) - 1] : (double?)null,
            maxMs = count > 0 ? ordered[^1] : (double?)null,
            meanMs = count > 0 ? ordered.Average(ms => (double)ms) : (double?)null,
            firstSampleFrame = count > 0 ? frames[0].Index : (int?)null,
            lastSampleFrame = count > 0 ? frames[^1].Index : (int?)null,
            spikeCount = frames.Count(frame => frame.IsSpike),
            droppedEvents = frames.Sum(frame => frame.DroppedEvents),
            overflowedScopes = frames.Sum(frame => (long)frame.OverflowedScopes),
            unbalancedEnds = frames.Sum(frame => (long)frame.UnbalancedEnds)
        };
    }

    private static object DescribeFrame(Frame frame, Step step = null) => new
    {
        caseId = step?.CaseId, phase = step?.Phase, stepIndex = step?.Index, stepType = step?.Type,
        frameIndex = frame.Index, captureOrdinal = frame.Ordinal, totalMs = frame.Ms, isSpike = frame.IsSpike,
        tickStart = frame.TickStart, tickEnd = frame.TickEnd, pauseMs = frame.PauseMs, allocatedBytes = frame.AllocatedBytes,
        droppedEvents = frame.DroppedEvents, overflowedScopes = frame.OverflowedScopes, unbalancedEnds = frame.UnbalancedEnds
    };
}
