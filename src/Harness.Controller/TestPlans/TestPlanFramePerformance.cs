using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using RimWorldAutoTestHarness.Controller.TestPlans.Steps;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal sealed class TestPlanFramePerformance
    {
        private const string ToolName = "rimworld/frame_profiler";
        private static readonly TimeSpan ControlTimeout = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan FinishTimeout = TimeSpan.FromSeconds(4);

        private readonly AgentClient client;
        private readonly TestPlanFramePerformanceComparison comparison;
        private readonly string captureId = Guid.NewGuid().ToString("N");
        private readonly JsonArray errors = new JsonArray();
        private readonly JsonArray unmeasuredSteps = new JsonArray();
        private readonly List<JsonObject> requestSteps = new List<JsonObject>();
        private bool beginAttempted;
        private bool marking;
        private bool requestStepWindows;

        public TestPlanFramePerformance(IGameRuntime runtime, TestPlanFramePerformanceComparison comparison)
        {
            client = runtime as AgentClient;
            this.comparison = comparison;
        }

        public async Task BeginAsync(bool? headless, CancellationToken cancellationToken)
        {
            JsonObject arguments = CreateArguments("begin");
            if (headless == true)
            {
                RecordError(arguments, "Frame performance observation is unavailable in Headless mode.");
                return;
            }
            if (client == null || !client.TryGetToolDescriptor(ToolName, out JsonValue descriptor))
            {
                RecordError(arguments, "Runtime Agent does not implement '" + ToolName + "'.");
                return;
            }

            using (Process controller = Process.GetCurrentProcess())
            {
                arguments.Add("controllerPid", controller.Id);
            }

            beginAttempted = true;
            marking = await TryCallAsync(arguments, ControlTimeout, cancellationToken) != null;
            requestStepWindows = SemanticJson.GetBool(descriptor as JsonObject, "requestStepWindows") == true;
        }

        public async Task<object> ExecuteStepAsync(IGameRuntime runtime, TestPlanContext context, TestStepModel step,
            TestPlanStepRegistration registration, string phase, int stepIndex, CancellationToken cancellationToken)
        {
            string stepType = step.ElementName;
            string caseId = context.CaseId;
            if (stepType == "AssertTrue" || stepType == "AssertFalse" || stepType == "AssertEquals" ||
                stepType == "AssertNumberInRange" || stepType == "AssertCorpseDelta" ||
                stepType == "AssertReservation" || stepType == "AssertPowerNetworkRelation" ||
                stepType == "AssertQueuedIncidents" || stepType == "AssertQueuedIncidentsEqual" ||
                stepType == "AssertQueuedIncidentOutcome" || stepType == "SelectQuestSignal" || stepType == "SelectQuestSignalPart")
            {
                RecordUnmeasuredStep(caseId, phase, stepIndex, stepType, "controller_local_assertion");
                return await StepExecutors.ExecuteAsync(runtime, context, step, cancellationToken);
            }

            if (marking && requestStepWindows && registration.Spec is PlanStepSpec spec && spec.SingleGameRequest &&
                comparison.UseRequestWindow(caseId, phase, stepIndex, stepType))
            {
                JsonObject arguments = CreateStepArguments("request", caseId, phase, stepIndex, stepType);
                using (AgentClient.FrameStepScope scope = client.TrackFrameStep(arguments))
                {
                    try
                    {
                        return await StepExecutors.ExecuteAsync(runtime, context, step, cancellationToken);
                    }
                    finally
                    {
                        if (scope.RequestCount == 0)
                            RecordUnmeasuredStep(caseId, phase, stepIndex, stepType, "no_game_request");
                        else
                            requestSteps.Add(arguments);
                        if (scope.RequestCount > 1)
                            RecordError(arguments, "The step issued more than one game request.");
                    }
                }
            }

            await MarkAsync(caseId, phase, stepIndex, stepType, true, cancellationToken);
            try
            {
                return await StepExecutors.ExecuteAsync(runtime, context, step, cancellationToken);
            }
            finally
            {
                await MarkAsync(caseId, phase, stepIndex, stepType, false, CancellationToken.None);
            }
        }

        private async Task MarkAsync(string caseId, string phase, int stepIndex, string stepType, bool entering,
            CancellationToken cancellationToken)
        {
            if (!marking) return;

            JsonObject arguments = CreateStepArguments("mark", caseId, phase, stepIndex, stepType);
            arguments.Add("edge", entering ? "start" : "stop");
            marking = await TryCallAsync(arguments, ControlTimeout, cancellationToken) != null;
        }

        private JsonObject CreateStepArguments(string action, string caseId, string phase, int stepIndex, string stepType)
        {
            JsonObject arguments = CreateArguments(action);
            arguments.Add("caseId", caseId);
            arguments.Add("phase", phase);
            arguments.Add("stepIndex", stepIndex);
            arguments.Add("stepType", stepType);
            return arguments;
        }

        private void RecordUnmeasuredStep(string caseId, string phase, int stepIndex, string stepType, string reason)
        {
            JsonObject step = new JsonObject();
            step.Add("caseId", caseId);
            step.Add("phase", phase);
            step.Add("stepIndex", stepIndex);
            step.Add("stepType", stepType);
            step.Add("reason", reason);
            unmeasuredSteps.Add(step);
        }

        public async Task<JsonObject> FinishAsync()
        {
            // 开始请求可能已经生效但未收到响应，使用同一采集 ID 尝试关闭。
            JsonObject capture = beginAttempted
                ? await TryCallAsync(CreateArguments("end"), FinishTimeout, CancellationToken.None)
                : null;

            JsonObject output = new JsonObject();
            output.Add("captureId", captureId);
            string status = SemanticJson.GetString(capture, "status");
            if (capture == null)
            {
                status = "unavailable";
                output.Add("steps", new JsonArray());
                output.Add("summary", JsonValue.Null);
            }
            else
            {
                if (capture.TryGet("steps", out JsonValue steps)) VerifyRequestWindows(steps.AsArray());
                foreach (KeyValuePair<string, JsonValue> member in capture.Members)
                {
                    if (member.Key != "success" && member.Key != "status" && member.Key != "captureId")
                    {
                        output.Add(member.Key, member.Value);
                    }
                }

                // 标记失败会遗漏后续步骤，保留采集端返回的有效窗口。
                if (errors.Count > 0 && (status == "complete" || status == "no_samples"))
                    status = "partial";
            }

            output.Add("status", status);
            output.Add("unmeasuredSteps", unmeasuredSteps);
            if (errors.Count > 0) output.Add("observationErrors", errors);
            return output;
        }

        private void VerifyRequestWindows(JsonArray steps)
        {
            if (requestSteps.Count == 0) return;
            var observed = new HashSet<(string CaseId, string Phase, int? Index, string Type)>();
            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i] as JsonObject;
                if (SemanticJson.GetString(step, "boundaryMode") == TestPlanFramePerformanceComparison.RequestWindow)
                    observed.Add(TestPlanFramePerformanceComparison.StepIdentity(step));
            }
            foreach (JsonObject arguments in requestSteps)
            {
                if (!observed.Contains(TestPlanFramePerformanceComparison.StepIdentity(arguments)))
                    RecordError(arguments, "Runtime Agent did not report the requested frame window.");
            }
        }

        private JsonObject CreateArguments(string action)
        {
            JsonObject arguments = new JsonObject();
            arguments.Add("action", action);
            arguments.Add("captureId", captureId);
            return arguments;
        }

        private async Task<JsonObject> TryCallAsync(
            JsonObject arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                // 同一时限覆盖等待共享客户端、连接管道和读取响应。
                deadline.CancelAfter(timeout);
                try
                {
                    JsonValue reply = await client.CallToolAsync(ToolName, arguments, deadline.Token, timeout);
                    JsonObject result = SemanticJson.ResultObject(reply, ToolName + " returned a non-object result.");
                    if (SemanticJson.GetBool(result, "success") != true)
                    {
                        throw new InvalidOperationException(SemanticJson.GetString(result, "reason") ??
                            SemanticJson.GetString(result, "error") ?? ToolName + " did not succeed.");
                    }
                    if (SemanticJson.GetString(result, "captureId") != captureId)
                    {
                        throw new BridgeProtocolErrorException(ToolName + " returned the wrong capture ID.");
                    }
                    if (SemanticJson.GetString(arguments, "action") == "end" &&
                        (string.IsNullOrEmpty(SemanticJson.GetString(result, "status")) ||
                         !result.TryGet("steps", out JsonValue steps) || !steps.IsArray))
                    {
                        throw new BridgeProtocolErrorException(ToolName + " returned an incomplete capture report.");
                    }
                    return result;
                }
                catch (OperationCanceledException)
                {
                    RecordError(arguments, cancellationToken.IsCancellationRequested
                        ? "Frame profiler command was canceled."
                        : "Frame profiler command timed out.");
                }
                catch (Exception ex)
                {
                    RecordError(arguments, ex.Message);
                }
            }
            return null;
        }

        private void RecordError(JsonObject arguments, string message)
        {
            JsonObject error = new JsonObject();
            foreach (KeyValuePair<string, JsonValue> member in arguments.Members)
            {
                if (member.Key != "captureId") error.Add(member.Key, member.Value);
            }
            error.Add("message", message);
            errors.Add(error);
        }
    }
}
