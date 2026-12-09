using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

internal static class Program
{
    internal static readonly List<string> Checks = new();
    internal static readonly Dictionary<string, object> Intervals = new();
    internal static readonly Dictionary<string, string> Rejections = new();
    internal static JsonElement? QuestSnapshot;

    internal static void Check(string name, bool condition)
    {
        if (!condition) throw new InvalidOperationException("断言未通过：" + name);
        Checks.Add(name);
    }

    internal static void Reject(string name, Action action)
    {
        try { action(); }
        catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException or InvalidOperationException)
        {
            Rejections.Add(name, ex.InnerException.Message);
            Checks.Add(name);
            return;
        }
        throw new InvalidOperationException("预期拒绝：" + name);
    }

    private static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static int Main(string[] args)
    {
        if (args.Length != 6 || args[4] != "-NoFileLog" ||
            !args[5].StartsWith("-savedatafolder=", StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(args[5]["-savedatafolder=".Length..]))
            throw new ArgumentException("依次传入 Steam 目录、Harmony DLL、Core DLL、新报告路径、-NoFileLog 和隔离的 -savedatafolder=<绝对路径>。");
        string game = Path.GetFullPath(args[0]), harmony = Path.GetFullPath(args[1]), core = Path.GetFullPath(args[2]);
        string gameDll = Path.Combine(game, "Assembly-CSharp.dll");
        string gameSha256 = Hash(gameDll), version = File.ReadAllText(Path.Combine(game, "Version.txt")).Trim();
        var assemblyVersion = AssemblyName.GetAssemblyName(gameDll).Version.ToString();
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            string path = name.Name == "0Harmony" ? harmony : Path.Combine(game, name.Name + ".dll");
            return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
        };
        using var report = new FileStream(args[3], FileMode.CreateNew, FileAccess.Write);
        string error = null;
        try
        {
            Check("Steam 1.7.5014 rev1195", version == "1.7.5014 rev1195" && assemblyVersion == "1.7.9819.35854" &&
                gameSha256 == "11D7C9FAF52BE22933DA840D906B1AF7B48F7EA574A886C045B1FB12BD366124");
            Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(core));
        }
        catch (Exception ex) { error = ex.ToString(); Console.Error.WriteLine(error); }
        JsonSerializer.Serialize(report, new { gameStarted = false, version, assemblyVersion, gameSha256,
            coreSha256 = Hash(core), harmonySha256 = Hash(harmony), checks = Checks,
            questSnapshot = QuestSnapshot, intervals = Intervals, rejections = Rejections, error }, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine($"{Checks.Count} checks passed, {Intervals.Count} intervals, {Rejections.Count} expected rejections.");
        return error == null ? 0 : 1;
    }

    // 延迟加载游戏类型，确保加载器先绑定到本轮指定的程序集。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(Assembly core) => SignalFixture.Run(core);
}
