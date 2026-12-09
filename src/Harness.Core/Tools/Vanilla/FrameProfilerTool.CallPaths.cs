using System;
using System.Collections.Generic;
using System.Linq;
using Waylith.Profiling;

namespace RimWorldAutoTestHarness.Tools;

internal static partial class FrameProfilerTool
{
    private sealed partial class SaveSnapshotTotals
    {
        private const int MaxPaths = 2048;
        private readonly Dictionary<int, PathTotal> paths = new();
        private readonly List<SlowFrame> slowFrames = new();
        private int omittedPathSamples;

        private readonly record struct PathTotal(int Parent, ProfilerLabelId Label, double TotalUs, double SelfUs, long Calls, long AllocBytes);
        private sealed record SlowFrame(int FrameIndex, float Ms, bool Spike, FrameProfiler.PathEntry[] Top);

        private void AddPath(FrameProfiler.PathEntry entry, ProfilerPathTable.Entry path)
        {
            if (paths.TryGetValue(entry.pathId, out var total) || paths.Count < MaxPaths)
                paths[entry.pathId] = new(path.parentPathId, path.labelId, total.TotalUs + entry.totalMicroseconds,
                    total.SelfUs + entry.selfMicroseconds, total.Calls + entry.calls, total.AllocBytes + entry.selfAllocBytes);
            else omittedPathSamples++;
        }

        private void AddSlowFrame(FrameProfiler.FrameSnapshot frame)
        {
            if (slowFrames.Count == 3 && slowFrames[^1].Ms >= frame.totalMs) return;
            var top = frame.pathEntries.AsSpan(0, frame.pathEntryCount).ToArray()
                .Where(path => path.pathId > ProfilerPathTable.Overflow && path.selfMicroseconds > 0)
                .OrderByDescending(path => path.selfMicroseconds).ThenBy(path => path.pathId).Take(8).ToArray();
            slowFrames.Add(new(frame.frameIndex, frame.totalMs, frame.isSpike, top));
            slowFrames.Sort((left, right) => right.Ms.CompareTo(left.Ms));
            if (slowFrames.Count > 3) slowFrames.RemoveAt(3);
        }

        private object DescribeMethods(SaveMethodProfiling methodProfile)
        {
            var observed = scopes.Select(entry => new
            {
                label = FrameProfiler.GetLabel(entry.Key), selfMs = entry.Value.SelfUs / 1000, calls = entry.Value.Calls,
                identities = methodProfile.Identify(entry.Key)
            }).Where(entry => entry.identities.Length != 0 || entry.label?.StartsWith("Auto:", StringComparison.Ordinal) == true)
                .OrderByDescending(entry => entry.selfMs).ThenBy(entry => entry.label, StringComparer.Ordinal).ToArray();
            var byMod = observed.Where(entry => entry.identities.Length == 1 && entry.identities[0].PackageId != null)
                .GroupBy(entry => entry.identities[0].PackageId, StringComparer.OrdinalIgnoreCase)
                .Select(group => new { packageId = group.Key, selfMs = group.Sum(entry => entry.selfMs),
                    methods = group.Count(), calls = group.Sum(entry => entry.calls) })
                .OrderByDescending(entry => entry.selfMs).ThenBy(entry => entry.packageId, StringComparer.Ordinal).ToArray();
            return new
            {
                byMod, topMethodsBySelf = observed.Take(40).ToArray(),
                unattributedMethodSelfMs = observed.Where(entry => entry.identities.Length != 1 || entry.identities[0].PackageId == null)
                    .Sum(entry => entry.selfMs),
                callTree = new
                {
                    pathLimit = MaxPaths, omittedPathSamples,
                    nodes = paths.OrderBy(entry => entry.Key).Select(entry => new
                    {
                        id = entry.Key, parentId = entry.Value.Parent, label = FrameProfiler.GetLabel(entry.Value.Label),
                        selfMs = entry.Value.SelfUs / 1000, totalMs = entry.Value.TotalUs / 1000,
                        calls = entry.Value.Calls, selfAllocationBytes = entry.Value.AllocBytes
                    }).ToArray()
                },
                spikeBreakdown = slowFrames.Select(frame => new
                {
                    frameIndex = frame.FrameIndex, frameMs = frame.Ms, isSpike = frame.Spike,
                    topPaths = frame.Top.Select(entry => new
                    {
                        pathId = entry.pathId, label = paths.TryGetValue(entry.pathId, out var path) ? FrameProfiler.GetLabel(path.Label) : null,
                        selfMs = entry.selfMicroseconds / 1000, totalMs = entry.totalMicroseconds / 1000, calls = entry.calls
                    }).ToArray()
                }).ToArray()
            };
        }
    }
}
