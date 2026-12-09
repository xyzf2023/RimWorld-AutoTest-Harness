using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    /// <summary>
    /// 解析 Test Plan XML 为原始模型树并保留元素行号；禁止 DTD 与外部实体解析。
    /// 支持在 TestCase 内使用 &lt;Matrix&gt;/&lt;Row&gt; 进行静态参数矩阵展开。
    /// </summary>
    internal static class TestPlanParser
    {
        private const int MaxMatrixRowsPerCase = 100;
        private static readonly Regex PlaceholderPattern = new Regex(@"\{\{([A-Za-z_][A-Za-z0-9_]*)\}\}", RegexOptions.Compiled);

        public static TestPlan Parse(string path)
        {
            string fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
            {
                throw new TestPlanException(
                    TestPlanErrorKind.ValidationError,
                    "Test Plan file does not exist: " + fullPath);
            }

            if (!string.Equals(Path.GetExtension(fullPath), ".xml", StringComparison.OrdinalIgnoreCase))
            {
                throw new TestPlanException(
                    TestPlanErrorKind.ValidationError,
                    "Test Plan file must have a .xml extension: " + fullPath);
            }

            return ParseInput(settings => XmlReader.Create(fullPath, settings), fullPath);
        }

        public static TestPlan ParseText(string xml, string source)
        {
            using (var input = new StringReader(xml))
                return ParseInput(settings => XmlReader.Create(input, settings), source);
        }

        private static TestPlan ParseInput(Func<XmlReaderSettings, XmlReader> createReader, string fullPath)
        {
            XDocument document;
            XmlReaderSettings settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                IgnoreWhitespace = true
            };

            try
            {
                using (XmlReader reader = createReader(settings))
                {
                    document = XDocument.Load(reader, LoadOptions.SetLineInfo);
                }
            }
            catch (XmlException ex)
            {
                throw new TestPlanException(
                    TestPlanErrorKind.ValidationError,
                    "Malformed Test Plan XML (line " + ex.LineNumber + ", column " + ex.LinePosition + "): " + ex.Message);
            }

            TestPlan plan = new TestPlan();
            plan.SourcePath = fullPath;

            XElement root = document.Root;
            if (root == null || root.Name.LocalName != "TestPlan")
            {
                throw new TestPlanException(
                    TestPlanErrorKind.ValidationError,
                    "Root element must be <TestPlan>.");
            }

            CollectLaunchMetadata(root, plan);
            plan.Version = GetAttributeValue(root, "version");
            XAttribute observeAttr = root.Attribute("observeFramePerformance");
            plan.ObserveFramePerformanceSpecified = observeAttr != null;
            if (plan.ObserveFramePerformanceSpecified &&
                !TestPlanValidator.TryParseBool(observeAttr.Value, out plan.ObserveFramePerformance))
            {
                AddError(plan, null, null, null, root.Name.LocalName,
                    "TestPlan attribute 'observeFramePerformance' must be true or false.",
                    root, "请将 observeFramePerformance 设为 true 或 false。");
            }
            plan.FramePerformanceBaseline = GetAttributeValue(root, "framePerformanceBaseline");

            foreach (XElement element in root.Elements())
            {
                if (element.Name.LocalName != "TestCase")
                {
                    AddError(plan, null, null, null, element.Name.LocalName,
                        "Unknown element under <TestPlan>: " + element.Name.LocalName,
                        element, "根节点 <TestPlan> 下只允许包含 <TestCase> 元素。");
                    continue;
                }

                ParseTestCaseWithMatrix(element, plan);
            }

            if (plan.Cases.Count == 0)
            {
                AddError(plan, null, null, null, root.Name.LocalName,
                    "TestPlan must contain at least one <TestCase>.",
                    root, "请在 <TestPlan> 内添加至少一个 <TestCase id=\"...\">。");
            }

            return plan;
        }

        private static void CollectLaunchMetadata(XElement root, TestPlan plan)
        {
            if (!string.IsNullOrEmpty(root.Name.NamespaceName))
                plan.UsesNamespaces = true;

            foreach (XElement element in root.Descendants())
            {
                if (!string.IsNullOrEmpty(element.Name.NamespaceName))
                    plan.UsesNamespaces = true;

                if (plan.VisualReadyAttributeValue != null)
                    continue;

                foreach (XAttribute attribute in element.Attributes())
                {
                    if (Regex.IsMatch(attribute.Value, @"^\$[^.]+\.visualReady$"))
                    {
                        plan.VisualReadyElementName = element.Name.LocalName;
                        plan.VisualReadyAttributeValue = attribute.Value;
                        break;
                    }
                }
            }
        }

        private static void ParseTestCaseWithMatrix(XElement element, TestPlan plan)
        {
            string baseId = GetAttributeValue(element, "id");
            List<XElement> matrixElements = new List<XElement>();
            foreach (XElement child in element.Elements())
            {
                if (child.Name.LocalName == "Matrix")
                {
                    matrixElements.Add(child);
                }
            }

            if (matrixElements.Count == 0)
            {
                plan.Cases.Add(ParseTestCase(element, plan, baseId, null));
                return;
            }

            if (matrixElements.Count > 1)
            {
                AddError(plan, baseId, "Matrix", null, "Matrix",
                    "TestCase '" + baseId + "' may contain at most one <Matrix> element.",
                    matrixElements[1], "请将所有参数组合并入同一个 <Matrix> 元素内。");
            }

            List<Dictionary<string, string>> rows = ParseMatrixRows(matrixElements[0], baseId, plan);
            if (rows.Count == 0)
            {
                // 即使矩阵无效也解析一次用例主体，便于一次性暴露其他语法错误。
                plan.Cases.Add(ParseTestCase(element, plan, baseId, null));
                return;
            }

            foreach (Dictionary<string, string> row in rows)
            {
                string rowName = row["name"];
                string expandedId = string.IsNullOrWhiteSpace(baseId) ? rowName : baseId + "[" + rowName + "]";
                plan.Cases.Add(ParseTestCase(element, plan, expandedId, row));
            }
        }

        private static List<Dictionary<string, string>> ParseMatrixRows(XElement matrixElement, string caseId, TestPlan plan)
        {
            List<Dictionary<string, string>> rows = new List<Dictionary<string, string>>();
            HashSet<string> rowNames = new HashSet<string>(StringComparer.Ordinal);

            foreach (XNode node in matrixElement.Nodes())
            {
                if (node is XText text && !string.IsNullOrWhiteSpace(text.Value))
                {
                    AddError(plan, caseId, "Matrix", null, "Matrix",
                        "Text content is not allowed inside <Matrix>.",
                        matrixElement, "请在 <Matrix> 内使用 <Row name=\"...\" ... /> 定义参数行。");
                    continue;
                }

                XElement child = node as XElement;
                if (child == null) continue;

                if (child.Name.LocalName != "Row")
                {
                    AddError(plan, caseId, "Matrix", null, child.Name.LocalName,
                        "Unknown element <" + child.Name.LocalName + "> inside <Matrix>.",
                        child, "<Matrix> 内只允许包含 <Row name=\"...\" ... /> 元素。");
                    continue;
                }

                if (child.HasElements || !string.IsNullOrWhiteSpace(child.Value))
                {
                    AddError(plan, caseId, "Matrix", null, "Row",
                        "<Row> inside <Matrix> must be an empty element with attributes only.",
                        child, "请仅通过 <Row> 的属性传递矩阵参数。");
                }

                string rowName = GetAttributeValue(child, "name");
                if (string.IsNullOrWhiteSpace(rowName))
                {
                    AddError(plan, caseId, "Matrix", null, "Row",
                        "<Row> inside <Matrix> requires a non-empty 'name' attribute.",
                        child, "请为每条 <Row> 指定唯一的 name 属性，例如 <Row name=\"case1\" ... />。");
                    continue;
                }

                if (!rowNames.Add(rowName))
                {
                    AddError(plan, caseId, "Matrix", null, "Row",
                        "Duplicate <Matrix> Row name '" + rowName + "' in TestCase '" + caseId + "'.",
                        child, "请确保同一 <Matrix> 内每条 <Row> 的 name 唯一。");
                    continue;
                }

                if (rows.Count >= MaxMatrixRowsPerCase)
                {
                    AddError(plan, caseId, "Matrix", null, "Matrix",
                        "<Matrix> in TestCase '" + caseId + "' exceeds maximum of " + MaxMatrixRowsPerCase + " rows.",
                        child, "请拆分测试用例，将单个 <Matrix> 的行数控制在 " + MaxMatrixRowsPerCase + " 行以内。");
                    break;
                }

                var row = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (XAttribute attr in child.Attributes())
                {
                    row[attr.Name.LocalName] = attr.Value;
                }
                rows.Add(row);
            }

            if (rows.Count == 0)
            {
                AddError(plan, caseId, "Matrix", null, "Matrix",
                    "<Matrix> in TestCase '" + caseId + "' must contain at least one valid <Row>.",
                    matrixElement, "请在 <Matrix> 中添加至少一条 <Row name=\"...\" ... />。");
            }

            return rows;
        }

        private static TestCaseModel ParseTestCase(
            XElement element, TestPlan plan, string caseId, Dictionary<string, string> matrixRow)
        {
            TestCaseModel testCase = new TestCaseModel();
            testCase.Id = caseId;
            CopyLineInfo(element, out testCase.LineNumber, out testCase.LinePosition);

            foreach (XElement phaseElement in element.Elements())
            {
                if (phaseElement.Name.LocalName == "Matrix")
                {
                    continue;
                }

                List<TestStepModel> target = null;
                TestPlanPhase phase;
                switch (phaseElement.Name.LocalName)
                {
                    case "Arrange":
                        target = testCase.Arrange;
                        phase = TestPlanPhase.Arrange;
                        break;
                    case "Act":
                        target = testCase.Act;
                        phase = TestPlanPhase.Act;
                        break;
                    case "Assert":
                        target = testCase.Assert;
                        phase = TestPlanPhase.Assert;
                        break;
                    case "Cleanup":
                        target = testCase.Cleanup;
                        phase = TestPlanPhase.Cleanup;
                        break;
                    default:
                        AddError(plan, testCase.Id, phaseElement.Name.LocalName, null, phaseElement.Name.LocalName,
                            "Unknown phase element <" + phaseElement.Name.LocalName + "> in TestCase '" + testCase.Id + "'.",
                            phaseElement, "TestCase 下只允许 Arrange、Act、Assert、Cleanup 或 Matrix 节点。");
                        continue;
                }

                foreach (XElement stepElement in phaseElement.Elements())
                {
                    target.Add(ParseStep(stepElement, phase, plan, testCase.Id, target.Count + 1, matrixRow));
                }
            }

            return testCase;
        }

        private static TestStepModel ParseStep(
            XElement element,
            TestPlanPhase phase,
            TestPlan plan,
            string caseId,
            int stepIndex,
            Dictionary<string, string> matrixRow,
            int depth = 1)
        {
            // 进程内入口接收外部 XML，限制递归深度，避免畸形嵌套耗尽宿主栈。
            if (depth > 128)
                throw new TestPlanException(TestPlanErrorKind.ValidationError, "Test Plan step nesting exceeds 128 levels.");

            TestStepModel step = new TestStepModel();
            step.ElementName = element.Name.LocalName;
            step.Phase = phase;
            CopyLineInfo(element, out step.LineNumber, out step.LinePosition);

            foreach (XAttribute attribute in element.Attributes())
            {
                string rawValue = attribute.Value;
                if (matrixRow != null && rawValue.IndexOf("{{", StringComparison.Ordinal) >= 0)
                {
                    rawValue = ExpandMatrixPlaceholders(rawValue, matrixRow, plan, caseId, phase, stepIndex, element, attribute.Name.LocalName);
                }
                else if (matrixRow == null && PlaceholderPattern.IsMatch(rawValue))
                {
                    AddError(plan, caseId, phase.ToString(), stepIndex, element.Name.LocalName,
                        "Matrix placeholder found in attribute '" + attribute.Name.LocalName + "' on <" + element.Name.LocalName +
                        "> without a <Matrix> definition in TestCase '" + caseId + "'.",
                        element, "请在当前 <TestCase> 下添加 <Matrix><Row ... /></Matrix>，或移除 {{...}} 占位符。");
                }
                step.Attributes[attribute.Name.LocalName] = rawValue;
            }

            foreach (XNode child in element.Nodes())
            {
                if (child is XElement childElement)
                {
                    step.Children.Add(ParseStep(childElement, phase, plan, caseId, stepIndex, matrixRow, depth + 1));
                }
                else if (child is XText textNode)
                {
                    if (!string.IsNullOrWhiteSpace(textNode.Value))
                    {
                        AddError(plan, caseId, phase.ToString(), stepIndex, element.Name.LocalName,
                            "Text content is not allowed inside <" + element.Name.LocalName + ">.",
                            element, "步骤参数应通过 XML 属性传入，不要在标签内直接写文本。");
                    }
                }
            }

            return step;
        }

        private static string ExpandMatrixPlaceholders(
            string rawValue,
            Dictionary<string, string> matrixRow,
            TestPlan plan,
            string caseId,
            TestPlanPhase phase,
            int stepIndex,
            XElement element,
            string attributeName)
        {
            return PlaceholderPattern.Replace(rawValue, match =>
            {
                string key = match.Groups[1].Value;
                string replacement;
                if (matrixRow.TryGetValue(key, out replacement))
                {
                    return replacement;
                }

                AddError(plan, caseId, phase.ToString(), stepIndex, element.Name.LocalName,
                    "Undefined matrix placeholder '{{" + key + "}}' in attribute '" + attributeName +
                    "' on <" + element.Name.LocalName + "> in TestCase '" + caseId + "'.",
                    element, "请在 <Matrix> 的对应 <Row> 中补充属性 " + key + "=\"...\"。");
                return match.Value;
            });
        }

        private static string GetAttributeValue(XElement element, string name)
        {
            XAttribute attribute = element.Attribute(name);
            return attribute == null ? string.Empty : attribute.Value;
        }

        private static void CopyLineInfo(XObject node, out int? lineNumber, out int? linePosition)
        {
            IXmlLineInfo info = node as IXmlLineInfo;
            if (info != null && info.HasLineInfo())
            {
                lineNumber = info.LineNumber;
                linePosition = info.LinePosition;
            }
            else
            {
                lineNumber = null;
                linePosition = null;
            }
        }

        private static void AddError(
            TestPlan plan,
            string caseId,
            string phase,
            int? stepIndex,
            string element,
            string message,
            XObject sourceNode = null,
            string suggestion = null)
        {
            int? lineNumber;
            int? linePosition;
            CopyLineInfo(sourceNode, out lineNumber, out linePosition);
            plan.ValidationErrors.Add(new TestPlanValidationError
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
    }
}
