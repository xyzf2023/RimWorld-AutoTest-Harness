using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class PawnCapacityCacheGuard
{
    // 原版异常退出仍会把条目标记为已缓存。弱键不会在退局后保留 Pawn。
    private static readonly ConditionalWeakTable<PawnCapacitiesHandler, ConcurrentDictionary<PawnCapacityDef, byte>> Suspect = new();

    // 复用线程栈，常态顶层缓存命中只需压栈、出栈，无逐次分配。
    [ThreadStatic] private static List<(PawnCapacitiesHandler Handler, PawnCapacityDef Def, long Faults)> frames;
    [ThreadStatic] private static long faults;

    internal static long CurrentThreadFaults => faults;

    internal static bool IsSuspect(PawnCapacitiesHandler handler, PawnCapacityDef def) =>
        Suspect.TryGetValue(handler, out var defs) && defs.ContainsKey(def);

    internal static int Enter(PawnCapacitiesHandler handler, PawnCapacityDef def)
    {
        frames ??= new();
        long before = faults;
        if (frames.Count > 0)
        {
            // 已污染的依赖也能让调用者得到表面正常的非零结果。
            bool suspect = def == null || IsSuspect(handler, def);
            for (int i = 0; !suspect && i < frames.Count; i++)
                suspect = ReferenceEquals(frames[i].Handler, handler) && ReferenceEquals(frames[i].Def, def);
            if (suspect) faults++;
        }
        frames.Add((handler, def, before));
        return frames.Count;
    }

    internal static void Exit(int depth, bool failed)
    {
        if (depth == 0 || frames?.Count != depth) return;
        var frame = frames[depth - 1];
        frames.RemoveAt(depth - 1);
        if (failed) faults++;
        if (frame.Faults != faults && frame.Def != null)
            Suspect.GetOrCreateValue(frame.Handler).TryAdd(frame.Def, 0);
    }

    internal static void Clear(PawnCapacitiesHandler handler) => Suspect.Remove(handler);
}
