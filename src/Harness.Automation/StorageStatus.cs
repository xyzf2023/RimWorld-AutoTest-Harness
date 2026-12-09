using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RimWorldAutoTestHarness.Automation;

// 与启动器共用存储契约；状态读取不创建目录或写入探针。
internal sealed class StorageStatus(string repoRoot)
{
    internal sealed record Configuration(string DataRoot, string RunsRoot, string VolumeId, string StoreId, bool Local);
    internal sealed record RuntimeModeInfo(
        string ExecutionMode,
        bool IsConfigured,
        string RimWorldPath,
        string LightweightDataRoot,
        string LightweightRunsRoot,
        int MaxRetainedRuns,
        bool LightweightActive,
        string LightweightActiveRunId,
        string ConfigPath,
        string UpdatedAtUtc);

    internal RuntimeModeInfo GetRuntimeMode()
    {
        string recordsRoot = RecordsRoot();
        string configPath = Path.Combine(recordsRoot, "runtime-mode.json");
        AssertPath(configPath);
        string executionMode = "Standard";
        bool isConfigured = false;
        string savedRimWorld = "";
        string configuredLwRoot = "";
        int maxRetained = 10;
        string updatedAt = "";
        if (File.Exists(configPath))
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(configPath));
            JsonElement root = doc.RootElement;
            string mode = PropertyText(root, "executionMode");
            if (mode is "Standard" or "Lightweight") executionMode = mode;
            isConfigured = true;
            savedRimWorld = PropertyText(root, "rimWorldPath");
            configuredLwRoot = PropertyText(root, "lightweightDataRoot");
            if (int.TryParse(PropertyText(root, "maxRetainedRuns"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int retained) && retained >= 1)
                maxRetained = retained;
            updatedAt = PropertyText(root, "updatedAtUtc");
        }
        string lwRoot = !string.IsNullOrWhiteSpace(configuredLwRoot)
            ? LocalPath(configuredLwRoot)
            : DefaultLightweightDataRoot();
        string lwRunsRoot = Path.Combine(lwRoot, "runs");
        (bool lwActive, string lwRunId) = InspectLightweightActive(Path.Combine(lwRoot, "lightweight-active.json"));
        return new(executionMode, isConfigured, savedRimWorld, lwRoot, lwRunsRoot, maxRetained, lwActive, lwRunId, configPath, updatedAt);
    }

    private string DefaultLightweightDataRoot()
    {
        string? envData = Environment.GetEnvironmentVariable("RATH_DATA_ROOT");
        if (!string.IsNullOrEmpty(envData)) return Path.Combine(LocalPath(envData), "lightweight");
        return Path.GetFullPath(Path.Combine(repoRoot, "runs", "lightweight"));
    }

    private static (bool Active, string RunId) InspectLightweightActive(string activePath)
    {
        if (!File.Exists(activePath)) return (false, "");
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(activePath));
            JsonElement root = doc.RootElement;
            string runId = PropertyText(root, "runId");
            bool workerAlive = IsProcessAlive(PropertyText(root, "workerPid"), PropertyText(root, "workerStartTimeUtc"));
            bool gameAlive = IsProcessAlive(PropertyText(root, "gamePid"), PropertyText(root, "gameStartTimeUtc"));
            return (workerAlive || gameAlive, workerAlive || gameAlive ? runId : "");
        }
        catch { return (false, ""); }
    }

    private static bool IsProcessAlive(string pidText, string startUtcText)
    {
        if (!int.TryParse(pidText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid) || pid <= 0) return false;
        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById(pid);
            if (proc.HasExited) return false;
            if (string.IsNullOrWhiteSpace(startUtcText)) return true;
            if (DateTime.TryParse(startUtcText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime expected))
            {
                return Math.Abs((proc.StartTime.ToUniversalTime() - expected.ToUniversalTime()).TotalSeconds) <= 2.0;
            }
            return true;
        }
        catch { return false; }
    }

    public JsonElement Get(bool writable, string? rimWorldPath, string? executionModeOverride = null)
    {
        string? dataRoot = null, runsRoot = null, recordsRoot = null;
        bool online = false;
        string reason = "", mode = "BoundVolume";
        RuntimeModeInfo runtimeMode = new("Standard", false, "", "", "", 10, false, "", "", "");
        string effectiveMode = "Standard";
        try
        {
            recordsRoot = RecordsRoot();
            runtimeMode = GetRuntimeMode();
            effectiveMode = executionModeOverride is "Standard" or "Lightweight" ? executionModeOverride : runtimeMode.ExecutionMode;
            if (effectiveMode == "Lightweight")
            {
                mode = "Lightweight";
                dataRoot = runtimeMode.LightweightDataRoot;
                runsRoot = runtimeMode.LightweightRunsRoot;
                AssertPath(runsRoot);
                var drive = new DriveInfo(Path.GetPathRoot(dataRoot)!);
                if (!drive.IsReady) throw new InvalidOperationException("[Lightweight] 轻量数据目录所在磁盘不可用：" + dataRoot);
                if (writable)
                {
                    if (drive.AvailableFreeSpace < 256L * 1024 * 1024)
                        throw new InvalidOperationException("[Lightweight] 所在磁盘可用空间不足（至少需要 256 MiB）：" + drive.Name);
                    Directory.CreateDirectory(runsRoot);
                    ProbeWritable(runsRoot);
                    ProbeWritable(recordsRoot);
                }
                online = true;
            }
            else
            {
                Configuration config = GetConfiguration();
                dataRoot = config.DataRoot;
                runsRoot = config.RunsRoot;
                if (config.Local) mode = "LocalDirectory";
                // 启动器在取运行目录时重新读取绑定，避免沿用刚才已变化的配置。
                config = GetConfiguration();
                AssertOnline(config);
                AssertPath(config.RunsRoot);
                if (writable) AssertWritable(config);
                runsRoot = config.RunsRoot;
                online = true;
            }
        }
        catch (Exception ex) { reason = ex.Message; }

        string? gamePath = null, version = null, harmonyPath = null;
        string gameReason = "";
        bool harmonyAvailable = false;
        try
        {
            var candidates = new List<string>();
            string? harmony = Environment.GetEnvironmentVariable("RIMWORLD_HARMONY_DLL");
            if (!string.IsNullOrEmpty(harmony)) candidates.Add(ResolveFileSystemPath(harmony));
            string? game = !string.IsNullOrWhiteSpace(rimWorldPath)
                ? rimWorldPath
                : (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RIMWORLD_DIR"))
                    ? Environment.GetEnvironmentVariable("RIMWORLD_DIR")
                    : (!string.IsNullOrWhiteSpace(runtimeMode.RimWorldPath) ? runtimeMode.RimWorldPath : null));
            if (!string.IsNullOrWhiteSpace(game))
            {
                gamePath = ResolveFileSystemPath(game);
                string versionPath = Path.Combine(gamePath, "Version.txt");
                if (File.Exists(versionPath)) version = File.ReadAllText(versionPath).Trim();
                else gameReason = "未找到 RimWorld Version.txt：" + versionPath;
                if (string.IsNullOrEmpty(harmony))
                {
                    candidates.Add(Path.Combine(gamePath, @"Mods\Harmony\1.7\Assemblies\0Harmony.dll"));
                    candidates.Add(Path.GetFullPath(Path.Combine(gamePath, @"..\..\workshop\content\294100\2009463077\1.7\Assemblies\0Harmony.dll")));
                }
            }
            else gameReason = "尚未设置 -RimWorldPath 或 RIMWORLD_DIR。";
            harmonyPath = candidates.FirstOrDefault(File.Exists) ?? candidates.FirstOrDefault();
            harmonyAvailable = harmonyPath is not null && File.Exists(harmonyPath);
        }
        catch (Exception ex) { gameReason = ex.Message; }

        var artifacts = new Dictionary<string, object>();
        foreach ((string name, string relative) in new[]
        {
            ("core", @"mod\RimWorldAutoTestHarness\1.7\Assemblies\RimWorldAutoTestHarness.dll"),
            ("controller", @"bin\controller\RimWorldAutoTestHarness.Controller.exe"),
            ("panel", @"bin\panel\RimWorldAutoTestHarness.Panel.exe"),
            ("hiddenHost", @"bin\hiddenhost\HiddenWindowHost.exe"),
            ("nonActivatingLauncher", @"bin\nonactivatinglauncher\NonActivatingProcessLauncher.exe"),
            ("offlineHook", @"bin\offlinehook\RimWorldAutoTestHarness.OfflineStartupHook.dll")
        })
        {
            string path = Path.Combine(repoRoot, relative);
            artifacts.Add(name, new { path, exists = File.Exists(path) });
        }
        return JsonSerializer.SerializeToElement(new
        {
            dataRoot, runsRoot, recordsRoot, online, reason, mode,
            executionMode = runtimeMode.ExecutionMode,
            runtimeMode = new
            {
                executionMode = runtimeMode.ExecutionMode,
                isConfigured = runtimeMode.IsConfigured,
                rimWorldPath = runtimeMode.RimWorldPath,
                lightweightDataRoot = runtimeMode.LightweightDataRoot,
                lightweightRunsRoot = runtimeMode.LightweightRunsRoot,
                maxRetainedRuns = runtimeMode.MaxRetainedRuns,
                lightweightActive = runtimeMode.LightweightActive,
                lightweightActiveRunId = runtimeMode.LightweightActiveRunId,
                configPath = runtimeMode.ConfigPath,
                updatedAtUtc = runtimeMode.UpdatedAtUtc
            },
            rimWorldPath = gamePath,
            rimWorldVersion = version, rimWorldReason = gameReason, harmonyPath, harmonyAvailable, artifacts
        });
    }

    internal string RecordsRoot()
    {
        string? data = Environment.GetEnvironmentVariable("RATH_DATA_ROOT");
        string? records = Environment.GetEnvironmentVariable("RATH_RECORDS_ROOT");
        if (!string.IsNullOrEmpty(records))
        {
            if (string.IsNullOrEmpty(data)) throw new InvalidOperationException("[Storage] RATH_RECORDS_ROOT 必须与 RATH_DATA_ROOT 一起使用。");
            return LocalPath(records);
        }
        return !string.IsNullOrEmpty(data)
            ? LocalPath(Path.Combine(LocalPath(data), "records"))
            : Path.GetFullPath(Path.Combine(repoRoot, "runs", "records"));
    }

    internal Configuration GetConfiguration()
    {
        string? data = Environment.GetEnvironmentVariable("RATH_DATA_ROOT");
        if (!string.IsNullOrEmpty(data))
        {
            string root = LocalPath(data);
            if (root.Equals(Path.GetFullPath(repoRoot), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("[Storage] 数据根目录不能等于仓库根目录，以免复用已停用的旧游戏池。");
            _ = RecordsRoot();
            return new(root, Path.Combine(root, "runs"), "", "directory:" + root.ToLowerInvariant(), true);
        }
        string file = Path.Combine(RecordsRoot(), "storage.json");
        AssertPath(file);
        if (!File.Exists(file)) throw new InvalidOperationException("[Storage] 本机尚未绑定测试盘，请先运行 launcher/configure-storage.ps1。");
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement config = json.RootElement;
        string volume = PropertyText(config, "volumeId"), store = PropertyText(config, "storeId");
        if (PropertyText(config, "schema") != "1" || !Regex.IsMatch(volume, "^[0-9a-f-]{36}$", RegexOptions.IgnoreCase) ||
            !Regex.IsMatch(store, "^[0-9a-f]{32}$", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("[Storage] 本机测试盘记录无效：" + file);
        string boundRoot = DataPath(PropertyText(config, "dataRoot"));
        return new(boundRoot, Path.Combine(boundRoot, "runs"), volume, store, false);
    }

    private static string PropertyText(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty property in element.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() ?? "" : property.Value.ToString();
        return "";
    }

    private string DataPath(string path)
    {
        if (!Regex.IsMatch(path, @"^[a-z]:\\[^\\]", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(path[3..], "[:*?\"<>|]") || Regex.IsMatch(path, @"\\\.{1,2}(\\|$)"))
            throw new InvalidOperationException("[Storage] 请指定盘符下的专用绝对目录。");
        string full = Path.GetFullPath(path).TrimEnd('\\');
        string repo = Path.GetFullPath(repoRoot);
        if ((full + "\\").StartsWith(repo + "\\", StringComparison.OrdinalIgnoreCase) ||
            (repo + "\\").StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("[Storage] 测试数据目录须独立于仓库。");
        return full;
    }

    private static string LocalPath(string path)
    {
        string normalized = path.Replace('/', '\\');
        if (!Regex.IsMatch(normalized, @"^[a-z]:\\[^\\]", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(normalized[3..], "[:*?\"<>|\\x00-\\x1f]"))
            throw new InvalidOperationException("[Storage] 环境变量须指定本地盘符下的专用绝对目录。");
        foreach (string segment in normalized[3..].TrimEnd('\\').Split('\\'))
            if (segment.Length == 0 || segment.EndsWith('.') || segment.EndsWith(' ') ||
                Regex.IsMatch(segment, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase))
                throw new InvalidOperationException("[Storage] 环境变量目录包含无效路径段。");
        string full = Path.GetFullPath(normalized).TrimEnd('\\');
        if (new DriveInfo(Path.GetPathRoot(full)!).DriveType == DriveType.Network)
            throw new InvalidOperationException("[Storage] 环境变量目录必须位于本地磁盘。");
        AssertPath(full);
        if (File.Exists(full)) throw new InvalidOperationException("[Storage] 目标目录已被文件占用：" + full);
        return full;
    }

    internal static void AssertPath(string path)
    {
        for (string? part = Path.GetFullPath(path); !string.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("[Storage] 路径经过重解析点：" + part);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    internal static void AssertOnline(Configuration config)
    {
        string driveRoot = Path.GetPathRoot(config.DataRoot)!;
        var drive = new DriveInfo(driveRoot);
        if (config.Local)
        {
            _ = LocalPath(config.DataRoot);
            if (!drive.IsReady) throw new InvalidOperationException("[Storage] 测试已暂停，本地数据目录所在盘不可用：" + config.DataRoot);
            return;
        }
        string letter = driveRoot[..1];
        if (!drive.IsReady) throw new InvalidOperationException($"[Storage] 测试已暂停，请接入指定的 {letter} 盘。");
        string volume;
        try { volume = RathPool.WindowsVolume.GetVolumeId(driveRoot); }
        catch (Exception ex) { throw new InvalidOperationException($"[Storage] 测试已暂停，无法核对 {letter} 盘的卷身份。", ex); }
        if (!volume.Equals(config.VolumeId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"[Storage] 测试已暂停，{config.DataRoot} 所在卷与已绑定移动盘不符。");
        string marker = Path.Combine(config.DataRoot, ".harness-data-id");
        AssertPath(marker);
        if (!File.Exists(marker) || File.ReadAllText(marker) != config.StoreId)
            throw new InvalidOperationException($"[Storage] 测试已暂停，指定测试目录缺失或身份不符：{config.DataRoot}");
    }

    private void AssertWritable(Configuration config)
    {
        var drive = new DriveInfo(Path.GetPathRoot(config.DataRoot)!);
        string policyPath = Path.Combine(config.RunsRoot, "game-pool", "resource-policy.json");
        AssertPath(policyPath);
        long floor = 3L * 1024 * 1024 * 1024, reserve = 1024L * 1024 * 1024;
        if (File.Exists(policyPath))
        {
            using JsonDocument json = JsonDocument.Parse(File.ReadAllText(policyPath));
            if (HasProperty(json.RootElement, "DiskFloor")) floor = Convert.ToInt64(PropertyText(json.RootElement, "DiskFloor"), CultureInfo.InvariantCulture);
            if (HasProperty(json.RootElement, "DiskReserve")) reserve = Convert.ToInt64(PropertyText(json.RootElement, "DiskReserve"), CultureInfo.InvariantCulture);
        }
        if (floor < 1 || reserve < 1 || (decimal)drive.AvailableFreeSpace < (decimal)floor + reserve)
            throw new InvalidOperationException("[Storage] 测试已暂停，测试盘可用空间或预留配置不足：" + drive.Name);
        ProbeWritable(config.RunsRoot);
        ProbeWritable(RecordsRoot());
    }

    private static bool HasProperty(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object &&
        element.EnumerateObject().Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static void ProbeWritable(string directory)
    {
        while (!Directory.Exists(directory))
        {
            if (File.Exists(directory)) throw new InvalidOperationException("[Storage] 测试已暂停，目标路径已被文件占用：" + directory);
            directory = Path.GetDirectoryName(directory) ?? throw new InvalidOperationException("[Storage] 测试已暂停，找不到可用的目标目录。");
        }
        string probe = Path.Combine(directory, ".write-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose);
            stream.WriteByte(0);
            stream.Flush(true);
        }
        catch (Exception ex) { throw new InvalidOperationException($"[Storage] 测试已暂停，无法写入 {directory}。{ex.Message}", ex); }
    }

    private string ResolveFileSystemPath(string path)
    {
        string original = path;
        try
        {
            const string prefix = "FileSystem::";
            const string qualifiedPrefix = @"Microsoft.PowerShell.Core\FileSystem::";
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) path = path[prefix.Length..];
            else if (path.StartsWith(qualifiedPrefix, StringComparison.OrdinalIgnoreCase)) path = path[qualifiedPrefix.Length..];
            else if (path.Contains("::") || Regex.IsMatch(path, @"^[a-z][a-z0-9_-]+:", RegexOptions.IgnoreCase))
                throw new ArgumentException("Only FileSystem paths are supported.");
            if (path == "~") path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            else if (path.StartsWith(@"~\") || path.StartsWith("~/"))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
            string full = Path.GetFullPath(path, repoRoot);
            return full.Length > Path.GetPathRoot(full)!.Length ? full.TrimEnd('\\', '/') : full;
        }
        catch (Exception ex) { throw new ArgumentException($"Invalid profile filesystem path '{original}': {ex.Message}", ex); }
    }
}
