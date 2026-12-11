using RimWorldAutoTestHarness.Controller.TestPlans;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace RimWorldAutoTestHarness.Automation;

public enum ProfileWriteOperation { Create, Mods, File }

// 面板只组织参数、编辑约定输入并读取证据，执行语义仍由现有启动器和 Controller 决定。
public sealed partial class AutomationService : IDisposable
{
    private const int MaximumTextBytes = 4 * 1024 * 1024;
    private const int ExternalLogHistoryLimit = 64;
    private static readonly TimeSpan ExternalSummaryGracePeriod = TimeSpan.FromSeconds(20);
    private static readonly Regex RunIdPattern = new("^\\d{8}-\\d{6}-[a-f0-9]{6}$", RegexOptions.CultureInvariant);
    private static readonly Regex PolicyNamePattern = new("^ProbePolicies/[A-Za-z0-9][A-Za-z0-9._-]{0,63}\\.xml$", RegexOptions.CultureInvariant);
    private static readonly string[] ProbeRoots = ["pawn", "thing", "comp", "game_component", "world_component"];
    private static readonly string[] EvidenceNames = ["Result.json", "TestPlanResult.json", "LaunchStages.json", "RunComplete.json", "RuntimeHealth.json", "LauncherError.json", "WarmRunEvidence.json"];
    private readonly string repoRoot;
    private readonly PathGuard paths;
    private readonly ConcurrentDictionary<string, AutomationProcess> jobs = new();
    private readonly SemaphoreSlim mutation = new(1, 1);
    private readonly object externalLogGate = new();
    private readonly Dictionary<string, (ExternalJobLog Log, long LastAccess)> externalLogs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> externalSummaryWaitStarted = new(StringComparer.OrdinalIgnoreCase);
    private long externalLogAccess;

    public AutomationService(string repoRoot, PathGuard paths)
    {
        this.repoRoot = repoRoot;
        this.paths = paths;
    }

    public object ListJobs()
    {
        var activeRunIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var local = jobs.Values.OrderByDescending(x => x.StartedAt).Select(x =>
        {
            if (x.IsRunning)
            {
                if (!string.IsNullOrWhiteSpace(x.EvidenceRunId)) activeRunIds.Add(x.EvidenceRunId);
                if (!string.IsNullOrWhiteSpace(x.RunDirectory))
                {
                    string dirName = Path.GetFileName(x.RunDirectory.TrimEnd('\\', '/'));
                    if (!string.IsNullOrWhiteSpace(dirName)) activeRunIds.Add(dirName);
                }
            }
            return x.Snapshot(includeLines: false);
        }).ToList();
        var merged = new List<object>(DiscoverExternalActiveJobs(activeRunIds));
        merged.AddRange(local);
        return new { jobs = merged.ToArray() };
    }
    public object InspectProfile(string path) => OpenProfile(DirectoryPath(path));
    public object PreviewCommand(JsonElement body) => Preview(BuildCommand(body));
    public Task<object> CancelJobAsync(string id)
    {
        if (id.StartsWith("external:", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult<object>(new { accepted = false, message = "该任务由先前的面板会话或外部命令行启动，当前面板不能直接取消；请等待其自然结束，或核实后在槽位卡片操作。" });
        return CancelAsync(GetJob(id));
    }

    public async Task<object> WriteProfileAsync(ProfileWriteOperation operation, JsonElement body)
    {
        await mutation.WaitAsync();
        try
        {
            string profile = paths.Validate(Text(body, "path"), true);
            await CheckStoragePathAsync(profile);
            return operation switch
            {
                ProfileWriteOperation.Create => CreateProfile(profile, OptionalText(body, "sourcePath")),
                ProfileWriteOperation.Mods => SaveMods(profile, body),
                ProfileWriteOperation.File => SaveProfileFile(profile, Text(body, "file"), body),
                _ => throw new ArgumentException("不支持的 Profile 写入操作。")
            };
        }
        finally { mutation.Release(); }
    }

    public async Task<object> EnvironmentAsync(string? rimWorldPath)
    {
        var storageStatus = new StorageStatus(repoRoot);
        StorageStatus.RuntimeModeInfo runtimeMode = storageStatus.GetRuntimeMode();
        string game = !string.IsNullOrWhiteSpace(rimWorldPath)
            ? DirectoryPath(rimWorldPath)
            : (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RIMWORLD_DIR"))
                ? Environment.GetEnvironmentVariable("RIMWORLD_DIR")!
                : runtimeMode.RimWorldPath);
        Task<JsonElement> storage = StorageAsync(false, game);
        Task<JsonElement> pool = Task.Run(() => new PoolStatus(repoRoot).Get());
        await Task.WhenAll(storage, pool);
        return new
        {
            repoRoot, rimWorldPath = game,
            controllerAvailable = File.Exists(ControllerPath()),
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
            storage = storage.Result, pool = pool.Result,
            processArchitecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
        };
    }

    private Task<JsonElement> StorageAsync(bool writable, string? rimWorldPath = null, string? executionModeOverride = null) => Task.Run(() =>
    {
        if (!string.IsNullOrWhiteSpace(rimWorldPath)) rimWorldPath = paths.Validate(rimWorldPath);
        JsonElement result = new StorageStatus(repoRoot).Get(writable, rimWorldPath, executionModeOverride);
        if (writable && !Bool(result, "online"))
            throw new InvalidOperationException(OptionalText(result, "reason") ?? "测试存储不可写。");
        return result;
    });

    private async Task CheckStoragePathAsync(string path)
    {
        JsonElement storage = await StorageAsync(false);
        string? root = OptionalText(storage, "dataRoot");
        if (root is not null && Inside(root, path)) await StorageAsync(true);
    }

    public object ListProfiles()
    {
        string root = paths.Validate(Path.Combine(repoRoot, "profiles"));
        var found = new List<object>();
        var errors = new List<string>();
        if (Directory.Exists(root))
            foreach (string directory in Directory.EnumerateDirectories(root).Take(1000).Order(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    paths.Validate(directory);
                    if (File.Exists(paths.Within(directory, "Config/ModsConfig.xml"))) found.Add(new { name = Path.GetFileName(directory), path = directory });
                }
                catch (Exception ex) when (IsInputError(ex)) { errors.Add(Path.GetFileName(directory) + "：" + ex.Message); }
            }
        return new { profiles = found, errors };
    }

    private object OpenProfile(string profile)
    {
        string modsPath = paths.Within(profile, "Config/ModsConfig.xml");
        string xml = ReadText(modsPath);
        XDocument document = ModsDocument(xml);
        var files = new List<object>();
        var warnings = new List<string>();
        foreach (string file in ProfileFileNames(profile))
        {
            string content = ReadText(paths.Within(profile, file));
            files.Add(new { file, content });
            try { ValidatePolicy(profile, file, content); }
            catch (Exception ex) when (IsInputError(ex)) { warnings.Add(file + "：" + ex.Message); }
        }
        return new
        {
            path = profile, name = Path.GetFileName(profile),
            activeMods = document.Root!.Element("activeMods")!.Elements("li").Select(x => x.Value.Trim()).ToArray(),
            modsConfigXml = xml, files, warnings
        };
    }

    private IEnumerable<string> ProfileFileNames(string profile)
    {
        foreach (string name in new[] { "Prerequisites.json", "HeadlessProbePolicies.json" })
            if (File.Exists(paths.Within(profile, name))) yield return name;
        string directory = paths.Within(profile, "ProbePolicies");
        if (!Directory.Exists(directory)) yield break;
        int count = 0;
        foreach (string file in Directory.EnumerateFileSystemEntries(directory).Take(257).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (++count > 256) throw new ArgumentException("Profile 策略文件超过 256 个。");
            string name = "ProbePolicies/" + Path.GetFileName(file);
            ValidateProfileFileName(name);
            paths.Validate(file);
            if (!File.Exists(file)) throw new ArgumentException("ProbePolicies 中只允许普通 XML 文件。");
            yield return name;
        }
    }

    private object CreateProfile(string profile, string? sourcePath)
    {
        if (File.Exists(profile) || Directory.Exists(profile)) throw new ArgumentException("新 Profile 目录已存在，请选择尚不存在的目录。");
        string source = DirectoryPath(sourcePath ?? Path.Combine(repoRoot, "profiles", "default"));
        var files = new Dictionary<string, string> { ["Config/ModsConfig.xml"] = ReadText(paths.Within(source, "Config/ModsConfig.xml")) };
        ModsDocument(files["Config/ModsConfig.xml"]);
        foreach (string file in ProfileFileNames(source)) files.Add(file, ReadText(paths.Within(source, file)));
        // 全部输入读取通过后才创建目标，避免复制过程中追随任意目录或链接。
        Directory.CreateDirectory(paths.Validate(profile, true));
        foreach ((string name, string content) in files) paths.AtomicWrite(paths.Within(profile, name, true), content);
        return OpenProfile(profile);
    }

    private object SaveMods(string profile, JsonElement body)
    {
        DirectoryPath(profile);
        string target = paths.Within(profile, "Config/ModsConfig.xml", true);
        XDocument document = ModsDocument(ReadText(target));
        string[] ids = StringArray(body, "activeMods", 1000, required: true);
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in ids)
            if (!Regex.IsMatch(id, "^[A-Za-z0-9][A-Za-z0-9._-]{0,255}$", RegexOptions.CultureInvariant) || !unique.Add(id))
                throw new ArgumentException("MOD packageId 必须有效且不能重复：" + id);
        XElement active = document.Root!.Element("activeMods")!;
        active.ReplaceNodes(ids.Select(id => new XElement("li", id)));
        paths.AtomicWrite(target, document.ToString());
        return OpenProfile(profile);
    }

    private object SaveProfileFile(string profile, string file, JsonElement body)
    {
        DirectoryPath(profile);
        ModsDocument(ReadText(paths.Within(profile, "Config/ModsConfig.xml")));
        file = file.Replace('\\', '/');
        ValidateProfileFileName(file);
        string target = paths.Within(profile, file, true);
        if (!TryProperty(body, "content", out JsonElement value)) throw new ArgumentException("缺少 content 字段。");
        if (value.ValueKind == JsonValueKind.Null)
        {
            // 只删除用户点名的可选输入文件，不清理任何目录或其他配置。
            if (File.Exists(target)) File.Delete(paths.Validate(target, true));
        }
        else
        {
            string content = Text(body, "content", allowEmpty: true);
            if (Encoding.UTF8.GetByteCount(content) > MaximumTextBytes) throw new ArgumentException("策略文件超过 4 MiB。");
            ValidatePolicy(profile, file, content);
            paths.AtomicWrite(target, content);
        }
        return OpenProfile(profile);
    }

    private static void ValidateProfileFileName(string file)
    {
        if (file is "Prerequisites.json" or "HeadlessProbePolicies.json") return;
        if (!PolicyNamePattern.IsMatch(file) || string.Equals(Path.GetFileName(file), "Core.xml", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("仅支持 Prerequisites.json、HeadlessProbePolicies.json 与非 Core 的 ProbePolicies/<id>.xml。");
    }

    private void ValidatePolicy(string profile, string file, string content)
    {
        if (file.EndsWith(".xml", StringComparison.Ordinal))
        {
            XDocument document = PathGuard.ReadXml(content);
            XElement root = document.Root ?? throw new ArgumentException("ProbePolicy 根节点缺失。");
            if (root.Name != "ProbePolicy" || (string?)root.Attribute("version") != "1" ||
                (string?)root.Attribute("id") != Path.GetFileNameWithoutExtension(file))
                throw new ArgumentException("ProbePolicy version 必须为 1，id 必须与文件名一致。");
            if (root.Attributes().Any(x => x.Name != "version" && x.Name != "id") || root.Nodes().OfType<XText>().Any(x => !string.IsNullOrWhiteSpace(x.Value)))
                throw new ArgumentException("ProbePolicy 包含未知属性或文本。");
            var ruleKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (XElement rule in root.Elements())
            {
                if (rule.Name != "Allow" || !ProbeRoots.Contains((string?)rule.Attribute("root")) ||
                    new[] { "type", "path" }.Any(key => string.IsNullOrWhiteSpace((string?)rule.Attribute(key))))
                    throw new ArgumentException("每条 ProbePolicy Allow 需要有效 root、type 与 path。");
                string? match = (string?)rule.Attribute("typeMatch");
                if (match == "") match = null;
                if (match is not null && match is not ("exact" or "assignable")) throw new ArgumentException("typeMatch 必须为 exact 或 assignable。");
                string[] attributes = ["root", "type", "assembly", "path", "typeMatch", "allowNonPublic", "allowCollection"];
                if (rule.Attributes().Any(x => !attributes.Contains(x.Name.ToString())) || rule.Elements().Any() || !string.IsNullOrWhiteSpace(rule.Value))
                    throw new ArgumentException("Allow 包含未知属性或子内容。");
                foreach (string name in new[] { "type", "path" })
                {
                    string value = (string)rule.Attribute(name)!;
                    if (value.Length > 512 || !Regex.IsMatch(value, "^[A-Za-z_][A-Za-z0-9_]*(\\.[A-Za-z_][A-Za-z0-9_]*)*$") || (name == "path" && value.Split('.').Length > 8))
                        throw new ArgumentException("ProbePolicy 的 " + name + " 不符合 Probe v1 标识符约定。");
                }
                string assembly = (string?)rule.Attribute("assembly") ?? "";
                if (assembly.IndexOfAny(['\\', '/', ':', '*']) >= 0) throw new ArgumentException("assembly 必须为程序集简单名称。");
                foreach (string name in new[] { "allowNonPublic", "allowCollection" })
                    if (rule.Attribute(name) is XAttribute flag && !bool.TryParse(flag.Value, out _)) throw new ArgumentException(name + " 必须为 true 或 false。");
                if (string.Equals((string?)rule.Attribute("allowNonPublic"), "true", StringComparison.OrdinalIgnoreCase) && match == "assignable")
                    throw new ArgumentException("allowNonPublic=true 仅支持 typeMatch=exact。");
                string key = string.Join("|", (string?)rule.Attribute("root"), (string?)rule.Attribute("type"), assembly, (string?)rule.Attribute("path"), match ?? "exact");
                if (!ruleKeys.Add(key)) throw new ArgumentException("ProbePolicy 存在重复或冲突的 Allow 规则。");
            }
            return;
        }
        using JsonDocument json = JsonDocument.Parse(content);
        JsonElement declaration = json.RootElement;
        if (declaration.ValueKind != JsonValueKind.Object) throw new ArgumentException("策略 JSON 根节点必须为对象。");
        if (file == "Prerequisites.json")
        {
            if (!TryProperty(declaration, "version", out JsonElement version) || !version.TryGetInt32(out int number) || number != 1)
                throw new ArgumentException("Prerequisites.version 必须为 1。");
            if (!TryProperty(declaration, "prerequisites", out JsonElement entries) || entries.ValueKind != JsonValueKind.Array)
                throw new ArgumentException("Prerequisites.prerequisites 必须为数组。");
            foreach (JsonElement entry in entries.EnumerateArray())
            {
                if (Text(entry, "prerequisiteType") is not ("official_dlc" or "mod")) throw new ArgumentException("prerequisiteType 仅支持 official_dlc 或 mod。");
                Text(entry, "id");
            }
            return;
        }
        var policyFiles = ProfileFileNames(profile).Where(x => x.StartsWith("ProbePolicies/", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        foreach (JsonProperty policy in declaration.EnumerateObject())
        {
            string policyFile = "ProbePolicies/" + policy.Name + ".xml";
            ValidateProfileFileName(policyFile);
            if (!policyFiles.Contains(policyFile))
                throw new ArgumentException("Headless 策略引用的 ProbePolicy 不存在或大小写不一致：" + policy.Name);
            if (policy.Value.ValueKind != JsonValueKind.Array || policy.Value.GetArrayLength() == 0 ||
                policy.Value.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || !ProbeRoots.Contains(x.GetString())))
                throw new ArgumentException("Headless 策略必须列出有效且非空的 Probe root 数组。");
        }
    }

    public object ScanMods(JsonElement body)
    {
        string game = DirectoryPath(Text(body, "rimWorldPath"));
        var roots = new List<(string Path, string Source, bool Direct)>();
        roots.Add((paths.Within(game, "Data"), "official", false));
        roots.Add((paths.Within(game, "Mods"), "local", false));
        string? workshop = OptionalText(body, "workshopPath");
        if (workshop is null)
        {
            string? steamApps = Directory.GetParent(game)?.Parent?.FullName;
            if (steamApps is not null) workshop = Path.Combine(steamApps, "workshop", "content", "294100");
        }
        if (workshop is not null) roots.Add((paths.Validate(workshop), "workshop", false));
        roots.Add((paths.Within(repoRoot, "mod/RimWorldAutoTestHarness"), "harness", true));
        roots.AddRange(StringArray(body, "modSources", 64).Select(x => (DirectoryPath(x), "explicit", true)));
        var mods = new List<object>();
        var errors = new List<string>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packageCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int scanned = 0;
        foreach ((string root, string source, bool direct) in roots)
        {
            if (!Directory.Exists(root)) continue;
            IEnumerable<string> candidates = direct ? [root] : Directory.EnumerateDirectories(root);
            foreach (string candidate in candidates)
            {
                if (++scanned > 10000) throw new ArgumentException("MOD 扫描超过 10000 个目录，请缩小来源。");
                if (!seenPaths.Add(candidate)) continue;
                try
                {
                    paths.Validate(candidate);
                    string about = paths.Within(candidate, "About/About.xml");
                    if (!File.Exists(about)) continue;
                    XElement rootElement = PathGuard.ReadXml(ReadText(about)).Root ?? throw new ArgumentException("About.xml 缺少根节点。");
                    string packageId = rootElement.Elements().FirstOrDefault(x => x.Name.LocalName.Equals("packageId", StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";
                    if (packageId.Length == 0) throw new ArgumentException("About.xml 缺少 packageId。");
                    string name = rootElement.Elements().FirstOrDefault(x => x.Name.LocalName.Equals("name", StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? packageId;
                    string[] dependencies = rootElement.Element("modDependencies")?.Elements("li").Select(x => (string?)x.Element("packageId")).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToArray() ?? [];
                    packageCounts[packageId] = packageCounts.GetValueOrDefault(packageId) + 1;
                    mods.Add(new { packageId, name, path = candidate, source, dependencies });
                }
                catch (Exception ex) when (IsInputError(ex)) { errors.Add(candidate + "：" + ex.Message); }
            }
        }
        return new { mods, errors, duplicatePackageIds = packageCounts.Where(x => x.Value > 1).Select(x => x.Key).ToArray() };
    }

    private AutomationCommand BuildCommand(JsonElement body)
    {
        string kind = Text(body, "kind");
        if (kind == "find-step")
        {
            string query = Text(body, "query");
            if (query.StartsWith('-') || query.Length > 256) throw new ArgumentException("步骤关键词必须为 1–256 个字符，且不能以连字符开头。");
            return Controller(["find-step", query, "--limit", Integer(body, "limit", 10, 1, 100).ToString(CultureInfo.InvariantCulture)], kind);
        }
        if (kind == "validate")
        {
            if (OptionalText(body, "xml") is not null && OptionalText(body, "plan") is null)
                throw new ArgumentException("内联 XML 请直接校验；命令预览需要指定已有 TestPlan 文件。");
            return Controller(["test-plan-validate", "--file", PlanPath(Text(body, "plan"))], kind);
        }
        if (kind == "configure-storage")
        {
            string dataRoot = paths.Validate(Text(body, "dataRoot"), write: true);
            return PowerShell("configure-storage.ps1", ["-DataRoot", dataRoot], kind, requiresStorage: false);
        }
        if (kind == "configure-mode")
        {
            string mode = Choice(body, "mode", "Standard", "Standard", "Lightweight");
            var args = new List<string> { "-Mode", mode };
            string? rimWorld = OptionalText(body, "rimWorldPath");
            if (rimWorld is not null) args.AddRange(["-RimWorldPath", DirectoryPath(rimWorld)]);
            string? lwRoot = OptionalText(body, "dataRoot");
            if (lwRoot is not null) args.AddRange(["-DataRoot", paths.Validate(lwRoot, write: true)]);
            if (TryProperty(body, "maxRetainedRuns", out _))
                args.AddRange(["-MaxRetainedRuns", Integer(body, "maxRetainedRuns", 10, 1, 500).ToString(CultureInfo.InvariantCulture)]);
            return PowerShell("configure-mode.ps1", args, kind, requiresStorage: false);
        }
        if (kind == "pool")
        {
            string action = Choice(body, "action", "Status", "Status", "InspectSource", "Sync", "Reset", "Configure");
            var args = new List<string> { "-Action", action };
            if (action == "Configure")
            {
                int slotCount = Integer(body, "slotCount", 1, 1, 16);
                int maxConcurrency = Integer(body, "maxConcurrency", 1, 1, slotCount);
                args.AddRange(["-SlotCount", slotCount.ToString(CultureInfo.InvariantCulture), "-MaxConcurrency", maxConcurrency.ToString(CultureInfo.InvariantCulture)]);
                string? recovery = OptionalText(body, "staleSlotRecovery");
                if (!string.IsNullOrWhiteSpace(recovery))
                {
                    if (!recovery.Equals("Manual", StringComparison.Ordinal) && !recovery.Equals("AutoRecover", StringComparison.Ordinal))
                        throw new ArgumentException("staleSlotRecovery 仅支持 Manual 或 AutoRecover。");
                    args.AddRange(["-StaleSlotRecovery", recovery]);
                }
            }
            else if (action != "Status")
            {
                if (action != "InspectSource") args.AddRange(["-SlotNumber", Integer(body, "slotNumber", 1, 1, 16).ToString(CultureInfo.InvariantCulture)]);
                args.AddRange(["-RimWorldPath", GamePath(body)]);
                if (action == "Reset" && Bool(body, "force"))
                {
                    string expectedRunId = Text(body, "expectedRunId");
                    if (!RunIdPattern.IsMatch(expectedRunId)) throw new ArgumentException("强制复位的 RunId 格式无效。");
                    args.AddRange(["-Force", "-ExpectedRunId", expectedRunId]);
                }
            }
            return PowerShell("game-pool.ps1", args, kind, requiresStorage: action is "Sync" or "Reset" or "Configure");
        }
        if (kind == "prerequisites")
        {
            string profile = DirectoryPath(Text(body, "profilePath"));
            ValidateProfile(profile);
            return PowerShell("profile-prerequisites.ps1", ["-ProfilePath", profile, "-RimWorldPath", GamePath(body)], kind);
        }
        if (kind is not ("single" or "warm" or "profile-save")) throw new ArgumentException("不支持的命令类型。");
        bool saveProfile = kind == "profile-save";
        var parameters = new Dictionary<string, object>();
        string warmCommand = kind == "warm" ? Choice(body, "command", "run", "ensure", "run", "status", "stop", "reset") : "";
        string? session = null;
        if (kind == "warm")
        {
            parameters["Command"] = warmCommand;
            session = OptionalText(body, "sessionName") ?? "default";
            if (!Regex.IsMatch(session, "^[a-zA-Z0-9_-]{1,64}$") || Regex.IsMatch(session, "^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase))
                throw new ArgumentException("常驻会话名无效。");
            parameters["SessionName"] = session;
        }
        bool passive = kind == "warm" && warmCommand is "status" or "stop";
        if (!saveProfile)
        {
            string? execMode = OptionalText(body, "executionMode");
            if (execMode is not null) parameters["ExecutionMode"] = Choice(body, "executionMode", execMode, "Standard", "Lightweight");
        }
        if (!passive)
        {
            parameters["RimWorldPath"] = GamePath(body);
            string? configuredProfile = saveProfile ? OptionalText(body, "profilePath") : Text(body, "profilePath");
            if (configuredProfile is not null)
            {
                string profile = DirectoryPath(configuredProfile);
                ValidateProfile(profile);
                parameters["ProfilePath"] = profile;
            }
            if (!saveProfile)
            {
                string environment = Choice(body, "environmentProfile", kind == "single" ? "FullVanilla" : "LeanLocal", "FullVanilla", "LeanLocal", "Preset");
                parameters["EnvironmentProfile"] = environment;
                string? preset = OptionalText(body, "presetFile");
                if (environment == "Preset" && preset is null) throw new ArgumentException("Preset 环境需要 presetFile。");
                if (preset is not null) parameters["PresetFile"] = ExistingFile(preset);
                string? mode = OptionalText(body, "launchMode");
                if (mode is not null) parameters["LaunchMode"] = Choice(body, "launchMode", mode, "Headless", "NoWindow", "Foreground", "HiddenUI");
            }
            AddSwitch(parameters, body, "buildHarness", "BuildHarness");
            string? workshop = OptionalText(body, "workshopPath");
            if (workshop is not null) parameters["WorkshopPath"] = DirectoryPath(workshop);
            string[] sources = StringArray(body, "modSources", 64).Select(DirectoryPath).ToArray();
            if (sources.Length > 0) parameters["ModSource"] = sources;
        }
        if (kind == "single")
        {
            string caseId = OptionalText(body, "case") ?? "Harness.SelfTest.Basic";
            if (caseId.Length > 256 || caseId.Any(char.IsControl)) throw new ArgumentException("Case 无效。");
            parameters["Case"] = caseId;
            foreach ((string key, string name) in new[] { ("all", "All"), ("noDeploy", "NoDeploy"), ("noAutoExit", "NoAutoExit") }) AddSwitch(parameters, body, key, name);
            if (Bool(body, "noDeploy") && Bool(body, "buildHarness")) throw new ArgumentException("NoDeploy 与 BuildHarness 不能同时启用。");
            foreach ((string key, string name, int fallback) in new[] { ("startupTimeoutSeconds", "StartupTimeoutSeconds", 240), ("runTimeoutSeconds", "RunTimeoutSeconds", 900), ("exitGraceSeconds", "ExitGraceSeconds", 30), ("noProgressTimeoutSeconds", "NoProgressTimeoutSeconds", 300), ("poolWaitSeconds", "PoolWaitSeconds", 120) })
                if (TryProperty(body, key, out _)) parameters[name] = Integer(body, key, fallback, key == "poolWaitSeconds" ? 0 : 1, 86400);
        }
        else if (saveProfile)
        {
            if (OptionalText(body, "savePath") is { } input)
            {
                string save = ExistingFile(input);
                if (!string.Equals(Path.GetExtension(save), ".rws", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("请选择 .rws 存档文件。");
                parameters["SavePath"] = save;
            }
            string? perfMode = OptionalText(body, "launchMode");
            if (perfMode is not null) parameters["LaunchMode"] = Choice(body, "launchMode", perfMode, "NoWindow", "Foreground");
            AddSwitch(parameters, body, "deep", "Deep");
        }
        else if (!passive)
        {
            string? plan = OptionalText(body, "plan");
            if (warmCommand == "run" && plan is null) throw new ArgumentException("常驻运行需要 TestPlan 文件。");
            if (plan is not null) parameters["Plan"] = PlanPath(plan);
            string[] tracked = StringArray(body, "trackedPaths", 64).Select(x => paths.Validate(x)).ToArray();
            foreach (string path in tracked) if (!Directory.Exists(path) && !File.Exists(path)) throw new ArgumentException("跟踪路径不存在：" + path);
            if (tracked.Length > 0) parameters["TrackedPath"] = tracked;
            AddSwitch(parameters, body, "forceRestart", "ForceRestart");
        }
        string script = kind == "single" ? "run-tests.ps1" : saveProfile ? "profile-save.ps1" : "warm-session.ps1";
        string preview = StandardCommand(script, parameters);
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { kind, parameters })));
        if (encoded.Length > 24576) throw new ArgumentException("启动参数过长，请减少 MOD 来源或跟踪路径。");
        AutomationCommand command = PowerShell("lib/PanelBridge.ps1", ["-Action", "Launch", "-RequestBase64", encoded], kind, session, !passive);
        return command with { Command = preview, CanCancel = kind is "single" or "profile-save" || warmCommand is "ensure" or "run" };
    }

    private void ValidateProfile(string profile)
    {
        ModsDocument(ReadText(paths.Within(profile, "Config/ModsConfig.xml")));
        foreach (string file in ProfileFileNames(profile)) ValidatePolicy(profile, file, ReadText(paths.Within(profile, file)));
    }

    public async Task<object> StartCommandAsync(JsonElement body)
    {
        AutomationProcess job = await StartPreparedCommandAsync(body);
        return new { jobId = job.Id, command = job.Command.Command, executable = job.Command.Executable, arguments = job.Command.Arguments };
    }

    // 复用命令校验、并发上限和监视器；同步查询不要求调用者再查询作业。
    public async Task<object> ExecuteOfflineAsync(JsonElement body, CancellationToken cancellationToken = default)
    {
        if (Text(body, "kind") is not ("find-step" or "validate" or "prerequisites" or "configure-mode") &&
            !(Text(body, "kind") == "warm" && OptionalText(body, "command") == "status"))
            throw new ArgumentException("同步入口仅支持离线查询与校验。");
        AutomationProcess job = await StartPreparedCommandAsync(body);
        try { await job.Completion.WaitAsync(TimeSpan.FromSeconds(45), cancellationToken); }
        catch (TimeoutException) { throw new InvalidOperationException("命令在 45 秒内未返回；进程继续完成自身清理，未强制终止它。"); }
        return CommandSummary(job);
    }

    // 异步面板作业与同步 MCP 查询沿用同一入口及并发上限；原生任务不创建子进程。
    private async Task<(AutomationCommand Command, Func<(int ExitCode, string Output)> Execute)?> PrepareNativeAsync(JsonElement body)
    {
        string kind = Text(body, "kind");
        if (kind == "pool" && (OptionalText(body, "action") ?? "Status") == "Status")
            return (new AutomationCommand("", [], "game-pool Status（进程内只读）", kind),
                () => (0, new PoolStatus(repoRoot).Get().GetRawText()));
        if (kind == "find-step")
        {
            AutomationCommand command = BuildCommand(body);
            string query = Text(body, "query");
            int limit = Integer(body, "limit", 10, 1, 100);
            return (command, () => { PlanToolResult result = PlanTools.FindStep(query, limit); return (result.ExitCode, result.Json); });
        }
        if (kind != "validate") return null;
        string? xml = null;
        string source;
        AutomationCommand validation;
        if (TryProperty(body, "xml", out JsonElement inline))
        {
            if (inline.ValueKind != JsonValueKind.String || inline.GetString() is not string text || Encoding.UTF8.GetByteCount(text) > MaximumTextBytes)
                throw new ArgumentException("内联 TestPlan 必须为不超过 4 MiB 的 XML 文本。");
            if (OptionalText(body, "plan") is not null) throw new ArgumentException("plan 与 xml 只能指定一个。");
            // 保留既有测试盘、空间和写权限门禁；内存解析不创建临时计划文件。
            JsonElement storage = await StorageAsync(true);
            source = paths.Within(Text(storage, "dataRoot"), "tasks/control-panel/validation/inline.xml", true);
            xml = text;
            validation = new AutomationCommand("", [], "test-plan-validate（内联 XML，进程内）", kind);
        }
        else
        {
            validation = BuildCommand(body);
            source = PlanPath(Text(body, "plan"));
            if (new FileInfo(source).Length > MaximumTextBytes) throw new ArgumentException("文本文件超过 4 MiB：" + source);
        }
        return (validation, () =>
        {
            // 在真正读取时重做路径检查，避免排队期间路径被替换为链接。
            if (xml is null && new FileInfo(PlanPath(source)).Length > MaximumTextBytes)
                throw new ArgumentException("文本文件超过 4 MiB：" + source);
            PlanToolResult result = xml is null ? PlanTools.Validate(source) : PlanTools.Validate(source, xml);
            return (result.ExitCode, result.Json);
        });
    }

    private async Task<AutomationProcess> StartPreparedCommandAsync(JsonElement body)
    {
        var native = await PrepareNativeAsync(body);
        AutomationCommand command = native?.Command ?? BuildCommand(body);
        if (native is null && !File.Exists(paths.Validate(command.Executable))) throw new FileNotFoundException("需要先构建或安装命令工具：" + command.Executable);
        string? requestedMode = OptionalText(body, "executionMode");
        JsonElement? storageConfiguration = command.RequiresStorage ? await StorageAsync(true, OptionalText(body, "rimWorldPath"), requestedMode) : null;
        string? effectiveMode = requestedMode is "Standard" or "Lightweight"
            ? requestedMode
            : (storageConfiguration.HasValue ? OptionalText(storageConfiguration.Value, "executionMode") : null);
        if (!string.IsNullOrWhiteSpace(effectiveMode)) command = command with { ExecutionMode = effectiveMode };
        AutomationWarmIdentity? warmIdentity = null;
        if (command.Kind == "warm" && command.CanCancel && storageConfiguration.HasValue)
        {
            string manifestPath = WarmManifestPath(storageConfiguration.Value, command.SessionName!);
            if (File.Exists(manifestPath))
            {
                JsonElement manifest = ReadJson(manifestPath);
                warmIdentity = new AutomationWarmIdentity(Text(manifest, "sessionId"), Integer(manifest, "pid", 0, 1, int.MaxValue),
                    Text(manifest, "processStartTimeUtc"), CheckedRunDirectory(storageConfiguration.Value, Text(manifest, "launcherRunDirectory")));
            }
        }
        await mutation.WaitAsync();
        try
        {
            if (jobs.Values.Count(x => x.IsRunning) >= 8) throw new InvalidOperationException("当前已有 8 个面板命令，请等待完成。");
            foreach (AutomationProcess completed in jobs.Values.Where(x => !x.IsRunning).OrderBy(x => x.StartedAt).Take(Math.Max(0, jobs.Count - 63)))
                if (jobs.TryRemove(completed.Id, out _)) completed.Dispose();
            var job = native is not null ? new AutomationProcess(command, native.Value.Execute) : new AutomationProcess(command, repoRoot, warmIdentity);
            jobs[job.Id] = job;
            return job;
        }
        finally { mutation.Release(); }
    }

    public async Task<object> JobAsync(string id, long after)
    {
        if (id.StartsWith("external:", StringComparison.OrdinalIgnoreCase))
            return await ExternalJobSnapshotAsync(id, after);
        AutomationProcess job = GetJob(id);
        object? liveProgress = null;
        if (job.RunDirectory is string runDirectory)
        {
            try
            {
                string root = await Task.Run(() => new StorageStatus(repoRoot).GetOnlineRunsRoot(job.Command.ExecutionMode));
                string run = CheckedRunDirectory(root, runDirectory);
                foreach (string name in new[] { "PoolWorker.stdout.log", "PoolWorker.stderr.log" }) job.TailFile(paths.Within(run, name), name);
                liveProgress = ReadLiveProgress(run);
            }
            catch (Exception ex) when (IsInputError(ex)) { return job.Snapshot(after, warning: ex.Message); }
        }
        return job.Snapshot(after, liveProgress: liveProgress);
    }

    // 探测重启面板前或由命令行/Agent 启动、当前仍占用测试槽位的后台运行，使其在面板可见。
    private List<object> DiscoverExternalActiveJobs(HashSet<string> knownLocalRunIds)
    {
        var external = new List<object>();
        var seen = new HashSet<string>(knownLocalRunIds, StringComparer.OrdinalIgnoreCase);
        try
        {
            JsonElement pool = new PoolStatus(repoRoot).Get();
            if (TryProperty(pool, "Slots", out JsonElement slots) && slots.ValueKind == JsonValueKind.Array)
            {
                int slotIndex = 0;
                foreach (JsonElement slot in slots.EnumerateArray())
                {
                    slotIndex++;
                    string status = OptionalText(slot, "Status") ?? "";
                    string runId = OptionalText(slot, "RunId") ?? "";
                    if (!IsPoolActiveStatus(status) || !RunIdPattern.IsMatch(runId) || !seen.Add(runId)) continue;
                    int? gamePid = TryProperty(slot, "GamePid", out JsonElement pidEl) && pidEl.ValueKind == JsonValueKind.Number && pidEl.TryGetInt32(out int p) ? p : null;
                    external.Add(BuildExternalJobSummary(runId, slotIndex, gamePid));
                }
            }
            if (TryProperty(pool, "LocalRecovery", out JsonElement localRec) && localRec.ValueKind == JsonValueKind.Object)
            {
                string state = OptionalText(localRec, "State") ?? "";
                string runId = OptionalText(localRec, "RunId") ?? "";
                if (IsPoolActiveStatus(state) && RunIdPattern.IsMatch(runId) && seen.Add(runId))
                {
                    int slotNum = TryProperty(localRec, "SlotNumber", out JsonElement sEl) && sEl.ValueKind == JsonValueKind.Number && sEl.TryGetInt32(out int sn) ? sn : 1;
                    int? gamePid = TryProperty(localRec, "GamePid", out JsonElement pidEl) && pidEl.ValueKind == JsonValueKind.Number && pidEl.TryGetInt32(out int p) ? p : null;
                    external.Add(BuildExternalJobSummary(runId, slotNum, gamePid));
                }
            }
        }
        catch { }
        return external;
    }

    private static bool IsPoolActiveStatus(string status) =>
        status.Equals("Active", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("Leased", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("Running", StringComparison.OrdinalIgnoreCase);

    private static DateTimeOffset ParseRunIdStartTime(string runId)
    {
        if (runId.Length >= 15 && DateTime.TryParseExact(runId[..15], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTime parsed))
            return new DateTimeOffset(parsed);
        return DateTimeOffset.UtcNow;
    }

    private static object BuildExternalJobSummary(string runId, int slotNumber, int? gamePid)
    {
        string id = "external:" + runId;
        DateTimeOffset started = ParseRunIdStartTime(runId);
        return new
        {
            id,
            jobId = id,
            kind = "external-run",
            command = $"后台/先前会话正在槽位 0{slotNumber} 运行 ({runId})" + (gamePid.HasValue ? $" · 游戏 PID {gamePid}" : ""),
            status = "Running",
            startedAt = started,
            startedAtUtc = started.ToUniversalTime().ToString("o"),
            endedAt = (DateTimeOffset?)null,
            exitCode = (int?)null,
            canCancel = false,
            isExternal = true,
            runId,
            slotNumber,
            gamePid
        };
    }

    private ExternalJobLog GetExternalJobLog(string runId, int slotNumber)
    {
        lock (externalLogGate)
        {
            if (!externalLogs.TryGetValue(runId, out var entry))
            {
                if (externalLogs.Count >= ExternalLogHistoryLimit)
                    externalLogs.Remove(externalLogs.MinBy(pair => pair.Value.LastAccess).Key);
                entry.Log = new ExternalJobLog($"[后台追踪] 轮次 {runId}（槽位 {slotNumber:00}）");
            }
            externalLogs[runId] = (entry.Log, ++externalLogAccess);
            return entry.Log;
        }
    }

    private async Task<object> ExternalJobSnapshotAsync(string id, long after)
    {
        string runId = id["external:".Length..];
        if (!RunIdPattern.IsMatch(runId)) throw new ArgumentException("无效的外部任务编号：" + id);
        bool stillActive = false;
        int slotNumber = 1;
        int? gamePid = null;
        try
        {
            JsonElement pool = new PoolStatus(repoRoot).Get();
            if (TryProperty(pool, "Slots", out JsonElement slots) && slots.ValueKind == JsonValueKind.Array)
            {
                int idx = 0;
                foreach (JsonElement slot in slots.EnumerateArray())
                {
                    idx++;
                    if (string.Equals(OptionalText(slot, "RunId"), runId, StringComparison.OrdinalIgnoreCase) &&
                        IsPoolActiveStatus(OptionalText(slot, "Status") ?? ""))
                    {
                        stillActive = true;
                        slotNumber = idx;
                        if (TryProperty(slot, "GamePid", out JsonElement pidEl) && pidEl.ValueKind == JsonValueKind.Number && pidEl.TryGetInt32(out int p)) gamePid = p;
                        break;
                    }
                }
            }
            if (!stillActive && TryProperty(pool, "LocalRecovery", out JsonElement rec) && rec.ValueKind == JsonValueKind.Object &&
                string.Equals(OptionalText(rec, "RunId"), runId, StringComparison.OrdinalIgnoreCase) &&
                IsPoolActiveStatus(OptionalText(rec, "State") ?? ""))
            {
                stillActive = true;
                if (TryProperty(rec, "SlotNumber", out JsonElement sEl) && sEl.ValueKind == JsonValueKind.Number && sEl.TryGetInt32(out int sn)) slotNumber = sn;
                if (TryProperty(rec, "GamePid", out JsonElement pidEl) && pidEl.ValueKind == JsonValueKind.Number && pidEl.TryGetInt32(out int p)) gamePid = p;
            }
        }
        catch { }

        object? liveProgress = null;
        ExternalJobLog.Page? logPage = null;
        string? runDir = null;
        int? exitCode = null;
        string status = stillActive ? "Running" : "AwaitingSummary";
        string? warning = stillActive
            ? "该任务由先前的面板会话或外部启动，面板已自动接管只读进度追踪，请等待其自然结束。"
            : "正在等待本轮运行摘要确认最终结果。";

        var storage = new StorageStatus(repoRoot);
        try
        {
            // 摘要在本机，测试盘断开或槽位仍待复位时也可以读取本轮结论。
            string recordsRoot = paths.Validate(storage.RecordsRoot());
            JsonElement? summary = TryReadJsonElement(paths.Within(recordsRoot, runId + ".json"));
            if (summary is JsonElement record && OptionalText(record, "runId") == runId)
            {
                string? finalStatus = OptionalText(record, "status");
                int? finalCode = TryProperty(record, "exitCode", out JsonElement code) &&
                    code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out int value) ? value : null;
                if ((finalStatus == "Completed" && finalCode == 0) || finalStatus is "Failed" or "Blocked")
                {
                    status = finalStatus;
                    exitCode = finalStatus == "Completed" || finalCode != 0 ? finalCode : null;
                    warning = OptionalText(record, "cause");
                }
            }
        }
        catch (Exception ex) when (IsInputError(ex)) { warning = "无法读取本轮运行摘要：" + ex.Message; }

        if (status == "AwaitingSummary")
        {
            DateTimeOffset waitStarted = externalSummaryWaitStarted.GetOrAdd(runId, _ => DateTimeOffset.UtcNow);
            if (DateTimeOffset.UtcNow - waitStarted >= ExternalSummaryGracePeriod)
            {
                // 异常中断且槽位已被复位时可能永远不会落盘终态摘要，超时后终止轮询避免面板无限等待。
                status = "Failed";
                warning = "任务已离开活动槽位，但超过 20 秒仍未写入最终运行摘要（可能异常中断或槽位已被复位），请检查运行目录或槽位记录。";
                externalSummaryWaitStarted.TryRemove(runId, out _);
            }
        }
        else
        {
            externalSummaryWaitStarted.TryRemove(runId, out _);
        }

        bool finished = status is "Completed" or "Failed" or "Blocked";
        try
        {
            // 外部槽位任务来自标准游戏池，直接核验标准运行根目录在线状态，避免轮询触发完整环境探测。
            string runsRoot = await Task.Run(() => storage.GetOnlineRunsRoot("Standard"));
            string candidate = paths.Within(runsRoot, runId);
            if (Directory.Exists(candidate))
            {
                runDir = candidate;
                string stdout = paths.Within(candidate, "PoolWorker.stdout.log");
                string stderr = paths.Within(candidate, "PoolWorker.stderr.log");
                logPage = GetExternalJobLog(runId, slotNumber).ReadPage(stdout, stderr, after, finished);
                liveProgress = ReadLiveProgress(candidate);
            }
        }
        catch (Exception ex) when (IsInputError(ex)) { warning ??= ex.Message; }
        if (logPage?.Warning is string logWarning) warning = string.IsNullOrWhiteSpace(warning) ? logWarning : warning + " " + logWarning;

        DateTimeOffset started = ParseRunIdStartTime(runId);
        return new
        {
            id,
            jobId = id,
            kind = "external-run",
            command = $"后台/先前会话运行 ({runId})" + (gamePid.HasValue ? $" · 游戏 PID {gamePid}" : ""),
            status,
            startedAt = started,
            startedAtUtc = started.ToUniversalTime().ToString("o"),
            endedAt = finished ? DateTimeOffset.UtcNow : (DateTimeOffset?)null,
            exitCode,
            canCancel = false,
            isExternal = true,
            runId,
            slotNumber,
            gamePid,
            runDirectory = runDir,
            warning,
            logGeneration = logPage?.Generation,
            firstSequence = logPage?.FirstSequence,
            nextSequence = logPage?.NextSequence ?? after,
            hasMoreLogs = logPage?.HasMore ?? false,
            lines = logPage?.Lines ?? [],
            liveProgress
        };
    }

    // 只读探测玩家本机默认 RimWorld 数据目录下的存档清单与当前启用的 MOD 列表。
    public object InspectPlayerSaveEnvironment(string? rimWorldPath)
    {
        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string playerRoot = Path.GetFullPath(Path.Combine(localApp, "..", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios"));
        bool exists = Directory.Exists(playerRoot);
        var saves = new List<object>();
        var activeMods = new List<object>();
        string? modsConfigPath = null;
        var nameLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(rimWorldPath))
        {
            try
            {
                string game = DirectoryPath(rimWorldPath);
                var scanRoots = new List<string> { paths.Within(game, "Data"), paths.Within(game, "Mods") };
                string? steamApps = Directory.GetParent(game)?.Parent?.FullName;
                if (steamApps is not null) scanRoots.Add(Path.Combine(steamApps, "workshop", "content", "294100"));
                foreach (string root in scanRoots)
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string dir in Directory.EnumerateDirectories(root).Take(3000))
                    {
                        try
                        {
                            string about = Path.Combine(dir, "About", "About.xml");
                            if (!File.Exists(about)) continue;
                            XElement? rootEl = PathGuard.ReadXml(ReadText(about)).Root;
                            string pid = rootEl?.Elements().FirstOrDefault(x => x.Name.LocalName.Equals("packageId", StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";
                            string title = rootEl?.Elements().FirstOrDefault(x => x.Name.LocalName.Equals("name", StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";
                            if (pid.Length > 0 && title.Length > 0 && !nameLookup.ContainsKey(pid)) nameLookup[pid] = title;
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        if (exists)
        {
            string savesDir = Path.Combine(playerRoot, "Saves");
            if (Directory.Exists(savesDir))
            {
                foreach (FileInfo fi in new DirectoryInfo(savesDir).EnumerateFiles("*.rws").OrderByDescending(f => f.LastWriteTimeUtc).Take(100))
                {
                    saves.Add(new { name = fi.Name, path = fi.FullName, sizeBytes = fi.Length, lastWriteUtc = fi.LastWriteTimeUtc.ToString("o") });
                }
            }
            string candidateMods = Path.Combine(playerRoot, "Config", "ModsConfig.xml");
            if (File.Exists(candidateMods))
            {
                modsConfigPath = candidateMods;
                try
                {
                    XDocument doc = ModsDocument(ReadText(candidateMods));
                    foreach (XElement li in doc.Root!.Element("activeMods")!.Elements("li"))
                    {
                        string pid = li.Value.Trim();
                        if (pid.Length == 0) continue;
                        nameLookup.TryGetValue(pid, out string? displayName);
                        activeMods.Add(new { packageId = pid, name = displayName ?? pid });
                    }
                }
                catch { }
            }
        }
        return new { playerRoot, exists, modsConfigPath, saves, activeMods, modNames = nameLookup };
    }

    // 流式读取 RimWorld .rws 存档头部的 <meta> 节点，毫秒级提取存档自带的 modIds 与 modNames。
    public object ReadSaveMods(JsonElement body)
    {
        string savePath = ExistingFile(Text(body, "savePath"));
        if (!string.Equals(Path.GetExtension(savePath), ".rws", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择 .rws 存档文件。");
        var modIds = new List<string>();
        var modNames = new List<string>();
        string gameVersion = "";
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreWhitespace = true };
        using var stream = new FileStream(savePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = XmlReader.Create(stream, settings);
        bool inMeta = false;
        string? currentList = null;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (reader.Name == "meta") { inMeta = true; continue; }
                if (!inMeta) continue;
                if (reader.Name == "gameVersion") { gameVersion = reader.ReadElementContentAsString().Trim(); continue; }
                if (reader.Name is "modIds" or "modNames") { currentList = reader.Name; continue; }
                if (reader.Name == "li" && currentList is not null)
                {
                    string text = reader.ReadElementContentAsString().Trim();
                    if (currentList == "modIds") modIds.Add(text);
                    else if (currentList == "modNames") modNames.Add(text);
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (reader.Name is "modIds" or "modNames") currentList = null;
                else if (reader.Name == "meta") break;
            }
        }
        var mods = new List<object>();
        for (int i = 0; i < modIds.Count; i++)
        {
            string id = modIds[i];
            if (string.IsNullOrWhiteSpace(id)) continue;
            string name = i < modNames.Count && !string.IsNullOrWhiteSpace(modNames[i]) ? modNames[i] : id;
            mods.Add(new { packageId = id, name });
        }
        return new { savePath, gameVersion, mods };
    }

    // 在绑定数据目录中生成一份仅用于本次存档性能检测的临时副本 Profile，绝不修改玩家原游戏配置。
    public async Task<object> PrepareSavePerfProfileAsync(JsonElement body)
    {
        string[] ids = StringArray(body, "activeMods", 2000, required: true);
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clean = new List<string>();
        foreach (string id in ids)
        {
            if (!Regex.IsMatch(id, "^[A-Za-z0-9][A-Za-z0-9._-]{0,255}$", RegexOptions.CultureInvariant))
                throw new ArgumentException("MOD packageId 格式无效：" + id);
            if (unique.Add(id)) clean.Add(id);
        }
        JsonElement storage = await StorageAsync(true);
        string profileDir = paths.Within(Text(storage, "dataRoot"), "tasks/control-panel/save-perf-profiles/" + Guid.NewGuid().ToString("N"), true);
        string targetConfig = paths.Within(profileDir, "Config/ModsConfig.xml", true);
        string versionText = "1.7";
        try
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string playerMods = Path.GetFullPath(Path.Combine(localApp, "..", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios", "Config", "ModsConfig.xml"));
            if (File.Exists(playerMods))
            {
                XDocument orig = ModsDocument(ReadText(playerMods));
                string? v = orig.Root?.Element("version")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(v)) versionText = v;
            }
        }
        catch { }
        var doc = new XDocument(new XElement("ModsConfigData",
            new XElement("version", versionText),
            new XElement("activeMods", clean.Select(id => new XElement("li", id))),
            new XElement("knownExpansions")));
        paths.AtomicWrite(targetConfig, doc.ToString());
        return new { profilePath = profileDir, activeModCount = clean.Count };
    }

    // 探测本机常见 Steam 目录下的 RimWorld 安装，供面板一键填入。
    public object DetectRimWorldInstalls()
    {
        var candidates = new List<string>();
        string? envDir = Environment.GetEnvironmentVariable("RIMWORLD_DIR");
        if (!string.IsNullOrWhiteSpace(envDir)) candidates.Add(envDir);
        foreach (string drive in EnumerateFixedDrives())
        {
            candidates.Add($@"{drive}:\Program Files (x86)\Steam\steamapps\common\RimWorld");
            candidates.Add($@"{drive}:\Steam\steamapps\common\RimWorld");
            candidates.Add($@"{drive}:\SteamLibrary\steamapps\common\RimWorld");
        }
        var found = new List<object>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in candidates)
        {
            try
            {
                string full = paths.Validate(raw);
                if (!seen.Add(full) || !Directory.Exists(full)) continue;
                string versionFile = paths.Within(full, "Version.txt");
                if (!File.Exists(versionFile)) continue;
                string version = ReadText(versionFile).Trim();
                string workshop = DeriveWorkshopPath(full);
                found.Add(new { path = full, version, workshopPath = workshop });
            }
            catch { }
        }
        return new { installs = found };
    }

    private string DeriveWorkshopPath(string rimWorldDir)
    {
        try
        {
            string? steamApps = Directory.GetParent(rimWorldDir)?.Parent?.FullName;
            if (steamApps is null) return "";
            string candidate = Path.Combine(steamApps, "workshop", "content", "294100");
            return Directory.Exists(candidate) ? paths.Validate(candidate) : "";
        }
        catch { return ""; }
    }

    // 读取已保存的面板本机路径偏好（游戏目录与创意工坊目录）；未保存时自动静默探测一次。
    public object GetPanelPreferences()
    {
        string rimWorldPath = "";
        string workshopPath = "";
        bool autoDetected = false;
        try
        {
            string prefPath = Path.Combine(new StorageStatus(repoRoot).RecordsRoot(), "panel-preferences.json");
            if (File.Exists(prefPath))
            {
                JsonElement saved = ReadJson(prefPath);
                rimWorldPath = OptionalText(saved, "rimWorldPath") ?? "";
                workshopPath = OptionalText(saved, "workshopPath") ?? "";
            }
        }
        catch { }

        if (string.IsNullOrWhiteSpace(rimWorldPath))
        {
            string? envDir = Environment.GetEnvironmentVariable("RIMWORLD_DIR");
            if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir))
            {
                rimWorldPath = envDir;
            }
            else
            {
                foreach (string drive in EnumerateFixedDrives())
                {
                    foreach (string sub in new[] { @"Program Files (x86)\Steam\steamapps\common\RimWorld", @"Steam\steamapps\common\RimWorld", @"SteamLibrary\steamapps\common\RimWorld" })
                    {
                        string candidate = $@"{drive}:\{sub}";
                        if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "Version.txt")))
                        {
                            rimWorldPath = candidate;
                            autoDetected = true;
                            break;
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(rimWorldPath)) break;
                }
            }
        }
        if (string.IsNullOrWhiteSpace(workshopPath) && !string.IsNullOrWhiteSpace(rimWorldPath))
        {
            workshopPath = DeriveWorkshopPath(rimWorldPath);
        }
        return new { rimWorldPath, workshopPath, autoDetected };
    }

    // 原子保存面板本机路径偏好（不修改 storage.json 存储绑定）。
    public object SavePanelPreferences(JsonElement body)
    {
        string rimWorldPath = OptionalText(body, "rimWorldPath") ?? "";
        string workshopPath = OptionalText(body, "workshopPath") ?? "";
        if (!string.IsNullOrWhiteSpace(rimWorldPath)) rimWorldPath = DirectoryPath(rimWorldPath);
        if (!string.IsNullOrWhiteSpace(workshopPath)) workshopPath = DirectoryPath(workshopPath);
        else if (!string.IsNullOrWhiteSpace(rimWorldPath)) workshopPath = DeriveWorkshopPath(rimWorldPath);
        string recordsRoot = new StorageStatus(repoRoot).RecordsRoot();
        string prefPath = paths.Within(recordsRoot, "panel-preferences.json", true);
        string json = JsonSerializer.Serialize(new
        {
            schema = 1,
            rimWorldPath,
            workshopPath,
            updatedAtUtc = DateTime.UtcNow.ToString("o")
        }, new JsonSerializerOptions { WriteIndented = true });
        paths.AtomicWrite(prefPath, json);
        return new { rimWorldPath, workshopPath, saved = true };
    }

    // 列出内置示例模板与用户在面板中保存的 XML 计划，供方案 A/B 载入。
    public async Task<object> ListPlanTemplatesAsync()
    {
        var items = new List<object>();
        string exampleDir = paths.Within(repoRoot, "examples/testplans");
        if (Directory.Exists(exampleDir))
        {
            foreach (string file in Directory.EnumerateFiles(exampleDir, "*.xml").Order(StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(file);
                if (name.Contains("invalid", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("intentional-fail", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    paths.Validate(file);
                    if (new FileInfo(file).Length > MaximumTextBytes) continue;
                    items.Add(new { name, source = "example", path = file, xml = ReadText(file) });
                }
                catch { }
            }
        }
        try
        {
            JsonElement storage = await StorageAsync(false);
            if (TryProperty(storage, "dataRoot", out JsonElement rootElem) && rootElem.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(rootElem.GetString()))
            {
                string savedDir = paths.Within(rootElem.GetString()!, "tasks/control-panel/plans");
                if (Directory.Exists(savedDir))
                {
                    foreach (string file in Directory.EnumerateFiles(savedDir, "*.xml").OrderDescending(StringComparer.OrdinalIgnoreCase).Take(64))
                    {
                        try
                        {
                            paths.Validate(file);
                            if (new FileInfo(file).Length > MaximumTextBytes) continue;
                            items.Add(new { name = Path.GetFileName(file), source = "saved", path = file, xml = ReadText(file) });
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }
        return new { templates = items };
    }

    // 将用户在面板中通过模板或可视化步骤生成的 XML 原子保存到绑定数据目录，并立即返回静态校验结果。
    public async Task<object> SavePlanAsync(JsonElement body)
    {
        string rawName = Text(body, "name").Trim();
        if (!rawName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) rawName += ".xml";
        if (!Regex.IsMatch(rawName, @"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}\.xml$", RegexOptions.CultureInvariant))
            throw new ArgumentException("计划文件名须以字母或数字开头，仅允许字母、数字、点、连字符或下划线。");
        string xml = Text(body, "xml");
        if (Encoding.UTF8.GetByteCount(xml) > MaximumTextBytes) throw new ArgumentException("计划 XML 超过 4 MiB。");
        _ = PathGuard.ReadXml(xml);
        JsonElement storage = await StorageAsync(true);
        string target = paths.Within(Text(storage, "dataRoot"), "tasks/control-panel/plans/" + rawName, true);
        paths.AtomicWrite(target, xml);
        PlanToolResult validation = PlanTools.Validate(target, xml);
        object? validationJson = null;
        try { validationJson = JsonSerializer.Deserialize<JsonElement>(validation.Json); } catch { }
        return new { path = target, name = rawName, valid = validation.ExitCode == 0, validation = validationJson };
    }

    // 从运行目录只读采集实时阶段、用例状态、XML 步骤进度与末条遥测心跳；容错忽略写盘瞬间竞争。
    private object? ReadLiveProgress(string runDirectory)
    {
        JsonElement? launchStages = TryReadJsonElement(paths.Within(runDirectory, "LaunchStages.json"));
        JsonElement? runState = TryReadJsonElement(paths.Within(runDirectory, "RunState.json"));
        JsonElement? planProgress = TryReadJsonElement(paths.Within(runDirectory, "TestPlanProgress.json"));
        JsonElement? telemetry = TryReadLastJsonLine(paths.Within(runDirectory, "RuntimeTelemetry.jsonl"));
        if (launchStages is null && runState is null && planProgress is null && telemetry is null) return null;
        return new { launchStages, runState, planProgress, telemetry };
    }

    private static JsonElement? TryReadJsonElement(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length == 0 || stream.Length > 2 * 1024 * 1024) return null;
            using var doc = JsonDocument.Parse(stream);
            return doc.RootElement.Clone();
        }
        catch { return null; }
    }

    private static JsonElement? TryReadLastJsonLine(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length == 0) return null;
            int tailBytes = (int)Math.Min(stream.Length, 8192);
            stream.Seek(-tailBytes, SeekOrigin.End);
            byte[] buffer = new byte[tailBytes];
            int read = 0;
            while (read < tailBytes)
            {
                int n = stream.Read(buffer, read, tailBytes - read);
                if (n == 0) break;
                read += n;
            }
            string text = Encoding.UTF8.GetString(buffer, 0, read);
            string[] parts = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                string candidate = parts[i].Trim();
                if (!candidate.StartsWith('{')) continue;
                try
                {
                    using var doc = JsonDocument.Parse(candidate);
                    return doc.RootElement.Clone();
                }
                catch { }
            }
            return null;
        }
        catch { return null; }
    }

    private async Task<object> CancelAsync(AutomationProcess job)
    {
        if (!job.IsRunning) return new { accepted = false, message = "命令已结束。", job = job.Snapshot(includeLines: false) };
        if (!job.Command.CanCancel)
            return new { accepted = false, message = "此命令没有协作取消协议；请等待当前操作结束。面板不会强杀进程。" };
        JsonElement storage = await StorageAsync(false, executionModeOverride: job.Command.ExecutionMode);
        RequireOnline(storage);
        string? run = job.RunDirectory;
        if (job.Command.Kind == "warm")
        {
            AutomationWarmIdentity? expected = job.WarmIdentity;
            if (expected is null || job.SelectedWarmPid != expected.Pid)
                return new { accepted = false, message = "当前作业尚未确认复用启动时的会话；新建、构建或重启阶段无法安全取消，请等待启动器完成自身超时与回收。" };
            string manifestPath = WarmManifestPath(storage, job.Command.SessionName!);
            if (!File.Exists(manifestPath)) return new { accepted = false, message = "作业绑定的常驻会话回执已不存在，未发送关闭请求。" };
            JsonElement manifest = ReadJson(manifestPath);
            if (Text(manifest, "sessionId") != expected.SessionId || Integer(manifest, "pid", 0, 1, int.MaxValue) != expected.Pid ||
                Text(manifest, "processStartTimeUtc") != expected.StartTimeUtc ||
                !string.Equals(Text(manifest, "launcherRunDirectory"), expected.RunDirectory, StringComparison.OrdinalIgnoreCase))
                return new { accepted = false, message = "会话身份已变化，无法将当前作业取消请求用于其他轮次。" };
            run = expected.RunDirectory;
        }
        if (!job.IsRunning) return new { accepted = false, message = "命令已结束，未发送关闭请求。" };
        if (run is null) return new { accepted = false, message = "启动器尚未返回运行目录，请稍后重试取消。" };
        run = CheckedRunDirectory(storage, run);
        if (job.Command.Kind == "single")
        {
            JsonElement requester = ReadJson(paths.Within(run, "PoolRequester.json"));
            if (Integer(requester, "pid", 0, 1, int.MaxValue) != job.ProcessId ||
                OptionalText(requester, "startTicks") != job.ProcessStartTicks.ToString(CultureInfo.InvariantCulture))
                throw new InvalidOperationException("运行请求进程身份不符，已拒绝取消。");
            // 取消标记仅覆盖启动前阶段；运行中的关闭还必须得到 Runtime Agent 确认。
            paths.AtomicWrite(paths.Within(run, "Cancel.request", true), "cancel");
        }
        string ownershipPath = paths.Within(run, "ProcessOwnership.json");
        if (!File.Exists(ownershipPath))
        {
            if (job.Command.Kind == "warm") return new { accepted = false, message = "缺少游戏进程身份回执，未发送关闭请求。" };
            job.MarkCancelRequested("已写入启动前取消请求；若游戏已跨过创建阶段，请再次取消以请求受控关闭。");
            return new { accepted = true, message = "启动前取消请求已写入，需等待启动器证据确认最终状态。", job = job.Snapshot(includeLines: false) };
        }
        JsonElement ownership = ReadJson(ownershipPath);
        int gamePid = Integer(ownership, "processId", 0, 1, int.MaxValue);
        if (job.Command.Kind == "warm" && (job.WarmIdentity!.Pid != gamePid ||
            Text(ownership, "processStartTimeUtc") != job.WarmIdentity.StartTimeUtc))
            throw new InvalidOperationException("游戏进程回执与作业绑定的常驻会话不符，未发送关闭请求。");
        string controller = paths.Within(run, "Tools/controller/RimWorldAutoTestHarness.Controller.exe");
        var command = new AutomationCommand(controller,
            ["--run-dir", run, "runtime-agent", "--agent-command", "game.shutdown", "--agent-expected-pid", gamePid.ToString(CultureInfo.InvariantCulture), "--discover-timeout", "2", "--agent-timeout", "20"],
            "Runtime Agent game.shutdown", "cancel");
        var result = await CaptureAsync(command);
        if (result.ExitCode != 0) return new { accepted = false, message = "关闭请求未获确认；启动器将继续按既有超时和回收规则处理。", output = result.Output, error = result.Error };
        JsonElement envelope = ParseOutput(result.Output);
        JsonElement response = ParseOutput(Text(envelope, "response"));
        bool acknowledged = Bool(envelope, "ok") && Bool(response, "success") && TryProperty(response, "result", out JsonElement content) && Bool(content, "shutdownRequested");
        if (acknowledged) job.MarkCancelRequested("Runtime Agent 已确认关闭请求，等待原启动器保存证据并复位槽位。");
        return new { accepted = acknowledged, message = acknowledged ? "关闭请求已确认，正在等待原启动器完成回收。" : "Runtime Agent 未确认关闭；未终止任何进程。", job = job.Snapshot(includeLines: false) };
    }

    public async Task<object> RunsAsync(int limit = 500)
    {
        if (limit is < 1 or > 500) throw new ArgumentException("limit 必须为 1–500。");
        JsonElement storage = await StorageAsync(false);
        string records = paths.Validate(Text(storage, "recordsRoot"));
        var runs = new List<JsonElement>();
        var savePerfRunIds = new List<string>();
        var errors = new List<string>();
        bool truncated = false;
        bool online = Bool(storage, "online");
        string? dataRoot = online ? OptionalText(storage, "dataRoot") : null;
        bool standardOnline = false;
        string? standardDataRoot = null;
        bool lightweightOnline = false;
        string? lightweightDataRoot = null;
        string? currentMode = OptionalText(storage, "mode");
        if (currentMode == "Lightweight")
        {
            lightweightOnline = online;
            lightweightDataRoot = dataRoot;
            try
            {
                JsonElement stdStorage = await StorageAsync(false, executionModeOverride: "Standard");
                standardOnline = Bool(stdStorage, "online");
                standardDataRoot = standardOnline ? OptionalText(stdStorage, "dataRoot") : null;
            }
            catch { }
        }
        else
        {
            standardOnline = online;
            standardDataRoot = dataRoot;
            try
            {
                JsonElement lwStorage = await StorageAsync(false, executionModeOverride: "Lightweight");
                lightweightOnline = Bool(lwStorage, "online");
                lightweightDataRoot = lightweightOnline ? OptionalText(lwStorage, "dataRoot") : null;
            }
            catch { }
        }
        if (Directory.Exists(records))
        {
            // 流式保留最新的 limit + 1 条 RunId 摘要，避免历史目录文件增多后因固定上限导致近期查询失效。
            int keep = limit + 1;
            var latest = new SortedSet<(string Id, string Path)>(
                Comparer<(string Id, string Path)>.Create((a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id)));
            foreach (string file in Directory.EnumerateFiles(records, "*.json"))
            {
                string id = Path.GetFileNameWithoutExtension(file);
                if (!RunIdPattern.IsMatch(id)) continue;
                if (latest.Count < keep)
                {
                    latest.Add((id, file));
                }
                else if (StringComparer.Ordinal.Compare(id, latest.Min.Id) > 0)
                {
                    latest.Remove(latest.Min);
                    latest.Add((id, file));
                }
            }
            string[] candidates = latest.Reverse().Select(x => x.Path).ToArray();
            truncated = candidates.Length > limit;
            foreach (string file in candidates.Take(limit))
            {
                try
                {
                    JsonElement record = ReadJson(paths.Validate(file));
                    string id = Path.GetFileNameWithoutExtension(file);
                    if (Text(record, "runId") != id) throw new ArgumentException("摘要 RunId 不符。");
                    runs.Add(record);
                    string? rel = OptionalText(record, "evidence")?.Replace('\\', '/');
                    if (rel == "runs/" + id || rel == "runs/WarmRuns/" + id)
                    {
                        if (standardOnline && !string.IsNullOrWhiteSpace(standardDataRoot))
                        {
                            try
                            {
                                if (File.Exists(paths.Within(standardDataRoot, rel + "/SavePerfReport.json")))
                                    savePerfRunIds.Add(id);
                            }
                            catch { }
                        }
                    }
                    else if (rel == "lightweight/runs/" + id || rel == "lightweight/runs/WarmRuns/" + id)
                    {
                        try
                        {
                            string mappedRel = rel["lightweight/".Length..];
                            string? lwDir = ResolveLightweightEvidenceDirectory(mappedRel, record, lightweightOnline, lightweightDataRoot, standardDataRoot);
                            if (lwDir is not null && File.Exists(paths.Within(lwDir, "SavePerfReport.json")))
                                savePerfRunIds.Add(id);
                        }
                        catch { }
                    }
                }
                catch (Exception ex) when (IsInputError(ex)) { errors.Add(Path.GetFileName(file) + "：" + ex.Message); }
            }
        }
        return new { runs, savePerfRunIds, errors, truncated, storage };
    }

    public async Task<object> RunAsync(string id)
    {
        if (!RunIdPattern.IsMatch(id)) throw new ArgumentException("RunId 格式无效。");
        string records = paths.Validate(new StorageStatus(repoRoot).RecordsRoot());
        JsonElement record = ReadJson(paths.Within(records, id + ".json"));
        if (Text(record, "runId") != id) throw new ArgumentException("运行摘要身份不符。");
        var evidence = new Dictionary<string, JsonElement>();
        var files = new List<object>();
        var errors = new List<string>();
        object? savePerformance = null;
        object? logSummary = null;
        string? directory = null;
        string relative = Text(record, "evidence").Replace('\\', '/');
        bool isLightweightEvidence = relative == "lightweight/runs/" + id || relative == "lightweight/runs/WarmRuns/" + id;
        bool isStandardEvidence = relative == "runs/" + id || relative == "runs/WarmRuns/" + id;
        if (!isLightweightEvidence && !isStandardEvidence) throw new ArgumentException("运行证据目录与摘要身份不符。");
        JsonElement storage = await StorageAsync(false, executionModeOverride: isLightweightEvidence ? "Lightweight" : "Standard");
        bool storageOnline = Bool(storage, "online");
        if (isLightweightEvidence)
        {
            string mappedRelative = relative["lightweight/".Length..];
            string? currentLwRoot = storageOnline ? OptionalText(storage, "dataRoot") : null;
            string? boundDataRoot = storageOnline ? OptionalText(storage, "boundDataRoot") : null;
            directory = ResolveLightweightEvidenceDirectory(mappedRelative, record, storageOnline, currentLwRoot, boundDataRoot);
        }
        else if (storageOnline)
        {
            directory = paths.Within(Text(storage, "dataRoot"), relative);
        }
        if (directory is not null)
        {
            foreach (string name in EvidenceNames)
            {
                try
                {
                    string file = paths.Within(directory, name);
                    if (!File.Exists(file)) continue;
                    files.Add(new { name, path = file, size = new FileInfo(file).Length });
                    evidence[name] = ReadJson(file);
                }
                catch (Exception ex) when (IsInputError(ex)) { errors.Add(name + "：" + ex.Message); }
            }
            foreach (string name in new[] { "SavePerfReport.json", "SavePerfSummary.md" })
            {
                try
                {
                    string file = paths.Within(directory, name);
                    if (!File.Exists(file)) continue;
                    files.Add(new { name, path = file, size = new FileInfo(file).Length });
                    if (name == "SavePerfReport.json")
                    {
                        JsonElement report = ReadJson(file);
                        if (Text(report, "runId") != id) throw new ArgumentException("存档性能报告 RunId 不符。");
                        savePerformance = SavePerformanceSummary(report);
                    }
                }
                catch (Exception ex) when (IsInputError(ex)) { errors.Add(name + "：" + ex.Message); }
            }
            if (relative.Contains("/WarmRuns/", StringComparison.Ordinal) &&
                evidence.TryGetValue("TestPlanResult.json", out JsonElement planEvidence) &&
                TryProperty(planEvidence, "runtimeHealth", out JsonElement health) &&
                TryProperty(health, "logSummary", out JsonElement planLogs) &&
                planLogs.ValueKind == JsonValueKind.Object)
                logSummary = planLogs;
            else
                logSummary = BuildLogSummary(directory);
        }
        else errors.Add(OptionalText(storage, "reason") ?? "测试盘离线，仅显示本机运行摘要。");
        JsonElement? result = evidence.TryGetValue("Result.json", out JsonElement standard) ? standard : null;
        JsonElement? plan = evidence.TryGetValue("TestPlanResult.json", out JsonElement planned) ? planned : null;
        JsonElement? stages = evidence.TryGetValue("LaunchStages.json", out JsonElement launch) ? launch : null;
        JsonElement? frame = plan.HasValue && TryProperty(plan.Value, "framePerformance", out JsonElement observation) ? observation : null;
        if (stages is null && evidence.TryGetValue("WarmRunEvidence.json", out JsonElement warm) && TryProperty(warm, "launchStages", out JsonElement warmStages)) stages = warmStages;
        return new { record, directory, result, testPlanResult = plan, launchStages = stages, framePerformance = frame,
            savePerformance, logSummary, artifacts = evidence, files, errors, storage };
    }

    // 按“摘要记录路径 -> 当前配置路径 -> 历史仓库旧目录”顺序定位轻量模式证据，均经过路径边界校验。
    private string? ResolveLightweightEvidenceDirectory(
        string mappedRelative, JsonElement record, bool lightweightOnline, string? lightweightDataRoot, string? boundDataRoot)
    {
        if (lightweightOnline)
        {
            string? recordedRoot = OptionalText(record, "lightweightDataRoot");
            if (!string.IsNullOrWhiteSpace(recordedRoot) && !string.IsNullOrWhiteSpace(boundDataRoot))
            {
                try
                {
                    string validatedBound = Path.GetFullPath(paths.Validate(boundDataRoot)).TrimEnd(Path.DirectorySeparatorChar);
                    string validatedRecorded = Path.GetFullPath(paths.Validate(recordedRoot)).TrimEnd(Path.DirectorySeparatorChar);
                    if (validatedRecorded.StartsWith(validatedBound + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        string candidate = paths.Within(validatedRecorded, mappedRelative);
                        if (Directory.Exists(candidate)) return candidate;
                    }
                }
                catch { }
            }
            if (!string.IsNullOrWhiteSpace(lightweightDataRoot))
            {
                try
                {
                    string currentCandidate = paths.Within(lightweightDataRoot, mappedRelative);
                    if (Directory.Exists(currentCandidate)) return currentCandidate;
                }
                catch { }
            }
        }
        try
        {
            string legacyRoot = Path.Combine(repoRoot, "runs", "lightweight");
            string legacyCandidate = paths.Within(legacyRoot, mappedRelative);
            if (Directory.Exists(legacyCandidate)) return legacyCandidate;
        }
        catch { }
        return lightweightOnline && !string.IsNullOrWhiteSpace(lightweightDataRoot)
            ? paths.Within(lightweightDataRoot, mappedRelative)
            : null;
    }

    // 分别限制两路输出的扫描量，先保留 stderr 中的崩溃样本。
    private object BuildLogSummary(string directory)
    {
        const int maxLines = 20000;
        const long maxBytes = 4 * 1024 * 1024;
        const int maxSamples = 8;

        int errorCount = 0;
        int warningCount = 0;
        int exceptionCount = 0;
        int scannedLines = 0;
        bool truncated = false;
        var samples = new List<string>(maxSamples);
        var files = new List<string>(2);
        var readErrors = new List<string>();
        string? primaryFile = null;
        foreach (string name in new[] { "Player.stderr.log", "Player.log", "Harness.log" })
        {
            if (name == "Harness.log" && primaryFile is not null) break;
            try
            {
                string path = paths.Within(directory, name);
                if (!File.Exists(path)) continue;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                int fileLines = 0;
                long fileBytes = 0;
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    fileBytes += Encoding.UTF8.GetByteCount(line) + 1;
                    if (fileLines == maxLines || fileBytes > maxBytes)
                    {
                        truncated = true;
                        break;
                    }
                    fileLines++;
                    scannedLines++;
                    string trimmed = line.Trim();
                    bool isException = trimmed.Contains("Exception:", StringComparison.Ordinal) ||
                        trimmed.StartsWith("Exception ", StringComparison.Ordinal) ||
                        trimmed.Contains("NullReferenceException", StringComparison.Ordinal) ||
                        trimmed.Contains("MissingMethodException", StringComparison.Ordinal);
                    bool isError = isException ||
                        trimmed.StartsWith("[Error]", StringComparison.OrdinalIgnoreCase) ||
                        trimmed.StartsWith("Error:", StringComparison.OrdinalIgnoreCase) ||
                        trimmed.Contains(" [Error] ", StringComparison.OrdinalIgnoreCase) ||
                        trimmed.Contains("XML error:", StringComparison.OrdinalIgnoreCase) ||
                        trimmed.Contains("Could not resolve cross-reference", StringComparison.OrdinalIgnoreCase);
                    if (isError)
                    {
                        errorCount++;
                        if (isException) exceptionCount++;
                        if (samples.Count < maxSamples) samples.Add(Short(trimmed, 240));
                    }
                    else if (trimmed.StartsWith("[Warning]", StringComparison.OrdinalIgnoreCase) ||
                        trimmed.StartsWith("Warning:", StringComparison.OrdinalIgnoreCase) ||
                        trimmed.Contains(" [Warning] ", StringComparison.OrdinalIgnoreCase))
                        warningCount++;
                }
                files.Add(name);
                if (name != "Player.stderr.log") primaryFile = name;
            }
            catch (Exception ex) when (IsInputError(ex))
            {
                readErrors.Add(name + "：" + ex.Message);
                truncated = true;
            }
        }

        return new
        {
            available = files.Count > 0,
            file = primaryFile ?? files.FirstOrDefault(),
            files,
            errorCount,
            warningCount,
            exceptionCount,
            scannedLines,
            truncated,
            samples,
            reason = readErrors.Count == 0 ? null : string.Join("；", readErrors)
        };
    }

    private string CheckedRunDirectory(JsonElement storage, string path)
    {
        RequireOnline(storage);
        return CheckedRunDirectory(Text(storage, "runsRoot"), path);
    }

    private string CheckedRunDirectory(string runsRoot, string path)
    {
        string root = paths.Validate(runsRoot);
        string run = DirectoryPath(path);
        if (!string.Equals(Path.GetDirectoryName(run), root, StringComparison.OrdinalIgnoreCase) || !RunIdPattern.IsMatch(Path.GetFileName(run)))
            throw new ArgumentException("运行目录必须是当前测试存储中的正式 RunId 目录。");
        return run;
    }

    private string WarmManifestPath(JsonElement storage, string session)
    {
        string relative = session == "default" ? "WarmRuntimeSession.json" : "WarmSessions/" + session + "/WarmRuntimeSession.json";
        return paths.Within(Text(storage, "runsRoot"), relative);
    }

    private static void RequireOnline(JsonElement storage)
    {
        if (!Bool(storage, "online")) throw new InvalidOperationException(OptionalText(storage, "reason") ?? "测试存储不可用。");
    }

    private async Task<(int ExitCode, string Output, string Error)> CaptureAsync(AutomationCommand command)
    {
        if (!File.Exists(paths.Validate(command.Executable))) throw new FileNotFoundException("需要先构建或安装命令工具：" + command.Executable);
        using var process = new AutomationProcess(command, repoRoot);
        try { await process.Completion.WaitAsync(TimeSpan.FromSeconds(45)); }
        catch (TimeoutException) { throw new InvalidOperationException("命令在 45 秒内未返回；进程继续完成自身清理，面板未强制终止它。"); }
        using JsonDocument snapshot = JsonDocument.Parse(JsonSerializer.Serialize(process.Snapshot(includeLines: false)));
        return (snapshot.RootElement.GetProperty("exitCode").GetInt32(), process.Output(), process.Output("stderr"));
    }

    private AutomationCommand PowerShell(string script, IEnumerable<string> arguments, string kind, string? session = null, bool requiresStorage = false)
    {
        string shell = ResolvePowerShellExecutable();
        string file = paths.Within(repoRoot, "launcher/" + script);
        var args = new List<string> { "-NoProfile", "-NonInteractive", "-File", file };
        args.AddRange(arguments);
        return new AutomationCommand(shell, args.ToArray(), "& " + Quote(shell) + " " + string.Join(" ", args.Select(Quote)), kind, session, requiresStorage);
    }

    private string? cachedPowerShellExecutable;

    // 枚举本机所有就绪固定磁盘盘符；异常时回退到常见盘符列表。
    private static IEnumerable<string> EnumerateFixedDrives()
    {
        try
        {
            string[] drives = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.Name.Length >= 1)
                .Select(d => d.Name[..1])
                .ToArray();
            if (drives.Length > 0) return drives;
        }
        catch { }
        return ["C", "D", "E", "F", "G"];
    }

    // 与 build.bat 一致，优先选用已安装的 PowerShell 7 宿主，不修改任何执行策略；未安装时回退到系统 Windows PowerShell。
    private string ResolvePowerShellExecutable()
    {
        string? cached = cachedPowerShellExecutable;
        if (!string.IsNullOrEmpty(cached) && File.Exists(cached)) return cached;
        var candidates = new List<string>();
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string entry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string trimmed = entry.Trim('"');
                if (trimmed.Length > 0) candidates.Add(Path.Combine(trimmed, "pwsh.exe"));
            }
        }
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            candidates.Add(Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe"));
            candidates.Add(Path.Combine(programFiles, "PowerShell", "7-preview", "pwsh.exe"));
        }
        foreach (string candidate in candidates)
        {
            try
            {
                string validated = paths.Validate(candidate);
                if (File.Exists(validated))
                {
                    cachedPowerShellExecutable = validated;
                    return validated;
                }
            }
            catch (Exception ex) when (IsInputError(ex)) { }
        }
        string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        cachedPowerShellExecutable = fallback;
        return fallback;
    }

    private AutomationCommand Controller(string[] arguments, string kind)
    {
        string controller = ControllerPath();
        return new AutomationCommand(controller, arguments, "& " + Quote(controller) + " " + string.Join(" ", arguments.Select(Quote)), kind);
    }

    private string StandardCommand(string script, Dictionary<string, object> parameters)
    {
        var output = new StringBuilder("& ").Append(Quote(Path.Combine(repoRoot, "launcher", script)));
        foreach ((string name, object value) in parameters)
        {
            output.Append(" -").Append(name);
            if (value is bool enabled) { if (!enabled) output.Append(":$false"); }
            else if (value is string[] array) output.Append(" @(").Append(string.Join(",", array.Select(Quote))).Append(')');
            else output.Append(' ').Append(Quote(Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""));
        }
        return output.ToString();
    }

    private string ControllerPath() => paths.Within(repoRoot, "bin/controller/RimWorldAutoTestHarness.Controller.exe");
    private static object Preview(AutomationCommand command) => new { command = command.Command, executable = command.Executable, arguments = command.Arguments, kind = command.Kind };
    private AutomationProcess GetJob(string id) => jobs.TryGetValue(id, out AutomationProcess? job) ? job : throw new KeyNotFoundException("面板任务不存在或已超过保留上限。");
    private string GamePath(JsonElement body)
    {
        string? configured = OptionalText(body, "rimWorldPath") ?? Environment.GetEnvironmentVariable("RIMWORLD_DIR");
        if (string.IsNullOrWhiteSpace(configured))
        {
            StorageStatus.RuntimeModeInfo rm = new StorageStatus(repoRoot).GetRuntimeMode();
            if (!string.IsNullOrWhiteSpace(rm.RimWorldPath)) configured = rm.RimWorldPath;
        }
        return DirectoryPath(configured ?? throw new ArgumentException("需要 RimWorld 安装路径。"));
    }
    private string DirectoryPath(string path) { path = paths.Validate(path); if (!Directory.Exists(path)) throw new DirectoryNotFoundException("目录不存在：" + path); return path; }
    private string ExistingFile(string path) { path = paths.Validate(path); if (!File.Exists(path)) throw new FileNotFoundException("文件不存在：" + path); return path; }
    private string PlanPath(string path) { path = ExistingFile(path); if (!Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("TestPlan 必须为 XML 文件。"); return path; }
    private string ReadText(string path)
    {
        path = paths.Validate(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (input.Length > MaximumTextBytes) throw new ArgumentException("文件超过面板 4 MiB 读取上限：" + path);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        int count;
        while ((count = input.Read(chunk)) > 0)
        {
            if (buffer.Length + count > MaximumTextBytes) throw new ArgumentException("读取中的文件超过面板 4 MiB 上限：" + path);
            buffer.Write(chunk, 0, count);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length)).TrimStart('\uFEFF');
    }
    private JsonElement ReadJson(string path) { using JsonDocument json = JsonDocument.Parse(ReadText(path)); return json.RootElement.Clone(); }
    private static XDocument ModsDocument(string text) { XDocument document = PathGuard.ReadXml(text); if (document.Root?.Name != "ModsConfigData" || document.Root.Element("activeMods") is null) throw new ArgumentException("ModsConfig.xml 需要 ModsConfigData/activeMods 节点。"); return document; }
    private static string Quote(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    private static bool Inside(string root, string path) => string.Equals(root.TrimEnd('\\', '/'), path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase) || path.StartsWith(root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static bool IsInputError(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException or System.Xml.XmlException;
    private static string Required(string? value, string name) => !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("缺少 " + name + "。");

    private static bool TryProperty(JsonElement body, string name, out JsonElement value)
    {
        if (body.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty property in body.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { value = property.Value; return true; }
        value = default;
        return false;
    }

    private static string? OptionalText(JsonElement body, string name)
    {
        if (!TryProperty(body, name, out JsonElement value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String) throw new ArgumentException(name + " 必须为字符串。");
        string? text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string Text(JsonElement body, string name, bool allowEmpty = false)
    {
        if (allowEmpty && TryProperty(body, name, out JsonElement value) && value.ValueKind == JsonValueKind.String) return value.GetString() ?? "";
        return Required(OptionalText(body, name), name);
    }

    private static bool Bool(JsonElement body, string name)
    {
        if (!TryProperty(body, name, out JsonElement value) || value.ValueKind == JsonValueKind.Null) return false;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new ArgumentException(name + " 必须为布尔值。");
        return value.GetBoolean();
    }

    private static int Integer(JsonElement body, string name, int fallback, int minimum, int maximum)
    {
        if (!TryProperty(body, name, out JsonElement value) || value.ValueKind == JsonValueKind.Null) return fallback;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int integer) || integer < minimum || integer > maximum)
            throw new ArgumentException($"{name} 必须为 {minimum}–{maximum} 的整数。");
        return integer;
    }

    private static string Choice(JsonElement body, string name, string fallback, params string[] choices)
    {
        string value = OptionalText(body, name) ?? fallback;
        if (!choices.Contains(value, StringComparer.Ordinal)) throw new ArgumentException(name + " 不在支持的选项中。");
        return value;
    }

    private static string[] StringArray(JsonElement body, string name, int maximum, bool required = false)
    {
        if (!TryProperty(body, name, out JsonElement value)) return required ? throw new ArgumentException("缺少 " + name + "。") : [];
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > maximum) throw new ArgumentException(name + " 必须为长度不超过 " + maximum + " 的数组。");
        return value.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? Required(x.GetString(), name) : throw new ArgumentException(name + " 只能包含字符串。")).ToArray();
    }

    private static void AddSwitch(Dictionary<string, object> parameters, JsonElement body, string key, string name) { if (Bool(body, key)) parameters[name] = true; }

    private static JsonElement ParseOutput(string text)
    {
        string trimmed = text.Trim().TrimStart('\uFEFF');
        try { using JsonDocument direct = JsonDocument.Parse(trimmed); return direct.RootElement.Clone(); }
        catch (JsonException)
        {
            // 固定脚本可能先输出诊断；只接受尾部完整 JSON 对象，不把诊断当结果。
            int index = trimmed.IndexOf('{');
            int attempts = 0;
            while (index >= 0 && attempts++ < 32)
            {
                try { using JsonDocument json = JsonDocument.Parse(trimmed[index..]); return json.RootElement.Clone(); }
                catch (JsonException) { index = trimmed.IndexOf('{', index + 1); }
            }
            throw new JsonException("命令没有返回可解析的 JSON 对象。");
        }
    }

    public void Dispose()
    {
        foreach (AutomationProcess job in jobs.Values) job.Dispose();
        mutation.Dispose();
    }
}
