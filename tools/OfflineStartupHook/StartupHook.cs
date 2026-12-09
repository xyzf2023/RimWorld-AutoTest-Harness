using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;

// .NET 在游戏入口点执行前调用全局类型的 Initialize。
internal static class StartupHook
{
    private const string HookVariable = "DOTNET_STARTUP_HOOKS";
    private const string HarmonyVariable = "RATH_OFFLINE_HARMONY";
    private const string ReadyVariable = "RATH_OFFLINE_READY";
    private const string ModsVariable = "RATH_OFFLINE_MODS";
    private const string SteamManagerType = "Verse.Steam.SteamManager";
    private const string SteamInitMethod = "InitIfNeeded";
    private static Action? publishReady;

    public static void Initialize()
    {
        if (!string.Equals(Path.GetFileName(Environment.ProcessPath), "RimWorld.exe", StringComparison.OrdinalIgnoreCase))
            return;

        string? readyPath = null;
        try
        {
            string? configuredReady = TakeEnvironmentVariable(ReadyVariable);
            string? configuredMods = TakeEnvironmentVariable(ModsVariable);
            string? configuredHarmony = TakeEnvironmentVariable(HarmonyVariable);
            RemoveInheritedHook();

            readyPath = RequireAbsolutePath(configuredReady, ReadyVariable);
            string runDirectory = Path.GetDirectoryName(readyPath)
                ?? throw new InvalidOperationException("离线证据必须位于运行目录内。");
            string modsPath = RequireAbsolutePath(configuredMods, ModsVariable);
            if (!SamePath(modsPath, Path.Combine(runDirectory, "OfflineMods")) || !Directory.Exists(modsPath))
                throw new InvalidOperationException($"离线 MOD 目录不存在或不在本次运行目录内：{modsPath}");

            ObserveTerminatingOutOfMemory(runDirectory);
            string harmonyPath = RequireAbsolutePath(configuredHarmony, HarmonyVariable);
            if (!harmonyPath.StartsWith(modsPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                !SamePath(Path.GetFileName(harmonyPath), "0Harmony.dll"))
                throw new InvalidOperationException($"Harmony 必须来自本次运行的离线 MOD 目录：{harmonyPath}");

            Assembly? entry = Assembly.GetEntryAssembly();
            if (entry?.GetName().Name != "RimWorld" || entry.EntryPoint?.DeclaringType?.FullName != "RimWorldWaylith.Program" ||
                !SamePath(entry.Location, Path.Combine(AppContext.BaseDirectory, "RimWorld.dll")))
                throw new InvalidOperationException("离线启动钩子要求 RimWorld 1.7 的 Waylith 入口点。");

            Assembly verse = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("Assembly-CSharp"));
            if (!SamePath(verse.Location, Path.Combine(AppContext.BaseDirectory, "Assembly-CSharp.dll")))
                throw new InvalidOperationException($"游戏程序集不在当前安装目录内：{verse.Location}");

            Type steamManager = verse.GetType(SteamManagerType, throwOnError: true)!;
            MethodInfo? steamInit = steamManager.GetMethod(SteamInitMethod, BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
            PropertyInfo? initialized = steamManager.GetProperty("Initialized", BindingFlags.Public | BindingFlags.Static);
            if (steamInit?.ReturnType != typeof(void) || initialized?.PropertyType != typeof(bool))
                throw new MissingMemberException(SteamManagerType, SteamInitMethod + "/Initialized");
            EnsureSteamUninitialized(initialized);

            Type filePaths = verse.GetType("Verse.GenFilePaths", throwOnError: true)!;
            FieldInfo? modsFolder = filePaths.GetField("modsFolderPath", BindingFlags.NonPublic | BindingFlags.Static);
            PropertyInfo? modsFolderPath = filePaths.GetProperty("ModsFolderPath", BindingFlags.Public | BindingFlags.Static);
            if (modsFolder?.FieldType != typeof(string) || modsFolderPath?.PropertyType != typeof(string))
                throw new MissingMemberException(filePaths.FullName, "modsFolderPath/ModsFolderPath");

            // 预置本地 MOD 路径缓存，避免游戏读取安装目录的 Mods。
            modsFolder.SetValue(null, modsPath);
            publishReady = () => ReportFirstSkip(readyPath, harmonyPath, modsPath, initialized, modsFolderPath);
            PatchSteamInit(steamInit, harmonyPath);
        }
        catch (Exception error)
        {
            Abort(error, readyPath);
        }
    }

    private static void ObserveTerminatingOutOfMemory(string runDirectory)
    {
        try
        {
            using Process process = Process.GetCurrentProcess();
            string destination = Path.Combine(runDirectory, "GameTermination.json");
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            // 提前准备回执字节和路径，降低耗尽内存时写证据需要的分配量。
            byte[] record = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1,
                runId = Path.GetFileName(runDirectory),
                gamePid = process.Id,
                processStartTimeUtc = process.StartTime.ToUniversalTime().ToString("O"),
                source = "AppDomain.UnhandledException",
                isTerminating = true,
                exceptionType = typeof(OutOfMemoryException).FullName
            });
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                try
                {
                    if (!args.IsTerminating || args.ExceptionObject is not Exception error) return;
                    // 仅剥去标准调用和类型初始化包装，其他异常中的任意历史原因不能证明退出原因。
                    while ((error is TargetInvocationException || error is TypeInitializationException) && error.InnerException is Exception inner)
                        error = inner;
                    if (error.GetType() != typeof(OutOfMemoryException)) return;
                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        stream.Write(record);
                    File.Move(temporary, destination);
                }
                catch (Exception) { /* 无法发布时保留运行时原有的终止行为。 */ }
            };
        }
        catch (Exception) { /* 诊断不可用时继续原有的游戏加载流程。 */ }
    }

    private static void PatchSteamInit(MethodInfo steamInit, string harmonyPath)
    {
        // 与游戏的 MOD 加载器使用相同路径和 Assembly.LoadFrom，让后续 MOD 共享同一 Harmony 实例。
        Assembly harmonyAssembly = Assembly.LoadFrom(harmonyPath);
        if (harmonyAssembly.GetName().Name != "0Harmony" || !SamePath(harmonyAssembly.Location, harmonyPath) ||
            AssemblyLoadContext.GetLoadContext(harmonyAssembly) != AssemblyLoadContext.Default)
            throw new InvalidOperationException($"未从选定路径加载 Harmony：{harmonyAssembly.Location}");

        Type harmonyType = harmonyAssembly.GetType("HarmonyLib.Harmony", throwOnError: true)!;
        Type harmonyMethodType = harmonyAssembly.GetType("HarmonyLib.HarmonyMethod", throwOnError: true)!;
        MethodInfo patch = harmonyType.GetMethod("Patch", new[]
        {
            typeof(MethodBase), harmonyMethodType, harmonyMethodType, harmonyMethodType, harmonyMethodType
        }) ?? throw new MissingMethodException(harmonyType.FullName, "Patch");
        MethodInfo prefix = typeof(StartupHook).GetMethod(nameof(SkipSteamInit), BindingFlags.NonPublic | BindingFlags.Static)!;
        object harmony = Activator.CreateInstance(harmonyType, "xyzf.rimworldautotestharness.offline")!;
        object harmonyPrefix = Activator.CreateInstance(harmonyMethodType, prefix)!;
        if (patch.Invoke(harmony, new[] { steamInit, harmonyPrefix, null, null, null }) is not MethodInfo)
            throw new InvalidOperationException("Harmony 未返回 Steam 初始化的替代方法。");
    }

    private static bool SkipSteamInit()
    {
        Interlocked.Exchange(ref publishReady, null)?.Invoke();
        return false;
    }

    private static void ReportFirstSkip(string readyPath, string harmonyPath, string modsPath, PropertyInfo initialized, PropertyInfo modsFolderPath)
    {
        try
        {
            EnsureSteamUninitialized(initialized);
            if (modsFolderPath.GetValue(null) is not string actualModsPath || !SamePath(actualModsPath, modsPath))
                throw new InvalidOperationException("游戏未使用本次运行的离线 MOD 目录。");

            // 只有游戏实际进入跳过 Steam 的前缀后，才向启动器发布成功证据。
            PublishJson(readyPath, new
            {
                status = "steam-init-skipped",
                processId = Environment.ProcessId,
                target = SteamManagerType + "." + SteamInitMethod,
                steamInitialized = false,
                harmonyPath,
                modsPath = actualModsPath
            });
        }
        catch (Exception error)
        {
            Abort(error, readyPath);
        }
    }

    private static void EnsureSteamUninitialized(PropertyInfo initialized)
    {
        if (initialized.GetValue(null) is not false)
            throw new InvalidOperationException("Steam 已在离线启动钩子生效前初始化。");
    }

    private static void RemoveInheritedHook()
    {
        string? configured = Environment.GetEnvironmentVariable(HookVariable);
        if (configured is null)
            return;

        Assembly current = typeof(StartupHook).Assembly;
        string[] remaining = configured.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(path => !SamePath(path, current.GetName().Name) &&
                (!Path.IsPathFullyQualified(path) || !SamePath(Path.GetFullPath(path), current.Location)))
            .ToArray();
        Environment.SetEnvironmentVariable(HookVariable, remaining.Length == 0 ? null : string.Join(Path.PathSeparator, remaining));
    }

    private static string? TakeEnvironmentVariable(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, null);
        return value;
    }

    private static string RequireAbsolutePath(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value))
            throw new InvalidOperationException($"{name} 必须是绝对路径。");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
    }

    private static bool SamePath(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static void PublishJson<T>(string path, T payload)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(stream, payload);
        File.Move(temporary, path);
    }

    private static void Abort(Exception error, string? readyPath)
    {
        try
        {
            if (readyPath is not null)
            {
                try
                {
                    PublishJson(readyPath + ".error", new { status = "error", processId = Environment.ProcessId, error = error.ToString() });
                }
                catch (Exception writeError)
                {
                    Console.Error.WriteLine(writeError);
                }
            }
            Console.Error.WriteLine(error);
        }
        finally
        {
            // 启动失败直接退出，避免回退到 Steam 在线启动路径。
            Environment.Exit(170);
        }
    }
}
