using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

internal static class Program
{
    internal static readonly List<string> Checks = new();
    internal static readonly Dictionary<string, JsonElement> Samples = new();

    internal static void Check(string label, bool passed)
    {
        if (!passed) throw new InvalidOperationException("Failed: " + label);
        Checks.Add(label);
    }

    internal static void Reject(string label, Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
            if (ex is ArgumentException or InvalidOperationException or KeyNotFoundException ||
                ex.GetType().Name is "TestPlanException" or "SemanticException")
            {
                Checks.Add(label);
                return;
            }
            throw;
        }
        throw new InvalidOperationException("Unexpected success: " + label);
    }

    private static int Main(string[] args)
    {
        if (args.Length != 5) throw new ArgumentException("Expected offline game references, Harmony DLL, Core DLL, Controller DLL and a new report path.");
        string[] paths = args.Select(Path.GetFullPath).ToArray();
        string game = paths[0], harmony = paths[1], core = paths[2], controller = paths[3];
        foreach (var file in new[] { Path.Combine(game, "Assembly-CSharp.dll"), Path.Combine(game, "Version.txt"), harmony, core, controller })
            if (!File.Exists(file)) throw new FileNotFoundException("Missing offline fixture input.", file);
        using var report = new FileStream(paths[4], FileMode.CreateNew, FileAccess.Write);
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            string path = name.Name == "0Harmony" ? harmony : Path.Combine(game, name.Name + ".dll");
            return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
        };
        string error = null;
        try { Run(core, controller); }
        catch (Exception ex) { error = ex.ToString(); Console.Error.WriteLine(error); }
        string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        var result = new
        {
            scope = "In-memory 1.7 PowerNet registrations and production native tool / Controller; no game loop, pool or IPC",
            gameStarted = false, gameVersion = File.ReadAllText(Path.Combine(game, "Version.txt")).Trim(),
            gameSha256 = Hash(Path.Combine(game, "Assembly-CSharp.dll")), coreSha256 = Hash(core),
            controllerSha256 = Hash(controller), checks = Checks, samples = Samples, error
        };
        JsonSerializer.Serialize(report, result, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine($"{Checks.Count} checks passed, {Samples.Count} samples");
        return error == null ? 0 : 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string core, string controller)
    {
        PowerFixture.Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(core));
        ControllerChecks.Run(AssemblyLoadContext.Default.LoadFromAssemblyPath(controller), Samples);
    }
}
