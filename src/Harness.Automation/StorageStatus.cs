using System.Globalization;
using System.Text;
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

    internal RuntimeModeInfo GetRuntimeMode() => GetRuntimeMode(true, out _, out _);

    private RuntimeModeInfo GetRuntimeMode(bool inspectActive, out Configuration? binding, out string? storageError)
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
            using JsonDocument doc = JsonDocument.Parse(ReadTextShared(configPath));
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
        string lwRoot = "", lwRunsRoot = "", lwRunId = "";
        bool lwActive = false;
        binding = null;
        storageError = null;
        try
        {
            binding = GetConfiguration(requireBinding: true);
            lwRoot = LightweightDataRoot(binding, configuredLwRoot);
            lwRunsRoot = Path.Combine(lwRoot, "runs");
            if (inspectActive)
            {
                AssertLightweightOnline(binding, lwRunsRoot);
                // 与启动器保持一致：轻量活跃租约固定存放在绑定根目录的 lightweight 目录。
                string activePath = Path.Combine(binding.DataRoot, "lightweight", "lightweight-active.json");
                AssertPath(activePath);
                (lwActive, lwRunId) = InspectLightweightActive(activePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException)
        {
            storageError = ex.Message;
        }
        return new(executionMode, isConfigured, savedRimWorld, lwRoot, lwRunsRoot, maxRetained, lwActive, lwRunId, configPath, updatedAt);
    }

    private string LightweightDataRoot(Configuration binding, string configuredRoot)
    {
        string baseRoot = binding.DataRoot;
        string? overrideRoot = Environment.GetEnvironmentVariable("RATH_DATA_ROOT");
        if (!string.IsNullOrEmpty(overrideRoot))
        {
            baseRoot = DataPath(overrideRoot.Replace('/', '\\'));
            if (!(baseRoot + "\\").StartsWith(binding.DataRoot + "\\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("[Storage] 测试已暂停，轻量模式的 RATH_DATA_ROOT 必须位于已绑定的测试目录内。");
        }
        string root = string.IsNullOrWhiteSpace(configuredRoot)
            ? Path.Combine(baseRoot, "lightweight")
            : DataPath(configuredRoot.Replace('/', '\\'));
        string pool = Path.Combine(binding.RunsRoot, "game-pool") + "\\";
        if (!root.StartsWith(baseRoot + "\\", StringComparison.OrdinalIgnoreCase) ||
            (root + "\\").StartsWith(pool, StringComparison.OrdinalIgnoreCase) ||
            pool.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("[Storage] 测试已暂停，轻量数据目录必须位于已绑定的测试目录内且与标准游戏池隔离。可通过 configure-mode.ps1 -Mode Lightweight -ClearDataRoot 恢复默认路径。");
        return root;
    }

    private static (bool Active, string RunId) InspectLightweightActive(string activePath)
    {
        if (!File.Exists(activePath)) return (false, "");
        try
        {
            using JsonDocument doc = JsonDocument.Parse(ReadTextShared(activePath));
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

    internal string GetOnlineRunsRoot(string? executionModeOverride)
    {
        if (executionModeOverride != "Standard")
        {
            RuntimeModeInfo runtimeMode = GetRuntimeMode(false, out Configuration? binding, out string? storageError);
            if (executionModeOverride == "Lightweight" || runtimeMode.ExecutionMode == "Lightweight")
            {
                if (storageError is not null) throw new InvalidOperationException(storageError);
                AssertLightweightOnline(binding!, runtimeMode.LightweightRunsRoot);
                return runtimeMode.LightweightRunsRoot;
            }
        }
        Configuration config = GetConfiguration();
        AssertStandardOnline(config);
        return config.RunsRoot;
    }

    private static void AssertLightweightOnline(Configuration binding, string runsRoot)
    {
        AssertOnline(binding);
        AssertPath(runsRoot);
        foreach (string directory in new[] { Path.GetDirectoryName(runsRoot)!, runsRoot })
            if (File.Exists(directory))
                throw new InvalidOperationException("[Storage] 测试已暂停，轻量数据路径已被文件占用：" + directory);
    }

    private static void AssertStandardOnline(Configuration config)
    {
        AssertOnline(config);
        AssertPath(config.RunsRoot);
    }

    public JsonElement Get(bool writable, string? rimWorldPath, string? executionModeOverride = null)
    {
        string? dataRoot = null, runsRoot = null, recordsRoot = null, boundDataRoot = null;
        bool online = false;
        string reason = "", mode = "BoundVolume";
        RuntimeModeInfo runtimeMode = new("Standard", false, "", "", "", 10, false, "", "", "");
        string effectiveMode = "Standard";
        try
        {
            recordsRoot = RecordsRoot();
            runtimeMode = GetRuntimeMode(true, out Configuration? binding, out string? lightweightStorageError);
            boundDataRoot = binding?.DataRoot;
            effectiveMode = executionModeOverride is "Standard" or "Lightweight" ? executionModeOverride : runtimeMode.ExecutionMode;
            if (effectiveMode == "Lightweight")
            {
                mode = "Lightweight";
                dataRoot = runtimeMode.LightweightDataRoot;
                runsRoot = runtimeMode.LightweightRunsRoot;
                if (lightweightStorageError is not null) throw new InvalidOperationException(lightweightStorageError);
                if (writable)
                {
                    var drive = new DriveInfo(Path.GetPathRoot(binding!.DataRoot)!);
                    if (drive.AvailableFreeSpace < 256L * 1024 * 1024)
                        throw new InvalidOperationException("[Storage] 测试已暂停，轻量模式至少需要 256 MiB 可用空间：" + drive.Name);
                    ProbeWritable(runsRoot);
                    ProbeWritable(recordsRoot);
                    Directory.CreateDirectory(runsRoot);
                }
                online = true;
            }
            else
            {
                Configuration config = GetConfiguration();
                dataRoot = config.DataRoot;
                boundDataRoot ??= config.DataRoot;
                runsRoot = config.RunsRoot;
                if (config.Local) mode = "LocalDirectory";
                AssertStandardOnline(config);
                if (writable) AssertWritable(config);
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
                if (File.Exists(versionPath)) version = ReadTextShared(versionPath, 64 * 1024).Trim();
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
            ("mcp", @"bin\mcp\RimWorldAutoTestHarness.Mcp.exe"),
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
            dataRoot, runsRoot, recordsRoot, boundDataRoot, online, reason, mode,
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

    internal string RecordsRoot(bool binding = false)
    {
        if (binding) return Path.GetFullPath(Path.Combine(repoRoot, "runs", "records"));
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

    internal Configuration GetConfiguration(bool requireBinding = false)
    {
        string? data = Environment.GetEnvironmentVariable("RATH_DATA_ROOT");
        if (!requireBinding && !string.IsNullOrEmpty(data))
        {
            string root = LocalPath(data);
            if (root.Equals(Path.GetFullPath(repoRoot), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("[Storage] 数据根目录不能等于仓库根目录，以免复用已停用的旧游戏池。");
            _ = RecordsRoot();
            return new(root, Path.Combine(root, "runs"), "", "directory:" + root.ToLowerInvariant(), true);
        }
        string file = Path.Combine(RecordsRoot(binding: requireBinding), "storage.json");
        AssertPath(file);
        if (!File.Exists(file)) throw new InvalidOperationException("[Storage] 本机尚未绑定测试盘，请先运行 launcher/configure-storage.ps1。");
        using JsonDocument json = JsonDocument.Parse(ReadTextShared(file));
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
            throw new InvalidOperationException($"[Storage] 测试已暂停，{config.DataRoot} 所在卷与已绑定数据卷不符。");
        string marker = Path.Combine(config.DataRoot, ".harness-data-id");
        AssertPath(marker);
        if (!File.Exists(marker) || ReadTextShared(marker, 64 * 1024) != config.StoreId)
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
            using JsonDocument json = JsonDocument.Parse(ReadTextShared(policyPath));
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

    // 以允许并发写与删除的共享模式读取只读文本，并限制文件大小防止异常占用。
    private static string ReadTextShared(string path, int maxBytes = 4 * 1024 * 1024)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > maxBytes)
            throw new InvalidOperationException($"[Storage] 配置文件超出大小上限（{maxBytes} 字节）：{path}");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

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
