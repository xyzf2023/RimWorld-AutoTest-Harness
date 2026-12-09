using System.Text.Json;

namespace RimWorldAutoTestHarness.Automation;

public sealed partial class AutomationService
{
    // Agent 查询只返回有限摘要；完整日志继续由启动器保存在证据目录。
    public object InspectProfileSummary(string path)
    {
        JsonElement profile = JsonSerializer.SerializeToElement(InspectProfile(path));
        return new
        {
            path = profile.GetProperty("path"), name = profile.GetProperty("name"),
            activeMods = profile.GetProperty("activeMods"), warnings = profile.GetProperty("warnings"),
            files = profile.GetProperty("files").EnumerateArray().Select(file => new
            {
                name = file.GetProperty("file").GetString(),
                path = paths.Within(path, file.GetProperty("file").GetString()!)
            }).ToArray()
        };
    }

    public object JobSummary(string id) => JobSummary(GetJob(id));

    private static object JobSummary(AutomationProcess job)
    {
        JsonElement snapshot = JsonSerializer.SerializeToElement(job.Snapshot(includeLines: false));
        string? directory = job.RunDirectory;
        string? runId = job.EvidenceRunId ?? (job.Command.Kind == "warm" && job.Command.CanCancel || directory is null ? null : Path.GetFileName(directory.TrimEnd('\\', '/')));
        if (runId is not null && !RunIdPattern.IsMatch(runId)) runId = null;
        JsonElement command = JsonSerializer.SerializeToElement(CommandSummary(job));
        return new
        {
            job = Select(snapshot, "id", "status", "exitCode", "startedAt", "endedAt", "processId", "kind", "runDirectory", "cancelRequested", "canCancel"),
            runId, result = command.GetProperty("result"), diagnostic = command.GetProperty("diagnostic"), stderr = command.GetProperty("stderr")
        };
    }

    public async Task<object> JobSummaryAsync(string id, int waitSeconds = 0, CancellationToken cancellationToken = default)
    {
        if (waitSeconds is < 0 or > 60) throw new ArgumentException("waitSeconds 必须为 0–60。");
        AutomationProcess job = GetJob(id);
        if (waitSeconds > 0 && !job.Completion.IsCompleted)
        {
            try { await job.Completion.WaitAsync(TimeSpan.FromSeconds(waitSeconds), cancellationToken); }
            catch (TimeoutException) { }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return JobSummary(job);
    }

    private static object CommandSummary(AutomationProcess job)
    {
        JsonElement snapshot = JsonSerializer.SerializeToElement(job.Snapshot(includeLines: false));
        object? result = null;
        string? diagnostic = null;
        if (job.Completion.IsCompleted)
        {
            try { result = Bounded(ParseOutput(job.Output())); }
            catch (JsonException) { diagnostic = Short(job.Output(), 2048); }
        }
        return new
        {
            exitCode = snapshot.GetProperty("exitCode"), result, diagnostic,
            stderr = job.Completion.IsCompleted ? Short(job.Output("stderr"), 2048) : null
        };
    }

    public async Task<object> RunsSummaryAsync(int limit)
    {
        if (limit is < 1 or > 100) throw new ArgumentException("limit 必须为 1–100。");
        JsonElement value = JsonSerializer.SerializeToElement(await RunsAsync(limit));
        JsonElement runs = value.GetProperty("runs");
        return new
        {
            runs = runs.EnumerateArray().Take(limit).Select(RecordSummary).ToArray(),
            truncated = value.GetProperty("truncated").GetBoolean() || runs.GetArrayLength() > limit,
            errors = Bounded(value.GetProperty("errors")),
            storageOffline = !Bool(value.GetProperty("storage"), "online"),
            reason = StorageReason(value)
        };
    }

    public async Task<object> RunEvidenceSummaryAsync(string id)
    {
        JsonElement value = JsonSerializer.SerializeToElement(await RunAsync(id));
        var artifacts = new Dictionary<string, object?>();
        foreach (JsonProperty artifact in value.GetProperty("artifacts").EnumerateObject())
        {
            var summary = Select(artifact.Value, "runId", "status", "overallStatus", "summary", "error", "message", "reason", "stages", "launchStages", "completedAt", "exitCode", "blockedAt", "lastProven", "cause", "abortReason");
            if (artifact.Value.ValueKind == JsonValueKind.Object && artifact.Value.TryGetProperty("cases", out JsonElement cases)) summary["cases"] = CaseSummaries(cases);
            if (artifact.Name == "TestPlanResult.json") summary["failedSteps"] = FailedSteps(artifact.Value);
            artifacts[artifact.Name] = summary;
        }
        return new
        {
            record = RecordSummary(value.GetProperty("record")), directory = value.GetProperty("directory"),
            artifacts, framePerformance = Bounded(value.GetProperty("framePerformance")),
            savePerformance = value.GetProperty("savePerformance"),
            logSummary = TryProperty(value, "logSummary", out JsonElement logs) ? Bounded(logs) : null,
            files = value.GetProperty("files"), errors = value.GetProperty("errors"),
            storageOffline = !Bool(value.GetProperty("storage"), "online"), reason = StorageReason(value)
        };
    }

    private static object SavePerformanceSummary(JsonElement report)
    {
        var summary = Select(report, "runId", "status", "reason", "gameVersion", "deepRequested");
        foreach (string key in new[] { "measurement", "deepMeasurement" })
        {
            if (!TryProperty(report, key, out var measurement) || measurement.ValueKind != JsonValueKind.Object) continue;
            var scope = Select(measurement, "mode", "status", "reason");
            scope["phases"] = Rows(measurement, "phases", 3).Select(phase =>
            {
                var detail = Select(phase, "speed", "status", "reason");
                if (TryProperty(phase, "window", out var window) && window.ValueKind == JsonValueKind.Object)
                {
                    if (TryProperty(window, "summary", out var frames))
                        detail["frames"] = Select(frames, "sampleCount", "meanMs", "p95Ms", "spikeCount");
                    if (TryProperty(window, "saveMetrics", out var metrics))
                    {
                        detail["metrics"] = Select(metrics, "fps", "tps", "ticksAdvanced", "gcPauseMs", "allocatedBytes", "p99FrameMs");
                        detail["topAllocationTypes"] = Rows(metrics, "topAllocationTypes", 8).Select(row => Select(row, "type", "bytes", "count")).ToArray();
                        detail["topNativeScopes"] = Rows(metrics, "topNativeScopes", 8).Select(row => Select(row, "label", "selfMs", "calls")).ToArray();
                        if (TryProperty(metrics, "methodMetrics", out var methods) && methods.ValueKind == JsonValueKind.Object)
                        {
                            detail["byMod"] = Rows(methods, "byMod", 12).Select(row => Select(row, "packageId", "selfMs", "methods", "calls")).ToArray();
                            detail["topMethods"] = Rows(methods, "topMethodsBySelf", 12).Select(row =>
                            {
                                var result = Select(row, "label", "selfMs", "calls");
                                result["identities"] = Rows(row, "identities", 2).Select(identity =>
                                    Select(identity, "Assembly", "Type", "Method", "PackageId", "TranspilerOwners")
                                        .ToDictionary(field => char.ToLowerInvariant(field.Key[0]) + field.Key[1..], field => field.Value)).ToArray();
                                return result;
                            }).ToArray();
                        }
                    }
                }
                return detail;
            }).ToArray();
            if (TryProperty(measurement, "inventory", out var inventory))
            {
                scope["maps"] = Rows(inventory, "maps", 12).Select(row => Select(row, "id", "width", "height", "things")).ToArray();
                if (TryProperty(inventory, "harmony", out var harmony)) scope["harmony"] = Select(harmony, "patchedMethods", "vanillaPatchedMethods");
            }
            summary[key] = scope;
        }
        return summary;

        static IEnumerable<JsonElement> Rows(JsonElement element, string name, int count) =>
            TryProperty(element, name, out var rows) && rows.ValueKind == JsonValueKind.Array ? rows.EnumerateArray().Take(count) : [];
    }

    private static string? StorageReason(JsonElement value)
    {
        JsonElement storage = value.GetProperty("storage");
        return Bool(storage, "online") ? null : OptionalText(storage, "reason") ?? "测试盘离线，仅显示本机摘要。";
    }

    private static object FailedSteps(JsonElement plan)
    {
        var items = new List<object>();
        int total = 0;
        if (TryProperty(plan, "cases", out JsonElement cases) && cases.ValueKind == JsonValueKind.Array)
            foreach (JsonElement testCase in cases.EnumerateArray())
            {
                if (!TryProperty(testCase, "phases", out JsonElement phases)) continue;
                foreach (string phase in new[] { "arrange", "act", "assert", "cleanup" })
                {
                    if (!TryProperty(phases, phase, out JsonElement steps) || steps.ValueKind != JsonValueKind.Array) continue;
                    foreach (JsonElement step in steps.EnumerateArray())
                    {
                        if (!TryProperty(step, "status", out JsonElement status) || status.ValueKind != JsonValueKind.String || status.GetString() is not ("FAIL" or "ERROR")) continue;
                        total++;
                        if (items.Count >= 20) continue;
                        var summary = Select(step, "phase", "index", "element", "line", "column", "status", "errorKind", "message", "suggestion");
                        summary["caseId"] = TryProperty(testCase, "id", out JsonElement caseId) ? Bounded(caseId) : null;
                        summary.TryAdd("phase", phase);
                        summary.TryAdd("errorKind", null);
                        summary.TryAdd("message", null);
                        object? result = TryProperty(step, "resultSummary", out JsonElement detail) ? Bounded(detail) : null;
                        // 单步总量也设上限，避免宽而深的结果对象放大整个响应。
                        string serialized = JsonSerializer.Serialize(result);
                        summary["resultSummary"] = serialized.Length <= 2048 ? result : Short(serialized, 2048);
                        items.Add(summary);
                    }
                }
            }
        return new { items, total, truncated = total > items.Count };
    }

    private static object RecordSummary(JsonElement value)
    {
        var summary = Select(value, "runId", "status", "requestedCase", "createdAtUtc", "gameVersion", "gameFingerprint", "dependencies", "evidence", "summary", "overallStatus", "exitCode", "cause", "reason",
            "savePerformanceStatus", "savePerformanceCause", "savePerformanceEvidence");
        if (value.TryGetProperty("cases", out JsonElement cases)) summary["cases"] = CaseSummaries(cases);
        return summary;
    }

    private static object? CaseSummaries(JsonElement cases) => cases.ValueKind == JsonValueKind.Array
        ? new { items = cases.EnumerateArray().Take(20).Select(item => Select(item, "id", "caseId", "status", "message", "error", "cause", "blockedAt", "lastProven", "abortReason")).ToArray(), total = cases.GetArrayLength(), truncated = cases.GetArrayLength() > 20 }
        : Bounded(cases);

    private static Dictionary<string, object?> Select(JsonElement value, params string[] names)
    {
        var result = new Dictionary<string, object?>();
        foreach (string name in names)
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement item)) result[name] = Bounded(item);
        return result;
    }

    private static string Short(string value, int length = 512) => value.Length <= length ? value : value[..length] + "（已截断）";

    private static object? Bounded(JsonElement value, int depth = 0)
    {
        if (depth >= 5 && value.ValueKind is JsonValueKind.Array or JsonValueKind.Object) return "（嵌套摘要已截断）";
        if (value.ValueKind == JsonValueKind.String) return Short(value.GetString()!);
        if (value.ValueKind == JsonValueKind.Array)
        {
            object?[] items = value.EnumerateArray().Take(20).Select(x => Bounded(x, depth + 1)).ToArray();
            return value.GetArrayLength() <= 20 ? items : new { items, total = value.GetArrayLength(), truncated = true };
        }
        if (value.ValueKind == JsonValueKind.Object)
        {
            var result = value.EnumerateObject().Take(32).ToDictionary(x => x.Name, x => Bounded(x.Value, depth + 1));
            if (value.EnumerateObject().Count() > 32) result["_truncated"] = true;
            return result;
        }
        return value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? null : value.Clone();
    }
}
