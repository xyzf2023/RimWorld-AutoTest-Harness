using System.Reflection;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using RimWorldAutoTestHarness.Automation;

namespace RimWorldAutoTestHarness.Mcp;

internal sealed class RpcException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            string? repo = null;
            for (int index = 0; index < args.Length; index++)
            {
                if (args[index] != "--repo" || repo is not null || ++index >= args.Length)
                    throw new ArgumentException("仅支持 --repo <仓库绝对目录>，且不能重复指定。");
                repo = args[index];
            }
            repo ??= RepositoryLocator.ResolveDefaultRepositoryRoot();
            var paths = new PathGuard(repo);
            repo = paths.RepoRoot;
            if (!File.Exists(paths.Within(repo, "launcher/run-tests.ps1"))) throw new ArgumentException("未找到 Harness 仓库，请使用 --repo 指定。");
            using var automation = new AutomationService(repo, paths);
            using var server = new StdioServer(new ToolCatalog(automation));
            using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true), false);
            await using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            // 标准输出由协议写入器独占，诊断和未捕获异常只写标准错误。
            await server.RunAsync(input, output);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("MCP 服务失败：" + error.Message);
            return 1;
        }
    }
}

internal sealed class StdioServer(ToolCatalog catalog) : IDisposable
{
    private const int MaximumFrameCharacters = 2 * 1024 * 1024;
    private static readonly JsonElement Empty = JsonSerializer.SerializeToElement(new { });
    private volatile bool initialized;
    private volatile bool ready;
    private readonly SemaphoreSlim writer = new(1, 1);
    private readonly ConcurrentDictionary<string, PendingRequest> pending = new();
    private sealed class PendingRequest
    {
        public bool Cancelled;
        public bool CanCancel;
        public readonly CancellationTokenSource Cancellation = new();
    }

    public async Task RunAsync(TextReader input, TextWriter output)
    {
        var frame = new StringBuilder();
        var buffer = new char[4096];
        bool oversized = false;
        var active = new List<Task>();
        int count;
        while ((count = await input.ReadAsync(buffer.AsMemory())) > 0)
        {
            for (int index = 0; index < count; index++)
            {
                char current = buffer[index];
                if (current == '\n')
                {
                    if (oversized) await WriteAsync(output, Error(null, -32700, "协议帧超过 2 Mi 字符上限。"));
                    else
                    {
                        string payload = frame.ToString().TrimEnd('\r');
                        // 握手阶段顺序执行，避免 initialize / notifications/initialized 与首批请求并发竞态。
                        if (!ready)
                        {
                            await HandleAsync(payload, output);
                        }
                        else
                        {
                            if (active.Count >= 32) await Task.WhenAny(active);
                            foreach (Task completed in active.Where(task => task.IsCompleted)) await completed;
                            active.RemoveAll(task => task.IsCompleted);
                            active.Add(HandleAsync(payload, output));
                        }
                    }
                    frame.Clear();
                    oversized = false;
                }
                else if (!oversized)
                {
                    if (frame.Length >= MaximumFrameCharacters) { oversized = true; frame.Clear(); }
                    else frame.Append(current);
                }
            }
        }
        // EOF 结束连接；尾部未换行的内容不构成完整 stdio 帧。
        if (oversized || frame.Length > 0) Console.Error.WriteLine("连接关闭时丢弃了未完成的协议帧。");
        // 等待已接收请求完成有限清理，已启动的游戏作业仍归原启动器管理。
        foreach (PendingRequest request in pending.Values)
            lock (request)
                if (request.CanCancel) { request.Cancelled = true; request.Cancellation.Cancel(); }
        await Task.WhenAll(active);
    }

    private async Task HandleAsync(string frame, TextWriter output)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(frame, new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (JsonException) { await WriteAsync(output, Error(null, -32700, "JSON 解析失败。")); return; }
        using (document)
        {
            JsonElement request = document.RootElement;
            JsonElement? id = null;
            bool notification = false;
            string? pendingKey = null;
            PendingRequest? running = null;
            try
            {
                if (request.ValueKind != JsonValueKind.Object) throw new RpcException(-32600, "请求必须为 JSON-RPC 对象，不支持批处理。");
                if (request.TryGetProperty("id", out JsonElement supplied))
                {
                    if (supplied.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) throw new RpcException(-32600, "请求 ID 必须为字符串或数字。");
                    id = supplied.Clone();
                }
                var names = new HashSet<string>(StringComparer.Ordinal);
                if (request.EnumerateObject().Any(property => !names.Add(property.Name))) throw new RpcException(-32600, "JSON-RPC 包含重复字段。");
                if (!request.TryGetProperty("jsonrpc", out JsonElement version) || version.ValueKind != JsonValueKind.String || version.GetString() != "2.0" ||
                    !request.TryGetProperty("method", out JsonElement methodValue) || methodValue.ValueKind != JsonValueKind.String)
                    throw new RpcException(-32600, "请求需要 jsonrpc=2.0 与 method。");
                notification = id is null;
                string method = methodValue.GetString()!;
                JsonElement parameters = request.TryGetProperty("params", out JsonElement provided) && provided.ValueKind != JsonValueKind.Null ? provided : Empty;
                if (parameters.ValueKind != JsonValueKind.Object) throw new RpcException(-32602, "params 必须为对象。");
                if (notification)
                {
                    if (method == "notifications/initialized" && initialized) ready = true;
                    if (method == "notifications/cancelled" && parameters.TryGetProperty("requestId", out JsonElement cancelledId) &&
                        cancelledId.ValueKind is JsonValueKind.String or JsonValueKind.Number &&
                        pending.TryGetValue(RequestKey(cancelledId), out PendingRequest? cancelled))
                        lock (cancelled) { if (cancelled.CanCancel) { cancelled.Cancelled = true; cancelled.Cancellation.Cancel(); } }
                    // 不把无 ID 的工具调用升级为实际操作；未知通知按协议忽略。
                    return;
                }
                if (pending.Count >= 16) throw new RpcException(-32000, "同时处理的请求达到 16 个上限，请稍后重试。");
                string key = RequestKey(id!.Value);
                running = new PendingRequest();
                if (!pending.TryAdd(key, running)) throw new RpcException(-32600, "请求 ID 已在处理中。");
                pendingKey = key;
                object result;
                switch (method)
                {
                    case "initialize":
                        if (initialized) throw new RpcException(-32600, "连接已经初始化。");
                        string requestedVersion = String(parameters, "protocolVersion");
                        if (!parameters.TryGetProperty("capabilities", out JsonElement capabilities) || capabilities.ValueKind != JsonValueKind.Object ||
                            !parameters.TryGetProperty("clientInfo", out JsonElement client) || client.ValueKind != JsonValueKind.Object)
                            throw new RpcException(-32602, "initialize 需要 capabilities 与 clientInfo 对象。");
                        _ = String(client, "name");
                        _ = String(client, "version");
                        initialized = true;
                        result = new
                        {
                            protocolVersion = requestedVersion is "2025-06-18" or "2025-11-25" ? requestedVersion : "2025-11-25",
                            capabilities = new { tools = new { listChanged = false } },
                            serverInfo = new { name = "rimworld-autotest-harness", version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0" },
                            instructions = "查询和校验同步返回单份 JSON 文本；运行及常驻控制返回 jobId，可用 job_status(waitSeconds=60) 等待。游戏启动和 reset 需用户授权；EOF 不强杀启动器或释放池租约。"
                        };
                        break;
                    case "ping": result = new { }; break;
                    case "tools/list":
                        RequireReady();
                        if (parameters.TryGetProperty("cursor", out JsonElement cursor) && cursor.ValueKind != JsonValueKind.Null &&
                            !(cursor.ValueKind == JsonValueKind.String && string.IsNullOrEmpty(cursor.GetString())))
                            throw new RpcException(-32602, "固定工具清单不接受分页游标。");
                        result = catalog.List();
                        break;
                    case "tools/call":
                        RequireReady();
                        string toolName = String(parameters, "name");
                        // 只读查询取消只结束等待；可能改变游戏状态的控制仍完成受理并返回 ID。
                        lock (running) running.CanCancel = toolName is "harness_environment_status" or "harness_detect_environment" or "harness_read_save_mods" or "harness_profile_list" or "harness_profile_inspect" or "harness_profile_preflight" or "harness_find_step" or "harness_validate_plan" or "harness_job_status" or "harness_list_runs" or "harness_get_run_evidence" ||
                            toolName == "harness_warm_session_control" && parameters.TryGetProperty("arguments", out JsonElement control) &&
                            control.ValueKind == JsonValueKind.Object && control.TryGetProperty("command", out JsonElement command) &&
                            command.ValueKind == JsonValueKind.String && command.GetString() == "status";
                        JsonElement callArgs = parameters.TryGetProperty("arguments", out JsonElement arguments) && arguments.ValueKind != JsonValueKind.Null ? arguments : Empty;
                        result = await catalog.CallAsync(toolName, callArgs, running.Cancellation.Token);
                        break;
                    default: throw new RpcException(-32601, "不支持的方法：" + method);
                }
                await WriteAsync(output, new { jsonrpc = "2.0", id, result }, running);
            }
            catch (RpcException error)
            {
                if (!notification) await WriteAsync(output, Error(id, error.Code, error.Message), running);
            }
            catch (OperationCanceledException) when (running?.Cancellation.IsCancellationRequested == true) { }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                if (!notification) await WriteAsync(output, Error(id, -32603, "服务内部错误，请检查标准错误日志。"), running);
            }
            finally
            {
                if (pendingKey is not null) pending.TryRemove(pendingKey, out _);
                if (running is not null) lock (running) { running.CanCancel = false; running.Cancellation.Dispose(); }
            }
        }
    }

    private void RequireReady()
    {
        if (!ready) throw new RpcException(-32002, "请先完成 initialize 与 notifications/initialized。");
    }

    private static string String(JsonElement value, string key)
    {
        if (!value.TryGetProperty(key, out JsonElement item) || item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
            throw new RpcException(-32602, key + " 必须为非空字符串。");
        return item.GetString()!;
    }
    private static object Error(JsonElement? id, int code, string message) => new { jsonrpc = "2.0", id, error = new { code, message } };
    private static string RequestKey(JsonElement id) => id.ValueKind == JsonValueKind.String ? "s:" + id.GetString()
        : "n:" + (id.TryGetDecimal(out decimal number) ? number.ToString("G29", System.Globalization.CultureInfo.InvariantCulture) : id.GetRawText());

    private async Task WriteAsync(TextWriter output, object value, PendingRequest? request = null)
    {
        await writer.WaitAsync();
        try
        {
            Task write;
            if (request is null) write = output.WriteLineAsync(JsonSerializer.Serialize(value));
            else lock (request)
            {
                if (request.Cancelled) return;
                // 锁内确认取消状态并提交写入；写入已提交后到达的取消不撤回响应。
                write = output.WriteLineAsync(JsonSerializer.Serialize(value));
            }
            await write;
        }
        finally { writer.Release(); }
    }

    public void Dispose() => writer.Dispose();
}
