using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using RimWorldAutoTestHarness.Runtime.Environment;
using RimWorldAutoTestHarness.Runtime.RuntimeAgent;
using RimWorldAutoTestHarness.Tools;

internal static class BatchReadChecks
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int checks;
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        checks++;
        Console.WriteLine("PASS " + message);
    }
    private static RuntimeAgentServer NewServer() => (RuntimeAgentServer)Activator.CreateInstance(
        typeof(RuntimeAgentServer), Hidden, null, new object[] { "batch-fixture" }, null);
    private static AgentArgs Call(string name = "rimautotest/read_probe", string json = "{}", string frame = null)
        => new() { ToolName = name, ArgumentsJson = json, FrameStepJson = frame };
    private static AgentRequest Batch(params AgentArgs[] calls) => new()
    {
        ProtocolVersion = 1, RequestId = "batch", SessionId = "batch-fixture",
        Command = AgentProtocol.CommandBatchRead, Args = new() { Calls = calls }
    };
    private static object Enqueue(RuntimeAgentServer server, AgentRequest request, CancellationToken ct)
    {
        var type = typeof(RuntimeAgentServer).GetNestedType("PendingRequest", BindingFlags.NonPublic);
        object pending = Activator.CreateInstance(type, true);
        type.GetField("Request").SetValue(pending, request);
        type.GetField("EnqueuedUtc").SetValue(pending, DateTime.UtcNow);
        type.GetField("Cancellation").SetValue(pending, ct);
        object queue = typeof(RuntimeAgentServer).GetField("waiting", Hidden).GetValue(server);
        queue.GetType().GetMethod("Enqueue").Invoke(queue, new[] { pending });
        return pending;
    }
    private static JsonElement Execute(AgentRequest request, CancellationToken ct = default)
    {
        var server = NewServer();
        object pending = Enqueue(server, request, ct);
        var completed = ((TaskCompletionSource<string>)pending.GetType().GetField("Completion").GetValue(pending)).Task;
        server.Update();
        Check(completed.IsCompleted, "整批在一次 Update 内完成或拒绝");
        server.Stop();
        return JsonDocument.Parse(completed.GetAwaiter().GetResult()).RootElement.Clone();
    }
    private static void Error(AgentRequest request, string code)
    {
        FixtureState.Calls = 0;
        var result = Execute(request);
        Check(!result.GetProperty("success").GetBoolean() && result.GetProperty("error").GetProperty("errorCode").GetString() == code,
            "明确拒绝：" + code);
        Check(FixtureState.Calls == 0, "预验证失败未执行任何工具");
    }
    private static void ServerChecks()
    {
        Error(Batch(Call(), Call("rimworld/pause_game")), "InvalidReadOnlyBatch");
        Error(Batch(Call(), Call(frame: "{}")), "InvalidReadOnlyBatch");
        var request = Batch(Call()); request.Args.FrameStepJson = "{}";
        Error(request, "InvalidReadOnlyBatch");
        Error(Batch(), "InvalidReadOnlyBatch");
        Error(Batch(Enumerable.Range(0, 65).Select(_ => Call()).ToArray()), "InvalidReadOnlyBatch");
        Error(Batch(Call(), null), "InvalidReadOnlyBatch");
        request = Batch(Call()); request.Args.Calls[0].Calls = new[] { Call() };
        Error(request, "InvalidReadOnlyBatch");
        request = Batch(Call()); request.ProtocolVersion = 2;
        Error(request, "ProtocolVersionMismatch");
        HarnessGameEpochService.IsTainted = true;
        try { Error(Batch(Call("harness/get_status")), "RuntimeTaintedRequiresFreshProcess"); }
        finally { HarnessGameEpochService.IsTainted = false; }

        var order = new List<int>();
        FixtureState.Invoke = (name, args, ct) =>
        {
            int n = args.GetProperty("n").GetInt32(); order.Add(n);
            if (n == 1) throw new ArgumentException("single-query-error");
            return Task.FromResult<object>(new { success = n != 2, n });
        };
        var response = Execute(Batch(Enumerable.Range(0, 64).Select(n => Call(json: "{\"n\":" + n + "}")).ToArray()));
        var results = JsonDocument.Parse(response.GetProperty("result").GetProperty("payloadJson").GetString()).RootElement;
        Check(order.SequenceEqual(Enumerable.Range(0, 64)) && results.GetArrayLength() == 64, "上限 64 条顺序完整，单条异常不丢弃后续结果");
        Check(!results[1].GetProperty("success").GetBoolean() && results[2].GetProperty("success").GetBoolean() &&
            !JsonDocument.Parse(results[2].GetProperty("result").GetProperty("payloadJson").GetString()).RootElement.GetProperty("success").GetBoolean(),
            "单条协议错误与业务 success=false 独立保留");
        Check(response.GetProperty("batchReadSupported").GetBoolean() && results[0].GetProperty("requestId").GetString() !=
            results[1].GetProperty("requestId").GetString(), "能力声明及每项独立日志关联标识");

        using var cancel = new CancellationTokenSource();
        FixtureState.Calls = 0;
        FixtureState.Invoke = (_, _, _) => { cancel.Cancel(); return Task.FromResult<object>(new { success = true }); };
        response = Execute(Batch(Call(), Call()), cancel.Token);
        Check(response.GetProperty("error").GetProperty("errorCode").GetString() == "RequestCancelled" && FixtureState.Calls == 1,
            "逐项检查取消，后续工具不执行");

        FixtureState.Calls = 0;
        CancellationToken captured = default;
        var incomplete = new TaskCompletionSource<object>();
        FixtureState.Invoke = (_, _, ct) => { captured = ct; return incomplete.Task; };
        response = Execute(Batch(Call("rimautotest/fixture_async"), Call()));
        Check(response.GetProperty("error").GetProperty("errorCode").GetString() == "BatchReadNotSynchronous" &&
            captured.IsCancellationRequested && FixtureState.Calls == 1, "未完成 Task 被取消隔离，批次不跨帧");
        incomplete.SetException(new InvalidOperationException("observed-late-fault"));

        var timedServer = NewServer();
        var timed = Enqueue(timedServer, Batch(Call(), Call()), CancellationToken.None);
        FixtureState.Calls = 0;
        FixtureState.Invoke = (_, _, _) =>
        {
            typeof(RuntimeAgentServer).GetField("activeStartedUtc", Hidden).SetValue(timedServer, DateTime.UtcNow.AddSeconds(-121));
            return Task.FromResult<object>(new { success = true });
        };
        timedServer.Update();
        var timedResult = ((TaskCompletionSource<string>)timed.GetType().GetField("Completion").GetValue(timed)).Task.GetAwaiter().GetResult();
        Check(JsonDocument.Parse(timedResult).RootElement.GetProperty("error").GetProperty("errorCode").GetString() == "RequestCancelled" &&
            FixtureState.Calls == 1, "总执行期限到期后拒绝继续读取，不实际等待两分钟");
        timedServer.Stop();

        FixtureState.Invoke = (_, _, _) => Task.FromResult<object>(new { text = new string('"', 3 << 20) });
        response = Execute(Batch(Call()));
        Check(response.GetProperty("error").GetProperty("errorCode").GetString() == "ResultTooLarge",
            "包含 JSON 二次转义后的 16 MiB 总响应上限");
        FixtureState.Invoke = null;
    }

    private static async Task<object> Pump(RuntimeAgentServer server, Task task)
    {
        var clock = Stopwatch.StartNew();
        while (!task.IsCompleted && clock.ElapsedMilliseconds < 7000) { server.Update(); await Task.Delay(1); }
        await task.WaitAsync(TimeSpan.FromSeconds(1));
        return task.GetType().GetProperty("Result")?.GetValue(task);
    }
    private static async Task ClientChecks(string path)
    {
        var assembly = Assembly.LoadFrom(Path.GetFullPath(path));
        Type clientType = assembly.GetType("RimWorldAutoTestHarness.Controller.Bridge.AgentClient", true);
        Type endpointType = assembly.GetType("RimWorldAutoTestHarness.Controller.RuntimeAgent.AgentEndpoint", true);
        Type jsonType = assembly.GetType("RimWorldAutoTestHarness.Controller.Bridge.JsonValue", true);
        Type callType = clientType.GetNestedType("ReadOnlyCall", BindingFlags.NonPublic);
        using var process = Process.GetCurrentProcess();
        object endpoint = Activator.CreateInstance(endpointType, true);
        string token = Guid.NewGuid().ToString("N");
        endpointType.GetProperty("ProcessId").SetValue(endpoint, process.Id);
        endpointType.GetProperty("ProcessStartUtc").SetValue(endpoint, process.StartTime.ToUniversalTime());
        endpointType.GetProperty("Token").SetValue(endpoint, token);
        var server = RuntimeAgentServer.TryStart(token);
        object client = null;
        try
        {
            client = await Pump(server, (Task)clientType.GetMethod("ConnectAsync").Invoke(null,
                new[] { endpoint, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3), (object)CancellationToken.None, false }));
            // 夹具只列基础工具；使用其只读状态工具验证真实客户端封包及能力回退。
            var calls = Array.CreateInstance(callType, 2);
            for (int i = 0; i < 2; i++) calls.SetValue(Activator.CreateInstance(callType,
                new[] { "harness/get_status", jsonType.GetMethod("Parse", new[] { typeof(string) }).Invoke(null, new object[] { "{}" }) }), i);
            object connection = clientType.GetField("connection", Hidden).GetValue(client);
            var capability = connection.GetType().GetField("BatchReadSupported", Hidden);
            var method = clientType.GetMethod("CallReadOnlyBatchAsync");
            Check((bool)clientType.GetProperty("BatchReadSupported").GetValue(client), "真实客户端从 tools.list 响应协商批量能力");
            FixtureState.Calls = 0;
            var result = (IList)await Pump(server, (Task)method.Invoke(client, new object[] { calls, CancellationToken.None, null }));
            Check(result.Count == 2 && FixtureState.Calls == 2, "真实客户端单批返回两个结果");
            capability.SetValue(connection, false);
            FixtureState.Calls = 0;
            result = (IList)await Pump(server, (Task)method.Invoke(client, new object[] { calls, CancellationToken.None, null }));
            Check(result.Count == 2 && FixtureState.Calls == 2, "未声明能力时逐条回退且完整返回");

            object json = jsonType.GetMethod("Parse", new[] { typeof(string) }).Invoke(null, new object[] { "{}" });
            var scope = (IDisposable)clientType.GetMethod("TrackFrameStep", Hidden).Invoke(client, new[] { json });
            Check(!(bool)clientType.GetProperty("BatchReadSupported").GetValue(client), "FrameStepScope 禁用批量封包");
            scope.Dispose();

            // 已发送批次中强制断线，不得触发逐条回退。
            FixtureState.Calls = 0;
            FixtureState.Invoke = (_, _, _) =>
            {
                object transport = connection.GetType().GetField("Transport", Hidden).GetValue(connection);
                transport.GetType().GetMethod("Disconnect").Invoke(transport, null);
                return Task.FromResult<object>(new { success = true });
            };
            bool failed = false;
            try { await Pump(server, (Task)method.Invoke(client, new object[] { calls, CancellationToken.None, null })); }
            catch { failed = true; }
            Check(failed && FixtureState.Calls >= 1 && FixtureState.Calls <= 2, "批量传输失败上报且不盲目重放");
        }
        finally { FixtureState.Invoke = null; (client as IDisposable)?.Dispose(); server.Stop(); }
    }
    internal static async Task Run(string controller)
    {
        ServerChecks();
        await ClientChecks(controller);
        Console.WriteLine($"Batch read 离线检查通过：{checks} 项");
    }
}
