using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using Verse;
using Verse.AI.Group;

namespace RimWorldAutoTestHarness.Tools.Observation;

[HarmonyPatch]
internal static class LordMembershipPatches
{
    private static readonly MethodInfo Add = AccessTools.Method(typeof(Lord), "AddPawnInternal", new[] { typeof(Pawn), typeof(bool) });
    private static readonly MethodInfo Remove = AccessTools.Method(typeof(Lord), nameof(Lord.RemovePawn), new[] { typeof(Pawn) });
    private static readonly MethodInfo Notify = AccessTools.Method(typeof(Lord), nameof(Lord.Notify_PawnLost));
    private static readonly MethodInfo RemoveAll = AccessTools.Method(typeof(Lord), nameof(Lord.RemoveAllPawns));
    private static readonly MethodInfo Cleanup = AccessTools.Method(typeof(Lord), nameof(Lord.Cleanup));
    private static readonly MethodInfo Expose = AccessTools.Method(typeof(Lord), nameof(Lord.ExposeData));
    private static readonly MethodInfo[] Targets = { Add, Remove, Notify, RemoveAll, Cleanup, Expose };
    private static readonly HashSet<MethodBase> Verified = new();
    private static readonly MethodInfo Observer = AccessTools.Method(typeof(LordMembershipPatches), nameof(Transpiler));
    private static readonly FieldInfo Owner = AccessTools.Field(typeof(Pawn), "lord");
    private static readonly FieldInfo Members = AccessTools.Field(typeof(Lord), nameof(Lord.ownedPawns));
    private static long generation;

    internal static long Generation => Interlocked.Read(ref generation);
    internal static bool Installed
    {
        get
        {
            lock (Verified)
                if (Verified.Count != Targets.Length) return false;
            return Targets.All(target => Harmony.GetPatchInfo(target)?.Transpilers.Any(p => p.PatchMethod == Observer) == true);
        }
    }

    private static IEnumerable<MethodBase> TargetMethods() => Targets.Where(target => target != null);

    [ThreadStatic] private static (Lord Lord, Pawn Pawn, PawnLostCondition Reason)? pending;

    // 原因仅从实际调用 RemovePawn 的指令传入。返回或抛错均复原外层上下文。
    private static void RemoveForReason(Lord lord, Pawn pawn, PawnLostCondition reason)
    {
        var previous = pending;
        pending = (lord, pawn, reason);
        try { lord.RemovePawn(pawn); }
        finally { pending = previous; }
    }

    private static PawnLostCondition? TakeReason(Lord lord, Pawn pawn)
    {
        if (pending is not { } next || next.Lord != lord || next.Pawn != pawn) return null;
        pending = null;
        return next.Reason;
    }

    private static void Joined(Lord lord, Pawn pawn) => LordMembershipObservation.Record(lord, pawn, true, null);

    private static bool RemovedFromList(bool removed, Lord lord, Pawn pawn)
    {
        // 已登记成员必须双向一致。单侧移除或只有反向引用时不可算作一次正常离队。
        if (pawn != null && removed != (pawn.GetLord() == lord)) LordMembershipObservation.MarkGap(lord, pawn);
        return removed;
    }

    private static void Left(bool removed, Lord lord, Pawn pawn, PawnLostCondition? reason)
    {
        if (removed) LordMembershipObservation.Record(lord, pawn, false, reason);
    }

    private static Lord CheckBulkOwner(Pawn pawn, Lord actual, Lord expected)
    {
        if (actual != expected) LordMembershipObservation.MarkGap(expected, pawn);
        return actual;
    }

    private static void BulkLeft(Pawn pawn, Lord lord) => LordMembershipObservation.Record(lord, pawn, false, null);

    private static void Pruned(int count, Lord lord)
    {
        if (count > 0) LordMembershipObservation.MarkGap(lord);
    }

    private static CodeInstruction Call(string name) => new(OpCodes.Call, AccessTools.Method(typeof(LordMembershipPatches), name));

    // 仅在核实了实际写入点的版本上开放订阅。签名或指令形状变化时保留原方法。
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions,
        MethodBase original, ILGenerator generator)
    {
        var code = instructions.ToList();
        Interlocked.Increment(ref generation);
        lock (Verified) Verified.Remove(original);
        if (original == Add)
        {
            int write = code.FindIndex(i => i.StoresField(Owner));
            if (write < 6 || code.Count(i => i.StoresField(Owner)) != 1 ||
                !code[write - 1].IsLdarg(0) || !code[write - 2].IsLdarg(1) ||
                !code[write - 3].Calls(AccessTools.Method(typeof(List<Pawn>), "Add")) ||
                !code[write - 4].IsLdarg(1) || !code[write - 5].LoadsField(Members) || !code[write - 6].IsLdarg(0))
                return code;
            code.InsertRange(write + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldarg_1), Call(nameof(Joined)) });
        }
        else if (original == Remove)
        {
            var listRemove = AccessTools.Method(typeof(List<Pawn>), "Remove");
            int take = code.FindIndex(i => i.Calls(listRemove));
            int clear = code.FindIndex(i => i.StoresField(Owner));
            if (take < 3 || clear <= take + 1 || take + 1 >= code.Count || code.Count(i => i.Calls(listRemove)) != 1 ||
                code[take + 1].opcode != OpCodes.Pop || !code[take - 1].IsLdarg(1) ||
                !code[take - 2].LoadsField(Members) || !code[take - 3].IsLdarg(0) ||
                code.Count(i => i.StoresField(Owner)) != 1 || code[clear - 1].opcode != OpCodes.Ldnull ||
                !code[clear - 2].IsLdarg(1)) return code;

            var removed = generator.DeclareLocal(typeof(bool));
            var reason = generator.DeclareLocal(typeof(PawnLostCondition?));
            code.InsertRange(clear + 1, new[] { new CodeInstruction(OpCodes.Ldloc, removed), new(OpCodes.Ldarg_0),
                new(OpCodes.Ldarg_1), new(OpCodes.Ldloc, reason), Call(nameof(Left)) });
            code[take + 1].opcode = OpCodes.Stloc;
            code[take + 1].operand = removed;
            code.InsertRange(take + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0),
                new(OpCodes.Ldarg_1), Call(nameof(RemovedFromList)) });
            code.InsertRange(0, new[] { new CodeInstruction(OpCodes.Ldarg_0), new(OpCodes.Ldarg_1),
                Call(nameof(TakeReason)), new(OpCodes.Stloc, reason) });
        }
        else if (original == Notify)
        {
            int call = code.FindIndex(i => i.Calls(Remove));
            if (call < 2 || code.Count(i => i.Calls(Remove)) != 1 || !code[call - 1].IsLdarg(1) ||
                !code[call - 2].IsLdarg(0)) return code;
            code.Insert(call, new CodeInstruction(OpCodes.Ldarg_2).MoveLabelsFrom(code[call]));
            code[call + 1].opcode = OpCodes.Call;
            code[call + 1].operand = AccessTools.Method(typeof(LordMembershipPatches), nameof(RemoveForReason));
        }
        else if (original == Expose)
        {
            var prune = AccessTools.Method(typeof(List<Pawn>), "RemoveAll");
            var calls = Enumerable.Range(0, code.Count).Where(i => code[i].Calls(prune)).Reverse().ToArray();
            if (calls.Length != 2) return code;
            foreach (int index in calls)
                code.InsertRange(index + 1, new[] { new CodeInstruction(OpCodes.Dup), new(OpCodes.Ldarg_0), Call(nameof(Pruned)) });
        }
        else if (original == Cleanup || original == RemoveAll)
        {
            int check = code.FindIndex(i => i.LoadsField(Owner));
            int clear = code.FindIndex(i => i.StoresField(Owner));
            if (check < 0 || clear < check + 4 || code.Count(i => i.LoadsField(Owner)) != 1 ||
                code.Count(i => i.StoresField(Owner)) != 1 || !code[check + 1].IsLdarg(0) ||
                (code[check + 2].opcode != OpCodes.Bne_Un && code[check + 2].opcode != OpCodes.Bne_Un_S) ||
                code[clear - 1].opcode != OpCodes.Ldnull) return code;
            // 批量操作中可能有嵌套的工作回调。在每次真正解除反向关系时保留那个 Pawn。
            code.InsertRange(clear + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0), Call(nameof(BulkLeft)) });
            code.Insert(clear - 1, new CodeInstruction(OpCodes.Dup).MoveLabelsFrom(code[clear - 1]));
            code.InsertRange(check + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0), Call(nameof(CheckBulkOwner)) });
            code.Insert(check, new CodeInstruction(OpCodes.Dup).MoveLabelsFrom(code[check]));
        }
        else return code;

        lock (Verified) Verified.Add(original);
        return code;
    }
}
