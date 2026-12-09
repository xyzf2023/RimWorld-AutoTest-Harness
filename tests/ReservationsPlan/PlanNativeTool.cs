using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge;

// 只替换网络边界。队列核对生产步骤实际发送的工具名和参数，逐个消费独立回执。
internal static class PlanNativeTool
{
    private static readonly Queue<(string Tool, JsonObject Args, JsonObject Body)> Replies = new();
    internal static int Pending => Replies.Count;
    internal static void Replay(string tool, JsonObject args, JsonObject body) => Replies.Enqueue((tool, args, body));

    public static Task<JsonObject> CallAsync(IGameRuntime runtime, string toolName, JsonObject arguments, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var reply = Replies.Dequeue();
        if (reply.Tool != toolName || reply.Args.Count != arguments.Count)
            throw new InvalidOperationException("Unexpected native request " + toolName + " " + arguments.ToJsonString());
        foreach (var field in reply.Args.Members)
            if (!arguments.TryGet(field.Key, out var actual) || actual.ToJsonString() != field.Value.ToJsonString())
                throw new InvalidOperationException("Unexpected native arguments " + arguments.ToJsonString());
        return Task.FromResult(reply.Body);
    }
}
