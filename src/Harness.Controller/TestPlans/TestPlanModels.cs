using System;
using System.Collections.Generic;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal enum TestPlanPhase
    {
        Arrange,
        Act,
        Assert,
        Cleanup
    }

    internal sealed class TestPlan
    {
        public string Version;
        public string SourcePath;
        public bool ObserveFramePerformance = true;
        public bool ObserveFramePerformanceSpecified;
        public string FramePerformanceBaseline;
        public bool UsesNamespaces;
        public string VisualReadyElementName;
        public string VisualReadyAttributeValue;
        public List<TestCaseModel> Cases = new List<TestCaseModel>();
        public List<TestPlanValidationError> ValidationErrors = new List<TestPlanValidationError>();
    }

    internal sealed class TestPlanValidationError
    {
        public string CaseId;
        public string Phase;
        public int? StepIndex;
        public string Element;
        public string Message;
        public int? LineNumber;
        public int? LinePosition;
        public string Suggestion;
    }

    internal sealed class TestCaseModel
    {
        public string Id;
        public int? LineNumber;
        public int? LinePosition;
        public List<TestStepModel> Arrange = new List<TestStepModel>();
        public List<TestStepModel> Act = new List<TestStepModel>();
        public List<TestStepModel> Assert = new List<TestStepModel>();
        public List<TestStepModel> Cleanup = new List<TestStepModel>();

        public List<TestStepModel> GetPhase(TestPlanPhase phase)
        {
            switch (phase)
            {
                case TestPlanPhase.Arrange:
                    return Arrange;
                case TestPlanPhase.Act:
                    return Act;
                case TestPlanPhase.Assert:
                    return Assert;
                case TestPlanPhase.Cleanup:
                    return Cleanup;
                default:
                    throw new ArgumentOutOfRangeException("phase");
            }
        }
    }

    internal sealed class TestStepModel
    {
        public string ElementName;
        public TestPlanPhase Phase;
        public int? LineNumber;
        public int? LinePosition;
        public Dictionary<string, string> Attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        public List<TestStepModel> Children = new List<TestStepModel>();
    }

    internal enum TestPlanErrorKind
    {
        ValidationError,
        StepError,
        AssertionFailed,
        VariablePropertyNotFound,
        WaitTimeout,
        GameUnresponsive,
        GameTickStalled,
        WatchdogInvalidState
    }

    internal sealed class TestPlanException : Exception
    {
        public TestPlanErrorKind Kind { get; }
        public JsonObject Details { get; }

        public string ErrorKindName
        {
            get
            {
                switch (Kind)
                {
                    case TestPlanErrorKind.ValidationError:
                        return "TestPlanValidationError";
                    case TestPlanErrorKind.StepError:
                        return "TestPlanStepError";
                    case TestPlanErrorKind.AssertionFailed:
                        return "AssertionFailed";
                    case TestPlanErrorKind.VariablePropertyNotFound:
                        return "VariablePropertyNotFound";
                    case TestPlanErrorKind.WaitTimeout:
                        return "WaitTimeout";
                    case TestPlanErrorKind.GameUnresponsive:
                        return "GameUnresponsive";
                    case TestPlanErrorKind.GameTickStalled:
                        return "GameTickStalled";
                    case TestPlanErrorKind.WatchdogInvalidState:
                        return "WatchdogInvalidState";
                    default:
                        return Kind.ToString();
                }
            }
        }

        public TestPlanException(TestPlanErrorKind kind, string message, JsonObject details = null)
            : base(message)
        {
            Kind = kind;
            Details = details;
        }
    }
}
