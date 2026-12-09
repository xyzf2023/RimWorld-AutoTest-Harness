using System.Diagnostics;
using System.Reflection;
using RimWorldAutoTestHarness.Runtime.RuntimeAgent;
using RimWorldAutoTestHarness.Tools;

internal static class ControllerChecks
{
    internal static int Checks { get; private set; }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Checks++;
        Console.WriteLine("PASS " + message);
    }

    private static async Task<object> Pump(RuntimeAgentServer server, Task task)
    {
        var watch = Stopwatch.StartNew();
        while (!task.IsCompleted && watch.ElapsedMilliseconds < 8000)
        {
            server.Update();
            await Task.Delay(1);
        }
        await task.WaitAsync(TimeSpan.FromSeconds(1));
        return task.GetType().GetProperty("Result")?.GetValue(task);
    }

    internal static async Task Run(string path)
    {
        // 直接加载发布的 Controller，验证其真实超时视图和连接所有权。
        Assembly controller = Assembly.LoadFrom(Path.GetFullPath(path));
        Type endpointType = controller.GetType("RimWorldAutoTestHarness.Controller.RuntimeAgent.AgentEndpoint", true);
        Type clientType = controller.GetType("RimWorldAutoTestHarness.Controller.Bridge.AgentClient", true);
        object endpoint = Activator.CreateInstance(endpointType, true);
        string token = Guid.NewGuid().ToString("N");
        using var process = Process.GetCurrentProcess();
        endpointType.GetProperty("ProcessId").SetValue(endpoint, process.Id);
        endpointType.GetProperty("ProcessStartUtc").SetValue(endpoint, process.StartTime.ToUniversalTime());
        endpointType.GetProperty("Token").SetValue(endpoint, token);
        var server = RuntimeAgentServer.TryStart(token);
        object parent = null;
        try
        {
            parent = await Pump(server, (Task)clientType.GetMethod("ConnectAsync").Invoke(null,
                new[] { endpoint, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3), (object)CancellationToken.None, false }));
            var connectionField = clientType.GetField("connection", BindingFlags.Instance | BindingFlags.NonPublic);
            object connection = connectionField.GetValue(parent);
            var transportField = connection.GetType().GetField("Transport", BindingFlags.Instance | BindingFlags.NonPublic);
            object original = transportField.GetValue(connection);
            var status = clientType.GetMethod("GetAgentStatusAsync");
            for (int i = 0; i < 25; i++)
                await Pump(server, (Task)status.Invoke(parent, new object[] { CancellationToken.None }));
            Check(ReferenceEquals(original, transportField.GetValue(connection)), "真实 AgentClient 连续 25 次请求复用原管道");
            object view = clientType.GetMethod("WithTimeouts").Invoke(parent, new object[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) });
            Check(ReferenceEquals(connection, connectionField.GetValue(view)), "超时视图共享父连接和信号量");
            await Pump(server, (Task)status.Invoke(view, new object[] { CancellationToken.None }));
            ((IDisposable)view).Dispose();
            ((IDisposable)view).Dispose();
            await Pump(server, (Task)status.Invoke(parent, new object[] { CancellationToken.None }));
            Check(ReferenceEquals(original, transportField.GetValue(connection)), "重复释放超时视图后父连接仍可用");

            original.GetType().GetMethod("Disconnect").Invoke(original, null);
            await Pump(server, (Task)status.Invoke(parent, new object[] { CancellationToken.None }));
            Check(!ReferenceEquals(original, transportField.GetValue(connection)), "空闲断开后仅为新请求重新连接");

            // 写请求已经执行但回包前断开时，调用方必须收到失败，执行次数保持一次。
            FixtureState.Calls = 0;
            FixtureState.Pending = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task write = (Task)clientType.GetMethod("PauseGameAsync").Invoke(parent, new object[] { true, CancellationToken.None });
            var timer = Stopwatch.StartNew();
            var queue = typeof(RuntimeAgentServer).GetField("waiting", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(server);
            while ((int)queue.GetType().GetProperty("Count").GetValue(queue) == 0 && timer.ElapsedMilliseconds < 5000) await Task.Delay(1);
            server.Update();
            Check(FixtureState.Calls == 1, "写工具已开始执行并等待跨帧完成");
            object transport = transportField.GetValue(connection);
            transport.GetType().GetMethod("Disconnect").Invoke(transport, null);
            bool failed = false;
            try { await write.WaitAsync(TimeSpan.FromSeconds(5)); } catch { failed = true; }
            await Task.Delay(20);
            server.Update();
            Check(failed && FixtureState.Calls == 1, "已开始执行的写请求断线后失败且不自动重放");
            FixtureState.Pending = null;
            await Pump(server, (Task)status.Invoke(parent, new object[] { CancellationToken.None }));
            Check(FixtureState.Calls == 2, "下一次新请求可恢复且没有额外执行旧写请求");
        }
        finally { (parent as IDisposable)?.Dispose(); server.Stop(); }
    }
}
