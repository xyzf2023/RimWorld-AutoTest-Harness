using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

internal static class Program
{
    internal static readonly List<string> Checks = new();
    internal static readonly Dictionary<string, JsonElement> Samples = new();
    internal static readonly Dictionary<string, JsonElement> SceneSamples = new();
    internal static readonly Dictionary<string, string> Rejections = new();

    internal static void Check(string name, bool condition)
    {
        if (!condition) throw new InvalidOperationException("断言未通过：" + name);
        Checks.Add(name);
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static int Main(string[] args)
    {
        if (args.Length < 4 || args.Skip(4).Any(a => a != "-NoFileLog" && !a.StartsWith("-savedatafolder=", StringComparison.Ordinal)))
            throw new ArgumentException("参数为游戏引用目录、Harmony DLL、候选 Core DLL、新报告路径。");
        string gameDir = Path.GetFullPath(args[0]), harmony = Path.GetFullPath(args[1]), core = Path.GetFullPath(args[2]);
        string gameDll = Path.Combine(gameDir, "Assembly-CSharp.dll");
        string version = File.ReadAllText(Path.Combine(gameDir, "Version.txt")).Trim();
        Version assemblyVersion = AssemblyName.GetAssemblyName(gameDll).Version;
        string gameSha256 = Hash(gameDll);
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            string path = name.Name == "0Harmony" ? harmony : Path.Combine(gameDir, name.Name + ".dll");
            return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
        };
        using var report = new FileStream(args[3], FileMode.CreateNew, FileAccess.Write);
        string error = null;
        try
        {
            Check("Steam 1.7.5014 rev1195", version == "1.7.5014 rev1195" &&
                assemblyVersion == new Version(1, 7, 9819, 35854) &&
                gameSha256 == "11D7C9FAF52BE22933DA840D906B1AF7B48F7EA574A886C045B1FB12BD366124");
            Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(core));
        }
        catch (Exception ex) { error = ex.ToString(); Console.Error.WriteLine(error); }
        JsonSerializer.Serialize(report, new { gameStarted = false, version, assemblyVersion = assemblyVersion.ToString(),
            scope = "In-memory maps, registered ThingDefs, storage cells and stacks. Vanilla ResourceCounterTick, UpdateResourceCounts and rot filter. Simulated tick/relocation/rot progress; cache writes only in fault injection. Fixed display labels for scene sampling.",
            gameSha256, coreSha256 = Hash(core), checks = Checks, samples = Samples, sceneSamples = SceneSamples,
            rejections = Rejections, error }, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine($"{Checks.Count} checks passed, {Samples.Count} resource samples, {SceneSamples.Count} scene samples");
        return error == null ? 0 : 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(Assembly core) => ResourceFixture.Run(core);
}
