using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using HarmonyLib;
using Verse;
using DamageResult = Verse.DamageWorker.DamageResult;

internal static class Program
{
    private static readonly List<string> Checks = new();

    private static void Main(string[] args)
    {
        if (args.Length != 4) throw new ArgumentException("Expected game reference directory, Harmony DLL, candidate DLL and output JSON.");
        string gameDir = Path.GetFullPath(args[0]), harmony = Path.GetFullPath(args[1]), candidate = Path.GetFullPath(args[2]);
        string gameDll = Path.Combine(gameDir, "Assembly-CSharp.dll");
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            string path = name.Name == "0Harmony" ? harmony : Path.Combine(gameDir, name.Name + ".dll");
            return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
        };
        string error = null;
        try { Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate)); }
        catch (Exception ex) { error = ex.ToString(); throw; }
        finally
        {
            string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            var report = new { scope = "offline real TakeDamage + production observation patches + fixture worker / capture sink",
                gameStarted = false, version = File.ReadAllText(Path.Combine(gameDir, "Version.txt")).Trim(),
                gameSha256 = Hash(gameDll), harmonySha256 = Hash(harmony), candidateSha256 = Hash(candidate),
                checks = Checks, rows = Capture.Rows, error };
            File.WriteAllText(args[3], JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static void Check(string name, bool pass)
    {
        if (!pass) throw new InvalidOperationException("Failed: " + name);
        Checks.Add(name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(Assembly candidate)
    {
        var observer = candidate.GetType("RimWorldAutoTestHarness.Tools.Observation.TargetDamageObservation", true);
        var patch = candidate.GetType("RimWorldAutoTestHarness.Tools.Observation.TargetDamagePatches", true);
        var harmony = new Harmony("offline.target.damage.dispatch");
        var take = AccessTools.Method(typeof(Thing), nameof(Thing.TakeDamage));
        // 进程内只替换入账和结账接收端。伤害本体、虚调用与观测探针均走实际程序集。
        harmony.Patch(AccessTools.Method(observer, "Enter"), prefix: new HarmonyMethod(typeof(Capture), nameof(Capture.Enter)));
        harmony.Patch(AccessTools.Method(observer, "Complete"), prefix: new HarmonyMethod(typeof(Capture), nameof(Capture.Complete)));
        harmony.CreateClassProcessor(patch).Patch();
        Check("production patch installed", (bool)AccessTools.Property(patch, "Installed").GetValue(null));
        var def = (DamageDef)RuntimeHelpers.GetUninitializedObject(typeof(DamageDef));
        def.defName = "FixtureDamage";
        def.workerClass = typeof(FixtureWorker);
        var source = FixtureTarget.Make(5);
        var target = FixtureTarget.Make(11);
        DamageResult Hit(FixtureTarget victim, float requested, Thing from = null)
            => victim.TakeDamage(new DamageInfo(def, requested, angle: 0f, instigator: from));
        bool Last(int targetId, string branch, float? returned) =>
            Capture.Rows.Last() is var row && row.Target == targetId && row.Branch == branch && row.Returned == returned;

        var hit = Hit(target, 30f, source);
        Check("worker positive return differs from nominal request", Last(11, "applied", 4f) && hit.totalDamageDealt == 4f
            && Capture.Rows.Last().Requested == 30f && Capture.Rows.Last().Instigator == 5 && target.PreCalls == 1 && target.WorkerCalls == 1);
        Hit(target, 10f, source);
        Check("destroyed target skips subsequent worker", Last(11, "destroyed", 0f) && target.WorkerCalls == 1);
        target = FixtureTarget.Make(12);
        Hit(target, 0f);
        Check("zero input skips pre-apply and worker", Last(12, "zeroInput", 0f) && target.PreCalls == 0 && target.WorkerCalls == 0);
        target.Absorb = true;
        Hit(target, 30f);
        Check("pre-apply absorbed returns zero without worker", Last(12, "absorbed", 0f) && target.PreCalls == 1 && target.WorkerCalls == 0);
        target.Absorb = false;
        target.Actual = 0f;
        Hit(target, 30f);
        Check("worker can return zero independently of absorption", Last(12, "applied", 0f) && target.WorkerCalls == 1);

        target = FixtureTarget.Make(13);
        var nested = FixtureTarget.Make(14);
        nested.Absorb = true;
        target.Nested = () => Hit(nested, 7f, source);
        Hit(target, 20f);
        var outer = Capture.Rows[^2];
        var inner = Capture.Rows[^1];
        Check("nested calls retain distinct tokens, entry and exit order", outer.Target == 13 && outer.Branch == "applied"
            && outer.Returned == 4 && inner.Target == 14 && inner.Branch == "absorbed" && inner.Completed < outer.Completed);
        target = FixtureTarget.Make(15);
        target.Throw = true;
        bool threw = false;
        try { Hit(target, 3f); } catch (ArithmeticException) { threw = true; }
        Check("exception propagates with unknown outcome", threw && Last(15, "gap", null));

        harmony.Patch(take, prefix: new HarmonyMethod(typeof(Capture), nameof(Capture.Skip)));
        Check("production coverage still first after skip patch", (bool)AccessTools.Property(patch, "Installed").GetValue(null));
        target = FixtureTarget.Make(16);
        target.Skip = true;
        var skipped = Hit(target, 3f);
        Check("skipped original cannot prove an outcome", Last(16, "skipped", null) && skipped == null && target.PreCalls == 0);
        target.Skip = false;
        Hit(target, 5f);
        Check("next call recovers after exception and bypass", Last(16, "applied", 4f));

        harmony.Patch(take, prefix: new HarmonyMethod(typeof(Capture), nameof(Capture.Redirect)) { priority = Priority.High });
        var generation = AccessTools.Property(patch, "Generation");
        var receiver = FixtureTarget.Make(18);
        target = FixtureTarget.Make(17);
        target.RedirectTo = receiver;
        long before = (long)generation.GetValue(null);
        Hit(target, 9f);
        Check("changed receiver invalidates coverage and original target attribution", Last(17, "gap", null)
            && receiver.WorkerCalls == 1 && target.WorkerCalls == 0 && (long)generation.GetValue(null) > before);
        target.CaptureEntry = false;
        target.RedirectTo = FixtureTarget.Make(19);
        before = (long)generation.GetValue(null);
        int rows = Capture.Rows.Count;
        Hit(target, 9f);
        Check("redirect from untracked caller can never prove absence on actual receiver", Capture.Rows.Count == rows
            && target.RedirectTo.WorkerCalls == 1 && (long)generation.GetValue(null) > before);
        target.RedirectTo = FixtureTarget.Make(20);
        target.RedirectTo.Throw = true;
        before = (long)generation.GetValue(null);
        threw = false;
        try { Hit(target, 9f); } catch (ArithmeticException) { threw = true; }
        Check("exception after redirect still invalidates actual receiver coverage", threw && target.RedirectTo.PreCalls == 1
            && Capture.Rows.Count == rows && (long)generation.GetValue(null) > before);
        target.RedirectTo.Skip = true;
        before = (long)generation.GetValue(null);
        skipped = Hit(target, 9f);
        Check("skipped original after redirect still invalidates coverage", skipped == null && target.RedirectTo.PreCalls == 1
            && Capture.Rows.Count == rows && (long)generation.GetValue(null) > before);
    }
}

internal sealed class CaptureRow
{
    public int Target { get; init; }
    public int? Instigator { get; init; }
    public float Requested { get; init; }
    public string Branch { get; set; }
    public float? Returned { get; set; }
    public int Completed { get; set; }
}

internal static class Capture
{
    internal static readonly List<CaptureRow> Rows = new();
    private static int completed;

    public static bool Enter(Thing target, DamageInfo request, ref object __result)
    {
        if (!((FixtureTarget)target).CaptureEntry)
        {
            __result = null;
            return false;
        }
        var row = new CaptureRow { Target = target.thingIDNumber, Instigator = request.Instigator?.thingIDNumber, Requested = request.Amount };
        Rows.Add(row);
        __result = row;
        return false;
    }

    public static bool Complete(object token, string branch, float? returnedAmount)
    {
        var row = (CaptureRow)token;
        row.Branch = branch;
        row.Returned = returnedAmount;
        row.Completed = ++completed;
        return false;
    }

    public static bool Skip(Thing __instance) => !((FixtureTarget)__instance).Skip;
    public static void Redirect(ref Thing __instance)
    {
        if (__instance is FixtureTarget { RedirectTo: { } replacement }) __instance = replacement;
    }
}

internal sealed class FixtureTarget : Thing
{
    private static readonly FieldInfo MapState = AccessTools.Field(typeof(Thing), "mapIndexOrState");
    public bool Absorb, Throw, Skip, CaptureEntry;
    public float Actual;
    public int PreCalls, WorkerCalls;
    public Action Nested;
    public FixtureTarget RedirectTo;

    public static FixtureTarget Make(int id)
    {
        var target = (FixtureTarget)RuntimeHelpers.GetUninitializedObject(typeof(FixtureTarget));
        MapState.SetValue(target, (sbyte)-1);
        target.def = (ThingDef)RuntimeHelpers.GetUninitializedObject(typeof(ThingDef));
        target.thingIDNumber = id;
        target.Actual = 4f;
        target.CaptureEntry = true;
        return target;
    }

    public override void PreApplyDamage(ref DamageInfo dinfo, out bool absorbed)
    {
        PreCalls++;
        absorbed = Absorb;
        Nested?.Invoke();
        if (Throw) throw new ArithmeticException("fixture");
    }

    // 夹具限定为结算即销毁的未生成目标，使后续原版判定跳过依赖游戏环境的易燃属性。
    public void MarkDestroyed() => MapState.SetValue(this, (sbyte)-2);
}

public sealed class FixtureWorker : DamageWorker
{
    public override DamageResult Apply(DamageInfo dinfo, Thing victim)
    {
        var target = (FixtureTarget)victim;
        target.WorkerCalls++;
        target.MarkDestroyed();
        return new DamageResult { totalDamageDealt = target.Actual };
    }
}
