using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller;

internal static class SavePerformance
{
    private const string Profiler = "rimworld/frame_profiler";
    private static readonly string[] Speeds = { "Paused", "Normal", "Superfast" };

    internal static async Task<JsonObject> RunAsync(AgentClient agent, string saveName, bool deep, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(saveName)) throw new ArgumentException("--save-name is required.");
        using var controller = Process.GetCurrentProcess();
        var report = new JsonObject();
        var phases = new JsonArray();
        string failure = null;
        foreach (string speed in Speeds)
        {
            string captureId = Guid.NewGuid().ToString("N");
            var phase = new JsonObject();
            phase.Add("speed", speed);
            phases.Add(phase);
            JsonObject observation = null;
            JsonObject frames = null;
            string reason = null;
            bool capturing = false;
            try
            {
                // 每档从同一份磁盘存档恢复，上一档推进的 Tick 不进入下一档。
                var load = new JsonObject();
                load.Add("saveName", saveName);
                load.Add("readiness", "visual");
                load.Add("pauseIfNeeded", true);
                load.Add("timeoutMs", 180_000);
                var ready = SemanticJson.ResultObject(await agent.CallToolAsync("rimworld/load_game_ready", load, cancellation,
                    TimeSpan.FromSeconds(190)), "Invalid save readiness response.");
                if (SemanticJson.GetBool(ready, "success") != true || SemanticJson.GetString(ready, "saveName") != saveName)
                    throw new InvalidOperationException("The requested save was not confirmed ready.");
                phase.Add("load", ready);
                if (!deep && !report.TryGet("inventory", out _))
                    report.Add("inventory", await Call(Arguments("inspect_save", captureId), cancellation));

                var begin = Arguments("begin", captureId);
                begin.Add("controllerPid", controller.Id);
                begin.Add("saveProfile", true);
                begin.Add("methodProfile", deep);
                var started = await Call(begin, cancellation);
                if (SemanticJson.GetBool(started, "success") != true)
                    throw new InvalidOperationException("Could not start the save profiler.");
                capturing = true;
                var sample = Arguments("sample_save", captureId);
                sample.Add("speed", speed);
                observation = await Call(sample, cancellation);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                reason = error.Message;
            }
            finally
            {
                if (capturing)
                {
                    try { frames = await Call(Arguments("end", captureId), CancellationToken.None); }
                    catch (Exception error) { reason ??= error.Message; }
                }
            }

            var settings = new JsonObject();
            foreach (var name in new[] { "waylithVersion", "activeModPackageIds", "mainThreadOnly", "ignoreThrottle", "allocationTracking",
                "skippedFrames", "invalidFrames", "status", "reason", "methodProfiling" })
                if (frames != null && frames.TryGet(name, out var value)) settings.Add(name, value);
            phase.Add("capture", settings);
            var window = ReadWindow(frames, speed);
            var metrics = SemanticJson.GetObject(window, "saveMetrics");
            var summary = SemanticJson.GetObject(window, "summary");
            long? ticks = SemanticJson.GetLong(metrics, "ticksAdvanced");
            reason ??= SemanticJson.GetString(observation, "reason") ?? SemanticJson.GetString(frames, "reason");
            if (reason == null && (SemanticJson.GetString(window, "status") != "complete" ||
                (SemanticJson.GetLong(summary, "sampleCount") ?? 0) < 2 || ticks == null)) reason = "incomplete_frame_samples";
            if (reason == null && (speed == "Paused" ? ticks != 0 : ticks <= 0)) reason = "unexpected_tick_progress";
            phase.Add("status", reason == null ? "complete" : "blocked");
            phase.Add("reason", reason);
            phase.Add("observation", observation);
            phase.Add("window", window);
            if (reason != null) failure ??= speed + ": " + reason;
        }

        report.Add("mode", deep ? "instrumented" : "baseline");
        report.Add("status", failure == null ? "complete" : "blocked");
        report.Add("reason", failure);
        report.Add("phases", phases);
        return report;

        async Task<JsonObject> Call(JsonObject arguments, CancellationToken token) => SemanticJson.ResultObject(
            await agent.CallToolAsync(Profiler, arguments, token, TimeSpan.FromSeconds(40)), "Invalid frame profiler response.");
    }

    private static JsonObject Arguments(string action, string captureId)
    {
        var args = new JsonObject();
        args.Add("action", action);
        args.Add("captureId", captureId);
        return args;
    }

    private static JsonObject ReadWindow(JsonObject frames, string speed)
    {
        if (frames == null || !frames.TryGet("steps", out var steps) || !steps.IsArray || steps.AsArray().Count != 1) return null;
        var window = steps.AsArray()[0];
        return window.IsObject && SemanticJson.GetString(window.AsObject(), "stepType") == speed ? window.AsObject() : null;
    }
}
