using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    /// <summary>
    /// Parses the Test Plan XML into a raw model tree. Security: DTD and
    /// external entities are prohibited; no resolver is attached.
    /// </summary>
    internal static class TestPlanParser
    {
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
            XmlDocument document = new XmlDocument();
            document.XmlResolver = null;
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
                    document.Load(reader);
                }
            }
            catch (XmlException ex)
            {
                throw new TestPlanException(
                    TestPlanErrorKind.ValidationError,
                    "Malformed Test Plan XML: " + ex.Message);
            }

            TestPlan plan = new TestPlan();
            plan.SourcePath = fullPath;

            XmlElement root = document.DocumentElement;
            if (root == null || root.Name != "TestPlan")
            {
                throw new TestPlanException(
                    TestPlanErrorKind.ValidationError,
                    "Root element must be <TestPlan>.");
            }

            CollectLaunchMetadata(root, plan);
            plan.Version = root.GetAttribute("version");
            plan.ObserveFramePerformanceSpecified = root.HasAttribute("observeFramePerformance");
            if (plan.ObserveFramePerformanceSpecified &&
                !TestPlanValidator.TryParseBool(root.GetAttribute("observeFramePerformance"), out plan.ObserveFramePerformance))
            {
                AddError(plan, null, null, null, root.Name,
                    "TestPlan attribute 'observeFramePerformance' must be true or false.");
            }
            plan.FramePerformanceBaseline = root.GetAttribute("framePerformanceBaseline");

            foreach (XmlNode child in root.ChildNodes)
            {
                if (child.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                XmlElement element = (XmlElement)child;
                if (element.Name != "TestCase")
                {
                    AddError(plan, null, null, null, element.Name,
                        "Unknown element under <TestPlan>: " + element.Name);
                    continue;
                }

                plan.Cases.Add(ParseTestCase(element, plan));
            }

            if (plan.Cases.Count == 0)
            {
                AddError(plan, null, null, null, root.Name,
                    "TestPlan must contain at least one <TestCase>.");
            }

            return plan;
        }

        private static void CollectLaunchMetadata(XmlElement root, TestPlan plan)
        {
            plan.UsesNamespaces = !string.IsNullOrEmpty(root.NamespaceURI);
            foreach (XmlNode node in root.SelectNodes(".//*"))
            {
                XmlElement element = (XmlElement)node;
                if (!string.IsNullOrEmpty(element.NamespaceURI))
                    plan.UsesNamespaces = true;

                if (plan.VisualReadyAttributeValue != null)
                    continue;

                foreach (XmlAttribute attribute in element.Attributes)
                {
                    if (Regex.IsMatch(attribute.Value, @"^\$[^.]+\.visualReady$"))
                    {
                        plan.VisualReadyElementName = element.Name;
                        plan.VisualReadyAttributeValue = attribute.Value;
                        break;
                    }
                }
            }
        }

        private static TestCaseModel ParseTestCase(XmlElement element, TestPlan plan)
        {
            TestCaseModel testCase = new TestCaseModel();
            testCase.Id = element.GetAttribute("id");

            foreach (XmlNode child in element.ChildNodes)
            {
                if (child.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                XmlElement phaseElement = (XmlElement)child;
                List<TestStepModel> target = null;
                TestPlanPhase phase;
                switch (phaseElement.Name)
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
                        AddError(plan, testCase.Id, phaseElement.Name, null, phaseElement.Name,
                            "Unknown phase element <" + phaseElement.Name + "> in TestCase '" + testCase.Id + "'.");
                        continue;
                }

                foreach (XmlNode stepNode in phaseElement.ChildNodes)
                {
                    if (stepNode.NodeType != XmlNodeType.Element)
                    {
                        continue;
                    }

                    target.Add(ParseStep((XmlElement)stepNode, phase, plan, testCase.Id, target.Count + 1));
                }
            }

            return testCase;
        }

        private static TestStepModel ParseStep(
            XmlElement element, TestPlanPhase phase, TestPlan plan, string caseId, int stepIndex, int depth = 1)
        {
            // 进程内入口接收外部 XML，限制递归深度，避免畸形嵌套耗尽宿主栈。
            if (depth > 128)
                throw new TestPlanException(TestPlanErrorKind.ValidationError, "Test Plan step nesting exceeds 128 levels.");
            TestStepModel step = new TestStepModel();
            step.ElementName = element.Name;
            step.Phase = phase;

            foreach (XmlAttribute attribute in element.Attributes)
            {
                step.Attributes[attribute.Name] = attribute.Value;
            }

            foreach (XmlNode child in element.ChildNodes)
            {
                if (child.NodeType == XmlNodeType.Element)
                {
                    step.Children.Add(ParseStep((XmlElement)child, phase, plan, caseId, stepIndex, depth + 1));
                }
                else if (child.NodeType == XmlNodeType.Text ||
                         child.NodeType == XmlNodeType.CDATA ||
                         child.NodeType == XmlNodeType.SignificantWhitespace)
                {
                    if (!string.IsNullOrWhiteSpace(child.Value))
                    {
                        AddError(plan, caseId, phase.ToString(), stepIndex, element.Name,
                            "Text content is not allowed inside <" + element.Name + ">.");
                    }
                }
            }

            return step;
        }

        private static void AddError(
            TestPlan plan, string caseId, string phase, int? stepIndex, string element, string message)
        {
            plan.ValidationErrors.Add(new TestPlanValidationError
            {
                CaseId = caseId,
                Phase = phase,
                StepIndex = stepIndex,
                Element = element,
                Message = message
            });
        }
    }
}
