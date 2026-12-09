using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using RimWorld;

namespace RimWorldAutoTestHarness.Tools.Observation;

[HarmonyPatch]
internal static class QuestSignalPatches
{
    private static readonly MethodInfo Target = AccessTools.Method(typeof(Quest), nameof(Quest.Notify_SignalReceived), new[] { typeof(Signal) });
    private static long generation;
    private static volatile bool verified;
    [ThreadStatic] private static object active;

    private struct SavedFrame
    {
        internal bool Entered;
        internal object Previous;
    }

    internal static long Generation => Interlocked.Read(ref generation);
    internal static bool Installed
    {
        get
        {
            if (!verified || Target == null || Harmony.GetPatchInfo(Target) is not { } info) return false;
            // 前置补丁可跳过接收器，额外终结器可重写异常。普通后置补丁的最终异常由此终结器读取。
            return info.Transpilers.Count == 1 && info.Transpilers[0].PatchMethod == Hook(nameof(Transpiler))
                && info.Prefixes.Count == 1 && info.Prefixes[0].PatchMethod == Hook(nameof(Prefix))
                && info.Finalizers.Count == 1 && info.Finalizers[0].PatchMethod == Hook(nameof(Finalizer));
        }
    }

    private static MethodInfo Hook(string name) => AccessTools.Method(typeof(QuestSignalPatches), name);
    private static CodeInstruction Call(string name) => new(OpCodes.Call, Hook(name));
    private static void Invalidate() => Interlocked.Increment(ref generation);

    private static IEnumerable<MethodBase> TargetMethods()
    {
        if (Target != null) yield return Target;
    }

    [HarmonyPriority(Priority.First)]
    private static void Prefix(out SavedFrame __state)
    {
        __state = new SavedFrame { Entered = true, Previous = active };
        active = null;
    }

    [HarmonyPriority(Priority.First)]
    private static void Finalizer(ref SavedFrame __state, Exception __exception)
    {
        if (!__state.Entered) return;
        // 读取整次调用（包括后置补丁）的最终异常，再恢复嵌套调用的外层。
        Finish(__exception);
        active = __state.Previous;
        __state.Entered = false;
    }

    private static void Enter(Quest quest, Signal signal)
    {
        try { active = QuestSignalObservation.Enter(quest, signal); }
        catch (Exception) { Invalidate(); }
    }

    private static void Route(bool qualified)
    {
        if (active == null) return;
        try { QuestSignalObservation.Route(active, qualified); }
        catch (Exception) { Invalidate(); }
    }

    private static void Finish(Exception exception)
    {
        var token = active;
        active = null;
        if (token == null) return;
        try { QuestSignalObservation.Complete(token, exception); }
        catch (Exception) { Invalidate(); }
    }

    private static void Part(QuestPart part, int ordinal, string status)
    {
        if (active == null) return;
        try { QuestSignalObservation.Part(active, part, ordinal, status); }
        catch (Exception) { Invalidate(); }
    }

    private static void Filtered(bool eligible, QuestPart part, int ordinal)
    {
        if (!eligible) Part(part, ordinal, "filtered");
    }

    private static bool BeforeCall(QuestPart part, int ordinal)
    {
        if (part == null || active == null) return false;
        Part(part, ordinal, "entered");
        return true;
    }

    private static void Caught(QuestPart part, int ordinal, bool called)
        => Part(part, ordinal, called ? "threw" : "filterException");

    private static bool BranchTo(List<CodeInstruction> c, int from, int to)
        => c[from].operand is Label label && c[to].labels.Contains(label);

    private static bool TrueBranchTo(List<CodeInstruction> c, int from, int to)
        => (c[from].opcode == OpCodes.Brtrue || c[from].opcode == OpCodes.Brtrue_S) && BranchTo(c, from, to);

    private static bool Matches(List<CodeInstruction> c)
    {
        var parts = AccessTools.Field(typeof(Quest), "parts");
        var item = AccessTools.PropertyGetter(typeof(List<QuestPart>), "Item");
        var notify = AccessTools.Method(typeof(QuestPart), nameof(QuestPart.Notify_QuestSignalReceived), new[] { typeof(Signal) });
        return c.Count == 104 && c.Count(i => i.opcode == OpCodes.Ret) == 2 && c[0].IsLdarg(1)
            && c[1].LoadsField(AccessTools.Field(typeof(Signal), nameof(Signal.global))) && TrueBranchTo(c, 2, 24)
            && c[4].LoadsField(AccessTools.Field(typeof(Signal), nameof(Signal.tag)))
            && Equals(c[10].operand, "Quest") && c[14].LoadsField(AccessTools.Field(typeof(Quest), nameof(Quest.id)))
            && Equals(c[17].operand, ".") && c[21].Calls(AccessTools.Method(typeof(string), nameof(string.StartsWith), new[] { typeof(string) }))
            && TrueBranchTo(c, 22, 24) && c[23].opcode == OpCodes.Ret && c[24].LoadsConstant(0) && c[25].IsStloc() && c[25].LocalIndex() == 2
            && BranchTo(c, 26, 98) && c[28].blocks.Any(b => b.blockType == ExceptionBlockType.BeginExceptionBlock)
            && c[29].LoadsField(parts) && c[30].IsLdloc() && c[30].LocalIndex() == 2 && c[31].Calls(item)
            && c[32].LoadsField(AccessTools.Field(typeof(QuestPart), nameof(QuestPart.signalListenMode))) && c[35].opcode == OpCodes.Switch
            && c[70].IsLdloc() && c[70].LocalIndex() == 3 && (c[71].opcode == OpCodes.Brfalse_S || c[71].opcode == OpCodes.Brfalse)
            && BranchTo(c, 71, 78) && c[73].LoadsField(parts) && c[74].IsLdloc() && c[74].LocalIndex() == 2 && c[75].Calls(item)
            && c[76].IsLdarg(1) && c[77].opcode == OpCodes.Callvirt && c[77].Calls(notify) && c.Count(i => i.Calls(notify)) == 1
            && BranchTo(c, 78, 94) && c[79].IsStloc()
            && c[79].blocks.Any(b => b.blockType == ExceptionBlockType.BeginCatchBlock && b.catchType == typeof(Exception))
            && BranchTo(c, 93, 94) && c[101].Calls(AccessTools.PropertyGetter(typeof(List<QuestPart>), "Count"))
            && BranchTo(c, 102, 27) && c[103].opcode == OpCodes.Ret;
    }

    [HarmonyPriority(Priority.Last)]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        Invalidate();
        verified = false;
        var c = instructions.ToList();
        if (!Matches(c)) return c;
        var part = generator.DeclareLocal(typeof(QuestPart));
        var called = generator.DeclareLocal(typeof(bool));
        // 倒序插入，不改变原版取件、分支、虚调用、捕获与记录异常的顺序。
        c.InsertRange(80, new[] { new CodeInstruction(OpCodes.Ldloc, part), new(OpCodes.Ldloc_2), new(OpCodes.Ldloc, called), Call(nameof(Caught)) });
        // 被过滤的跳转直达原 leave，只有真正从虚调用返回才经过这里。
        c.InsertRange(78, new[] { new CodeInstruction(OpCodes.Ldloc, part), new(OpCodes.Ldloc_2), new(OpCodes.Ldstr, "returned"), Call(nameof(Part)) });
        c.InsertRange(76, new[] { new CodeInstruction(OpCodes.Dup), new(OpCodes.Stloc, part), new(OpCodes.Dup),
            new(OpCodes.Ldloc_2), Call(nameof(BeforeCall)), new(OpCodes.Stloc, called) });
        c.InsertRange(71, new[] { new CodeInstruction(OpCodes.Dup), new(OpCodes.Ldloc, part), new(OpCodes.Ldloc_2), Call(nameof(Filtered)) });
        c.InsertRange(32, new[] { new CodeInstruction(OpCodes.Dup), new(OpCodes.Stloc, part) });
        // 每轮清空引用，避免索引或监听判断先抛异常时误报上一个 part。
        c.InsertRange(28, new[] { new CodeInstruction(OpCodes.Ldnull), new(OpCodes.Stloc, part), new(OpCodes.Ldc_I4_0), new(OpCodes.Stloc, called) });
        c.InsertRange(24, new[] { new CodeInstruction(OpCodes.Ldc_I4_1).MoveLabelsFrom(c[24]), Call(nameof(Route)) });
        c.InsertRange(23, new[] { new CodeInstruction(OpCodes.Ldc_I4_0), Call(nameof(Route)) });
        c.InsertRange(0, new[] { new CodeInstruction(OpCodes.Ldarg_0), new(OpCodes.Ldarg_1), Call(nameof(Enter)) });
        verified = true;
        return c;
    }
}
