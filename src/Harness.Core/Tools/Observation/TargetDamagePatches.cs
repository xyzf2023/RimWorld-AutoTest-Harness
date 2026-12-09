using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using Verse;
using DamageResult = Verse.DamageWorker.DamageResult;

namespace RimWorldAutoTestHarness.Tools.Observation;

[HarmonyPatch]
internal static class TargetDamagePatches
{
    private static readonly MethodInfo Target = AccessTools.Method(typeof(Thing), nameof(Thing.TakeDamage), new[] { typeof(DamageInfo) });
    private static readonly MethodInfo Destroyed = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Destroyed));
    private static readonly MethodInfo Amount = AccessTools.PropertyGetter(typeof(DamageInfo), nameof(DamageInfo.Amount));
    private static readonly MethodInfo PreApply = AccessTools.Method(typeof(Thing), "PreApplyDamage",
        new[] { typeof(DamageInfo).MakeByRefType(), typeof(bool).MakeByRefType() });
    private static readonly MethodInfo Apply = AccessTools.Method(typeof(DamageWorker), nameof(DamageWorker.Apply), new[] { typeof(DamageInfo), typeof(Thing) });
    private static readonly ConstructorInfo EmptyResult = AccessTools.Constructor(typeof(DamageResult));
    private static long generation;
    private static volatile bool verified;

    private struct CallFrame
    {
        internal object Token;
        internal Thing RequestedTarget;
        internal DamageDef RequestedDef;
        internal Thing RequestedInstigator;
        internal string Branch;
        internal DamageResult WorkerResult;
        internal DamageResult OriginalResult;
        internal float? OriginalAmount;
    }

    private struct SavedFrame
    {
        internal bool Entered;
        internal CallFrame Previous;
    }

    [ThreadStatic] private static CallFrame current;

    internal static long Generation => Interlocked.Read(ref generation);
    internal static bool Installed
    {
        get
        {
            if (!verified || Target == null || Harmony.GetPatchInfo(Target) is not { } patches) return false;
            // 最先读取请求、最后核对返回；后续转写若能移走探针，就不能证明观察完整。
            return PatchProcessor.GetSortedPatchMethods(Target, patches.Prefixes.ToArray()).FirstOrDefault() == Hook(nameof(Prefix))
                && PatchProcessor.GetSortedPatchMethods(Target, patches.Transpilers.ToArray()).LastOrDefault() == Hook(nameof(Transpiler))
                && PatchProcessor.GetSortedPatchMethods(Target, patches.Finalizers.ToArray()).LastOrDefault() == Hook(nameof(Finalizer));
        }
    }

    private static MethodInfo Hook(string name) => AccessTools.Method(typeof(TargetDamagePatches), name);
    private static IEnumerable<MethodBase> TargetMethods()
    {
        if (Target != null) yield return Target;
    }

    [HarmonyPriority(Priority.First)]
    private static void Prefix(Thing __instance, DamageInfo dinfo, out SavedFrame __state)
    {
        __state = new SavedFrame { Entered = true, Previous = current };
        current = new CallFrame { RequestedTarget = __instance };
        try
        {
            current.Token = TargetDamageObservation.Enter(__instance, dinfo);
            if (current.Token != null)
            {
                current.RequestedDef = dinfo.Def;
                current.RequestedInstigator = dinfo.Instigator;
            }
        }
        catch (Exception) { Interlocked.Increment(ref generation); }
    }

    // 包括未订阅的递归受伤调用在内，每次调用都有独立栈帧，异常也还原外层。
    [HarmonyPriority(Priority.Last)]
    private static void Finalizer(ref SavedFrame __state, Thing __instance, DamageResult __result, Exception __exception, bool __runOriginal)
    {
        if (!__state.Entered) return;
        var frame = current;
        current = __state.Previous;
        __state.Entered = false;
        // 异常退出和前缀短路均绕过原方法的返回探针，接收者仍可能被替换。
        if ((__exception != null || !__runOriginal) && !ReferenceEquals(frame.RequestedTarget, __instance))
            Interlocked.Increment(ref generation);
        if (frame.Token == null) return;
        string branch = "gap";
        float? amount = null;
        if (__exception == null)
        {
            if (!__runOriginal) branch = "skipped";
            else if (frame.Branch != null && __result != null && ReferenceEquals(frame.OriginalResult, __result)
                && frame.OriginalAmount == __result.totalDamageDealt)
            {
                branch = frame.Branch;
                amount = __result.totalDamageDealt;
            }
        }
        try { TargetDamageObservation.Complete(frame.Token, branch, amount); }
        catch (Exception) { Interlocked.Increment(ref generation); }
    }

    private static void ObservedWorker(DamageResult result)
    {
        if (current.Token != null) current.WorkerResult = result;
    }

    private static void ObservedReturn(DamageResult result, string branch, DamageInfo effective, Thing receiver)
    {
        // 外部前缀可替换 this；实际目标可能订阅了另一条游标，所有跨该边界的区间都失去完整性。
        if (!ReferenceEquals(current.RequestedTarget, receiver))
        {
            Interlocked.Increment(ref generation);
            return;
        }
        if (current.Token == null || result == null) return;
        // 前缀和 PreApplyDamage 可以改写请求。保留原请求量，但禁止将另一来源或 Def 的返回归给它。
        if (!ReferenceEquals(current.RequestedDef, effective.Def) || !ReferenceEquals(current.RequestedInstigator, effective.Instigator)) return;
        if (branch == "applied" && !ReferenceEquals(current.WorkerResult, result)) return;
        current.Branch = branch;
        current.OriginalResult = result;
        current.OriginalAmount = result.totalDamageDealt;
    }

    // 早退必须由相应判断直接进入空结果构造和返回；其它跳转不能落入这一支。
    private static bool EarlyReturn(List<CodeInstruction> code, int test, OpCode jump, OpCode shortJump)
    {
        if (test < 0 || test + 3 >= code.Count) return false;
        var conditional = code[test];
        return (conditional.opcode == jump || conditional.opcode == shortJump)
            && conditional.operand is Label next && code[test + 3].labels.Contains(next)
            && code[test + 1].opcode == OpCodes.Newobj && Equals(code[test + 1].operand, EmptyResult)
            && code[test + 2].opcode == OpCodes.Ret
            && Enumerable.Range(test, 3).All(i => code[i].labels.Count == 0 && code[i].blocks.Count == 0);
    }

    [HarmonyPriority(Priority.Last)]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        Interlocked.Increment(ref generation);
        verified = false;
        int pre = code.FindIndex(i => i.Calls(PreApply));
        int apply = code.FindIndex(i => i.Calls(Apply));
        int last = code.Count - 1;
        // 仅接受已核实的分支形状，尤其区分 out absorbed 和返回零的 Worker。
        if (pre <= 13 || pre + 5 >= last || apply <= pre + 5 || apply + 1 >= last
            || code.Count(i => i.opcode == OpCodes.Ret) != 4
            || !code[0].IsLdarg(0) || !code[1].Calls(Destroyed)
            || !EarlyReturn(code, 2, OpCodes.Brfalse, OpCodes.Brfalse_S)
            || !code[5].IsLdarga(1) || !code[6].Calls(Amount) || code[7].opcode != OpCodes.Ldc_R4 || !Equals(code[7].operand, 0f)
            || !EarlyReturn(code, 8, OpCodes.Bne_Un, OpCodes.Bne_Un_S)
            || !code[pre - 3].IsLdarg(0) || !code[pre - 2].IsLdarga(1)
            || (code[pre - 1].opcode != OpCodes.Ldloca && code[pre - 1].opcode != OpCodes.Ldloca_S)
            || code[pre - 1].operand is not LocalBuilder flag || flag.LocalType != typeof(bool)
            || !code[pre + 1].IsLdloc() || code[pre + 1].LocalIndex() != flag.LocalIndex
            || !EarlyReturn(code, pre + 2, OpCodes.Brfalse, OpCodes.Brfalse_S)
            || code.Count(i => i.Calls(PreApply)) != 1 || code.Count(i => i.Calls(Apply)) != 1
            || !code[apply - 2].IsLdarg(1) || !code[apply - 1].IsLdarg(0) || !code[apply + 1].IsStloc()
            || !code[last - 1].IsLdloc() || code[last - 1].LocalIndex() != code[apply + 1].LocalIndex()
            || code[last].opcode != OpCodes.Ret
            || new[] { 1, 6, 7, pre - 2, pre - 1, pre, pre + 1, apply - 1, apply, apply + 1, last }
                .Any(i => code[i].labels.Count != 0 || code[i].blocks.Count != 0))
            return code;

        var observed = new List<CodeInstruction>(code.Count + 22);
        for (int i = 0; i < code.Count; i++)
        {
            if (code[i].opcode == OpCodes.Ret)
            {
                string branch = i == 4 ? "destroyed" : i == 10 ? "zeroInput" : i == pre + 4 ? "absorbed" : "applied";
                observed.Add(new CodeInstruction(OpCodes.Dup));
                observed.Add(new CodeInstruction(OpCodes.Ldstr, branch));
                observed.Add(new CodeInstruction(OpCodes.Ldarg_1));
                observed.Add(new CodeInstruction(OpCodes.Ldarg_0));
                observed.Add(new CodeInstruction(OpCodes.Call, Hook(nameof(ObservedReturn))));
            }
            observed.Add(code[i]);
            if (i == apply)
            {
                observed.Add(new CodeInstruction(OpCodes.Dup));
                observed.Add(new CodeInstruction(OpCodes.Call, Hook(nameof(ObservedWorker))));
            }
        }
        verified = true;
        return observed;
    }
}
