using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

internal static class Program
{
    internal static readonly List<string> Checks = new();
    internal static readonly Dictionary<string, JsonElement> Samples = new();
    internal static readonly Dictionary<string, string> Rejections = new();

    internal static void Check(string label, bool passed)
    {
        if (!passed) throw new InvalidOperationException("Failed: " + label);
        Checks.Add(label);
    }

    private static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static int Main(string[] args)
    {
        if (args.Length < 4 || args.Skip(4).Any(a => a != "-NoFileLog" && !a.StartsWith("-savedatafolder=", StringComparison.Ordinal)))
            throw new ArgumentException("Expected game reference directory, Harmony DLL, Core DLL and new report path.");
        var gameDir = Path.GetFullPath(args[0]);
        var harmony = Path.GetFullPath(args[1]);
        var candidate = Path.GetFullPath(args[2]);
        var gameDll = Path.Combine(gameDir, "Assembly-CSharp.dll");
        var version = File.ReadAllText(Path.Combine(gameDir, "Version.txt")).Trim();
        var assemblyVersion = AssemblyName.GetAssemblyName(gameDll).Version;
        var gameSha256 = Hash(gameDll);
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            string dependency = name.Name == "0Harmony" ? harmony : Path.Combine(gameDir, name.Name + ".dll");
            return File.Exists(dependency) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(dependency) : null;
        };
        using var output = new FileStream(args[3], FileMode.CreateNew, FileAccess.Write);
        string error = null;
        try
        {
            Check("Steam 1.7.5014 rev1195 references", version == "1.7.5014 rev1195" &&
                assemblyVersion == new Version(1, 7, 9819, 35854) &&
                gameSha256 == "11D7C9FAF52BE22933DA840D906B1AF7B48F7EA574A886C045B1FB12BD366124");
            Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate));
        }
        catch (Exception ex) { error = ex.ToString(); Console.Error.WriteLine(error); }
        var result = new { scope = "In-memory BillStack operations and production native catalog. Reconstructed Game, no Scribe load.",
            gameStarted = false, version, assemblyVersion = assemblyVersion.ToString(), gameSha256, coreSha256 = Hash(candidate),
            checks = Checks, samples = Samples, rejections = Rejections, error };
        JsonSerializer.Serialize(output, result, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine($"{Checks.Count} checks passed, {Samples.Count} samples");
        return error == null ? 0 : 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(Assembly candidate) => BillFixture.Run(candidate);
}
