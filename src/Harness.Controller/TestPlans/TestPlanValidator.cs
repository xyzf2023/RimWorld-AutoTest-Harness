using System;
using System.Collections.Generic;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal static class TestPlanValidator
    {
        public static void Validate(TestPlan plan)
        {
            TestPlanValidationReport report = CollectErrors(plan);
            if (report.TotalErrorCount > 0)
                throw new TestPlanException(TestPlanErrorKind.ValidationError, report.Message, report.ToJson());
        }

        public static TestPlanValidationReport CollectErrors(TestPlan plan)
        {
            var report = new TestPlanValidationReport();
            foreach (TestPlanValidationError error in plan.ValidationErrors) report.Add(error);
            if (plan.Version != "1")
                report.Add(null, null, null, "TestPlan",
                    "Unsupported TestPlan version '" + plan.Version + "'. Expected '1'.",
                    null, null, "请将根节点属性设为 <TestPlan version=\"1\">。");

            TestPlanStepRegistry registry = TestPlanStepRegistry.Default;
            HashSet<string> caseIds = new HashSet<string>(StringComparer.Ordinal);

            foreach (TestCaseModel testCase in plan.Cases)
            {
                if (string.IsNullOrWhiteSpace(testCase.Id))
                    report.Add(testCase.Id, null, null, "TestCase", "TestCase id must be non-empty.",
                        testCase.LineNumber, testCase.LinePosition, "请为 <TestCase> 指定非空 id 属性。");
                else if (!caseIds.Add(testCase.Id))
                    report.Add(testCase.Id, null, null, "TestCase", "Duplicate TestCase id '" + testCase.Id + "'.",
                        testCase.LineNumber, testCase.LinePosition, "同一 TestPlan 内每个 <TestCase> 的 id 必须唯一。");

                foreach (TestPlanPhase phase in new[]
                {
                    TestPlanPhase.Arrange,
                    TestPlanPhase.Act,
                    TestPlanPhase.Assert,
                    TestPlanPhase.Cleanup
                })
                {
                    List<TestStepModel> steps = testCase.GetPhase(phase);
                    for (int index = 0; index < steps.Count; index++)
                        ValidateStep(registry, testCase.Id, steps[index], false, phase, index + 1, report);
                }

                ValidateDuplicateResults(testCase, report);
            }
            return report;
        }

        private static void ValidateStep(
            TestPlanStepRegistry registry,
            string caseId,
            TestStepModel step,
            bool predicateContext,
            TestPlanPhase phase,
            int stepIndex,
            TestPlanValidationReport report)
        {
            List<string> errors = new List<string>();
            TestPlanStepRegistration registration;
            if (!registry.TryGet(step.ElementName, out registration))
            {
                report.Add(caseId, phase.ToString(), stepIndex, step.ElementName,
                    "Unknown element <" + step.ElementName +
                    "> in TestCase '" + caseId + "'.",
                    step.LineNumber, step.LinePosition,
                    "请使用 find-step 或 harness_find_step 查询可用步骤名，确认大小写拼写无误。");
                foreach (TestStepModel child in step.Children)
                    ValidateStep(registry, caseId, child, false, phase, stepIndex, report);
                return;
            }

            ITestPlanStepSpec spec = registration.Spec;
            if (spec.Kind == TestPlanStepKind.Predicate && !predicateContext)
            {
                errors.Add(
                    "Predicate <" + step.ElementName +
                    "> may only appear inside <WaitUntil> in TestCase '" + caseId + "'.");
            }

            foreach (string name in step.Attributes.Keys)
            {
                bool resultAttribute = string.Equals(name, "result", StringComparison.Ordinal);
                bool known = spec.Attributes.ContainsKey(name) ||
                    (resultAttribute && spec.ResultPolicy != TestPlanResultPolicy.Forbidden);
                if (!known)
                {
                    errors.Add(
                        "Unknown attribute '" + name + "' on <" + step.ElementName +
                        "> in TestCase '" + caseId + "'.");
                }
            }

            foreach (KeyValuePair<string, PlanAttrSpec> pair in spec.Attributes)
            {
                string raw;
                bool present = step.Attributes.TryGetValue(pair.Key, out raw);
                if (pair.Value.Required && !present)
                {
                    errors.Add(
                        "Missing required attribute '" + pair.Key + "' on <" +
                        step.ElementName + "> in TestCase '" + caseId + "'.");
                }
                else if (present)
                {
                    ValidateAttribute(
                        caseId,
                        step.ElementName,
                        pair.Key,
                        raw,
                        pair.Value.Type,
                        errors);
                }
            }

            string result;
            bool hasResult = step.Attributes.TryGetValue("result", out result);
            if (spec.ResultPolicy == TestPlanResultPolicy.Required && !hasResult)
            {
                errors.Add(
                    "Missing required attribute 'result' on <" + step.ElementName +
                    "> in TestCase '" + caseId + "'.");
            }
            else if (hasResult && spec.ResultPolicy != TestPlanResultPolicy.Forbidden)
            {
                ValidateAttribute(
                    caseId,
                    step.ElementName,
                    "result",
                    result,
                    PlanAttrType.Result,
                    errors);
            }

            spec.Validate(
                new TestPlanStepValidationContext(caseId, registry, errors),
                step);

            foreach (string error in errors)
                report.Add(caseId, phase.ToString(), stepIndex, step.ElementName, error,
                    step.LineNumber, step.LinePosition, SuggestForStepError(step.ElementName, error));

            ValidateChildren(registry, caseId, step, spec, phase, stepIndex, report);
        }

        private static void ValidateChildren(
            TestPlanStepRegistry registry,
            string caseId,
            TestStepModel step,
            ITestPlanStepSpec spec,
            TestPlanPhase phase,
            int stepIndex,
            TestPlanValidationReport report)
        {
            if (!spec.AllowedChildKind.HasValue)
            {
                if (step.Children.Count > 0)
                {
                    report.Add(caseId, phase.ToString(), stepIndex, step.ElementName,
                        "Element <" + step.ElementName +
                        "> does not allow child elements in TestCase '" + caseId + "'.",
                        step.LineNumber, step.LinePosition,
                        "请移除 <" + step.ElementName + "> 内的子节点，参数应通过属性传入。");
                }
                foreach (TestStepModel child in step.Children)
                    ValidateStep(registry, caseId, child, false, phase, stepIndex, report);
                return;
            }

            int count = step.Children.Count;
            if (count < spec.MinimumChildren || count > spec.MaximumChildren)
            {
                if (spec.MinimumChildren == 1 && spec.MaximumChildren == 1 &&
                    spec.AllowedChildKind.Value == TestPlanStepKind.Predicate)
                {
                    report.Add(caseId, phase.ToString(), stepIndex, step.ElementName,
                        "<" + step.ElementName +
                        "> must contain exactly one predicate in TestCase '" + caseId + "'.",
                        step.LineNumber, step.LinePosition);
                }
                else
                {
                    report.Add(caseId, phase.ToString(), stepIndex, step.ElementName,
                        "<" + step.ElementName + "> child count must be " +
                        spec.MinimumChildren + ".." + spec.MaximumChildren +
                        " in TestCase '" + caseId + "'.",
                        step.LineNumber, step.LinePosition);
                }
            }

            foreach (TestStepModel child in step.Children)
            {
                TestPlanStepRegistration childRegistration;
                bool registered = registry.TryGet(child.ElementName, out childRegistration);
                if (!registered || childRegistration.Spec.Kind != spec.AllowedChildKind.Value)
                {
                    string role = spec.AllowedChildKind.Value == TestPlanStepKind.Predicate
                        ? "predicate"
                        : "child";
                    report.Add(caseId, phase.ToString(), stepIndex, child.ElementName,
                        "Unsupported <" + step.ElementName + "> " + role +
                        " <" + child.ElementName + "> in TestCase '" + caseId + "'.",
                        child.LineNumber, child.LinePosition,
                        "请使用 find-step 查询 <" + step.ElementName + "> 支持的子节点/谓词类型。");
                    if (!registered) continue;
                }

                ValidateStep(
                    registry,
                    caseId,
                    child,
                    childRegistration.Spec.Kind == TestPlanStepKind.Predicate,
                    phase,
                    stepIndex,
                    report);
            }
        }

        private static void ValidateAttribute(
            string caseId,
            string element,
            string name,
            string raw,
            PlanAttrType type,
            List<string> errors)
        {
            string prefix =
                "Attribute '" + name + "' on <" + element +
                "> in TestCase '" + caseId + "': ";
            if (type == PlanAttrType.LiteralOrRefList)
            {
                foreach (string item in raw.Split(','))
                    ValidateAttribute(caseId, element, name, item.Trim(), PlanAttrType.LiteralOrRef, errors);
                return;
            }
            bool variable = raw.StartsWith("$", StringComparison.Ordinal);
            if (variable && !TestPlanValidationRules.VariablePattern.IsMatch(raw))
            {
                errors.Add(prefix + "malformed variable reference '" + raw + "'.");
                return;
            }

            switch (type)
            {
                case PlanAttrType.Result:
                    if (!TestPlanValidationRules.IdentifierPattern.IsMatch(raw))
                        errors.Add(prefix + "must be a valid result identifier.");
                    break;

                case PlanAttrType.Bool:
                    bool ignoredBool;
                    if (!variable && !TryParseBool(raw, out ignoredBool))
                        errors.Add(prefix + "must be true or false.");
                    break;

                case PlanAttrType.Int:
                case PlanAttrType.IntOrRef:
                    long ignoredInt;
                    if (!variable && !TryParseInt(raw, out ignoredInt))
                        errors.Add(prefix + "must be an integer or $variable.");
                    break;

                case PlanAttrType.BoolOrRef:
                    bool ignoredBool2;
                    if (!variable && !TryParseBool(raw, out ignoredBool2))
                        errors.Add(prefix + "must be true/false or $variable.");
                    break;

                case PlanAttrType.ProbeRoot:
                    if (variable || !IsProbeRoot(raw))
                        errors.Add(prefix + "must be literal pawn/thing/comp/game_component/world_component.");
                    break;

                case PlanAttrType.TypeLiteral:
                    if (variable || raw.Length > 512 ||
                        !TestPlanValidationRules.TypeNamePattern.IsMatch(raw))
                    {
                        errors.Add(prefix +
                            "must be a literal CLR full name of at most 512 characters.");
                    }
                    break;

                case PlanAttrType.PathLiteral:
                    if (variable || !IsValidProbePath(raw))
                        errors.Add(prefix + "must be a literal Probe v1 dot path.");
                    break;

                case PlanAttrType.PolicyLiteral:
                    if (variable || !TestPlanValidationRules.PolicyIdPattern.IsMatch(raw))
                        errors.Add(prefix + "must be a valid literal policy id.");
                    break;
            }
        }

        private static bool IsProbeRoot(string raw)
        {
            return raw == "pawn" ||
                   raw == "thing" ||
                   raw == "comp" ||
                   raw == "game_component" || raw == "world_component";
        }

        private static bool IsValidProbePath(string path)
        {
            if (string.IsNullOrEmpty(path) ||
                path.Length > 512 ||
                path[0] == '.' ||
                path[path.Length - 1] == '.')
            {
                return false;
            }

            if (path.IndexOfAny(new[] { '(', ')', '[', ']', '?', '"', '*' }) >= 0 ||
                path.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            string[] parts = path.Split('.');
            if (parts.Length > 8) return false;
            foreach (string part in parts)
            {
                if (!TestPlanValidationRules.SegmentPattern.IsMatch(part)) return false;
            }
            return true;
        }

        private static void ValidateDuplicateResults(
            TestCaseModel testCase,
            TestPlanValidationReport report)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (TestPlanPhase phase in new[]
            {
                TestPlanPhase.Arrange,
                TestPlanPhase.Act,
                TestPlanPhase.Assert,
                TestPlanPhase.Cleanup
            })
            {
                List<TestStepModel> steps = testCase.GetPhase(phase);
                for (int index = 0; index < steps.Count; index++)
                {
                    TestStepModel step = steps[index];
                    string result;
                    if (step.Attributes.TryGetValue("result", out result) &&
                        TestPlanValidationRules.IdentifierPattern.IsMatch(result) &&
                        !seen.Add(result))
                    {
                        report.Add(testCase.Id, phase.ToString(), index + 1, step.ElementName,
                            "Duplicate result variable '" + result +
                            "' in TestCase '" + testCase.Id + "'.",
                            step.LineNumber, step.LinePosition,
                            "请为该步骤改用新的 result 变量名，避免与同用例前面步骤重复。");
                    }
                }
            }
        }

        private static string SuggestForStepError(string elementName, string error)
        {
            if (error.StartsWith("Unknown attribute ", StringComparison.Ordinal))
                return "请使用 find-step " + elementName + " 核对允许的属性名，并移除多余属性。";
            if (error.StartsWith("Missing required attribute ", StringComparison.Ordinal))
                return "请使用 find-step " + elementName + " 查看必填属性列表并补齐。";
            if (error.StartsWith("Predicate <", StringComparison.Ordinal))
                return "请将谓词 <" + elementName + "> 放入 <WaitUntil> 元素内部。";
            if (error.IndexOf("malformed variable reference", StringComparison.Ordinal) >= 0)
                return "变量引用格式应为 $var 或 $var.prop（不支持函数或下标表达式）。";
            return null;
        }

        internal static bool TryParseBool(string raw, out bool value)
        {
            if (string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                return true;
            }
            if (string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase))
            {
                value = false;
                return true;
            }
            value = false;
            return false;
        }

        internal static bool TryParseInt(string raw, out long value)
        {
            return long.TryParse(
                raw,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out value);
        }

        internal static bool TryParseFloating(string raw, out double value)
        {
            if (!double.TryParse(
                raw,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out value))
            {
                return false;
            }
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                value = 0d;
                return false;
            }
            return true;
        }
    }

    internal sealed class TestPlanValidationReport
    {
        private const int MaximumErrors = 20;
        public List<TestPlanValidationError> Errors { get; } = new List<TestPlanValidationError>();
        public int TotalErrorCount { get; private set; }
        public bool Truncated => TotalErrorCount > Errors.Count;

        public string Message
        {
            get
            {
                var messages = new List<string>();
                foreach (TestPlanValidationError error in Errors) messages.Add(error.Message);
                if (Truncated) messages.Add("Only the first " + MaximumErrors + " of " + TotalErrorCount + " errors are shown.");
                return "Test Plan validation failed:" + Environment.NewLine + string.Join(Environment.NewLine, messages);
            }
        }

        public void Add(
            string caseId,
            string phase,
            int? stepIndex,
            string element,
            string message,
            int? lineNumber = null,
            int? linePosition = null,
            string suggestion = null)
        {
            Add(new TestPlanValidationError
            {
                CaseId = caseId,
                Phase = phase,
                StepIndex = stepIndex,
                Element = element,
                Message = message,
                LineNumber = lineNumber,
                LinePosition = linePosition,
                Suggestion = suggestion
            });
        }

        public void Add(TestPlanValidationError error)
        {
            TotalErrorCount++;
            if (Errors.Count < MaximumErrors) Errors.Add(error);
        }

        public JsonObject ToJson()
        {
            var output = new JsonObject();
            output.Add("ok", false);
            output.Add("errorKind", "TestPlanValidationError");
            output.Add("message", Message);
            var rows = new JsonArray();
            foreach (TestPlanValidationError error in Errors)
            {
                var row = new JsonObject();
                row.Add("caseId", error.CaseId);
                row.Add("phase", error.Phase);
                row.Add("stepIndex", JsonValue.FromObject(error.StepIndex));
                row.Add("element", error.Element);
                row.Add("message", error.Message);
                if (error.LineNumber.HasValue) row.Add("line", error.LineNumber.Value);
                if (error.LinePosition.HasValue) row.Add("column", error.LinePosition.Value);
                if (!string.IsNullOrEmpty(error.Suggestion)) row.Add("suggestion", error.Suggestion);
                rows.Add(row);
            }
            output.Add("errors", rows);
            output.Add("totalErrorCount", TotalErrorCount);
            output.Add("truncated", Truncated);
            return output;
        }
    }
}
