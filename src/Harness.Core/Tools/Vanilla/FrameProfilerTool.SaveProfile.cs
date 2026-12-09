using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Verse;
using Waylith.Profiling;
using Waylith.Profiling.Instrumentation;

namespace RimWorldAutoTestHarness.Tools;

internal static partial class FrameProfilerTool
{
    private static readonly TimeSpan SaveWarmup = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SaveSampling = TimeSpan.FromSeconds(12);

    private sealed class SaveStage(TimeSpeed speed, TickManager ticks, Map map, object view,
        string[] dismissed, CancellationToken cancellation)
    {
        internal readonly TimeSpeed Speed = speed;
        internal readonly TickManager Ticks = ticks;
        internal readonly Map Map = map;
        internal readonly CancellationToken Cancellation = cancellation;
        internal readonly long Started = Stopwatch.GetTimestamp();
        internal readonly TaskCompletionSource<object> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal long SampleStarted;

        internal object Report(string reason) => new
        {
            speed = Speed.ToString(), status = reason == null ? "sampled" : "blocked", reason,
            warmupSeconds = SaveWarmup.TotalSeconds, requestedSampleSeconds = SaveSampling.TotalSeconds,
            view, dismissedWindows = dismissed,
            blockingWindows = (Find.WindowStack?.Windows ?? []).Where(window => window.forcePause)
                .Select(window => window.GetType().FullName).ToArray()
        };
    }

    private sealed partial class Capture
    {
        private (bool Main, bool Throttle, bool Allocations, bool AutoMute)? previousSaveSettings;
        private SaveStage saveStage;
        internal SaveMethodProfiling MethodProfile { get; private set; }
        internal bool IsSaveProfile => previousSaveSettings.HasValue;
        internal bool SaveInstrumentationChanged => IsSaveProfile && (MethodProfile?.Changed ?? ProfilerInstrumentation.IsEnabled);

        internal void ConfigureSaveProfile(bool methodProfile)
        {
            if (ProfilerInstrumentation.IsEnabled || Waylith.EngineApplication.Instance.Headless)
                throw new InvalidOperationException("Save profiling requires rendering and inactive method instrumentation.");
            previousSaveSettings = (FrameProfiler.MainThreadOnly, FrameProfiler.IgnoreThrottle, FrameProfiler.AllocationTracking,
                FrameProfiler.AutoMuteTrivialLabels);
            FrameProfiler.SetMainThreadOnly(true);
            FrameProfiler.IgnoreThrottle = false;
            FrameProfiler.SetAllocationTracking(FrameProfiler.AllocationTrackingSupported);
            if (methodProfile)
            {
                FrameProfiler.AutoMuteTrivialLabels = false;
                MethodProfile = new SaveMethodProfiling();
            }
        }

        internal void RestoreSaveProfile()
        {
            try { MethodProfile?.Dispose(); }
            finally
            {
                if (!OwnershipLost && previousSaveSettings is { } previous)
                {
                    FrameProfiler.SetMainThreadOnly(previous.Main);
                    FrameProfiler.IgnoreThrottle = previous.Throttle;
                    FrameProfiler.SetAllocationTracking(previous.Allocations);
                    FrameProfiler.AutoMuteTrivialLabels = previous.AutoMute;
                }
            }
        }

        internal Task<object> StartSaveStage(string requestedSpeed, CancellationToken cancellation)
        {
            if (!IsSaveProfile || seal != null || saveStage != null || open != null)
                throw new InvalidOperationException("No idle save profiling capture is available.");
            var speed = requestedSpeed switch
            {
                "Paused" => TimeSpeed.Paused,
                "Normal" => TimeSpeed.Normal,
                "Superfast" => TimeSpeed.Superfast,
                _ => throw new ArgumentException("Unknown save profiling speed: " + requestedSpeed)
            };
            var game = Current.Game;
            var map = game?.CurrentMap;
            if (map == null || game.tickManager == null || LongEventHandler.AnyEventNowOrWaiting)
                throw new InvalidOperationException("Save profiling requires a loaded map with no pending transition.");

            var dismissed = new List<string>();
            if (Find.WindowStack is { } stack)
            {
                foreach (var window in stack.Windows.ToArray())
                {
                    // 只处理已在参考存档中核实的更新通知，并记录关闭成功的窗口。
                    var type = window.GetType();
                    var identity = (type.Assembly.GetName().Name, type.FullName);
                    if (window.forcePause && identity is (("CompNearfuelConnect", "Dialog_UpdateNotice") or
                        ("MechFusion", "MechFusion.Dialog_MechFusionUpdate")) &&
                        stack.TryRemove(window, doCloseSound: false))
                        dismissed.Add(type.FullName);
                }
            }

            var camera = Find.CameraDriver;
            var position = camera?.transform.position;
            var view = new
            {
                mapId = map.uniqueID, mapCount = game.Maps.Count, width = UI.screenWidth, height = UI.screenHeight,
                zoom = camera?.RootSize, cameraX = position?.x, cameraZ = position?.z,
                targetFrameRate = Application.targetFrameRate
            };
            var stage = new SaveStage(speed, game.tickManager, map, view, dismissed.ToArray(), cancellation);
            stage.Ticks.CurTimeSpeed = speed;
            saveStage = stage;
            UpdateSaveStage();
            return stage.Reply.Task;
        }

        internal void UpdateSaveStage()
        {
            if (saveStage is not { } stage) return;
            string reason = stage.Cancellation.IsCancellationRequested ? "sample_cancelled" :
                Current.Game?.tickManager != stage.Ticks || Current.Game.CurrentMap != stage.Map ||
                    LongEventHandler.AnyEventNowOrWaiting ? "scene_changed" :
                stage.Speed != TimeSpeed.Paused && stage.Ticks.ForcePaused ? "force_paused" :
                stage.Ticks.CurTimeSpeed != stage.Speed ? "speed_changed" : null;
            if (reason != null)
            {
                StopSaveStage(reason);
            }
            else if (stage.SampleStarted == 0 && Stopwatch.GetElapsedTime(stage.Started) >= SaveWarmup)
            {
                OpenWindow(new Step("SavePerformance", "baseline", windows.Count + 1, stage.Speed.ToString()), requestStep: false);
                stage.SampleStarted = Stopwatch.GetTimestamp();
            }
            else if (stage.SampleStarted != 0 && Stopwatch.GetElapsedTime(stage.SampleStarted) >= SaveSampling)
            {
                StopSaveStage(null);
            }
        }

        internal void StopSaveStage(string reason)
        {
            if (saveStage is not { } stage) return;
            saveStage = null;
            if (stage.SampleStarted != 0) CloseWindow(interrupted: reason != null);
            if (Current.Game?.tickManager == stage.Ticks) stage.Ticks.CurTimeSpeed = TimeSpeed.Paused;
            stage.Reply.TrySetResult(stage.Report(reason));
        }
    }

    private sealed partial class SaveSnapshotTotals
    {
        private const int MaxDistinct = 4096;
        private readonly Dictionary<string, (long Bytes, long Count)> allocationTypes = new(StringComparer.Ordinal);
        private readonly Dictionary<ProfilerLabelId, (double SelfUs, long Calls)> scopes = new();
        private double gcPauseMs;
        private long allocated, tracked, unlistedBytes, gen0, gen1, gen2;
        private bool scopeLimit;

        internal void Add(FrameProfiler.FrameSnapshot snapshot, bool detailed)
        {
            allocated += snapshot.allocatedBytes;
            tracked += snapshot.trackedAllocBytes;
            unlistedBytes += snapshot.allocOverflowBytes;
            gen0 += snapshot.gen0Collections;
            gen1 += snapshot.gen1Collections;
            gen2 += snapshot.gen2Collections;
            foreach (var pause in snapshot.pauses.AsSpan(0, snapshot.pauseCount))
                if (pause.reason is RuntimePauseReason.GC or RuntimePauseReason.GCPrep)
                    gcPauseMs += (pause.endMicroseconds - pause.startMicroseconds) / 1000.0;

            foreach (var type in snapshot.topAllocTypes.AsSpan(0, snapshot.topAllocTypeCount))
            {
                var name = type.type?.AssemblyQualifiedName ?? FrameProfiler.GetLabel(type.labelId) ?? "<unknown>";
                if (allocationTypes.TryGetValue(name, out var total) || allocationTypes.Count < MaxDistinct)
                    allocationTypes[name] = (total.Bytes + type.bytes, total.Count + type.count);
                else unlistedBytes += type.bytes;
            }

            var table = ProfilerPathTable.Entries;
            foreach (var entry in snapshot.pathEntries.AsSpan(0, snapshot.pathEntryCount))
            {
                if ((uint)entry.pathId >= (uint)table.Length || entry.pathId <= ProfilerPathTable.Overflow) continue;
                var path = table[entry.pathId];
                var label = path.labelId;
                if (scopes.TryGetValue(label, out var total) || scopes.Count < MaxDistinct)
                    scopes[label] = (total.SelfUs + entry.selfMicroseconds, total.Calls + entry.calls);
                else scopeLimit = true;
                if (detailed) AddPath(entry, path);
            }
            if (detailed) AddSlowFrame(snapshot);
        }

        internal object Describe(IReadOnlyList<Frame> frames, SaveMethodProfiling methodProfile)
        {
            double seconds = (frames[^1].EndNs - frames[0].BeginNs) / 1_000_000_000.0;
            bool continuous = seconds > 0 && frames[0].TickEnd >= frames[0].TickStart;
            for (int i = 1; continuous && i < frames.Count; i++)
            {
                var previous = frames[i - 1];
                var current = frames[i];
                continuous = current.Ordinal == previous.Ordinal + 1 && current.Index == previous.Index + 1 &&
                    current.TickStart == previous.TickEnd && current.TickEnd >= current.TickStart;
            }
            long ticks = (long)frames[^1].TickEnd - frames[0].TickStart;
            var frameMs = frames.Select(frame => frame.Ms).Order().ToArray();
            return new
            {
                continuous, seconds, startTick = frames[0].TickStart, endTick = frames[^1].TickEnd,
                p99FrameMs = frameMs[(int)Math.Ceiling(frameMs.Length * 0.99) - 1],
                ticksAdvanced = continuous ? ticks : (long?)null,
                fps = continuous ? frames.Count / seconds : (double?)null,
                tps = continuous ? ticks / seconds : (double?)null,
                runtimePauseMs = frames.Sum(frame => (double)frame.PauseMs), gcPauseMs,
                gen0Collections = gen0, gen1Collections = gen1, gen2Collections = gen2,
                allocatedBytes = allocated, trackedAllocationBytes = tracked, unlistedAllocationBytes = unlistedBytes,
                allocationTrackingSupported = FrameProfiler.AllocationTrackingSupported,
                runtimePausesSupported = FrameProfiler.RuntimePausesSupported,
                topAllocationTypes = allocationTypes.OrderByDescending(entry => entry.Value.Bytes)
                    .ThenBy(entry => entry.Key, StringComparer.Ordinal).Take(20)
                    .Select(entry => new { type = entry.Key, bytes = entry.Value.Bytes, count = entry.Value.Count }).ToArray(),
                scopeLimit,
                topNativeScopes = scopes.Where(entry => FrameProfiler.GetLabel(entry.Key)?.StartsWith("Auto:", StringComparison.Ordinal) != true).Select(entry => new
                    { label = FrameProfiler.GetLabel(entry.Key), selfMs = entry.Value.SelfUs / 1000, calls = entry.Value.Calls })
                    .OrderByDescending(entry => entry.selfMs).ThenBy(entry => entry.label, StringComparer.Ordinal).Take(20).ToArray(),
                methodMetrics = methodProfile == null ? null : DescribeMethods(methodProfile)
            };
        }
    }
}
