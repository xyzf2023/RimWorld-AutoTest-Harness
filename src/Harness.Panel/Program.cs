using RimWorldAutoTestHarness.Automation;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace RimWorldAutoTestHarness.Panel;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try { return await RunAsync(args); }
        catch (Exception error)
        {
            Console.Error.WriteLine("面板启动失败：" + error.Message);
            // 交互式直接双击启动失败时等待按键，避免控制台窗口一闪而过看不清错误。
            if (!Console.IsInputRedirected && !Console.IsOutputRedirected)
            {
                Console.Error.WriteLine();
                Console.Error.WriteLine("按任意键关闭窗口...");
                try { Console.ReadKey(intercept: true); } catch { }
            }
            return 1;
        }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        string repo = "";
        string profilePath = "", rimWorldPath = Environment.GetEnvironmentVariable("RIMWORLD_DIR") ?? "";
        int port = 0;
        bool? openBrowserOption = null;
        bool exitOnIdle = false;
        for (int i = 0; i < args.Length; i++)
        {
            string Value() => ++i < args.Length ? args[i] : throw new ArgumentException("启动参数缺少值。");
            switch (args[i])
            {
                case "--repo": repo = Value(); break;
                case "--port": port = int.Parse(Value()); break;
                case "--profile-path": profilePath = Value(); break;
                case "--rimworld-path": rimWorldPath = Value(); break;
                case "--exit-on-idle": exitOnIdle = true; break;
                case "--open-browser":
                    if (openBrowserOption == false) throw new ArgumentException("--open-browser 与 --no-browser 不能同时指定。");
                    openBrowserOption = true;
                    break;
                case "--no-browser":
                    if (openBrowserOption == true) throw new ArgumentException("--open-browser 与 --no-browser 不能同时指定。");
                    openBrowserOption = false;
                    break;
                default: throw new ArgumentException("不支持的启动参数：" + args[i]);
            }
        }
        if (string.IsNullOrWhiteSpace(repo)) repo = RepositoryLocator.ResolveDefaultRepositoryRoot();
        // 双击或交互式终端直接运行时默认自动打开浏览器；脚本重定向标准输出时默认静默不弹窗。
        bool interactive = !Console.IsOutputRedirected;
        bool openBrowser = openBrowserOption ?? interactive;
        if (port < 0 || port > 65535) throw new ArgumentException("端口必须为 0 至 65535。");
        var paths = new PathGuard(repo);
        repo = paths.RepoRoot;
        if (!File.Exists(paths.Within(repo, "launcher/run-tests.ps1"))) throw new ArgumentException("未找到 Harness 仓库。");
        if (profilePath.Length > 0) profilePath = paths.Validate(profilePath);
        if (rimWorldPath.Length > 0) Environment.SetEnvironmentVariable("RIMWORLD_DIR", paths.Validate(rimWorldPath));
        using var service = new PanelService(repo, paths);
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = repo });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            // 使用显式 IPv4 回环套接字，不接受配置文件或环境变量覆盖监听地址。
            options.Listen(IPAddress.Loopback, port);
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 2 * 1024 * 1024;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(30);
        });
        await using var app = builder.Build();
        var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
        string origin = "";
        int activeClients = 0;
        long everConnected = 0;
        long lastClientChangeTicks = DateTime.UtcNow.Ticks;
        using var mutationGate = new SemaphoreSlim(1, 1);
        app.Run(async context =>
        {
            string currentOrigin = Volatile.Read(ref origin);
            var request = context.Request;
            var response = context.Response;
            response.Headers.CacheControl = "no-store";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
            async Task Error(int status, string message)
            {
                if (response.HasStarted) return;
                response.StatusCode = status;
                await response.WriteAsJsonAsync(new { error = message }, jsonOptions);
            }
            bool held = false;
            try
            {
                if (string.IsNullOrEmpty(currentOrigin))
                { await Error(503, "面板正在初始化，请稍后重试。"); return; }
                if (context.Connection.RemoteIpAddress is null || !IPAddress.IsLoopback(context.Connection.RemoteIpAddress) ||
                    request.Host.Value != "127.0.0.1:" + context.Connection.LocalPort ||
                    (request.Headers.TryGetValue("Origin", out var source) && source.ToString() != currentOrigin) ||
                    (request.Headers.TryGetValue("Sec-Fetch-Site", out var site) && site.ToString() is not ("same-origin" or "none")))
                { await Error(403, "仅允许来自面板本身的回环同源请求。"); return; }
                string route = request.Path.Value ?? "/";
                if (request.Method is not ("GET" or "POST"))
                { await Error(405, "不支持此 HTTP 方法。"); return; }
                if (request.Method == "POST")
                {
                    if (request.Headers.Origin.ToString() != currentOrigin ||
                        !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(request.Headers["X-Panel-Token"].ToString()),
                            System.Text.Encoding.UTF8.GetBytes(token)))
                    { await Error(403, "请求令牌或同源校验失败，请刷新面板。"); return; }
                    if (request.ContentType?.Split(';')[0].Trim() != "application/json")
                    { await Error(415, "仅接受 JSON 请求。"); return; }
                    // 仅对会修改本地配置或启动外部作业的写入路由串行化，放行只读 POST、取消与停服路由。
                    bool needsMutationGate = route is not ("/api/shutdown" or "/api/job/cancel" or "/api/mods/scan" or "/api/profile/open" or "/api/command/preview" or "/api/save-perf/read-save-mods");
                    if (needsMutationGate)
                    {
                        await mutationGate.WaitAsync(context.RequestAborted);
                        held = true;
                    }
                }
                if (request.Method == "GET" && route == "/api/session")
                {
                    await response.WriteAsJsonAsync(new { token, repoRoot = repo, profilePath, rimWorldPath, exitOnIdle }, jsonOptions);
                    return;
                }
                if (request.Method == "GET" && route == "/api/presence")
                {
                    // 通过同源 SSE 长连接跟踪活跃浏览器标签页，支撑无黑框模式下的关闭网页自动退出。
                    response.ContentType = "text/event-stream; charset=utf-8";
                    response.Headers.CacheControl = "no-store";
                    Interlocked.Increment(ref activeClients);
                    Interlocked.Exchange(ref everConnected, 1);
                    Interlocked.Exchange(ref lastClientChangeTicks, DateTime.UtcNow.Ticks);
                    using var linkedStop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
                    try
                    {
                        await response.WriteAsync("event: ready\ndata: ok\n\n", linkedStop.Token);
                        await response.Body.FlushAsync(linkedStop.Token);
                        while (!linkedStop.IsCancellationRequested)
                        {
                            await Task.Delay(TimeSpan.FromSeconds(15), linkedStop.Token);
                            await response.WriteAsync(": ping\n\n", linkedStop.Token);
                            await response.Body.FlushAsync(linkedStop.Token);
                        }
                    }
                    catch (OperationCanceledException) { }
                    finally
                    {
                        Interlocked.Decrement(ref activeClients);
                        Interlocked.Exchange(ref lastClientChangeTicks, DateTime.UtcNow.Ticks);
                    }
                    return;
                }
                if (request.Method == "POST" && route == "/api/shutdown")
                {
                    await response.WriteAsJsonAsync(new { stopping = true, message = "本地控制面板服务正在停止。" }, jsonOptions);
                    await response.Body.FlushAsync(context.RequestAborted);
                    _ = Task.Run(async () => { await Task.Delay(80); lifetime.StopApplication(); });
                    return;
                }
                if (!route.StartsWith("/api/", StringComparison.Ordinal))
                {
                    string? asset = request.Method == "GET" ? route switch
                    {
                        "/" => "index.html", "/app.js" => "app.js", "/style.css" => "style.css", _ => null
                    } : null;
                    if (asset is null) { await Error(404, "未找到资源。"); return; }
                    await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PanelWeb/" + asset);
                    if (stream is null) { await Error(404, "前端资源缺失，请重新构建。"); return; }
                    response.ContentType = asset.EndsWith(".js") ? "text/javascript; charset=utf-8" : asset.EndsWith(".css") ? "text/css; charset=utf-8" : "text/html; charset=utf-8";
                    await stream.CopyToAsync(response.Body, context.RequestAborted);
                    return;
                }
                using var body = request.Method == "POST"
                    ? await JsonDocument.ParseAsync(request.Body, new JsonDocumentOptions { MaxDepth = 32 }, context.RequestAborted)
                    : JsonDocument.Parse("{}");
                if (body.RootElement.ValueKind != JsonValueKind.Object) throw new ArgumentException("请求必须为 JSON 对象。");
                var query = new NameValueCollection();
                foreach (var item in request.Query) query.Add(item.Key, item.Value.ToString());
                var result = await service.HandleAsync(request.Method, route, body.RootElement, query);
                await response.WriteAsJsonAsync(result, jsonOptions);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            catch (KeyNotFoundException error) { await Error(404, error.Message); }
            catch (BadHttpRequestException error) { await Error(error.StatusCode, "HTTP 请求无效或超出大小限制。"); }
            catch (Exception error) when (error is ArgumentException or JsonException or System.Xml.XmlException or InvalidOperationException or IOException or UnauthorizedAccessException)
            { await Error(400, error.Message); }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                await Error(500, "面板处理失败，请检查服务端日志。");
            }
            finally { if (held) mutationGate.Release(); }
        });
        await app.StartAsync();
        Volatile.Write(ref origin, app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single().TrimEnd('/'));
        Console.WriteLine("PANEL_URL=" + origin + "/");
        if (interactive)
        {
            Console.WriteLine("RimWorld AutoTest Harness 本地控制面板已启动（仅监听本机回环地址）。");
            Console.WriteLine("仓库目录：" + repo);
            Console.WriteLine("访问地址：" + origin + "/");
            Console.WriteLine("按 Ctrl+C 或关闭此窗口即可停止面板。");
        }
        if (openBrowser)
        {
            try { Process.Start(new ProcessStartInfo(origin + "/") { UseShellExecute = true }); }
            catch (Exception error) { Console.Error.WriteLine("请手动打开上述地址：" + error.Message); }
        }
        if (exitOnIdle)
        {
            // 无黑框模式下监控活跃网页连接：首次等待 90 秒打开页面，全部标签页关闭后宽限 25 秒防刷新误退。
            _ = Task.Run(async () =>
            {
                while (!lifetime.ApplicationStopping.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2));
                    if (Volatile.Read(ref activeClients) > 0) continue;
                    bool hadClient = Volatile.Read(ref everConnected) != 0;
                    double idleSeconds = (DateTime.UtcNow - new DateTime(Volatile.Read(ref lastClientChangeTicks), DateTimeKind.Utc)).TotalSeconds;
                    if ((!hadClient && idleSeconds >= 90) || (hadClient && idleSeconds >= 25))
                    {
                        lifetime.StopApplication();
                        break;
                    }
                }
            });
        }
        await app.WaitForShutdownAsync();
        return 0;
    }
}
