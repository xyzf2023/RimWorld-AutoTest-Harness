using System;
using System.Collections.Generic;
using System.Diagnostics;
using RimWorldAutoTestHarness.Cases;

namespace RimWorldAutoTestHarness.Runtime
{
    internal enum TestCasePhase
    {
        ARRANGE,
        ACT,
        ASSERT,
        CLEANUP,
        COMPLETED
    }

    internal sealed class TestCaseExecution
    {
        private const double CleanupTimeoutSeconds = 30d;

        private readonly IAutoTestCase testCase;
        private readonly CleanupRegistry cleanupRegistry;
        private readonly AutoTestCaseContext context;
        private readonly Stopwatch stopwatch = new Stopwatch();
        private readonly List<Exception> cleanupFailures = new List<Exception>();

        private IEnumerator<TestYield> currentEnumerator;
        private TestYield currentWait;
        private TestCasePhase phase;
        private double cleanupStartedAtSeconds;

        private bool primaryOutcomeSet;
        private AutoTestStatus primaryStatus;
        private string primaryMessage;
        private string primaryException;
        private string primaryStage;
        private string primaryErrorKind;

        public TestCaseExecution(HarnessRequest request, IAutoTestCase testCase)
        {
            if (request == null)
            {
                throw new ArgumentNullException("request");
            }

            if (testCase == null)
            {
                throw new ArgumentNullException("testCase");
            }

            this.testCase = testCase;
            cleanupRegistry = new CleanupRegistry();
            context = new AutoTestCaseContext(request, testCase.Id, cleanupRegistry);
            phase = TestCasePhase.ARRANGE;
        }

        public bool Completed { get; private set; }

        public bool AbortRun { get; private set; }

        public string AbortReason { get; private set; }

        public AutoTestCaseResult Result { get; private set; }

        public string CaseId
        {
            get { return testCase.Id; }
        }

        public string Phase
        {
            get { return phase.ToString(); }
        }

        public void Start(long frameIndex)
        {
            if (stopwatch.IsRunning || Completed)
            {
                return;
            }

            context.SetCurrentFrame(frameIndex);
            stopwatch.Start();
        }

        public void Update(long frameIndex)
        {
            if (Completed)
            {
                return;
            }

            if (!stopwatch.IsRunning)
            {
                Start(frameIndex);
            }

            context.SetCurrentFrame(frameIndex);

            if (phase != TestCasePhase.CLEANUP &&
                phase != TestCasePhase.COMPLETED &&
                testCase.TimeoutSeconds > 0 &&
                stopwatch.Elapsed.TotalSeconds >= testCase.TimeoutSeconds)
            {
                SetPrimaryOutcome(
                    AutoTestStatus.ERROR,
                    "Case exceeded its realtime timeout of " + testCase.TimeoutSeconds + " second(s).",
                    null,
                    phase.ToString(),
                    "Timeout");
                BeginCleanup();
            }

            if (phase == TestCasePhase.CLEANUP &&
                stopwatch.Elapsed.TotalSeconds - cleanupStartedAtSeconds >= CleanupTimeoutSeconds)
            {
                RecordCleanupFailure(new TimeoutException(
                    "Cleanup exceeded the Harness cleanup timeout of " + CleanupTimeoutSeconds + " realtime second(s)."));
                FinishCleanup();
                return;
            }

            try
            {
                Pump();
            }
            catch (Exception ex)
            {
                HandlePhaseException(ex);
            }
        }

        private void Pump()
        {
            while (!Completed)
            {
                if (currentWait != null)
                {
                    int gameTick = context.CurrentGameTick;
                    long frame = context.CurrentFrame;
                    double realtime = context.RealtimeSeconds;

                    bool complete = currentWait.IsComplete(gameTick, frame, realtime);
                    if (!complete)
                    {
                        if (currentWait.IsTimedOut(realtime))
                        {
                            throw new TestWaitTimeoutException(currentWait.DescribeTimeout());
                        }

                        return;
                    }

                    currentWait = null;
                }

                if (phase == TestCasePhase.COMPLETED)
                {
                    return;
                }

                if (currentEnumerator == null)
                {
                    IEnumerable<TestYield> sequence = GetCurrentPhaseSequence();
                    if (sequence == null)
                    {
                        CompleteCurrentPhase();
                        continue;
                    }

                    currentEnumerator = sequence.GetEnumerator();
                    if (currentEnumerator == null)
                    {
                        throw new InvalidOperationException("Case phase returned an enumerable with a null enumerator.");
                    }
                }

                bool moved = currentEnumerator.MoveNext();
                if (!moved)
                {
                    CompleteCurrentPhase();
                    continue;
                }

                TestYield yielded = currentEnumerator.Current;
                if (yielded == null)
                {
                    throw new InvalidOperationException(
                        "Case yielded null. Use context.WaitFrames(1) when a one-frame yield is required.");
                }

                int currentGameTick = context.CurrentGameTick;
                long currentFrame = context.CurrentFrame;
                double currentRealtime = context.RealtimeSeconds;
                yielded.Begin(currentGameTick, currentFrame, currentRealtime);

                if (yielded.IsComplete(currentGameTick, currentFrame, currentRealtime))
                {
                    continue;
                }

                if (yielded.IsTimedOut(currentRealtime))
                {
                    throw new TestWaitTimeoutException(yielded.DescribeTimeout());
                }

                currentWait = yielded;
                return;
            }
        }

        private IEnumerable<TestYield> GetCurrentPhaseSequence()
        {
            switch (phase)
            {
                case TestCasePhase.ARRANGE:
                    return testCase.Arrange(context);
                case TestCasePhase.ACT:
                    return testCase.Act(context);
                case TestCasePhase.ASSERT:
                    return testCase.Assert(context);
                case TestCasePhase.CLEANUP:
                    return testCase.Cleanup(context);
                default:
                    throw new InvalidOperationException("Cannot create a sequence for phase " + phase + ".");
            }
        }

        private void CompleteCurrentPhase()
        {
            DisposeCurrentEnumeratorOrThrow();
            currentWait = null;

            switch (phase)
            {
                case TestCasePhase.ARRANGE:
                    phase = TestCasePhase.ACT;
                    break;
                case TestCasePhase.ACT:
                    phase = TestCasePhase.ASSERT;
                    break;
                case TestCasePhase.ASSERT:
                    if (!primaryOutcomeSet)
                    {
                        SetPrimaryOutcome(
                            AutoTestStatus.PASS,
                            "Case completed successfully.",
                            null,
                            TestCasePhase.ASSERT.ToString(),
                            null);
                    }
                    BeginCleanup();
                    break;
                case TestCasePhase.CLEANUP:
                    FinishCleanup();
                    break;
                default:
                    throw new InvalidOperationException("Unexpected phase completion: " + phase + ".");
            }
        }

        private void HandlePhaseException(Exception ex)
        {
            if (phase == TestCasePhase.CLEANUP)
            {
                RecordCleanupFailure(ex);
                FinishCleanup();
                return;
            }

            if (ex is TestAssertionException)
            {
                SetPrimaryOutcome(AutoTestStatus.FAIL, ex.Message, ex, phase.ToString(), "Assertion");
            }
            else if (ex is TestSkipException)
            {
                SetPrimaryOutcome(AutoTestStatus.SKIP, ex.Message, null, phase.ToString(), null);
            }
            else if (ex is TestUnsupportedException)
            {
                SetPrimaryOutcome(AutoTestStatus.UNSUPPORTED, ex.Message, null, phase.ToString(), null);
            }
            else if (ex is TestWaitTimeoutException)
            {
                SetPrimaryOutcome(AutoTestStatus.ERROR, ex.Message, ex, phase.ToString(), "Timeout");
            }
            else
            {
                SetPrimaryOutcome(
                    AutoTestStatus.ERROR,
                    "Unhandled exception during case " + phase + ".",
                    ex,
                    phase.ToString(),
                    "Exception");
            }

            BeginCleanup();
        }

        private void SetPrimaryOutcome(
            AutoTestStatus status,
            string message,
            Exception exception,
            string stage,
            string errorKind)
        {
            if (primaryOutcomeSet)
            {
                return;
            }

            primaryOutcomeSet = true;
            primaryStatus = status;
            primaryMessage = message;
            primaryException = exception == null ? null : exception.ToString();
            primaryStage = stage;
            primaryErrorKind = errorKind;
        }

        private void BeginCleanup()
        {
            if (phase == TestCasePhase.CLEANUP || phase == TestCasePhase.COMPLETED)
            {
                return;
            }

            Exception disposeFailure = DisposeCurrentEnumerator();
            if (disposeFailure != null)
            {
                RecordCleanupFailure(disposeFailure);
            }

            currentWait = null;
            phase = TestCasePhase.CLEANUP;
            cleanupStartedAtSeconds = stopwatch.Elapsed.TotalSeconds;
        }

        private void FinishCleanup()
        {
            if (Completed)
            {
                return;
            }

            Exception disposeFailure = DisposeCurrentEnumerator();
            if (disposeFailure != null)
            {
                RecordCleanupFailure(disposeFailure);
            }

            currentWait = null;

            Exception registryFailure = cleanupRegistry.ExecuteAll();
            if (registryFailure != null)
            {
                RecordCleanupFailure(registryFailure);
            }

            if (!primaryOutcomeSet)
            {
                SetPrimaryOutcome(
                    AutoTestStatus.ERROR,
                    "Case reached cleanup without a primary outcome.",
                    null,
                    TestCasePhase.CLEANUP.ToString(),
                    "HarnessRuntime");
            }

            stopwatch.Stop();

            var primary = new AutoTestCaseResult
            {
                CaseId = testCase.Id,
                DisplayName = testCase.DisplayName,
                Category = testCase.Category,
                Status = primaryStatus.ToString(),
                Stage = primaryStage,
                ErrorKind = primaryErrorKind,
                Message = primaryMessage,
                Exception = primaryException
            };
            Result = primary;
            if (cleanupFailures.Count > 0)
            {
                Exception cleanupException = cleanupFailures.Count == 1
                    ? cleanupFailures[0]
                    : new AggregateException("Multiple cleanup failures occurred.", cleanupFailures);

                Result = AutoTestCaseResult.Create(
                    testCase.Id,
                    testCase.DisplayName,
                    testCase.Category,
                    AutoTestStatus.ERROR,
                    "Cleanup failed after primary case outcome " + primaryStatus + ".",
                    cleanupException,
                    TestCasePhase.CLEANUP.ToString(),
                    "CleanupFailure");

                if (primaryStatus == AutoTestStatus.FAIL || primaryStatus == AutoTestStatus.ERROR)
                {
                    Result.PrimaryFailure = primary;
                }
                AbortRun = true;
                AbortReason = "CleanupFailure";
            }

            Result.DurationMilliseconds = stopwatch.ElapsedMilliseconds;
            if (context.StageReceipts.Count > 0) Result.StageReceipts = context.StageReceipts.ToArray();
            phase = TestCasePhase.COMPLETED;
            Completed = true;
        }

        private void RecordCleanupFailure(Exception ex)
        {
            if (ex != null)
            {
                cleanupFailures.Add(ex);
            }
        }

        private void DisposeCurrentEnumeratorOrThrow()
        {
            Exception failure = DisposeCurrentEnumerator();
            if (failure != null)
            {
                throw failure;
            }
        }

        private Exception DisposeCurrentEnumerator()
        {
            IEnumerator<TestYield> enumerator = currentEnumerator;
            currentEnumerator = null;

            if (enumerator == null)
            {
                return null;
            }

            try
            {
                enumerator.Dispose();
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }
    }

    internal sealed class TestWaitTimeoutException : TimeoutException
    {
        public TestWaitTimeoutException(string message)
            : base(message)
        {
        }
    }
}
