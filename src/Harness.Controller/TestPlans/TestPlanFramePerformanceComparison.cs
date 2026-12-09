using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Monitoring;
using RimWorldAutoTestHarness.Controller.RuntimeAgent;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal sealed class TestPlanFramePerformanceComparison
    {
        private const int MinSamples = 120;
        private const double MinP95IncreaseMs = 2.0;
        private const double MinP95IncreaseFraction = 0.10;
        private const double MinSpikeIncreasePer1000Frames = 10.0;
        private const int MinCurrentSpikeCount = 3;
        private const int MaxResultBytes = 16 * 1024 * 1024;
        private const string InsufficientEvidence = "insufficient_evidence";
        internal const string RequestWindow = "tool_request";
        private const string MarkWindow = "separate_marks";

        private readonly Dictionary<(string CaseId, string Phase, int? Index, string Type), string> baselineModes =
            new Dictionary<(string CaseId, string Phase, int? Index, string Type), string>();
        private readonly JsonObject baselineResult;
        private readonly string baselinePath;
        private readonly string baselineIssue;
        private readonly string baselineReadDetail;
        private JsonObject context;
        private string contextIssueDetail;

        public TestPlanFramePerformanceComparison(TestPlan plan, string resultPath)
        {
            if (string.IsNullOrWhiteSpace(plan.FramePerformanceBaseline))
            {
                baselineIssue = "baseline_not_configured";
                return;
            }

            try
            {
                baselinePath = ResolveBaselinePath(plan);
                if (string.Equals(baselinePath, Path.GetFullPath(resultPath), StringComparison.OrdinalIgnoreCase))
                {
                    baselineIssue = "baseline_is_current_result";
                    return;
                }
                RequireLocalFile(baselinePath);
                baselineResult = ReadResult(baselinePath);
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                baselineIssue = "baseline_missing";
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                baselineIssue = "baseline_read_failed";
                baselineReadDetail = ex.Message;
            }
        }

        public void Prepare(TestPlan plan, AgentEndpoint endpoint, JsonObject initialGameInfo)
        {
            try
            {
                context = CreateContext(plan, endpoint, initialGameInfo);
                if (!IsPassingBaseline(baselineResult, plan.Cases.Count)) return;
                JsonObject capture = SemanticJson.GetObject(baselineResult, "framePerformance");
                JsonObject priorContext = SemanticJson.GetObject(capture, "context");
                if (!IsComplete(capture) || priorContext == null ||
                    !SameMember(context, priorContext, "planSha256") || !SameMember(context, priorContext, "machineName") ||
                    !SameMember(context, priorContext, "launch") || !SameMember(context, priorContext, "initialGame") ||
                    !capture.TryGet("steps", out JsonValue value) || !(value is JsonArray steps)) return;

                // 开始采集前沿用可匹配基线的逐步口径。旧报告未注明时使用独立标记。
                for (int index = 0; index < steps.Count; index++)
                {
                    if (!(steps[index] is JsonObject step)) continue;
                    string mode = GetBoundaryMode(step);
                    if (mode != null) baselineModes[StepIdentity(step)] = mode;
                }
            }
            catch (Exception ex) when (IsReadFailure(ex) || ex is CryptographicException)
            {
                contextIssueDetail = ex.Message;
            }
        }

        public bool UseRequestWindow(string caseId, string phase, int index, string stepType) =>
            !baselineModes.TryGetValue((caseId, phase, index, stepType), out string mode) || mode == RequestWindow;

        public void Attach(TestPlanRunResult result)
        {
            JsonObject comparison = new JsonObject();
            result.FramePerformance.Add("comparison", comparison);
            comparison.Add("thresholds", Thresholds());
            string reason;
            if (contextIssueDetail != null)
            {
                comparison.Add("detail", contextIssueDetail);
                reason = "comparison_context_unavailable";
            }
            else
            {
                if (context != null) result.FramePerformance.Add("context", context);
                reason = Compare(result, comparison);
            }
            if (reason != null)
            {
                comparison.Add("verdict", InsufficientEvidence);
                comparison.Add("reason", reason);
            }
        }

        private string Compare(TestPlanRunResult result, JsonObject comparison)
        {
            if (baselineIssue == "baseline_not_configured")
                return "baseline_not_configured";

            if (result.OverallStatus != "PASS" || result.Total != result.PlannedTotal)
                return "current_run_not_complete_or_passing";

            JsonObject current = result.FramePerformance;
            if (!IsComplete(current))
                return "current_capture_not_complete";

            if (baselinePath != null) comparison.Add("baselinePath", baselinePath);
            if (baselineIssue != null)
            {
                if (baselineReadDetail != null) comparison.Add("detail", baselineReadDetail);
                return baselineIssue;
            }

            if (!IsPassingBaseline(baselineResult, result.PlannedTotal))
                return "baseline_run_not_complete_or_passing";

            JsonObject baseline = SemanticJson.GetObject(baselineResult, "framePerformance");
            if (!IsComplete(baseline))
                return "baseline_capture_not_complete";
            if (SemanticJson.GetString(baseline, "captureId") == SemanticJson.GetString(current, "captureId"))
                return "baseline_is_current_capture";

            comparison.Add("baselineCaptureId", SemanticJson.GetString(baseline, "captureId"));
            comparison.Add("baselineEndedAtUtc", SemanticJson.GetString(baselineResult, "endedAtUtc"));
            JsonObject baselineContext = SemanticJson.GetObject(baseline, "context");
            string contextIssue = ContextIssue(current, baseline, context, baselineContext);
            if (contextIssue != null)
                return contextIssue;

            return CompareWindows(current, baseline, comparison);
        }

        private static bool IsPassingBaseline(JsonObject baseline, int expectedCases)
        {
            JsonObject summary = SemanticJson.GetObject(baseline, "summary");
            return SemanticJson.GetString(baseline, "overallStatus") == "PASS" &&
                SemanticJson.GetBool(baseline, "aborted") == false &&
                SemanticJson.GetBool(baseline, "isolationStopped") == false &&
                SemanticJson.GetInt(summary, "plannedTotal") == expectedCases &&
                SemanticJson.GetInt(summary, "pass") == expectedCases &&
                SemanticJson.GetInt(summary, "total") == expectedCases;
        }

        private static bool IsComplete(JsonObject capture) =>
            SemanticJson.GetString(capture, "status") == "complete" &&
            !string.IsNullOrWhiteSpace(SemanticJson.GetString(capture, "captureId")) &&
            SemanticJson.GetInt(capture, "skippedFrames") == 0 &&
            SemanticJson.GetInt(capture, "invalidFrames") == 0 &&
            !capture.TryGet("observationErrors", out _);

        private static string ContextIssue(JsonObject current, JsonObject baseline, JsonObject context,
            JsonObject baselineContext)
        {
            if (baselineContext == null)
                return "baseline_context_missing";
            if (!SameMember(context, baselineContext, "planSha256"))
                return "different_plan";
            if (!SameMember(context, baselineContext, "machineName"))
                return "different_machine";
            if (!SameMember(context, baselineContext, "launch"))
                return "missing_or_different_launch";
            if (!SameMember(context, baselineContext, "initialGame"))
                return "missing_or_different_initial_game";
            if (string.IsNullOrWhiteSpace(SemanticJson.GetString(current, "waylithVersion")) ||
                !SameMember(current, baseline, "waylithVersion") ||
                !SameMember(current, baseline, "activeModPackageIds"))
                return "missing_or_different_runtime_configuration";
            if (SemanticJson.GetBool(current, "mainThreadOnly") == null ||
                SemanticJson.GetBool(current, "ignoreThrottle") == null ||
                SemanticJson.GetBool(current, "allocationTracking") == null ||
                !SameMember(current, baseline, "mainThreadOnly") ||
                !SameMember(current, baseline, "ignoreThrottle") ||
                !SameMember(current, baseline, "allocationTracking") ||
                !SameMember(current, baseline, "windowFrameSource") ||
                !SameMember(current, baseline, "spikeCriterion"))
                return "missing_or_different_sampling_configuration";
            return null;
        }

        private static bool SameMember(JsonObject current, JsonObject baseline, string name) =>
            current.TryGet(name, out JsonValue value) && value != null && !value.IsNull &&
            baseline.TryGet(name, out JsonValue other) && SemanticJson.SameJsonValue(value, other);

        private static string CompareWindows(JsonObject current, JsonObject baseline, JsonObject comparison)
        {
            if (!current.TryGet("steps", out JsonValue currentSteps) || !currentSteps.IsArray ||
                !baseline.TryGet("steps", out JsonValue baselineSteps) || !baselineSteps.IsArray ||
                currentSteps.AsArray().Count != baselineSteps.AsArray().Count)
                return "different_step_windows";

            JsonArray rows = new JsonArray();
            int compared = 0;
            int flagged = 0;
            int shortBoth = 0;
            int shortOne = 0;
            int incompatibleBoundary = 0;
            for (int i = 0; i < currentSteps.AsArray().Count; i++)
            {
                JsonValue currentValue = currentSteps.AsArray()[i];
                JsonValue baselineValue = baselineSteps.AsArray()[i];
                if (!currentValue.IsObject || !baselineValue.IsObject)
                    return "invalid_step_window";
                JsonObject currentStep = currentValue.AsObject();
                JsonObject baselineStep = baselineValue.AsObject();
                if (!SameMember(currentStep, baselineStep, "caseId") ||
                    !SameMember(currentStep, baselineStep, "phase") ||
                    !SameMember(currentStep, baselineStep, "stepIndex") ||
                    !SameMember(currentStep, baselineStep, "stepType"))
                    return "different_step_windows";
                if (!TryReadMetrics(currentStep, out Metrics now) || !TryReadMetrics(baselineStep, out Metrics good))
                    return "invalid_step_metrics";

                JsonObject row = new JsonObject();
                row.Add("caseId", SemanticJson.GetString(currentStep, "caseId"));
                row.Add("phase", SemanticJson.GetString(currentStep, "phase"));
                row.Add("stepIndex", SemanticJson.GetInt(currentStep, "stepIndex").GetValueOrDefault());
                row.Add("stepType", SemanticJson.GetString(currentStep, "stepType"));
                row.Add("baseline", good.ToJson());
                row.Add("current", now.ToJson());
                rows.Add(row);

                string currentMode = GetBoundaryMode(currentStep);
                string baselineMode = GetBoundaryMode(baselineStep);
                row.Add("currentBoundaryMode", currentMode);
                row.Add("baselineBoundaryMode", baselineMode);
                if (currentMode == null || currentMode != baselineMode)
                {
                    incompatibleBoundary++;
                    row.Add("verdict", InsufficientEvidence);
                    row.Add("reason", "step_boundary_mode_differs");
                    continue;
                }

                if (now.SampleCount < MinSamples || good.SampleCount < MinSamples)
                {
                    row.Add("verdict", InsufficientEvidence);
                    row.Add("reason", "too_few_step_samples");
                    if (now.SampleCount < MinSamples && good.SampleCount < MinSamples) shortBoth++;
                    else shortOne++;
                    continue;
                }

                compared++;
                double p95Delta = now.P95Ms - good.P95Ms;
                double p95Threshold = Math.Max(MinP95IncreaseMs, good.P95Ms * MinP95IncreaseFraction);
                double spikeDelta = now.SpikeRate - good.SpikeRate;
                bool p95Regressed = p95Delta >= p95Threshold;
                bool spikesRegressed = now.SpikeCount >= MinCurrentSpikeCount &&
                    spikeDelta >= MinSpikeIncreasePer1000Frames;
                bool regression = p95Regressed || spikesRegressed;
                if (regression) flagged++;
                row.Add("verdict", regression ? "regression_detected" : "no_regression_detected");
                row.Add("p95DeltaMs", RuntimeMonitorResult.Number(p95Delta));
                row.Add("p95IncreaseThresholdMs", RuntimeMonitorResult.Number(p95Threshold));
                row.Add("spikeDeltaPer1000Frames", RuntimeMonitorResult.Number(spikeDelta));
                row.Add("p95ThresholdExceeded", p95Regressed);
                row.Add("spikeThresholdExceeded", spikesRegressed);
            }

            comparison.Add("comparedStepCount", compared);
            comparison.Add("regressedStepCount", flagged);
            comparison.Add("shortInBothStepCount", shortBoth);
            comparison.Add("shortInOneStepCount", shortOne);
            comparison.Add("incompatibleBoundaryStepCount", incompatibleBoundary);
            comparison.Add("steps", rows);
            if (flagged > 0)
                comparison.Add("verdict", "regression_detected");
            else if (shortOne > 0)
                return "sample_coverage_differs";
            else if (compared == 0)
                return incompatibleBoundary > 0 ? "step_boundary_mode_differs" : "no_step_with_enough_samples";
            else
                comparison.Add("verdict", shortBoth == 0 && incompatibleBoundary == 0
                    ? "no_regression_detected" : "no_regression_in_compared_steps");
            return null;
        }

        private static string GetBoundaryMode(JsonObject step)
        {
            if (!step.TryGet("boundaryMode", out _)) return MarkWindow;
            string mode = SemanticJson.GetString(step, "boundaryMode");
            return mode == RequestWindow || mode == MarkWindow ? mode : null;
        }

        internal static (string CaseId, string Phase, int? Index, string Type) StepIdentity(JsonObject step) =>
            (SemanticJson.GetString(step, "caseId"), SemanticJson.GetString(step, "phase"),
                SemanticJson.GetInt(step, "stepIndex"), SemanticJson.GetString(step, "stepType"));

        private static bool TryReadMetrics(JsonObject step, out Metrics metrics)
        {
            metrics = default;
            JsonObject summary = SemanticJson.GetObject(step, "summary");
            int? count = SemanticJson.GetInt(summary, "sampleCount");
            int? spikes = SemanticJson.GetInt(summary, "spikeCount");
            if (!count.HasValue || count.Value < 0 || !spikes.HasValue || spikes.Value < 0 || spikes.Value > count.Value ||
                SemanticJson.GetString(step, "status") != (count.Value == 0 ? "no_samples" : "complete"))
                return false;

            double p95 = 0;
            if (count.Value > 0 && (!summary.TryGet("p95Ms", out JsonValue raw) || !(raw is JsonNumber number) ||
                !double.TryParse(number.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out p95) ||
                p95 <= 0 || p95 > float.MaxValue || double.IsNaN(p95)))
                return false;

            metrics = new Metrics(count.Value, spikes.Value, p95);
            return true;
        }

        private readonly struct Metrics
        {
            internal readonly int SampleCount;
            internal readonly int SpikeCount;
            internal readonly double P95Ms;

            internal Metrics(int sampleCount, int spikeCount, double p95Ms)
            {
                SampleCount = sampleCount;
                SpikeCount = spikeCount;
                P95Ms = p95Ms;
            }

            internal double SpikeRate => SpikeCount * 1000.0 / SampleCount;

            internal JsonObject ToJson()
            {
                JsonObject output = new JsonObject();
                output.Add("sampleCount", SampleCount);
                output.Add("spikeCount", SpikeCount);
                output.Add("p95Ms", SampleCount > 0 ? RuntimeMonitorResult.Number(P95Ms) : JsonValue.Null);
                output.Add("spikesPer1000Frames", SampleCount > 0 ? RuntimeMonitorResult.Number(SpikeRate) : JsonValue.Null);
                return output;
            }
        }

        private static JsonObject Thresholds()
        {
            JsonObject thresholds = new JsonObject();
            thresholds.Add("minSamplesPerStepPerRun", MinSamples);
            thresholds.Add("minP95IncreaseMs", RuntimeMonitorResult.Number(MinP95IncreaseMs));
            thresholds.Add("minP95IncreasePercent", RuntimeMonitorResult.Number(MinP95IncreaseFraction * 100));
            thresholds.Add("minSpikeIncreasePer1000Frames", RuntimeMonitorResult.Number(MinSpikeIncreasePer1000Frames));
            thresholds.Add("minCurrentSpikeCount", MinCurrentSpikeCount);
            return thresholds;
        }

        private static JsonObject CreateContext(TestPlan plan, AgentEndpoint endpoint, JsonObject initialGameInfo)
        {
            JsonObject context = new JsonObject();
            context.Add("machineName", Environment.MachineName);
            context.Add("planSha256", PlanSha256(plan));
            context.Add("launch", DescribeLaunch(endpoint) ?? JsonValue.Null);
            context.Add("initialGame", DescribeInitialGame(initialGameInfo) ?? JsonValue.Null);
            return context;
        }

        private static JsonObject DescribeLaunch(AgentEndpoint endpoint)
        {
            JsonObject ownership = endpoint?.OwnershipRecord;
            string mode = SemanticJson.GetString(ownership, "launchMode");
            string profile = SemanticJson.GetString(ownership, "profile");
            string environment = SemanticJson.GetString(ownership, "environmentProfile");
            bool? offline = SemanticJson.GetBool(ownership, "offline");
            if (string.IsNullOrWhiteSpace(mode) || string.IsNullOrWhiteSpace(profile) ||
                string.IsNullOrWhiteSpace(environment) || !offline.HasValue)
                return null;

            JsonObject launch = new JsonObject();
            launch.Add("launchMode", mode);
            launch.Add("profile", profile);
            launch.Add("environmentProfile", environment);
            launch.Add("offline", offline.Value);
            if (environment == "Preset")
            {
                // 使用该启动目录已经发布的预设证明，排除偶然不同的预设输入。
                try
                {
                    JsonObject preset = ReadResult(Path.Combine(Path.GetDirectoryName(endpoint.OwnershipPath),
                        "StartPresetResult.json"));
                    string presetHash = SemanticJson.GetString(preset, "presetSha256");
                    if (SemanticJson.GetBool(preset, "completed") != true ||
                        SemanticJson.GetBool(preset, "succeeded") != true ||
                        SemanticJson.GetString(preset, "runId") != SemanticJson.GetString(ownership, "runId") ||
                        string.IsNullOrWhiteSpace(presetHash))
                        return null;
                    launch.Add("presetSha256", presetHash);
                }
                catch (Exception ex) when (IsReadFailure(ex))
                {
                    return null;
                }
            }
            return launch;
        }

        private static JsonObject DescribeInitialGame(JsonObject info)
        {
            JsonObject state = SemanticJson.GetObject(info, "state");
            string version = SemanticJson.GetString(info, "version");
            string mapId = SemanticJson.GetString(state, "currentMapId");
            string timeSpeed = SemanticJson.GetString(state, "timeSpeed");
            int? mapCount = SemanticJson.GetInt(state, "mapCount");
            bool? paused = SemanticJson.GetBool(state, "paused");
            bool? headless = SemanticJson.GetBool(state, "headless");
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(mapId) || string.IsNullOrWhiteSpace(timeSpeed) ||
                !mapCount.HasValue || mapCount.Value < 1 || !paused.HasValue || !headless.HasValue ||
                SemanticJson.GetBool(state, "playable") != true ||
                !state.TryGet("loadedMaps", out JsonValue maps) || !maps.IsArray || maps.AsArray().Count != mapCount.Value)
                return null;

            JsonObject game = new JsonObject();
            game.Add("rimWorldVersion", version);
            game.Add("currentMapId", mapId);
            game.Add("loadedMaps", maps);
            game.Add("paused", paused.Value);
            game.Add("timeSpeed", timeSpeed);
            game.Add("headless", headless.Value);
            return game;
        }

        private static string PlanSha256(TestPlan plan)
        {
            // 摘要绑定执行顺序、完整步骤参数和子谓词。计划路径及基线文件配置不参与计算。
            JsonArray cases = new JsonArray();
            foreach (TestCaseModel testCase in plan.Cases)
            {
                JsonObject item = new JsonObject();
                item.Add("id", testCase.Id);
                foreach (TestPlanPhase phase in Enum.GetValues(typeof(TestPlanPhase)))
                    item.Add(phase.ToString(), DescribeSteps(testCase.GetPhase(phase)));
                cases.Add(item);
            }
            JsonObject definition = new JsonObject();
            definition.Add("version", plan.Version);
            definition.Add("cases", cases);
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(definition.ToJsonString())))
                    .Replace("-", string.Empty);
            }
        }

        private static JsonArray DescribeSteps(IEnumerable<TestStepModel> steps)
        {
            JsonArray rows = new JsonArray();
            foreach (TestStepModel step in steps)
            {
                JsonObject row = new JsonObject();
                row.Add("element", step.ElementName);
                JsonObject attributes = new JsonObject();
                foreach (var attribute in step.Attributes.OrderBy(entry => entry.Key, StringComparer.Ordinal))
                    attributes.Add(attribute.Key, attribute.Value);
                row.Add("attributes", attributes);
                row.Add("children", DescribeSteps(step.Children));
                rows.Add(row);
            }
            return rows;
        }

        private static JsonObject ReadResult(string path)
        {
            using (FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (StreamReader reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
            {
                if (stream.Length > MaxResultBytes)
                    throw new FormatException("The comparison input exceeds 16 MiB.");
                JsonValue value = JsonValue.Parse(reader.ReadToEnd(), 64);
                if (!value.IsObject)
                    throw new FormatException("The comparison input must be a JSON object.");
                return value.AsObject();
            }
        }

        private static string ResolveBaselinePath(TestPlan plan)
        {
            string path = plan.FramePerformanceBaseline.Trim();
            if (Path.IsPathRooted(path) && !IsDriveAbsolutePath(path))
                throw new FormatException("The baseline path must be relative to the plan or an absolute local drive path.");

            string fullPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(plan.SourcePath), path));
            if (!IsDriveAbsolutePath(fullPath) || fullPath.IndexOf(':', 2) >= 0 ||
                !string.Equals(Path.GetExtension(fullPath), ".json", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("The baseline must be a local .json file.");
            return fullPath;
        }

        private static bool IsDriveAbsolutePath(string path) =>
            path.Length >= 3 && ((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) &&
            path[1] == ':' && (path[2] == Path.DirectorySeparatorChar || path[2] == Path.AltDirectorySeparatorChar);

        private static void RequireLocalFile(string fullPath)
        {
            string root = Path.GetPathRoot(fullPath);
            DriveType driveType = new DriveInfo(root).DriveType;
            if (driveType != DriveType.Fixed && driveType != DriveType.Removable &&
                driveType != DriveType.Ram && driveType != DriveType.CDRom)
                throw new FormatException("The baseline must be on a local drive.");

            // 逐级检查，避免在访问文件时跟随目录链接或设备路径。
            string[] parts = fullPath.Substring(root.Length).Split(Path.DirectorySeparatorChar);
            string path = root;
            FileAttributes attributes = 0;
            foreach (string part in parts)
            {
                path = Path.Combine(path, part);
                attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                    throw new FormatException("The baseline path must refer to an ordinary local file.");
            }
            if ((attributes & FileAttributes.Directory) != 0)
                throw new FormatException("The baseline path must refer to a JSON file.");
        }

        private static bool IsReadFailure(Exception ex) =>
            ex is IOException || ex is UnauthorizedAccessException ||
            ex is ArgumentException || ex is NotSupportedException ||
            ex is SecurityException || ex is FormatException;
    }
}
