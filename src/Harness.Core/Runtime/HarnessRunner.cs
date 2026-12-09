using System;
using System.Collections.Generic;
using System.Linq;
using RimWorldAutoTestHarness.Cases;
using RimWorldAutoTestHarness.Results;

namespace RimWorldAutoTestHarness.Runtime
{
    internal sealed class HarnessRunner
    {
        private readonly HarnessRequest request;
        private readonly RunStateWriter stateWriter;
        private readonly ResultWriter resultWriter;
        private readonly List<AutoTestCaseResult> results = new List<AutoTestCaseResult>();

        private IReadOnlyList<IAutoTestCase> selectedCases;
        private DateTime startedAtUtc;
        private int nextCaseIndex;
        private long frameIndex;
        private TestCaseExecution currentExecution;
        private bool aborted;
        private string abortReason;

        public HarnessRunner(HarnessRequest request, RunStateWriter stateWriter)
        {
            this.request = request;
            this.stateWriter = stateWriter;
            resultWriter = new ResultWriter(request.OutputDirectory, request.RunId);
        }

        public bool Started { get; private set; }

        public bool Completed { get; private set; }

        public bool AutoExit
        {
            get { return request.AutoExit; }
        }

        public string CurrentCaseId { get; private set; }

        public void Start()
        {
            if (Started)
            {
                return;
            }

            startedAtUtc = DateTime.UtcNow;
            stateWriter.Write(HarnessRunState.DISCOVERING_CASES);

            CaseRegistry registry = CaseRegistry.Discover();
            selectedCases = registry.Select(request.Mode, request.CaseIds);

            if (selectedCases.Count == 0)
            {
                throw new InvalidOperationException("AutoTest request selected zero cases.");
            }

            Started = true;
            stateWriter.Write(
                HarnessRunState.RUNNING,
                null,
                "Discovered " + registry.Count + " case(s); selected " + selectedCases.Count + ".");
        }

        public void Update()
        {
            if (!Started || Completed)
            {
                return;
            }

            frameIndex++;

            if (currentExecution == null && nextCaseIndex < selectedCases.Count)
            {
                IAutoTestCase testCase = selectedCases[nextCaseIndex];
                CurrentCaseId = testCase.Id;
                stateWriter.Write(HarnessRunState.RUNNING, CurrentCaseId);
                currentExecution = new TestCaseExecution(request, testCase);
                currentExecution.Start(frameIndex);
            }

            if (currentExecution != null)
            {
                currentExecution.Update(frameIndex);
                if (currentExecution.Completed)
                {
                    AutoTestCaseResult result = currentExecution.Result;
                    if (result == null)
                    {
                        throw new InvalidOperationException(
                            "Case execution completed without producing a result: " + currentExecution.CaseId + ".");
                    }

                    results.Add(result);
                    nextCaseIndex++;

                    if (currentExecution.AbortRun)
                    {
                        aborted = true;
                        abortReason = currentExecution.AbortReason;
                        nextCaseIndex = selectedCases.Count;
                    }

                    currentExecution = null;
                    CurrentCaseId = null;
                }
            }

            if (currentExecution == null && nextCaseIndex >= selectedCases.Count)
            {
                FinalizeRun();
            }
        }

        private void FinalizeRun()
        {
            stateWriter.Write(HarnessRunState.FINALIZING);

            RunResult runResult = new RunResult
            {
                ProtocolVersion = HarnessRequest.CurrentProtocolVersion,
                RunId = request.RunId,
                StartedAtUtc = startedAtUtc.ToString("o"),
                FinishedAtUtc = DateTime.UtcNow.ToString("o"),
                Aborted = aborted,
                AbortReason = abortReason,
                Cases = results,
                Summary = BuildSummary(results)
            };

            resultWriter.WriteResult(runResult);
            stateWriter.Write(HarnessRunState.COMPLETE);
            resultWriter.WriteRunComplete();
            Completed = true;
        }

        private static RunSummary BuildSummary(IEnumerable<AutoTestCaseResult> caseResults)
        {
            List<AutoTestCaseResult> list = caseResults.ToList();
            return new RunSummary
            {
                Total = list.Count,
                Pass = CountStatus(list, AutoTestStatus.PASS),
                Fail = CountStatus(list, AutoTestStatus.FAIL),
                Error = CountStatus(list, AutoTestStatus.ERROR),
                Skip = CountStatus(list, AutoTestStatus.SKIP),
                Unsupported = CountStatus(list, AutoTestStatus.UNSUPPORTED)
            };
        }

        private static int CountStatus(IEnumerable<AutoTestCaseResult> caseResults, AutoTestStatus status)
        {
            string expected = status.ToString();
            return caseResults.Count(result =>
                string.Equals(result.Status, expected, StringComparison.OrdinalIgnoreCase));
        }
    }
}
