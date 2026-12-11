using System.Text.Json;
using System.Text.Encodings.Web;
using RimWorldAutoTestHarness.Automation;

namespace RimWorldAutoTestHarness.Mcp;

internal sealed record ToolDefinition(string Name, string Description, JsonElement InputSchema, bool ReadOnly);

internal sealed class ToolCatalog(AutomationService automation)
{
    private static readonly JsonSerializerOptions ResultJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static object Text(string description, int maxLength = 32000) => new { type = "string", description, minLength = 1, maxLength };
    private static object Flag(string description) => new { type = "boolean", description };
    private static object Number(string description, int minimum, int maximum) => new { type = "integer", description, minimum, maximum };
    private static object Choice(string description, params string[] choices) => new Dictionary<string, object> { ["type"] = "string", ["description"] = description, ["enum"] = choices };
    private static object Paths(string description) => new { type = "array", description, maxItems = 64, items = Text("本地绝对路径") };

    private static ToolDefinition Define(string name, string description, Dictionary<string, object>? properties = null, string[]? required = null, bool readOnly = true, object? oneOf = null)
    {
        var schema = new Dictionary<string, object>
        {
            ["type"] = "object", ["properties"] = properties ?? [], ["required"] = required ?? [], ["additionalProperties"] = false
        };
        if (oneOf is not null) schema["oneOf"] = oneOf;
        return new(name, description, JsonSerializer.SerializeToElement(schema), readOnly);
    }

    private static Dictionary<string, object> RunProperties(bool warm)
    {
        var properties = new Dictionary<string, object>
        {
            ["profilePath"] = Text("外部或仓库 Profile 的绝对目录"),
            ["rimWorldPath"] = Text("Steam 游戏安装目录；省略时使用 RIMWORLD_DIR"),
            ["environmentProfile"] = Choice("环境模板；单轮默认 FullVanilla，常驻默认 LeanLocal", "FullVanilla", "LeanLocal", "Preset"),
            ["presetFile"] = Text("Preset 环境所需的既有预设文件绝对路径"),
            ["launchMode"] = Choice("游戏显示模式", "Headless", "NoWindow", "Foreground", "HiddenUI"),
            ["executionMode"] = Choice("运行模式；省略时沿用本机配置（Standard 标准槽位池 / Lightweight 轻量直连）", "Standard", "Lightweight"),
            ["buildHarness"] = Flag("运行前由标准启动器构建 Harness，默认 false"),
            ["workshopPath"] = Text("可选 Workshop 根目录"), ["modSources"] = Paths("额外 MOD 来源目录")
        };
        if (warm)
        {
            properties["plan"] = Text("既有 XML TestPlan 的绝对路径");
            properties["sessionName"] = Text("常驻会话名，仅支持字母、数字、下划线和连字符；默认 default", 64);
            properties["trackedPaths"] = Paths("需要追踪变化的既有本地文件或目录");
            properties["forceRestart"] = Flag("是否请求标准启动器重启该常驻会话，默认 false");
        }
        else
        {
            properties["case"] = Text("用例 ID，默认 Harness.SelfTest.Basic", 256);
            properties["all"] = Flag("运行所有常规用例，默认 false");
            properties["noDeploy"] = Flag("跳过部署，不能与 buildHarness 同时启用");
            properties["noAutoExit"] = Flag("结束后保留游戏，由启动器管理生命周期");
            foreach (string key in new[] { "startupTimeoutSeconds", "runTimeoutSeconds", "exitGraceSeconds", "noProgressTimeoutSeconds", "poolWaitSeconds" })
                properties[key] = Number("启动器等待上限，单位秒；省略时采用 CLI 默认值", key == "poolWaitSeconds" ? 0 : 1, 86400);
        }
        return properties;
    }

    private static Dictionary<string, object> WarmControlProperties()
    {
        var properties = RunProperties(true);
        foreach (string name in new[] { "plan", "trackedPaths", "forceRestart" }) properties.Remove(name);
        properties["command"] = Choice("常驻控制；reset 可能重建游戏，需实机授权及 profilePath，rimWorldPath 可沿用环境变量", "status", "reset", "stop");
        return properties;
    }

    public static readonly ToolDefinition[] Definitions =
    [
        Define("harness_environment_status", "只读检查构建工具、运行模式（标准/轻量）、测试存储和游戏池状态，不初始化槽位。", new() { ["rimWorldPath"] = Text("可选游戏安装目录") }),
        Define("harness_configure_mode", "切换本机运行模式（Standard 标准槽位池 / Lightweight 轻量直连）并可选保存 RimWorld 路径；有活跃测试或常驻会话时拒绝切换。", new()
        {
            ["mode"] = Choice("目标运行模式：Standard（标准槽位池）或 Lightweight（轻量直连）", "Standard", "Lightweight"),
            ["rimWorldPath"] = Text("可选 Steam 游戏安装目录"),
            ["dataRoot"] = Text("可选轻量模式自定义数据目录；省略时使用默认轻量目录"),
            ["maxRetainedRuns"] = Number("轻量模式滚动保留的历史运行目录数，默认 10", 1, 500)
        }, ["mode"], false),
        Define("harness_detect_environment", "只读自动探测本机 Steam 的 RimWorld 1.7 目录、创意工坊（294100）目录，以及玩家默认存档清单与当前启用 MOD 名称。", new() { ["rimWorldPath"] = Text("可选游戏安装目录；省略时优先使用探测结果") }),
        Define("harness_read_save_mods", "只读流式解析 .rws 存档头部，毫秒级返回存档版本与自带 MOD 列表（名称与 packageId），无需加载完整大存档。", new() { ["savePath"] = Text(".rws 存档的本地绝对路径") }, ["savePath"]),
        Define("harness_profile_list", "列出仓库内有效 Profile；外部 Profile 可直接按路径检查。"),
        Define("harness_profile_inspect", "校验并摘要读取 Profile、MOD 顺序与策略文件路径，不修改文件。", new() { ["profilePath"] = Text("Profile 的本地绝对目录") }, ["profilePath"]),
        Define("harness_profile_preflight", "同步前置检查，直接返回 exitCode 与结果；最多等待 45 秒，不启动游戏。", new() { ["profilePath"] = Text("Profile 的本地绝对目录"), ["rimWorldPath"] = Text("游戏安装目录；省略时使用 RIMWORLD_DIR") }, ["profilePath"]),
        Define("harness_find_step", "进程内同步查询步骤目录，直接返回匹配摘要；最多等待 45 秒。", new() { ["query"] = Text("步骤名或关键词，不能以连字符开头", 256), ["limit"] = Number("最多返回的匹配数，默认 10", 1, 100) }, ["query"]),
        Define("harness_validate_plan", "同步离线校验并返回 exitCode；最多等待 45 秒。plan 与 xml 二选一；内联 XML 保留测试盘写入门禁，进程内解析且不落盘。", new() { ["plan"] = Text("既有 XML 文件的本地绝对路径"), ["xml"] = Text("内联 TestPlan XML", 1024 * 1024) }, readOnly: false, oneOf: new[] { new { required = new[] { "plan" } }, new { required = new[] { "xml" } } }),
        Define("harness_start_case_run", "启动真实单轮游戏测试并返回 jobId；使用现有启动器、池租约及证据回收协议。调用前确认用户已授权实机测试。", RunProperties(false), ["profilePath"], false),
        Define("harness_start_warm_run", "启动或复用常驻游戏会话执行 TestPlan，返回 jobId；可能启动游戏，需事先取得用户实机测试授权。", RunProperties(true), ["profilePath", "plan"], false),
        Define("harness_profile_save", "启动真实存档性能分析并返回 jobId。通过 harness_get_run_evidence 读取三档与热点摘要。运行前确认用户已授权实机测试。", new()
        {
            ["rimWorldPath"] = Text("Steam 游戏安装目录；省略时使用 RIMWORLD_DIR"),
            ["profilePath"] = Text("包含 Config 的数据根目录；省略时使用玩家数据目录"),
            ["savePath"] = Text(".rws 存档绝对路径；省略时选取最新存档"),
            ["launchMode"] = Choice("启动窗口模式，默认 NoWindow（无窗口后台采样），可选 Foreground（前台观察）", "NoWindow", "Foreground"),
            ["deep"] = Flag("在基线后另采受控方法热点、调用树与可归因 MOD 排名"),
            ["buildHarness"] = Flag("运行前由标准启动器构建 Harness"),
            ["workshopPath"] = Text("可选 Workshop 根目录"), ["modSources"] = Paths("额外 MOD 来源目录")
        }, readOnly: false),
        Define("harness_warm_session_control", "常驻会话 status 同步返回 exitCode 与会话状态摘要，最多等待 45 秒；reset/stop 返回 jobId，用 job_status 等待完成。status/stop 仅需会话名，reset 需要 profilePath 与游戏路径且可能启动游戏。stop 由原启动器核验身份并回收，不强制释放租约。", WarmControlProperties(), ["command"], false),
        Define("harness_job_status", "读取作业状态与有限摘要，能识别时返回 runId。waitSeconds 可等待完成或超时；取消请求仅结束等待，不取消作业。非零 job.exitCode 表示失败。", new() { ["jobId"] = Text("本连接返回的作业 ID", 32), ["waitSeconds"] = Number("长轮询最长等待秒数，默认 0 立即返回", 0, 60) }, ["jobId"]),
        Define("harness_job_cancel", "请求原启动器协作取消本连接的游戏作业。只读作业不能取消，不强杀进程、不释放池租约；accepted 不代表已退出。", new() { ["jobId"] = Text("本连接返回的作业 ID", 32) }, ["jobId"], false),
        Define("harness_list_runs", "只读取最近 limit 个记录文件并返回精简摘要；损坏记录计入读取上限，返回范围内的错误与截断标记。", new() { ["limit"] = Number("读取记录文件数，默认 20", 1, 100) }),
        Define("harness_get_run_evidence", "核对 RunId 后读取标准 JSON 证据摘要、性能数据与原始文件路径；不返回大体积日志。", new() { ["runId"] = Text("正式 RunId，格式 yyyyMMdd-HHmmss-六位小写十六进制", 22) }, ["runId"])
    ];

    public object List() => new
    {
        tools = Definitions.Select(tool => new
        {
            name = tool.Name, description = tool.Description, inputSchema = tool.InputSchema,
            annotations = new { readOnlyHint = tool.ReadOnly, destructiveHint = !tool.ReadOnly, idempotentHint = tool.ReadOnly, openWorldHint = false }
        }).ToArray()
    };

    public async Task<object> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken = default)
    {
        ToolDefinition tool = Definitions.FirstOrDefault(x => x.Name == name) ?? throw new RpcException(-32602, "未知工具：" + name);
        Validate(arguments, tool.InputSchema, "arguments");
        string Required(string key) => arguments.GetProperty(key).GetString()!;
        string? Optional(string key) => arguments.TryGetProperty(key, out JsonElement value) ? value.GetString() : null;
        async Task<object> Execute(string kind, bool synchronous = false)
        {
            var body = arguments.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone());
            body.Add("kind", JsonSerializer.SerializeToElement(kind));
            if (synchronous) return await automation.ExecuteOfflineAsync(JsonSerializer.SerializeToElement(body), cancellationToken);
            JsonElement result = JsonSerializer.SerializeToElement(await automation.StartCommandAsync(JsonSerializer.SerializeToElement(body)));
            return new { jobId = result.GetProperty("jobId"), kind, command = result.GetProperty("command") };
        }
        try
        {
            object result = name switch
            {
                "harness_environment_status" => await automation.EnvironmentAsync(Optional("rimWorldPath")),
                "harness_configure_mode" => await Execute("configure-mode", true),
                "harness_detect_environment" => new { detected = automation.DetectRimWorldInstalls(), player = automation.InspectPlayerSaveEnvironment(Optional("rimWorldPath")) },
                "harness_read_save_mods" => automation.ReadSaveMods(arguments),
                "harness_profile_list" => automation.ListProfiles(),
                "harness_profile_inspect" => automation.InspectProfileSummary(Required("profilePath")),
                "harness_profile_preflight" => await Execute("prerequisites", true),
                "harness_find_step" => await Execute("find-step", true),
                "harness_validate_plan" => await Execute("validate", true),
                "harness_start_case_run" => await Execute("single"),
                "harness_start_warm_run" => await Execute("warm"),
                "harness_profile_save" => await Execute("profile-save"),
                "harness_warm_session_control" => await Execute("warm", Required("command") == "status"),
                "harness_job_status" => await automation.JobSummaryAsync(Required("jobId"), arguments.TryGetProperty("waitSeconds", out JsonElement wait) ? wait.GetInt32() : 0, cancellationToken),
                "harness_job_cancel" => await automation.CancelJobAsync(Required("jobId")),
                "harness_list_runs" => await automation.RunsSummaryAsync(arguments.TryGetProperty("limit", out JsonElement limit) ? limit.GetInt32() : 20),
                "harness_get_run_evidence" => await automation.RunEvidenceSummaryAsync(Required("runId")),
                _ => throw new RpcException(-32602, "未知工具。")
            };
            JsonElement value = JsonSerializer.SerializeToElement(result);
            return Result(result, value.TryGetProperty("exitCode", out JsonElement exit) && exit.ValueKind == JsonValueKind.Number && exit.GetInt32() != 0);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or KeyNotFoundException or JsonException or System.Xml.XmlException)
        {
            return Result(new { error = error.Message }, true);
        }
    }

    private static object Result(object value, bool isError) => new
    {
        // 单份 JSON 文本兼容两个协议版本及只读取 content 的客户端，避免重复发送整份结果。
        content = new[] { new { type = "text", text = JsonSerializer.Serialize(value, ResultJson) } }, isError
    };

    // 仅实现工具目录实际使用的 Schema 关键字，目录和运行时校验使用同一份定义。
    private static void Validate(JsonElement value, JsonElement schema, string path)
    {
        void Fail(string message) => throw new RpcException(-32602, path + "：" + message);
        string type = schema.GetProperty("type").GetString()!;
        bool valid = type switch
        {
            "object" => value.ValueKind == JsonValueKind.Object,
            "string" => value.ValueKind == JsonValueKind.String,
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
            "array" => value.ValueKind == JsonValueKind.Array, _ => false
        };
        if (!valid) Fail("类型必须为 " + type);
        if (type == "object")
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            JsonElement properties = schema.GetProperty("properties");
            foreach (JsonProperty property in value.EnumerateObject())
            {
                if (!seen.Add(property.Name) || !properties.TryGetProperty(property.Name, out _)) Fail("未知或重复字段：" + property.Name);
                Validate(property.Value, properties.GetProperty(property.Name), path + "." + property.Name);
            }
            foreach (JsonElement required in schema.GetProperty("required").EnumerateArray())
                if (!seen.Contains(required.GetString()!)) Fail("缺少字段 " + required.GetString());
            if (schema.TryGetProperty("oneOf", out JsonElement alternatives) && alternatives.EnumerateArray().Count(item => item.GetProperty("required").EnumerateArray().All(key => seen.Contains(key.GetString()!))) != 1)
                Fail("plan 与 xml 必须且只能提供一个。");
        }
        else if (type == "string")
        {
            string text = value.GetString()!;
            if (string.IsNullOrWhiteSpace(text) || text.Contains('\0')) Fail("字符串不能为空或包含空字符。");
            if (schema.TryGetProperty("maxLength", out JsonElement max) && text.Length > max.GetInt32()) Fail("字符串超出长度上限。");
            if (schema.TryGetProperty("enum", out JsonElement choices) && !choices.EnumerateArray().Any(choice => choice.GetString() == text)) Fail("值不在支持的选项中。");
        }
        else if (type == "integer" && (value.GetInt32() < schema.GetProperty("minimum").GetInt32() || value.GetInt32() > schema.GetProperty("maximum").GetInt32())) Fail("整数超出范围。");
        else if (type == "array")
        {
            if (value.GetArrayLength() > schema.GetProperty("maxItems").GetInt32()) Fail("数组超出长度上限。");
            foreach (JsonElement item in value.EnumerateArray()) Validate(item, schema.GetProperty("items"), path + "[]");
        }
    }
}
