using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;
using Attempt = RimWorldAutoTestHarness.Tools.Observation.QueuedIncidentHistory.Attempt;

namespace RimWorldAutoTestHarness.Tools.Observation;

[HarmonyPatch(typeof(IncidentQueue), nameof(IncidentQueue.IncidentQueueTick))]
internal static class QueuedIncidentPatches
{
    private static readonly MethodInfo Tick = AccessTools.Method(typeof(IncidentQueue), nameof(IncidentQueue.IncidentQueueTick));
    private static readonly MethodInfo Fire = AccessTools.Method(typeof(Storyteller), nameof(Storyteller.TryFire),
        new[] { typeof(FiringIncident), typeof(bool) });
    private static readonly MethodInfo Notify = AccessTools.Method(typeof(QueuedIncident), nameof(QueuedIncident.Notify_TriedToFire));
    private static readonly MethodInfo Remove = AccessTools.Method(typeof(List<QueuedIncident>), nameof(List<QueuedIncident>.Remove));
    private static readonly FieldInfo Items = AccessTools.Field(typeof(IncidentQueue), "queuedIncidents");
    private static volatile bool verified;
    private static long generation;
    internal static long Generation => Interlocked.Read(ref generation);

    internal static bool Installed
    {
        get
        {
            var patches = Harmony.GetPatchInfo(Tick);
            return verified && patches != null && patches.Transpilers.Count == 1 &&
                patches.Transpilers[0].PatchMethod == Hook(nameof(Transpiler)) &&
                patches.Finalizers.Any(p => p.PatchMethod == Hook(nameof(Finalizer)));
        }
    }

    private static MethodInfo Hook(string name) => AccessTools.Method(typeof(QueuedIncidentPatches), name);
    private static void Invalidate() => Interlocked.Increment(ref generation);

    // 原版尝试或后续通知抛异常时，队列结算边界不再完整。
    private static void Finalizer(Exception __exception)
    {
        if (__exception != null) Invalidate();
    }

    private static Attempt Begin(IncidentQueue queue, QueuedIncident item)
    {
        try
        {
            var attempt = QueuedIncidentHistory.Observe(queue, item);
            attempt?.Append(queue, item, "attempted");
            return attempt;
        }
        catch (Exception) { Invalidate(); return null; }
    }

    private static void Returned(bool accepted, Attempt attempt, IncidentQueue queue, QueuedIncident item)
    {
        if (attempt == null) return;
        try
        {
            attempt.Accepted = accepted;
            if (!accepted) attempt.Append(queue, item, "rejected");
        }
        catch (Exception) { Invalidate(); }
    }

    private static Attempt BeforeRemove(IncidentQueue queue, QueuedIncident item, Attempt attempt, bool expired)
    {
        try
        {
            if (expired) return QueuedIncidentHistory.Observe(queue, item);
            if (attempt == null || QueuedIncidentHistory.HasCount(queue, item, 1)) return attempt;
            attempt.Gap();
        }
        catch (Exception) { Invalidate(); }
        return null;
    }

    private static void Removed(bool removed, IncidentQueue queue, QueuedIncident item, Attempt attempt, bool expired)
    {
        if (attempt == null) return;
        try
        {
            if (!removed || !item.TriedToFire || !QueuedIncidentHistory.HasCount(queue, item, 0))
                attempt.Gap();
            else if (expired)
            {
                if (unchecked(item.FireTick + item.RetryDurationTicks) <= Find.TickManager.TicksGame)
                    attempt.Append(queue, item, "expiredRemoved");
                else attempt.Gap();
            }
            else if (attempt.Accepted == true)
                attempt.Append(queue, item, "successfullyConsumed");
            else if (attempt.Accepted == false && item.RetryDurationTicks == 0)
                attempt.Append(queue, item, "rejectedRemoved");
            else attempt.Gap();
        }
        catch (Exception) { Invalidate(); }
    }

    private static void Retained(Attempt attempt, IncidentQueue queue, QueuedIncident item)
    {
        if (attempt == null) return;
        try
        {
            if (attempt.Accepted == false && item.TriedToFire && item.RetryDurationTicks != 0 &&
                QueuedIncidentHistory.HasCount(queue, item, 1))
                attempt.Append(queue, item, "retainedForRetry");
            else attempt.Gap();
        }
        catch (Exception) { Invalidate(); }
    }

    private static bool Item(CodeInstruction i) => i.IsLdloc() && i.LocalIndex() == 1;
    private static bool BranchTo(List<CodeInstruction> c, int from, int to) =>
        c[from].operand is Label destination && c[to].labels.Contains(destination);

    [HarmonyPriority(Priority.Last)]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var c = instructions.ToList();
        Invalidate();
        verified = false;
        // 只认 1.7 已核实的两个实际 TryFire 调用、三个 List.Remove 调用和共同循环尾。
        int[] fires = { 24, 65 }, removes = { 34, 48, 72 };
        var firing = AccessTools.PropertyGetter(typeof(QueuedIncident), nameof(QueuedIncident.FiringIncident));
        if (c.Count != 82 || c.Any(i => i.blocks.Count != 0) ||
            c.Count(i => i.Calls(Fire)) != 2 || c.Count(i => i.Calls(Remove)) != 3 ||
            fires.Any(i => !Item(c[i - 3]) || !c[i - 2].Calls(firing) || !c[i - 1].LoadsConstant(1)
                || !c[i].Calls(Fire) || !Item(c[i + 1]) || !c[i + 2].Calls(Notify) || c[i].labels.Count != 0) ||
            removes.Any(i => !c[i - 3].IsLdarg(0) || !c[i - 2].LoadsField(Items) || !Item(c[i - 1]) ||
                !c[i].Calls(Remove) || c[i + 1].opcode != OpCodes.Pop || c[i].labels.Count != 0) ||
            !BranchTo(c, 27, 31) || !BranchTo(c, 30, 74) || !BranchTo(c, 44, 51) ||
            !BranchTo(c, 68, 74) || !c[74].IsLdloc() || c[74].LocalIndex() != 0) return c;

        var token = generator.DeclareLocal(typeof(Attempt));
        var output = new List<CodeInstruction>();
        for (int i = 0; i < c.Count; i++)
        {
            var original = c[i];
            if (fires.Contains(i))
            {
                output.Add(new(OpCodes.Ldarg_0));
                output.Add(new(OpCodes.Ldloc_1));
                output.Add(new(OpCodes.Call, Hook(nameof(Begin))));
                output.Add(new(OpCodes.Stloc, token));
            }
            if (removes.Contains(i))
            {
                output.Add(new(OpCodes.Ldarg_0));
                output.Add(new(OpCodes.Ldloc_1));
                output.Add(new(OpCodes.Ldloc, token));
                output.Add(new(i == 48 ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
                output.Add(new(OpCodes.Call, Hook(nameof(BeforeRemove))));
                output.Add(new(OpCodes.Stloc, token));
            }
            if (i == 74)
            {
                output.Add(new CodeInstruction(OpCodes.Ldloc, token).MoveLabelsFrom(original));
                output.Add(new(OpCodes.Ldarg_0));
                output.Add(new(OpCodes.Ldloc_1));
                output.Add(new(OpCodes.Call, Hook(nameof(Retained))));
                output.Add(new(OpCodes.Ldnull));
                output.Add(new(OpCodes.Stloc, token));
            }
            output.Add(original);
            if (fires.Contains(i))
            {
                output.Add(new(OpCodes.Dup));
                output.Add(new(OpCodes.Ldloc, token));
                output.Add(new(OpCodes.Ldarg_0));
                output.Add(new(OpCodes.Ldloc_1));
                output.Add(new(OpCodes.Call, Hook(nameof(Returned))));
            }
            if (removes.Contains(i))
            {
                output.Add(new(OpCodes.Dup));
                output.Add(new(OpCodes.Ldarg_0));
                output.Add(new(OpCodes.Ldloc_1));
                output.Add(new(OpCodes.Ldloc, token));
                output.Add(new(i == 48 ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
                output.Add(new(OpCodes.Call, Hook(nameof(Removed))));
                output.Add(new(OpCodes.Ldnull));
                output.Add(new(OpCodes.Stloc, token));
            }
        }
        verified = true;
        return output;
    }
}
