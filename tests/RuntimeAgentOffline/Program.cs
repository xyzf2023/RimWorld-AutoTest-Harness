using System.Collections;
using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;
using RimWorldAutoTestHarness.Controller.RuntimeAgent;
using RimWorldAutoTestHarness.Runtime.RuntimeAgent;
using RimWorldAutoTestHarness.Tools;

internal static class Program
{
    private const string Token = "offline-test";
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Type ServerType = typeof(RuntimeAgentServer);
    private static readonly Type PendingType = ServerType.GetNestedType("PendingRequest", BindingFlags.NonPublic)!;
    private static readonly FieldInfo Waiting = ServerType.GetField("waiting", PrivateInstance)!;
    private static readonly MethodInfo Handle = ServerType.GetMethod("HandleClientAsync", PrivateInstance)!;
    private static int checks;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        checks++;
        Console.WriteLine("PASS " + message);
    }
    private static RuntimeAgentServer Server() => (RuntimeAgentServer)Activator.CreateInstance(ServerType, PrivateInstance, null, new object[] { Token }, null)!;
    private static AgentRequest Request(string id, string command = AgentProtocol.CommandPing, string tool = null, string frame = null) => new()
    {
        ProtocolVersion = AgentProtocol.CurrentProtocolVersion, RequestId = id, SessionId = Token, Command = command,
        Args = tool == null ? null : new AgentArgs { ToolName = tool, ArgumentsJson = "{}", FrameStepJson = frame }
    };
    private static string Json(AgentRequest request) => JsonSerializer.Serialize(request, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    private static object Enqueue(RuntimeAgentServer server, AgentRequest request)
    {
        object pending = Activator.CreateInstance(PendingType, true)!;
        PendingType.GetField("Request")!.SetValue(pending, request);
        PendingType.GetField("EnqueuedUtc")!.SetValue(pending, DateTime.UtcNow);
        PendingType.GetField("Cancellation")!.SetValue(pending, CancellationToken.None);
        object queue = Waiting.GetValue(server)!;
        queue.GetType().GetMethod("Enqueue")!.Invoke(queue, new[] { pending });
        return pending;
    }
    private static int Count(RuntimeAgentServer server) => (int)Waiting.GetValue(server)!.GetType().GetProperty("Count")!.GetValue(Waiting.GetValue(server))!;
    private static Task<string> Completion(object pending) => ((TaskCompletionSource<string>)PendingType.GetField("Completion")!.GetValue(pending)!).Task;
    private static async Task Until(Func<bool> condition, string message)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.ElapsedMilliseconds < 5000) await Task.Delay(5);
        Check(condition(), message);
    }
    private static void AssertId(string json, string id)
    {
        using var doc = JsonDocument.Parse(json);
        Check(doc.RootElement.GetProperty("requestId").GetString() == id && doc.RootElement.GetProperty("success").GetBoolean(), "响应完整且 ID 匹配：" + id);
    }
    private static async Task<(NamedPipeServerStream, NamedPipeRuntimeTransport, Task)> Connect(RuntimeAgentServer server)
    {
        string name = "rath-offline-" + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Task accepting = pipe.WaitForConnectionAsync();
        var transport = new NamedPipeRuntimeTransport(5000);
        await transport.ConnectAsync(name, CancellationToken.None);
        await accepting;
        return (pipe, transport, (Task)Handle.Invoke(server, new object[] { pipe })!);
    }
    private static async Task Close(NamedPipeServerStream pipe, NamedPipeRuntimeTransport transport, Task handler)
    {
        transport.Disconnect();
        try { await handler.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        pipe.Dispose();
    }
    private static async Task PipeTests()
    {
        var server = Server();
        var (pipe, transport, handler) = await Connect(server);
        for (int i = 0; i < 30; i++)
        {
            string id = "reuse-" + i;
            Task<string> result = transport.RequestAsync(Json(Request(id)), 5, CancellationToken.None);
            await Until(() => Count(server) == 1, "请求已排队 " + id);
            server.Update();
            AssertId(await result.WaitAsync(TimeSpan.FromSeconds(5)), id);
        }
        Check(transport.IsConnected, "30 条请求复用同一连接");
        Console.WriteLine("正在验证同连接空闲超过 120 秒后仍可开始新请求……");
        await Task.Delay(TimeSpan.FromSeconds(121));
        var idleResult = transport.RequestAsync(Json(Request("after-idle")), 5, CancellationToken.None);
        await Until(() => Count(server) == 1, "空闲超过120秒后新请求仍可入队");
        server.Update();
        AssertId(await idleResult.WaitAsync(TimeSpan.FromSeconds(5)), "after-idle");
        await Close(pipe, transport, handler);
        (pipe, transport, handler) = await Connect(server);
        var shortResult = transport.RequestAsync(Json(Request("short")), 5, CancellationToken.None);
        await Until(() => Count(server) == 1, "短连接请求已排队");
        server.Update();
        AssertId(await shortResult.WaitAsync(TimeSpan.FromSeconds(5)), "short");
        await Close(pipe, transport, handler);

        (pipe, transport, handler) = await Connect(server);
        FixtureState.Calls = 0;
        Task<string> timed = transport.RequestAsync(Json(Request("timeout", AgentProtocol.CommandCallTool, "harness/get_status")), 1, CancellationToken.None);
        await Until(() => Count(server) == 1, "客户端期限检查的请求已排队");
        bool timedOut = false;
        try { await timed.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (OperationCanceledException) { timedOut = true; }
        Check(timedOut && !transport.IsConnected, "客户端期限到期后关闭连接");
        try { await handler.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        server.Update();
        Check(FixtureState.Calls == 0, "客户端超时后未执行排队请求");
        pipe.Dispose();

        (pipe, transport, handler) = await Connect(server);
        FixtureState.Calls = 0;
        var lost = transport.RequestAsync(Json(Request("lost", AgentProtocol.CommandCallTool, "harness/get_status")), 5, CancellationToken.None);
        await Until(() => Count(server) == 1, "断线前请求已排队");
        transport.Disconnect();
        try { await lost.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        try { await handler.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        server.Update();
        Check(FixtureState.Calls == 0, "断线取消尚未执行的请求");
        pipe.Dispose();

        (pipe, transport, handler) = await Connect(server);
        var after = transport.RequestAsync(Json(Request("after-loss", AgentProtocol.CommandCallTool, "harness/get_status")), 5, CancellationToken.None);
        await Until(() => Count(server) == 1, "重新连接的新请求已排队");
        server.Update();
        AssertId(await after.WaitAsync(TimeSpan.FromSeconds(5)), "after-loss");
        Check(FixtureState.Calls == 1, "重新连接不重放断线请求");
        await Close(pipe, transport, handler);

        string name = "rath-offline-" + Guid.NewGuid().ToString("N");
        using var rawServer = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var rawClient = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        Task accept = rawServer.WaitForConnectionAsync();
        await rawClient.ConnectAsync(5000); await accept;
        Task rawHandler = (Task)Handle.Invoke(server, new object[] { rawServer })!;
        byte[] body = Encoding.UTF8.GetBytes(Json(Request("early", AgentProtocol.CommandCallTool, "harness/get_status")));
        await rawClient.WriteAsync(BitConverter.GetBytes(body.Length)); await rawClient.WriteAsync(body); await rawClient.FlushAsync();
        await Until(() => Count(server) == 1, "协议违约前请求已排队");
        await rawClient.WriteAsync(new byte[] { 42 }); await rawClient.FlushAsync();
        await rawHandler.WaitAsync(TimeSpan.FromSeconds(5));
        server.Update();
        Check(FixtureState.Calls == 1, "提前发送字节关闭连接并取消待执行请求");
        server.Stop();
    }

    private static async Task QueueTests()
    {
        var warm = Server();
        for (int i = 0; i < 32; i++) { Enqueue(warm, Request("warm" + i)); warm.Update(); }
        warm.Stop();

        var cancelled = Server();
        var liveHead = Enqueue(cancelled, Request("live-head"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        for (int i = 0; i < 7; i++)
            PendingType.GetField("Cancellation")!.SetValue(Enqueue(cancelled, Request("cancelled-" + i)), cancellation.Token);
        ServerType.GetMethod("DiscardCancelledRequests", PrivateInstance)!.Invoke(cancelled, null);
        Check(Count(cancelled) == 1 && !Completion(liveHead).IsCompleted, "有效队首之后的取消请求也能回收");
        var liveTail = Enqueue(cancelled, Request("live-tail"));
        cancelled.Update();
        Check(Completion(liveHead).IsCompleted && Completion(liveTail).IsCompleted, "取消项回收后继续接纳有效请求");
        cancelled.Stop();

        bool reachedSixteen = false;
        for (int attempt = 0; attempt < 10 && !reachedSixteen; attempt++)
        {
            var server = Server();
            var pending = Enumerable.Range(0, 20).Select(i => Enqueue(server, Request("batch" + i))).ToArray();
            server.Update();
            int finished = pending.Count(p => Completion(p).IsCompleted);
            Check(finished <= 16, "单帧最多执行 16 条请求");
            reachedSixteen = finished == 16;
            server.Stop();
        }
        Check(reachedSixteen, "空闲环境下单帧可执行 16 条只读请求");

        var slow = Server();
        FixtureState.DelayMs = 8;
        var first = Enqueue(slow, Request("slow", AgentProtocol.CommandCallTool, "harness/get_status"));
        var second = Enqueue(slow, Request("after-slow"));
        slow.Update();
        Check(Completion(first).IsCompleted && !Completion(second).IsCompleted, "超过 4 毫秒预算后留待下一帧");
        FixtureState.DelayMs = 0;
        slow.Update();
        Check(Completion(second).IsCompleted, "下一帧继续处理预算后的请求");
        slow.Stop();

        var mixed = Server();
        first = Enqueue(mixed, Request("read-before"));
        var write = Enqueue(mixed, Request("write", AgentProtocol.CommandEnsureBuildingFixture));
        second = Enqueue(mixed, Request("read-after"));
        mixed.Update();
        Check(Completion(first).IsCompleted && !Completion(write).IsCompleted && !Completion(second).IsCompleted, "只读请求不与后续写请求同帧连跑");
        mixed.Update();
        Check(Completion(write).IsCompleted && !Completion(second).IsCompleted, "写请求独占一帧");
        mixed.Update();
        Check(Completion(second).IsCompleted, "写请求后的只读请求留待下一帧");
        mixed.Stop();

        var framed = Server();
        Waylith.Time.FrameCount = 10;
        FixtureState.StepStops = 0;
        var beforeFrame = Enqueue(framed, Request("before-frame"));
        first = Enqueue(framed, Request("framed", AgentProtocol.CommandCallTool, "harness/get_status", "{}"));
        second = Enqueue(framed, Request("after-frame"));
        framed.Update();
        Check(Completion(beforeFrame).IsCompleted && !Completion(first).IsCompleted, "帧采集请求不与前一只读请求同帧连跑");
        framed.Update();
        Check(!Completion(first).IsCompleted && !Completion(second).IsCompleted, "帧采集请求在开窗帧等待");
        Waylith.Time.FrameCount++;
        framed.Update();
        Check(Completion(first).IsCompleted && !Completion(second).IsCompleted && FixtureState.StepStops == 1, "帧采集完成时不连跑后续请求");
        framed.Update();
        Check(Completion(second).IsCompleted, "帧采集后的请求留待下一帧");
        framed.Stop();

        var asynchronous = Server();
        FixtureState.Pending = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        first = Enqueue(asynchronous, Request("async", AgentProtocol.CommandCallTool, "harness/get_status"));
        second = Enqueue(asynchronous, Request("after-async"));
        asynchronous.Update();
        Check(!Completion(first).IsCompleted && !Completion(second).IsCompleted, "跨帧工具未完成时后续请求等待");
        FixtureState.Pending.SetResult(new { success = true });
        asynchronous.Update();
        Check(Completion(first).IsCompleted && !Completion(second).IsCompleted, "跨帧工具完成时不连跑后续请求");
        FixtureState.Pending = null;
        asynchronous.Update();
        Check(Completion(second).IsCompleted, "跨帧工具之后的请求留待下一帧");
        asynchronous.Stop();

        var empty = Server();
        await Task.Run(empty.Update).WaitAsync(TimeSpan.FromSeconds(2));
        Check(Count(empty) == 0, "空队列立即返回且不等待新请求");
        empty.Stop();
    }

    private static void DeadlineSource(string path)
    {
        string source = File.ReadAllText(path);
        int method = source.IndexOf("private async Task HandleClientAsync(", StringComparison.Ordinal);
        int firstByte = source.IndexOf("int first = await stream.ReadAsync", method, StringComparison.Ordinal);
        int deadline = source.IndexOf("using var deadline = CancellationTokenSource.CreateLinkedTokenSource", firstByte, StringComparison.Ordinal);
        int timeout = source.IndexOf("deadline.CancelAfter(TimeSpan.FromSeconds(120))", deadline, StringComparison.Ordinal);
        int rest = source.IndexOf("await stream.ReadExactlyAsync(header.AsMemory(1), deadline.Token)", timeout, StringComparison.Ordinal);
        int cancel = source.IndexOf("finally { deadline.Cancel(); }", rest, StringComparison.Ordinal);
        Check(method >= 0 && firstByte > method && deadline > firstByte && timeout > deadline && rest > timeout && cancel > rest,
            "源码核对：首字节后为每条帧创建 120 秒期限并在结束时取消");
    }

    private static async Task<int> Main(string[] args)
    {
        try
        {
            Check(args.Length is 2 or 3, "提供实际服务端源码与 Controller 路径");
            if (args.Length == 3 && args[2] == "--batch-only")
            {
                await BatchReadChecks.Run(args[1]);
                return 0;
            }
            DeadlineSource(args[0]);
            await QueueTests();
            await PipeTests();
            await ControllerChecks.Run(args[1]);
            Console.WriteLine($"Runtime Agent 离线检查通过：{checks + ControllerChecks.Checks} 项");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
