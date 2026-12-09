using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RimWorldAutoTestHarness.Automation;

// 只读镜像 game-pool.ps1 Status；不获取锁、不修复状态，也不把已退出 PID 擅自改判为 Ready。
internal sealed class PoolStatus(string repoRoot)
{
    private readonly StorageStatus storage = new(repoRoot);

    public JsonElement Get()
    {
        JsonElement? recovery = null;
        string? pool = null;
        try
        {
            string local = Path.Combine(storage.RecordsRoot(), @"pool-leases\current.json");
            AssertPath(local);
            if (File.Exists(local))
            {
                JsonElement record = Read(local);
                if (Text(record, "Owner") != "RathLocalLease/v1" ||
                    !new[] { "Active", "Quarantined", "Ready" }.Contains(Text(record, "State")) ||
                    !Regex.IsMatch(Text(record, "RunId"), "^[A-Za-z0-9][A-Za-z0-9_-]{0,120}$") ||
                    !int.TryParse(Text(record, "SlotNumber"), NumberStyles.None, CultureInfo.InvariantCulture, out int slotNo) ||
                    slotNo < 1 || slotNo > 16)
                    throw new InvalidOperationException("[ResetFailure] 本机槽位记录无效：" + local);
                recovery = record;
            }
            StorageStatus.Configuration config = storage.GetConfiguration();
            StorageStatus.AssertOnline(config);
            StorageStatus.AssertPath(config.RunsRoot);
            pool = Path.Combine(config.RunsRoot, "game-pool");
            AssertPath(pool);
        }
        catch (Exception ex)
        {
            try
            {
                string runs = storage.GetConfiguration().RunsRoot;
                pool = new DriveInfo(Path.GetPathRoot(runs)!).IsReady ? Path.Combine(runs, "game-pool") : null;
            }
            catch { pool = null; }
            var offlineCap = ReadCapacity(pool);
            return JsonSerializer.SerializeToElement(new
            {
                Root = pool, StorageStatus = "Unavailable", Reason = ex.Message,
                Capacity = offlineCap.SlotCount, TrialConcurrencyLimit = offlineCap.MaxConcurrency, Slots = Array.Empty<object>(), LocalRecovery = recovery
            });
        }

        var capacity = ReadCapacity(pool);
        HashSet<string> missing = MissingIssuedSlots(pool, capacity.SlotCount);
        var slots = new List<object>();
        for (int n = 1; n <= capacity.SlotCount; n++)
        {
            string root = Path.Combine(pool, "slot-" + n);
            try
            {
                AssertPath(root);
                if (!Directory.Exists(root) && !File.Exists(root))
                {
                    if (missing.Contains(root)) throw new InvalidOperationException("Previously leased slot directory missing: " + root);
                    slots.Add(new { SlotRoot = root, Status = "Uninitialized" });
                    continue;
                }
                JsonElement lease = SlotRecord(root);
                string manifestPath = Path.Combine(root, "baseline.json");
                JsonElement manifest = Read(manifestPath);
                if (!Truthy(manifest, "BuildId") || !Truthy(manifest, "Version") || !Truthy(manifest, "Fingerprint"))
                    throw new InvalidOperationException("Incomplete slot baseline: " + manifestPath);
                string slotLock = Path.Combine(root, "slot.lock");
                AssertPath(slotLock);
                if (!File.Exists(slotLock)) throw new InvalidOperationException("Missing slot lock: " + slotLock);
                slots.Add(new
                {
                    SlotRoot = root, Status = Value(lease, "Status"), Reason = Value(lease, "Reason"), RunId = Value(lease, "RunId"),
                    BuildId = Value(manifest, "BuildId"), Version = Value(manifest, "Version"), Fingerprint = Value(manifest, "Fingerprint"),
                    GamePid = Value(lease, "GamePid"), SyncPending = File.Exists(Path.Combine(root, "sync-pending.json"))
                });
            }
            catch (Exception ex) { slots.Add(new { SlotRoot = root, Status = "MaintenanceRequired", Reason = ex.Message }); }
        }
        return JsonSerializer.SerializeToElement(new
        {
            Root = pool, StorageStatus = "Online", Capacity = capacity.SlotCount, TrialConcurrencyLimit = capacity.MaxConcurrency, Slots = slots, LocalRecovery = recovery,
            Resources = new { FreeDiskBytes = new DriveInfo(Path.GetPathRoot(pool)!).AvailableFreeSpace }, Policy = Policy(pool)
        });
    }

    private static JsonElement SlotRecord(string root)
    {
        JsonElement record;
        try { record = Read(Path.Combine(root, "lease.json")); }
        catch (Exception ex) { throw new InvalidOperationException($"[ResetFailure] Unreadable slot record at {root}: {ex.Message}"); }
        foreach (string key in new[] { "Owner", "SlotRoot", "Status", "JobName", "GamePid", "RunId", "WorkerPid", "WorkerStartTicks", "DiskReserve" })
            if (!TryValue(record, key, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
                throw new InvalidOperationException($"[ResetFailure] Missing {key} in {root}");
        bool Equal(string key, string value) => Text(record, key).Equals(value, StringComparison.OrdinalIgnoreCase);
        string state = Text(record, "Status"), job = Text(record, "JobName");
        if (!Equal("Owner", "RathGamePool/v1") || !Equal("SlotRoot", root) ||
            !new[] { "Ready", "Active", "Quarantined", "Maintenance" }.Contains(state, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("[ResetFailure] Unknown slot identity or state: " + root);
        if (!Digits(Text(record, "GamePid")) || (Equal("Status", "Ready") && Truthy(record, "JobName")) ||
            (job.Length > 0 && !Regex.IsMatch(job, @"^Global\\RathPool-[a-f0-9]{32}$", RegexOptions.IgnoreCase)))
            throw new InvalidOperationException("[ResetFailure] Unknown job identity: " + root);
        if (!Digits(Text(record, "DiskReserve")) || (Equal("Status", "Active") && Number(record, "DiskReserve") <= 0))
            throw new InvalidOperationException("[ResetFailure] Invalid DiskReserve in " + root);
        if (Equal("Status", "Active") && (Number(record, "WorkerPid") < 1 || !Digits(Text(record, "WorkerStartTicks")) ||
            !Regex.IsMatch(Text(record, "RunId"), "^[a-zA-Z0-9][a-zA-Z0-9_-]{0,120}$")))
            throw new InvalidOperationException("[ResetFailure] Active slot identity is incomplete: " + root);
        return record;
    }

    private (int SlotCount, int MaxConcurrency) ReadCapacity(string? pool)
    {
        int slotCount = 1;
        int maxConcurrency = 1;
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(pool)) candidates.Add(Path.Combine(pool, "pool-capacity.json"));
        try { candidates.Add(Path.Combine(storage.RecordsRoot(), "pool-capacity.json")); } catch { }
        foreach (string path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                JsonElement cfg = Read(path);
                if (TryValue(cfg, "slotCount", out JsonElement sc) && sc.TryGetInt32(out int parsedSlots) && parsedSlots is >= 1 and <= 16)
                    slotCount = parsedSlots;
                if (TryValue(cfg, "maxConcurrency", out JsonElement mc) && mc.TryGetInt32(out int parsedConc) && parsedConc >= 1 && parsedConc <= slotCount)
                    maxConcurrency = parsedConc;
                else if (maxConcurrency > slotCount)
                    maxConcurrency = slotCount;
                break;
            }
            catch { }
        }
        return (slotCount, maxConcurrency);
    }

    private static HashSet<string> MissingIssuedSlots(string pool, int slotCount)
    {
        var missing = Enumerable.Range(1, slotCount).Select(n => Path.Combine(pool, "slot-" + n))
            .Where(path => !Directory.Exists(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var issuedMissing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string issued = Path.Combine(pool, "issued");
        if (missing.Count == 0 || !Directory.Exists(issued)) return issuedMissing;
        AssertPath(issued);
        foreach (string path in Directory.EnumerateFiles(issued, "*.json"))
        {
            JsonElement receipt = Read(path);
            string root = Text(receipt, "SlotRoot");
            if (!Text(receipt, "Owner").Equals("RathGamePool/v1", StringComparison.OrdinalIgnoreCase) ||
                !Truthy(receipt, "SlotRoot") || Text(receipt, "RunId") != Path.GetFileNameWithoutExtension(path))
                throw new InvalidOperationException("[ResetFailure] Unknown issued lease: " + path);
            if (missing.Remove(root)) issuedMissing.Add(root);
            if (missing.Count == 0) break;
        }
        return issuedMissing;
    }

    private static Dictionary<string, long> Policy(string pool)
    {
        var values = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
        { ["DiskReserve"] = 1024L * 1024 * 1024, ["DiskFloor"] = 3L * 1024 * 1024 * 1024, ["StableSeconds"] = 5 };
        string path = Path.Combine(pool, "resource-policy.json");
        if (File.Exists(path))
            foreach (JsonProperty property in Read(path).EnumerateObject())
            {
                if (new[] { "PhysicalReserve", "CommitReserve" }.Contains(property.Name, StringComparer.OrdinalIgnoreCase)) continue;
                if (!values.ContainsKey(property.Name) || !Regex.IsMatch(property.Value.ToString(), "^[1-9][0-9]*$"))
                    throw new InvalidOperationException("[Measurement] Invalid resource-policy.json value: " + property.Name);
                values[property.Name] = long.Parse(property.Value.ToString(), CultureInfo.InvariantCulture);
            }
        return values;
    }

    private static JsonElement Read(string path)
    {
        AssertPath(path);
        FileStream stream;
        try { stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new InvalidOperationException($"Exception calling \"Open\" with \"4\" argument(s): \"{ex.Message}\"");
        }
        using var input = stream;
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        using JsonDocument json = JsonDocument.Parse(reader.ReadToEnd());
        return json.RootElement.Clone();
    }

    private static void AssertPath(string path)
    {
        for (string? part = Path.GetFullPath(path); !string.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("[ResetFailure] Reparse point: " + part);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static bool TryValue(JsonElement value, string key, out JsonElement result)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty property in value.EnumerateObject())
                if (property.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) { result = property.Value; return true; }
        result = default;
        return false;
    }
    private static JsonElement Value(JsonElement value, string key) => TryValue(value, key, out JsonElement result) ? result :
        throw new InvalidOperationException($"The property '{key}' cannot be found on this object. Verify that the property exists.");
    private static string Text(JsonElement value, string key) => TryValue(value, key, out JsonElement result) ? result.ToString() : "";
    private static bool Truthy(JsonElement value, string key) => TryValue(value, key, out JsonElement result) && result.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.False => false,
        JsonValueKind.String => result.GetString()!.Length > 0,
        JsonValueKind.Number => result.GetDecimal() != 0,
        _ => true
    };
    private static bool Digits(string value) => Regex.IsMatch(value, "^\\d+$");
    private static long Number(JsonElement value, string key) => long.Parse(Text(value, key), CultureInfo.InvariantCulture);
}
