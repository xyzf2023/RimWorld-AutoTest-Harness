using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Monitoring;
using RimWorldAutoTestHarness.Controller.Semantics;
using RimWorldAutoTestHarness.Controller.TestPlans.Steps;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal static class TestPlanRunner
    {
        public static async Task<TestPlanRunResult> RunAsync(
            IGameRuntime runtime,
            TestPlan plan,
            string runDirectory,
            CancellationToken cancellationToken)
        {
            TestPlanRunResult result = new TestPlanRunResult();
            result.RunId = new DirectoryInfo(runDirectory).Name;
            result.SourcePath = plan.SourcePath;
            result.StartedAtUtc = DateTime.UtcNow.ToString("o");
            result.PlannedTotal = plan.Cases.Count;

            TestPlanIsolationAnalysis isolationAnalysis = TestPlanIsolationAnalyzer.Analyze(plan);
            RuntimeSessionMonitor monitor = new RuntimeSessionMonitor(runtime, runDirectory);
            string resultPath = Path.Combine(runDirectory, "TestPlanResult.json");
            TestPlanFramePerformanceComparison frameComparison = plan.ObserveFramePerformance
                ? new TestPlanFramePerformanceComparison(plan, resultPath)
                : null;
            TestPlanFramePerformance framePerformance = frameComparison == null
                ? null : new TestPlanFramePerformance(runtime, frameComparison);
            ProgressTracker progress = new ProgressTracker(runDirectory, plan.Cases.Count);
            CancellationTokenSource executionCts = null;

            try
            {
                progress.WriteStarted();
                if (runtime is AgentClient agent) agent.PlanTimings = new AgentRequestTimings();
                await monitor.StartAsync(cancellationToken);
                executionCts = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken,
                    monitor.FatalCancellationToken);
                CancellationToken executionToken = executionCts.Token;

                if (framePerformance != null)
                {
                    frameComparison.Prepare(plan, (runtime as AgentClient)?.Endpoint, monitor.InitialGameInfo);
                    await framePerformance.BeginAsync(monitor.Headless, executionToken);
                }

                for (int caseIndex = 0; caseIndex < plan.Cases.Count; caseIndex++)
                {
                    if (monitor.HasFatal)
                    {
                        result.Aborted = true;
                        result.AbortReason = monitor.FatalSummary;
                        break;
                    }

                    TestCaseModel testCase = plan.Cases[caseIndex];
                    TestPlanCaseResult caseResult;
                    try
                    {
                        caseResult = await RunCaseAsync(
                            runtime,
                            testCase,
                            isolationAnalysis.Cases[caseIndex],
                            runDirectory,
                            monitor,
                            framePerformance,
                            progress,
                            executionToken);
                    }
                    catch (OperationCanceledException) when (monitor.HasFatal)
                    {
                        result.Aborted = true;
                        result.AbortReason = monitor.FatalSummary;
                        break;
                    }

                    result.Cases.Add(caseResult);
                    result.Total++;
                    if (caseResult.Status == "PASS") result.Pass++;
                    else if (caseResult.Status == "FAIL") result.Fail++;
                    else result.Error++;
                    progress.CompleteCase(testCase.Id, caseResult.Status, result.Total);

                    if (monitor.HasFatal)
                    {
                        result.Aborted = true;
                        result.AbortReason = monitor.FatalSummary;
                        break;
                    }

                    IsolationDecision decision = caseResult.IsolationDecision;
                    if (decision == null)
                    {
                        result.Aborted = true;
                        result.AbortReason =
                            "TestCase '" + testCase.Id +
                            "' produced no isolation scheduling decision; remaining TestCases were not executed.";
                        break;
                    }

                    if (decision.Kind == IsolationDecisionKind.AbortUntrusted)
                    {
                        result.Aborted = true;
                        if (decision.Reason == IsolationDecisionReason.CleanupFailed)
                        {
                            result.AbortReason =
                                "TestCase '" + testCase.Id +
                                "' cleanup failed; remaining TestCases were not executed because test-environment isolation is no longer trusted.";
                        }
                        else
                        {
                            result.AbortReason =
                                "TestCase '" + testCase.Id +
                                "' ended with an untrusted isolation state (" + decision.Reason +
                                "); remaining TestCases were not executed.";
                        }
                        break;
                    }

                    bool hasRemainingCases = caseIndex + 1 < plan.Cases.Count;
                    if (hasRemainingCases &&
                        decision.Kind == IsolationDecisionKind.RequireStrongIsolation)
                    {
                        result.IsolationStopped = true;
                        result.IsolationStopCaseId = testCase.Id;
                        result.IsolationStopDecision = decision;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                result.Aborted = true;
                if (string.IsNullOrEmpty(result.AbortReason)) result.AbortReason = ex.Message;
                throw;
            }
            finally
            {
                try
                {
                    monitor.SetExecutionContext(null, "Monitor", "Finalizing");
                    try
                    {
                        result.RuntimeHealth = await monitor.StopAsync();
                    }
                    catch (Exception ex)
                    {
                        result.RuntimeHealth = monitor.Result;
                        result.Aborted = true;
                        if (string.IsNullOrEmpty(result.AbortReason))
                            result.AbortReason = "Monitor stop failed: " + ex.Message;
                    }

                    if (framePerformance != null)
                    {
                        try
                        {
                            result.FramePerformance = await framePerformance.FinishAsync();
                        }
                        catch (Exception ex)
                        {
                            result.Aborted = true;
                            if (string.IsNullOrEmpty(result.AbortReason))
                                result.AbortReason = "Frame performance finish failed: " + ex.Message;
                        }
                    }

                    result.EndedAtUtc = DateTime.UtcNow.ToString("o");
                    if (runtime is AgentClient timedAgent)
                    {
                        result.RequestTimings = timedAgent.PlanTimings?.ToJson();
                        timedAgent.PlanTimings = null;
                    }
                    if (result.FramePerformance != null)
                    {
                        frameComparison.Attach(result);
                    }
                    result.WriteToFile(resultPath);
                    progress.WriteCompleted(result.OverallStatus);
                }
                finally
                {
                    if (executionCts != null)
                    {
                        executionCts.Dispose();
                    }
                    monitor.Dispose();
                }
            }

            return result;
        }

        private static async Task<TestPlanCaseResult> RunCaseAsync(
            IGameRuntime runtime,
            TestCaseModel testCase,
            TestPlanCaseIsolationAnalysis staticIsolation,
            string runDirectory,
            RuntimeSessionMonitor monitor,
            TestPlanFramePerformance framePerformance,
            ProgressTracker progress,
            CancellationToken cancellationToken)
        {
            progress.BeginCase(testCase);
            TestPlanContext context = new TestPlanContext(runDirectory, testCase.Id);
            MutationLedger ledger = context.Mutations;
            context.LogBaselineSequence = await monitor.SynchronizeLogBaselineAsync(cancellationToken)
                ?? await ReadLogBaselineAsync(runtime, cancellationToken);
            monitor.SetExecutionContext(testCase.Id, "Case", "LogBaseline");

            TestPlanCaseResult output = new TestPlanCaseResult();
            output.Id = testCase.Id;
            output.LogBaselineSequence = context.LogBaselineSequence;

            bool mainError = false;
            bool assertionFailed = false;

            ExecutePhaseResult arrange = await ExecutePhaseAsync(
                runtime,
                context,
                ledger,
                testCase.Arrange,
                TestPlanPhase.Arrange,
                output.Arrange,
                monitor,
                framePerformance,
                progress,
                cancellationToken,
                false);
            mainError = arrange.Aborted;
            assertionFailed = arrange.HadFail;

            ExecutePhaseResult act = await ExecutePhaseAsync(
                runtime,
                context,
                ledger,
                testCase.Act,
                TestPlanPhase.Act,
                output.Act,
                monitor,
                framePerformance,
                progress,
                cancellationToken,
                mainError);
            mainError = mainError || act.Aborted;
            assertionFailed = assertionFailed || act.HadFail;

            ExecutePhaseResult asserts = await ExecutePhaseAsync(
                runtime,
                context,
                ledger,
                testCase.Assert,
                TestPlanPhase.Assert,
                output.Assert,
                monitor,
                framePerformance,
                progress,
                cancellationToken,
                mainError);
            mainError = mainError || asserts.Aborted;
            assertionFailed = assertionFailed || asserts.HadFail;

            ExecutePhaseResult cleanup = await ExecutePhaseAsync(
                runtime,
                context,
                ledger,
                testCase.Cleanup,
                TestPlanPhase.Cleanup,
                output.Cleanup,
                monitor,
                framePerformance,
                progress,
                cancellationToken,
                false);
            bool cleanupError = cleanup.Aborted || cleanup.HadFail;
            output.CleanupStatus = cleanupError ? "ERROR" : "PASS";

            // Automatic recovery stays all-or-nothing at the complete static-case
            // surface. B3.2 covers only Draft/Pause exact restore. M3-A3 separately
            // covers only Thing|Map + CreatesHarnessOwned + DestroyCreatedResource.
            // A mixed/unknown case satisfies neither gate, so no partial auto-recovery
            // is attempted even if one individual step has an adapter.
            monitor.SetExecutionContext(testCase.Id, "Recovery", "AutomaticRecovery");
            await RecoverSupportedMutationsAsync(
                runtime,
                context,
                ledger,
                staticIsolation,
                cancellationToken);

            if (mainError || cleanupError)
            {
                output.Status = "ERROR";
            }
            else if (assertionFailed)
            {
                output.Status = "FAIL";
            }
            else
            {
                output.Status = "PASS";
            }

            output.Isolation = ledger.BuildResult(staticIsolation);
            output.IsolationDecision = IsolationDecisionPlanner.Decide(
                staticIsolation,
                output.Isolation,
                output.Status,
                output.CleanupStatus);
            monitor.SetExecutionContext(testCase.Id, "Case", "Decision");
            return output;
        }

        private sealed class ExecutePhaseResult
        {
            public bool Aborted;
            public bool HadFail;
        }

        private static async Task<ExecutePhaseResult> ExecutePhaseAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            MutationLedger ledger,
            System.Collections.Generic.List<TestStepModel> steps,
            TestPlanPhase phase,
            System.Collections.Generic.List<TestPlanStepResult> output,
            RuntimeSessionMonitor monitor,
            TestPlanFramePerformance framePerformance,
            ProgressTracker progress,
            CancellationToken cancellationToken,
            bool skipAll)
        {
            ExecutePhaseResult phaseResult = new ExecutePhaseResult();
            int index = 0;
            IReadOnlyList<AgentClient.ReadOnlyResult> batchResults = null;
            int batchOffset = 0;
            foreach (TestStepModel step in steps)
            {
                index++;
                monitor.SetExecutionContext(ledger.CaseId, phase.ToString(), step.ElementName);
                progress.BeginStep(phase.ToString(), index, step.ElementName);

                TestPlanStepResult record = new TestPlanStepResult();
                record.Index = index;
                record.Phase = phase.ToString();
                record.Element = step.ElementName;
                record.LineNumber = step.LineNumber;
                record.LinePosition = step.LinePosition;
                record.StartedAtUtc = DateTime.UtcNow.ToString("o");

                if (skipAll)
                {
                    record.Status = "SKIPPED";
                    record.Message = "Skipped because an earlier step failed.";
                    record.EndedAtUtc = DateTime.UtcNow.ToString("o");
                    output.Add(record);
                    progress.EndStep(phase.ToString(), index, record.Status, record.Message);
                    continue;
                }

                MutationRecord mutationRecord = null;
                TestPlanStepRegistration registration = null;
                bool executionStarted = false;
                try
                {
                    registration = TestPlanStepRegistry.Default.Get(step.ElementName);
                    mutationRecord = ledger.BeginStep(phase, index, registration);

                    if (mutationRecord != null && registration.RecoveryAdapter != null)
                    {
                        try
                        {
                            CapturedPreState captured = await registration.RecoveryAdapter.CaptureAsync(
                                runtime,
                                context,
                                step,
                                cancellationToken);
                            ledger.MarkCaptured(mutationRecord, captured);
                        }
                        catch (Exception captureException)
                        {
                            ledger.MarkCaptureFailed(mutationRecord, captureException);
                            throw;
                        }
                    }

                    executionStarted = true;
                    if (batchResults == null && framePerformance == null && runtime is AgentClient batchAgent &&
                        batchAgent.BatchReadSupported)
                    {
                        var calls = PrepareProbeBatch(context, steps, index - 1);
                        if (calls.Count >= 2)
                        {
                            // 就绪检查可能启动调试游戏，必须先按原有语义完成；仅探针本身进入纯读批次。
                            await GameSemanticService.EnsureReadyAsync(runtime, cancellationToken);
                            try { batchResults = await batchAgent.CallReadOnlyBatchAsync(calls, cancellationToken, TimeSpan.FromSeconds(5)); }
                            catch (BridgeRequestTimeoutException)
                            {
                                throw new ProbeException(ProbeErrorCode.ProbeTimeout,
                                    "ReadProbe request timed out before the companion responded.");
                            }
                            batchOffset = 0;
                        }
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    object stepResult = batchResults != null
                        ? ProbeSemanticService.ParseReadResult(batchResults[batchOffset++].GetValue())
                        : framePerformance == null
                        ? await StepExecutors.ExecuteAsync(runtime, context, step, cancellationToken)
                        : await framePerformance.ExecuteStepAsync(runtime, context, step, registration,
                            record.Phase, index, cancellationToken);
                    if (batchResults != null && batchOffset == batchResults.Count) batchResults = null;
                    if (mutationRecord != null && registration.OwnedResourceObserver != null)
                    {
                        registration.OwnedResourceObserver.ObserveSuccess(
                            ledger,
                            mutationRecord,
                            stepResult);
                    }
                    if (mutationRecord != null && registration.RecoveryAdapter != null)
                    {
                        registration.RecoveryAdapter.ObserveSuccess(ledger, mutationRecord, stepResult);
                    }
                    ledger.MarkSucceeded(mutationRecord);

                    record.Status = "PASS";
                    record.Message = "OK";
                    string resultVariable;
                    if (step.Attributes.TryGetValue("result", out resultVariable))
                    {
                        context.SetResult(resultVariable, stepResult, step.ElementName);
                        record.ResultVariable = resultVariable;
                    }
                    record.ResultSummary = TestPlanResultSummary.Build(stepResult, step.ElementName);
                }
                catch (OperationCanceledException ex)
                {
                    ObserveFailure(registration, ledger, mutationRecord, executionStarted, ex);
                    if (!monitor.HasFatal)
                    {
                        throw;
                    }

                    record.Status = "ERROR";
                    record.ErrorKind = "RuntimeMonitorFatal";
                    record.Message = monitor.FatalSummary;
                    phaseResult.Aborted = true;
                }
                catch (TestPlanException ex)
                {
                    ObserveFailure(registration, ledger, mutationRecord, executionStarted, ex);
                    if (ex.Details != null) record.ResultSummary = ex.Details;
                    record.ErrorKind = ex.ErrorKindName;
                    record.Message = ex.Message;
                    record.Suggestion = SuggestForRuntimeFailure(ex.Kind, step.ElementName);
                    if (ex.Kind == TestPlanErrorKind.AssertionFailed)
                    {
                        record.Status = "FAIL";
                        phaseResult.HadFail = true;
                    }
                    else
                    {
                        record.Status = "ERROR";
                        phaseResult.Aborted = true;
                    }
                }
                catch (ProbeException ex)
                {
                    ObserveFailure(registration, ledger, mutationRecord, executionStarted, ex);
                    record.ErrorKind = ex.Code.ToString();
                    record.Message = ex.Message;
                    record.Status = "ERROR";
                    phaseResult.Aborted = true;
                }
                catch (SemanticException ex)
                {
                    ObserveFailure(registration, ledger, mutationRecord, executionStarted, ex);
                    if ((step.ElementName == "ReadDirectPawnRelations" || step.ElementName == "ReadFactionRelation") &&
                        ex.Details is JsonObject relationsReceipt)
                    {
                        record.ResultSummary = relationsReceipt;
                    }
                    else if (step.ElementName == "ActivateMainButton" && ex.Details is JsonObject buttonReceipt)
                    {
                        record.ResultSummary = buttonReceipt;
                    }
                    else if ((step.ElementName == "BeginQuestSignals" || step.ElementName == "ReadQuestSignals" ||
                        step.ElementName == "EndQuestSignals") && ex.Details is JsonObject signalReceipt)
                    {
                        record.ResultSummary = signalReceipt;
                    }
                    else if ((step.ElementName == "LoadScenario" || step.ElementName == "SaveScenario") &&
                        ex.Details is JsonObject details && details.TryGet("verdict", out _))
                    {
                        record.ResultSummary = details;
                    }
                    else if ((step.ElementName == "ReadHeldThings" || step.ElementName == "BeginLordMembership" ||
                        step.ElementName == "ReadLordMembership" || step.ElementName == "EndLordMembership" ||
                        step.ElementName == "BeginPawnJobs" || step.ElementName == "ReadPawnJobs" ||
                        step.ElementName == "EndPawnJobs" || step.ElementName == "BeginTargetDamage" ||
                        step.ElementName == "ReadTargetDamage" || step.ElementName == "EndTargetDamage") &&
                        ex.Details is JsonObject sample)
                    {
                        record.ResultSummary = TestPlanResultSummary.Build(sample);
                    }
                    record.ErrorKind = ex.Kind.ToString();
                    record.Message = ex.Message;
                    record.Status = "ERROR";
                    phaseResult.Aborted = true;
                }
                catch (BridgeException ex)
                {
                    ObserveFailure(registration, ledger, mutationRecord, executionStarted, ex);
                    record.ErrorKind = ex.Kind.ToString();
                    record.Message = ex.Message;
                    record.Status = "ERROR";
                    phaseResult.Aborted = true;
                }
                catch (Exception ex)
                {
                    ObserveFailure(registration, ledger, mutationRecord, executionStarted, ex);
                    record.Status = "ERROR";
                    record.ErrorKind = "StepError";
                    record.Message = ex.Message;
                    phaseResult.Aborted = true;
                }

                record.EndedAtUtc = DateTime.UtcNow.ToString("o");
                output.Add(record);
                progress.EndStep(phase.ToString(), index, record.Status, record.Message);
                if (phaseResult.Aborted) break;
            }

            return phaseResult;
        }

        private static List<AgentClient.ReadOnlyCall> PrepareProbeBatch(TestPlanContext context,
            List<TestStepModel> steps, int start)
        {
            var calls = new List<AgentClient.ReadOnlyCall>();
            var produced = new HashSet<string>(StringComparer.Ordinal);
            for (int i = start; i < steps.Count && calls.Count < 64; i++)
            {
                var step = steps[i];
                if (step.ElementName != "ReadProbe" || step.Children.Count != 0) break;
                bool dependent = false;
                foreach (var value in step.Attributes.Values)
                    if (value != null && value.StartsWith("$", StringComparison.Ordinal) &&
                        produced.Contains(value.Substring(1).Split('.')[0])) dependent = true;
                if (dependent) break;
                // 后续步骤的解析失败留给其正常执行位置，不提前改变失败归因或结果变量。
                try { calls.Add(ProbeTestPlanSteps.PrepareReadOnlyCall(context, step)); }
                catch (TestPlanException) { break; }
                catch (ProbeException) { break; }
                if (step.Attributes.TryGetValue("result", out var result)) produced.Add(result);
            }
            return calls;
        }

        private static void ObserveFailure(
            TestPlanStepRegistration registration,
            MutationLedger ledger,
            MutationRecord mutationRecord,
            bool executionStarted,
            Exception exception)
        {
            if (mutationRecord == null)
                return;

            if (executionStarted && registration != null && registration.RecoveryAdapter != null)
            {
                try
                {
                    registration.RecoveryAdapter.ObserveFailure(
                        ledger,
                        mutationRecord,
                        exception);
                }
                catch
                {
                    // The original execution failure remains authoritative.
                }
            }

            ledger.MarkFailed(mutationRecord);
        }

        private static async Task RecoverSupportedMutationsAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            MutationLedger ledger,
            TestPlanCaseIsolationAnalysis staticIsolation,
            CancellationToken cancellationToken)
        {
            bool exactRecovery = ExactRecoveryPolicy.CanRecover(staticIsolation);
            bool resourceRecovery = ResourceRecoveryPolicy.CanRecover(staticIsolation);
            if (!exactRecovery && !resourceRecovery)
                return;

            for (int i = ledger.Mutations.Count - 1; i >= 0; i--)
            {
                MutationRecord mutation = ledger.Mutations[i];
                if (mutation.Outcome == MutationExecutionOutcome.CaptureFailed ||
                    mutation.Outcome == MutationExecutionOutcome.SupersededByBaseline ||
                    mutation.RecoveryProof.Status == RecoveryStatus.Proven)
                    continue;
                if (mutation.BoundaryEffect == IsolationBoundaryEffect.ReplacesBaseline &&
                    mutation.Outcome == MutationExecutionOutcome.Succeeded)
                    continue;
                if (!mutation.RecoveryAdapterAvailable)
                    continue;

                TestPlanStepRegistration registration =
                    TestPlanStepRegistry.Default.Get(mutation.Element);
                ITestPlanRecoveryAdapter adapter = registration.RecoveryAdapter;
                if (adapter == null)
                    continue;

                if (mutation.CapturedPreState == null)
                {
                    ledger.MarkRecoveryFailed(
                        mutation,
                        new InvalidOperationException(
                            "Recovery adapter has no captured pre-state for <" + mutation.Element + ">."));
                    continue;
                }

                ledger.MarkRecoveryPending(mutation);
                try
                {
                    RecoveryProof proof = await adapter.RecoverAndVerifyAsync(
                        runtime,
                        context,
                        mutation,
                        cancellationToken);
                    ledger.ApplyRecoveryProof(mutation, proof);
                }
                catch (Exception recoveryException)
                {
                    ledger.MarkRecoveryFailed(mutation, recoveryException);
                }
            }
        }

        private static async Task<long> ReadLogBaselineAsync(
            IGameRuntime runtime,
            CancellationToken cancellationToken)
        {
            JsonObject logs = await EvidenceSemanticService.LogsAsync(runtime, 500, null, null, cancellationToken);
            long maxSequence = 0;
            JsonValue entries;
            if (logs.TryGet("logs", out entries) && entries.IsArray)
            {
                JsonArray array = entries.AsArray();
                for (int i = 0; i < array.Count; i++)
                {
                    if (!array[i].IsObject) continue;
                    long? sequence = SemanticJson.GetLong(array[i].AsObject(), "sequence");
                    if (sequence.HasValue && sequence.Value > maxSequence) maxSequence = sequence.Value;
                }
            }
            return maxSequence;
        }

        // 实时落盘 XML 计划推进进度，供本地控制面板等外部观察者轮询展示；写盘失败不影响计划本身执行。
        private static string SuggestForRuntimeFailure(TestPlanErrorKind kind, string elementName)
        {
            switch (kind)
            {
                case TestPlanErrorKind.AssertionFailed:
                    return "请先核对本用例前置条件是否符合正常游戏流程，再判断是 MOD 真实缺陷还是测试断言误报。";
                case TestPlanErrorKind.WaitTimeout:
                    return "条件在超时前未满足，请检查游戏是否暂停、前置动作是否生效或适当延长 timeoutSeconds。";
                case TestPlanErrorKind.GameTickStalled:
                    return "游戏 tick 在 watchdog 窗口内未推进，请检查是否意外暂停、卡死或出现死循环异常。";
                case TestPlanErrorKind.WatchdogInvalidState:
                    return "启用 tickWatchdogSeconds 时游戏不能处于暂停状态，请先解除暂停再等待。";
                case TestPlanErrorKind.VariablePropertyNotFound:
                    return "请核对前序步骤保存的 result 变量名及其属性路径拼写是否正确。";
                case TestPlanErrorKind.GameUnresponsive:
                    return "游戏观察链未在预算内响应，请检查 Player.log 是否有严重异常或卡顿死锁。";
                default:
                    return "请结合 <" + elementName + "> 所在行号与本轮日志摘要进一步定位根因。";
            }
        }

        private sealed class ProgressTracker
        {
            private sealed class StepEntry
            {
                public string Phase;
                public int Index;
                public string Element;
                public string Status;
                public string Message;
            }

            private readonly string path;
            private readonly int plannedCases;
            private int completedCases;
            private string status = "running";
            private string overallStatus;
            private string currentCaseId;
            private string currentPhase;
            private int currentStepIndex;
            private string currentStepElement;
            private readonly List<StepEntry> steps = new List<StepEntry>();

            public ProgressTracker(string runDirectory, int plannedCases)
            {
                path = string.IsNullOrWhiteSpace(runDirectory)
                    ? null
                    : Path.Combine(runDirectory, "TestPlanProgress.json");
                this.plannedCases = plannedCases;
            }

            public void WriteStarted()
            {
                status = "running";
                Flush();
            }

            public void BeginCase(TestCaseModel testCase)
            {
                currentCaseId = testCase.Id;
                currentPhase = null;
                currentStepIndex = 0;
                currentStepElement = null;
                steps.Clear();
                AddPlannedSteps("Arrange", testCase.Arrange);
                AddPlannedSteps("Act", testCase.Act);
                AddPlannedSteps("Assert", testCase.Assert);
                AddPlannedSteps("Cleanup", testCase.Cleanup);
                Flush();
            }

            public void BeginStep(string phase, int index, string element)
            {
                currentPhase = phase;
                currentStepIndex = index;
                currentStepElement = element;
                StepEntry entry = FindStep(phase, index);
                if (entry != null) entry.Status = "running";
                Flush();
            }

            public void EndStep(string phase, int index, string stepStatus, string message)
            {
                StepEntry entry = FindStep(phase, index);
                if (entry != null)
                {
                    entry.Status = stepStatus;
                    entry.Message = message;
                }
                Flush();
            }

            public void CompleteCase(string caseId, string caseStatus, int completed)
            {
                completedCases = completed;
                currentCaseId = caseId;
                currentPhase = "Completed";
                currentStepElement = caseStatus;
                Flush();
            }

            public void WriteCompleted(string finalStatus)
            {
                status = "completed";
                overallStatus = finalStatus;
                Flush();
            }

            private void AddPlannedSteps(string phase, List<TestStepModel> list)
            {
                if (list == null) return;
                for (int i = 0; i < list.Count; i++)
                {
                    steps.Add(new StepEntry
                    {
                        Phase = phase,
                        Index = i + 1,
                        Element = list[i].ElementName,
                        Status = "pending"
                    });
                }
            }

            private StepEntry FindStep(string phase, int index)
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    if (steps[i].Phase == phase && steps[i].Index == index) return steps[i];
                }
                return null;
            }

            private void Flush()
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                try
                {
                    JsonObject root = new JsonObject();
                    root.Add("status", status);
                    if (!string.IsNullOrEmpty(overallStatus)) root.Add("overallStatus", overallStatus);
                    root.Add("updatedAtUtc", DateTime.UtcNow.ToString("o"));
                    root.Add("plannedCases", plannedCases);
                    root.Add("completedCases", completedCases);
                    if (!string.IsNullOrEmpty(currentCaseId)) root.Add("currentCaseId", currentCaseId);
                    if (!string.IsNullOrEmpty(currentPhase)) root.Add("currentPhase", currentPhase);
                    if (currentStepIndex > 0) root.Add("currentStepIndex", currentStepIndex);
                    if (!string.IsNullOrEmpty(currentStepElement)) root.Add("currentStepElement", currentStepElement);
                    JsonArray array = new JsonArray();
                    for (int i = 0; i < steps.Count; i++)
                    {
                        StepEntry item = steps[i];
                        JsonObject row = new JsonObject();
                        row.Add("phase", item.Phase);
                        row.Add("index", item.Index);
                        row.Add("element", item.Element);
                        row.Add("status", item.Status);
                        if (!string.IsNullOrEmpty(item.Message)) row.Add("message", item.Message);
                        array.Add(row);
                    }
                    root.Add("steps", array);
                    string directory = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                    string temp = path + ".tmp";
                    File.WriteAllText(temp, root.ToJsonString(), new System.Text.UTF8Encoding(false));
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(temp, path);
                }
                catch
                {
                    // 进度文件仅用于实时观测，忽略偶发读写竞争，不干扰测试流程。
                }
            }
        }
    }
}
