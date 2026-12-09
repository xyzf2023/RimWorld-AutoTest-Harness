using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Monitoring;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal sealed class TestPlanStepResult
    {
        public int Index;
        public string Phase;
        public string Element;
        public int? LineNumber;
        public int? LinePosition;
        public string Status;
        public string StartedAtUtc;
        public string EndedAtUtc;
        public string Message;
        public string Suggestion;
        public string ResultVariable;
        public string ErrorKind;
        public JsonObject ResultSummary;
    }

    internal sealed class TestPlanCaseResult
    {
        public string Id;
        public string Status;
        public string CleanupStatus = "PASS";
        public List<TestPlanStepResult> Arrange = new List<TestPlanStepResult>();
        public List<TestPlanStepResult> Act = new List<TestPlanStepResult>();
        public List<TestPlanStepResult> Assert = new List<TestPlanStepResult>();
        public List<TestPlanStepResult> Cleanup = new List<TestPlanStepResult>();
        public long LogBaselineSequence;
        public TestPlanCaseIsolationRuntimeResult Isolation;
        public IsolationDecision IsolationDecision;
    }

    internal sealed class TestPlanRunResult
    {
        public string PlanVersion = "1";
        public string RunId;
        public string AttemptId = Guid.NewGuid().ToString("N");
        public string SourcePath;
        public string StartedAtUtc;
        public string EndedAtUtc;
        public int PlannedTotal;
        public int Total;
        public int Pass;
        public int Fail;
        public int Error;
        public bool Aborted;
        public string AbortReason;
        public bool IsolationStopped;
        public string IsolationStopCaseId;
        public IsolationDecision IsolationStopDecision;
        public RuntimeMonitorResult RuntimeHealth;
        public JsonObject FramePerformance;
        public JsonObject RequestTimings;
        public List<TestPlanCaseResult> Cases = new List<TestPlanCaseResult>();

        public string OverallStatus
        {
            get
            {
                if (RuntimeHealth != null && RuntimeHealth.HasBlockingIssue)
                {
                    return "ERROR";
                }

                if (Aborted || Error > 0)
                {
                    return "ERROR";
                }

                if (Fail > 0)
                {
                    return "FAIL";
                }

                if (RuntimeHealth != null && RuntimeHealth.Status == RuntimeHealthStatus.Degraded)
                {
                    return "PASS_WITH_ANOMALY";
                }

                return "PASS";
            }
        }

        public int ExitCode
        {
            get
            {
                // Runtime health is deliberately orthogonal to business Case counts.
                // Error/Fatal health still blocks a successful automation run, while
                // DEGRADED is surfaced as PASS_WITH_ANOMALY with exit code 0.
                if ((RuntimeHealth != null && RuntimeHealth.HasBlockingIssue) ||
                    Aborted ||
                    Error > 0)
                {
                    return 2;
                }

                if (Fail > 0)
                {
                    return 1;
                }

                return 0;
            }
        }

        public JsonObject ToJsonObject()
        {
            JsonObject summary = new JsonObject();
            summary.Add("plannedTotal", PlannedTotal);
            summary.Add("total", Total);
            summary.Add("pass", Pass);
            summary.Add("fail", Fail);
            summary.Add("error", Error);
            summary.Add("overallStatus", OverallStatus);
            summary.Add(
                "runtimeHealthStatus",
                RuntimeHealth == null ? null : RuntimeHealth.Status.ToString().ToUpperInvariant());

            JsonArray cases = new JsonArray();
            JsonObject lastProven = null;
            JsonObject blockedAt = null;
            string cause = null;
            foreach (TestPlanCaseResult testCase in Cases)
            {
                JsonObject caseObject = new JsonObject();
                caseObject.Add("id", testCase.Id);
                caseObject.Add("status", testCase.Status);
                caseObject.Add("cleanupStatus", testCase.CleanupStatus);
                caseObject.Add("logBaselineSequence", testCase.LogBaselineSequence);
                if (testCase.Isolation != null)
                {
                    caseObject.Add("isolation", testCase.Isolation.ToJsonObject());
                }
                if (testCase.IsolationDecision != null)
                {
                    caseObject.Add("isolationDecision", testCase.IsolationDecision.ToJsonObject());
                }

                JsonObject phases = new JsonObject();
                phases.Add("arrange", StepArray(testCase.Arrange));
                phases.Add("act", StepArray(testCase.Act));
                phases.Add("assert", StepArray(testCase.Assert));
                phases.Add("cleanup", StepArray(testCase.Cleanup));
                foreach (var steps in new[] { testCase.Arrange, testCase.Act, testCase.Assert, testCase.Cleanup })
                {
                    foreach (var step in steps)
                    {
                        if (blockedAt != null || step.Status == "SKIPPED") continue;
                        bool blocked = step.Status == "ERROR" || step.Status == "FAIL";
                        if (!blocked && (step.Status != "PASS" || steps == testCase.Cleanup)) continue;
                        var point = new JsonObject();
                        point.Add("caseId", testCase.Id);
                        point.Add("stage", step.Phase);
                        point.Add("step", step.Element);
                        point.Add("index", step.Index);
                        if (step.LineNumber.HasValue) point.Add("line", step.LineNumber.Value);
                        if (step.LinePosition.HasValue) point.Add("column", step.LinePosition.Value);
                        if (!string.IsNullOrEmpty(step.Suggestion)) point.Add("suggestion", step.Suggestion);
                        point.Add("evidence", "TestPlanResult.json");
                        if (blocked)
                        {
                            blockedAt = point;
                            cause = step.Message;
                        }
                        else lastProven = point;
                    }
                }
                caseObject.Add("phases", phases);
                cases.Add(caseObject);
            }

            JsonObject output = new JsonObject();
            output.Add("planVersion", PlanVersion);
            output.Add("runId", RunId);
            output.Add("attemptId", AttemptId);
            output.Add("lastProven", (JsonValue)lastProven ?? JsonValue.Null);
            if (blockedAt == null && Aborted)
            {
                blockedAt = new JsonObject();
                blockedAt.Add("stage", "planExecution");
                blockedAt.Add("evidence", "TestPlanResult.json");
                cause = AbortReason;
            }
            if (blockedAt == null && RuntimeHealth != null && RuntimeHealth.HasBlockingIssue)
            {
                blockedAt = new JsonObject();
                blockedAt.Add("stage", "runtimeHealth");
                blockedAt.Add("evidence", "RuntimeHealth.json");
                cause = RuntimeHealth.Status.ToString();
            }
            output.Add("blockedAt", (JsonValue)blockedAt ?? JsonValue.Null);
            output.Add("cause", cause);
            output.Add("source", SourcePath);
            output.Add("startedAtUtc", StartedAtUtc);
            output.Add("endedAtUtc", EndedAtUtc);
            output.Add("overallStatus", OverallStatus);
            output.Add("aborted", Aborted);
            output.Add("abortReason", AbortReason);
            output.Add("isolationStopped", IsolationStopped);
            if (IsolationStopped && IsolationStopDecision != null)
            {
                JsonObject isolationStop = new JsonObject();
                isolationStop.Add("caseId", IsolationStopCaseId);
                isolationStop.Add("decision", IsolationStopDecision.ToJsonObject());
                output.Add("isolationStop", isolationStop);
            }
            else
            {
                output.Add("isolationStop", JsonValue.Null);
            }

            if (RuntimeHealth != null)
            {
                output.Add("runtimeHealth", RuntimeHealth.ToJsonObject());
            }
            else
            {
                output.Add("runtimeHealth", JsonValue.Null);
            }

            if (RequestTimings != null) output.Add("requestTimings", RequestTimings);
            if (FramePerformance != null)
            {
                output.Add("framePerformance", FramePerformance);
            }

            output.Add("summary", summary);
            output.Add("cases", cases);
            return output;
        }

        private static JsonArray StepArray(List<TestPlanStepResult> steps)
        {
            JsonArray array = new JsonArray();
            foreach (TestPlanStepResult step in steps)
            {
                JsonObject obj = new JsonObject();
                obj.Add("index", step.Index);
                obj.Add("phase", step.Phase);
                obj.Add("element", step.Element);
                if (step.LineNumber.HasValue) obj.Add("line", step.LineNumber.Value);
                if (step.LinePosition.HasValue) obj.Add("column", step.LinePosition.Value);
                obj.Add("status", step.Status);
                obj.Add("startedAtUtc", step.StartedAtUtc);
                obj.Add("endedAtUtc", step.EndedAtUtc);
                obj.Add("message", step.Message);
                if (!string.IsNullOrEmpty(step.Suggestion))
                {
                    obj.Add("suggestion", step.Suggestion);
                }
                if (!string.IsNullOrEmpty(step.ResultVariable))
                {
                    obj.Add("resultVariable", step.ResultVariable);
                }

                if (!string.IsNullOrEmpty(step.ErrorKind))
                {
                    obj.Add("errorKind", step.ErrorKind);
                }

                if (step.ResultSummary != null)
                {
                    obj.Add("resultSummary", step.ResultSummary);
                }

                array.Add(obj);
            }

            return array;
        }

        public void WriteToFile(string path)
        {
            string json = ToJsonObject().ToJsonString();
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }
    }
}
