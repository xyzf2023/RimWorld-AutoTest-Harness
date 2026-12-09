using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;
using Waylith.Profiling;
using Waylith.Profiling.Instrumentation;

namespace RimWorldAutoTestHarness.Tools;

internal sealed class SaveMethodProfiling : IDisposable
{
    private const int CandidateLimit = 3000;
    private static readonly string[] CoreTargets =
    [
        "Assembly-CSharp!Verse.TickManager::TickManagerUpdate", "Assembly-CSharp!Verse.TickManager::DoSingleTick",
        "Assembly-CSharp!Verse.TickList::Tick", "Assembly-CSharp!Verse.World::WorldTick",
        "Assembly-CSharp!Verse.Map::MapPreTick", "Assembly-CSharp!Verse.Map::MapPostTick",
        "Assembly-CSharp!Verse.Thing::DoTick", "Assembly-CSharp!Verse.Pawn::Tick*",
        "Assembly-CSharp!Verse.AI.Pawn_JobTracker::JobTrackerTick", "Assembly-CSharp!Verse.AI.Pawn_PathFollower::PatherTick",
        "Assembly-CSharp!Verse.AI.Pawn_MindState::MindStateTick", "Assembly-CSharp!Verse.Pawn_HealthTracker::HealthTick",
        "Assembly-CSharp!Verse.AI.PathFinder::FindPath*", "Assembly-CSharp!Verse.Reachability::CanReach",
        "Assembly-CSharp!Verse.DynamicDrawManager::DrawDynamicThings", "Assembly-CSharp!Verse.MapDrawer::DrawMapMesh",
        "Assembly-CSharp!Verse.MapDrawer::MapMeshDrawerUpdate*", "Assembly-CSharp!RimWorld.MapInterface::MapInterfaceOnGUI*",
        "Assembly-CSharp!RimWorld.ColonistBar::ColonistBarOnGUI", "Assembly-CSharp!RimWorld.AlertsReadout::CheckAddOrRemoveAlert"
    ];
    private static readonly string[] ModMethods = [ "*Tick*", "*OnGUI*", "*Draw*", "*Update*", "*Prefix*", "*Postfix*" ];
    private static readonly FieldInfo Instrumented = AccessTools.Field(typeof(ProfilerInstrumentation), "instrumentedMethods");

    internal sealed record MethodIdentity(string Id, string Assembly, string Type, string Method, string PackageId,
        string[] PackageCandidates, string[] TranspilerOwners);

    private readonly string[] previousTargets = ProfilerInstrumentation.Targets.ToArray();
    private readonly Dictionary<ProfilerLabelId, MethodIdentity[]> methods;
    private readonly string[] targets;
    private readonly int candidates;
    private readonly int instrumented;
    private readonly int muted;
    private readonly int omittedPatterns;
    private readonly double setupMs;

    internal SaveMethodProfiling()
    {
        if (!ProfilerInstrumentation.IsSupported || ProfilerInstrumentation.IsEnabled ||
            ProfilerInstrumentation.InstrumentedMethodCount != 0)
            throw new InvalidOperationException("The method profiler is unsupported or already in use.");

        var watch = Stopwatch.StartNew();
        var owners = AssemblyOwners();
        var uniqueAssemblies = AppDomain.CurrentDomain.GetAssemblies().GroupBy(a => a.GetName().Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var assemblyNames = owners.Keys.Where(a => !a.IsDynamic && a != typeof(SaveMethodProfiling).Assembly)
            .Select(a => a.GetName().Name).Where(name => name is not (null or "Assembly-CSharp" or "0Harmony") &&
                name.IndexOfAny(['*', '?', '!', ':']) < 0 && uniqueAssemblies.Contains(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var proposed = CoreTargets.Concat(ModMethods.SelectMany(method => assemblyNames.Select(name => name + "!*::" + method))).ToArray();
        var counts = ProfilerInstrumentation.CountMatches(proposed, out _);
        int remaining = CandidateLimit;
        var selected = new List<string>();
        for (int i = 0; i < proposed.Length; i++)
        {
            if (counts[i] == 0) continue;
            if (counts[i] > remaining) { omittedPatterns++; continue; }
            selected.Add(proposed[i]);
            remaining -= counts[i];
        }
        targets = selected.ToArray();
        ProfilerInstrumentation.CountMatches(targets, out candidates);
        // 候选数由引擎预检，超过预算时禁止安装，不能用安装后计数作为门槛。
        if (candidates is <= 0 or > CandidateLimit)
            throw new InvalidOperationException("Invalid method candidate count: " + candidates);

        try
        {
            ProfilerInstrumentation.SetTargets(targets);
            ProfilerInstrumentation.SetEnabled(true);
            instrumented = ProfilerInstrumentation.InstrumentedMethodCount;
            muted = ProfilerInstrumentation.MutedMethodCount;
            if (!ProfilerInstrumentation.IsEnabled || instrumented is <= 0 or > CandidateLimit ||
                ProfilerInstrumentation.MatchedMethodCount > CandidateLimit)
                throw new InvalidOperationException("Waylith did not apply a bounded method profile.");
            methods = ReadMethodIdentities(owners);
            setupMs = watch.Elapsed.TotalMilliseconds;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal bool Changed => !ProfilerInstrumentation.IsEnabled || ProfilerInstrumentation.MatchedMethodCount > CandidateLimit ||
        ProfilerInstrumentation.InstrumentedMethodCount != instrumented || !ProfilerInstrumentation.Targets.SequenceEqual(targets);

    internal MethodIdentity[] Identify(ProfilerLabelId label) => methods.GetValueOrDefault(label) ?? [];

    internal object Describe() => new
    {
        candidateLimit = CandidateLimit, candidates, instrumented, muted, omittedPatterns, setupMs,
        identityLabels = methods.Count, ambiguousLabels = methods.Count(entry => entry.Value.Length > 1), targets
    };

    public void Dispose()
    {
        ProfilerInstrumentation.SetEnabled(false);
        if (ProfilerInstrumentation.IsEnabled || ProfilerInstrumentation.InstrumentedMethodCount != 0)
            throw new InvalidOperationException("Waylith did not remove the method instrumentation.");
        ProfilerInstrumentation.SetTargets(previousTargets);
    }

    private static Dictionary<ProfilerLabelId, MethodIdentity[]> ReadMethodIdentities(Dictionary<Assembly, string[]> owners)
    {
        // rev893 没有公开反查 API。以实际安装项的模块和 token 为准，结构不可用时保留未归因状态。
        if (Instrumented?.GetValue(null) is not IDictionary entries) return new();
        var result = new Dictionary<ProfilerLabelId, List<MethodIdentity>>();
        foreach (DictionaryEntry item in entries)
        {
            var entry = item.Value;
            var entryType = entry.GetType();
            if (entryType.GetField("Label")?.GetValue(entry) is not ProfilerLabelId label) continue;
            var match = entryType.GetField("Match")?.GetValue(entry);
            if (match?.GetType().GetField("Module")?.GetValue(match) is not Module module ||
                match.GetType().GetField("Token")?.GetValue(match) is not int token) continue;
            MethodBase method;
            try { method = module.ResolveMethod(token); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException) { continue; }
            if (method == null) continue;
            if (!result.TryGetValue(label, out var candidates)) result[label] = candidates = new();
            candidates.Add(IdentifyMethod(method, owners));
        }
        return result.ToDictionary(entry => entry.Key, entry => entry.Value.DistinctBy(method => method.Id)
            .OrderBy(method => method.Id, StringComparer.Ordinal).ToArray());
    }

    internal static Dictionary<Assembly, string[]> AssemblyOwners() => LoadedModManager.RunningModsListForReading
        .SelectMany(mod => (mod.assemblies?.loadedAssemblies ?? []).Select(assembly => (assembly, mod.PackageId)))
        .GroupBy(item => item.assembly)
        .ToDictionary(group => group.Key, group => group.Select(item => item.PackageId)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray());

    internal static MethodIdentity IdentifyMethod(MethodBase method, Dictionary<Assembly, string[]> owners)
    {
        var module = method.Module;
        var assembly = module.Assembly;
        var packages = assembly == typeof(TickManager).Assembly ? ["ludeon.rimworld"] : owners.GetValueOrDefault(assembly) ?? [];
        var transpilers = Harmony.GetPatchInfo(method)?.Transpilers.Select(patch => patch.owner)
            .Where(owner => owner != null).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray() ?? [];
        return new MethodIdentity(MethodId(method), assembly.GetName().Name, method.DeclaringType?.FullName, method.ToString(),
            packages.Length == 1 ? packages[0] : null, packages, transpilers);
    }

    internal static string MethodId(MethodBase method) => $"{method.Module.ModuleVersionId:N}:{method.MetadataToken:X8}";
}
