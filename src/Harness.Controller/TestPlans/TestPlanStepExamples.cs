using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Xml;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal static class TestPlanStepExamples
    {
        private const string ResourcePrefix = "HarnessExamples/";
        private static readonly Dictionary<string, Example> Examples = LoadExamples();

        public static JsonObject Find(string elementName)
        {
            Example example;
            if (elementName == null || !Examples.TryGetValue(elementName, out example))
            {
                return null;
            }

            var result = new JsonObject();
            result.Add("path", example.Path);
            result.Add("xml", example.Xml);
            return result;
        }

        public static string PathFor(string elementName)
        {
            Example example;
            return elementName != null && Examples.TryGetValue(elementName, out example)
                ? example.Path : null;
        }

        private static Dictionary<string, Example> LoadExamples()
        {
            var examples = new Dictionary<string, Example>(StringComparer.Ordinal);
            Assembly assembly = typeof(TestPlanStepExamples).Assembly;
            string[] names = assembly.GetManifestResourceNames();
            Array.Sort(names, StringComparer.Ordinal);

            foreach (string name in names)
            {
                if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                string path = name.Substring(ResourcePrefix.Length);
                using (Stream stream = assembly.GetManifestResourceStream(name))
                using (XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    IgnoreComments = true,
                    IgnoreWhitespace = true
                }))
                {
                    var document = new XmlDocument { XmlResolver = null };
                    document.Load(reader);
                    XmlNodeList phases = document.SelectNodes("/TestPlan/TestCase/Arrange | /TestPlan/TestCase/Act | /TestPlan/TestCase/Assert | /TestPlan/TestCase/Cleanup");
                    foreach (XmlNode phase in phases)
                    {
                        foreach (XmlNode node in phase.ChildNodes)
                        {
                            AddElementAndChildren(node, path, examples);
                        }
                    }
                }
            }

            return examples;
        }

        private static void AddElementAndChildren(XmlNode node, string path, Dictionary<string, Example> examples)
        {
            if (node.NodeType != XmlNodeType.Element)
            {
                return;
            }

            string xml = node.OuterXml;
            Example current;
            // 保留最短的完整片段；长度相同时沿用先出现的示例。
            if (!examples.TryGetValue(node.Name, out current) || xml.Length < current.Xml.Length)
            {
                examples[node.Name] = new Example(path, xml);
            }

            foreach (XmlNode child in node.ChildNodes)
            {
                AddElementAndChildren(child, path, examples);
            }
        }

        private sealed class Example
        {
            public readonly string Path;
            public readonly string Xml;

            public Example(string path, string xml)
            {
                Path = path;
                Xml = xml;
            }
        }
    }
}
