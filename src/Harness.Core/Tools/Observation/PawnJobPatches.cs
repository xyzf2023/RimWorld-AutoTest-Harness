using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using Verse;
using Verse.AI;

namespace RimWorldAutoTestHarness.Tools.Observation;

[HarmonyPatch]
internal static class PawnJobPatches
{
    private static readonly MethodInfo Start = AccessTools.Method(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.StartJob));
    private static readonly MethodInfo Cleanup = AccessTools.Method(typeof(Pawn_JobTracker), "CleanupCurrentJob");
    private static readonly MethodInfo Expose = AccessTools.Method(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.ExposeData));
    private static readonly FieldInfo Current = AccessTools.Field(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.curJob));
    private static readonly MethodInfo[] Targets = { Start, Cleanup, Expose };
    private static readonly MethodInfo Probe = AccessTools.Method(typeof(PawnJobPatches), nameof(Transpiler));
    private static readonly HashSet<MethodBase> Verified = new();
    private static long generation;

    internal static long Generation => Interlocked.Read(ref generation);
    internal static bool Installed
    {
        get
        {
            lock (Verified)
                if (Verified.Count != Targets.Length) return false;
            // 在此之后再改写 IL 的补丁可能移除探针，不能声称覆盖完整。
            return Targets.All(target => Harmony.GetPatchInfo(target) is { } info &&
                PatchProcessor.GetSortedPatchMethods(target, info.Transpilers.ToArray()).LastOrDefault() == Probe);
        }
    }

    private static IEnumerable<MethodBase> TargetMethods() => Targets.Where(target => target != null);

    private static (Job Job, int Id, long Version) AtCleanupEntry(Pawn_JobTracker tracker)
        => (tracker.curJob, tracker.curJob?.loadID ?? -1, PawnJobObservation.WriteVersion(tracker));

    private static void Changed(Pawn_JobTracker tracker, Job before)
        => PawnJobObservation.Record(tracker, before, tracker.curJob, null);

    private static void Cleared(Pawn_JobTracker tracker, Job before, JobCondition condition,
        (Job Job, int Id, long Version) entry)
    {
        // Cleanup 的回调可嵌套，且同一个 Job 对象可能已回池重用或挂起后重新进入。
        if (!ReferenceEquals(before, entry.Job) || before?.loadID != entry.Id ||
            PawnJobObservation.WriteVersion(tracker) != entry.Version)
        {
            PawnJobObservation.MarkGap(tracker);
            PawnJobObservation.Record(tracker, before, tracker.curJob, null);
            return;
        }
        PawnJobObservation.Record(tracker, before, tracker.curJob, condition);
    }

    private static void CheckScribedJob(Pawn_JobTracker tracker)
    {
        if (Scribe.mode == LoadSaveMode.LoadingVars) PawnJobObservation.MarkGap(tracker);
    }

    private static CodeInstruction Call(string name) => new(OpCodes.Call, AccessTools.Method(typeof(PawnJobPatches), name));

    // 保留原版 stfld。只在已核对的具体赋值后记录，后继指令的跳转标签不会进入这段探针。
    [HarmonyPriority(Priority.Last)]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions,
        MethodBase original, ILGenerator generator)
    {
        var code = instructions.ToList();
        Interlocked.Increment(ref generation);
        lock (Verified) Verified.Remove(original);
        int[] writes = Enumerable.Range(0, code.Count).Where(i => code[i].StoresField(Current)).ToArray();
        if (original == Expose)
        {
            int address = code.FindIndex(i => i.opcode == OpCodes.Ldflda && Equals(i.operand, Current));
            if (writes.Length != 0 || address < 1 || address + 3 >= code.Count || !code[address - 1].IsLdarg(0) ||
                code.Count(i => i.opcode == OpCodes.Ldflda && Equals(i.operand, Current)) != 1 ||
                code[address + 1].opcode != OpCodes.Ldstr || !Equals(code[address + 1].operand, "curJob") ||
                code[address + 3].operand is not MethodInfo look || look.DeclaringType != typeof(Scribe_Deep) ||
                look.Name != "Look" || !look.IsGenericMethod || look.GetGenericArguments()[0] != typeof(Job)) return code;
            code.InsertRange(address + 4, new[] { new CodeInstruction(OpCodes.Ldarg_0), Call(nameof(CheckScribedJob)) });
        }
        else
        {
            bool cleanup = original == Cleanup;
            if (cleanup ? writes.Length != 1 : original != Start || writes.Length != 2) return code;
            foreach (int write in writes)
            {
                bool assignArgument = !cleanup && write == writes[0];
                if (write < 2 || !code[write - 2].IsLdarg(0) ||
                    (assignArgument ? !code[write - 1].IsLdarg(1) : code[write - 1].opcode != OpCodes.Ldnull) ||
                    code[write - 1].labels.Count != 0 || code[write].labels.Count != 0) return code;
            }
            var before = generator.DeclareLocal(typeof(Job));
            var entry = cleanup ? generator.DeclareLocal(typeof((Job, int, long))) : null;
            foreach (int write in writes.Reverse())
            {
                var report = new List<CodeInstruction> { new(OpCodes.Ldarg_0), new(OpCodes.Ldloc, before) };
                if (cleanup)
                {
                    report.Add(new(OpCodes.Ldarg_1));
                    report.Add(new(OpCodes.Ldloc, entry));
                }
                report.Add(Call(cleanup ? nameof(Cleared) : nameof(Changed)));
                code.InsertRange(write + 1, report);
                // 取出栈上实际 tracker 的旧值，保留原写入所需的 tracker。
                code.InsertRange(write - 1, new[] { new CodeInstruction(OpCodes.Dup),
                    new(OpCodes.Ldfld, Current), new(OpCodes.Stloc, before) });
            }
            if (cleanup) code.InsertRange(0, new[] { new CodeInstruction(OpCodes.Ldarg_0), Call(nameof(AtCleanupEntry)),
                new(OpCodes.Stloc, entry) });
        }
        lock (Verified) Verified.Add(original);
        return code;
    }
}
