using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

internal static class Program
{
    private const string AssemblyHash = "11D7C9FAF52BE22933DA840D906B1AF7B48F7EA574A886C045B1FB12BD366124";
    internal static readonly List<string> Checks = new();
    internal static readonly Dictionary<string, JsonElement> Receipts = new();

    private static string Sha256(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    internal static void Check(string name, bool condition)
    {
        if (!condition) throw new InvalidOperationException(name);
        Checks.Add(name);
    }

    private static void Main(string[] args)
    {
        if (args.Length < 4 || args.Skip(4).Any(a => !a.StartsWith("-savedatafolder=", StringComparison.Ordinal) && a != "-NoFileLog"))
            throw new ArgumentException("Expected game reference directory, Harmony DLL, candidate Core DLL, new report path and optional fixture data/log switches.");
        var gameDir = Path.GetFullPath(args[0]);
        var harmony = Path.GetFullPath(args[1]);
        var candidate = Path.GetFullPath(args[2]);
        var gameDll = Path.Combine(gameDir, "Assembly-CSharp.dll");
        var gameHash = Sha256(gameDll);
        var version = File.ReadAllText(Path.Combine(gameDir, "Version.txt")).Trim();
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            var path = name.Name == "0Harmony" ? harmony : Path.Combine(gameDir, name.Name + ".dll");
            return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
        };
        using var output = new FileStream(args[3], FileMode.CreateNew, FileAccess.Write);
        string error = null;
        try
        {
            Check("real reference build", version == "1.7.5014 rev1195" && gameHash == AssemblyHash &&
                AssemblyName.GetAssemblyName(gameDll).Version == new Version(1, 7, 9819, 35854));
            Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate));
        }
        catch (Exception ex)
        {
            error = ex.ToString();
            throw;
        }
        finally
        {
            var report = new { scope = "1.7 native button entry and production Harness in an offline in-memory UI fixture",
                gameStarted = false, rendered = false, version, gameHash, candidateSha256 = Sha256(candidate), harmonySha256 = Sha256(harmony),
                checks = Checks, receipts = Receipts, error };
            JsonSerializer.Serialize(output, report, new JsonSerializerOptions { WriteIndented = true });
            Console.WriteLine($"{Checks.Count} checks, {Receipts.Count} receipts.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(Assembly candidate) => Acceptance.Run(candidate);
}
