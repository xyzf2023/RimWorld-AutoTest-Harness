using System;
using System.Linq;
using System.Xml.Linq;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal static class TestPlanStepLookup
    {
        internal static JsonObject Search(string query, int limit)
        {
            if (string.IsNullOrWhiteSpace(query))
                throw new ArgumentException("query must not be empty.", nameof(query));
            var specs = TestPlanStepRegistry.Default.Registrations.Select(entry => entry.Spec);
            var exact = specs.FirstOrDefault(spec => string.Equals(spec.ElementName, query, StringComparison.OrdinalIgnoreCase));
            var output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "find-step");
            output.Add("query", query);
            if (query.IndexOf(',') >= 0)
            {
                var steps = new JsonArray();
                var notFound = new JsonArray();
                foreach (string part in query.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string name = part.Trim();
                    if (name.Length == 0) continue;
                    var spec = specs.FirstOrDefault(candidate =>
                        string.Equals(candidate.ElementName, name, StringComparison.OrdinalIgnoreCase));
                    if (spec == null) notFound.Add(new JsonString(name));
                    else steps.Add(Describe(spec));
                }
                output.Add("steps", steps);
                output.Add("notFound", notFound);
                return output;
            }
            if (exact != null)
            {
                output.Add("step", Describe(exact));
                return output;
            }

            var topicNames = TestPlanStepTopics.FindNames(query);
            var matches = specs.Where(spec => spec.ElementName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                              topicNames.Contains(spec.ElementName) ||
                                              (query == "断言" && spec.ElementName.StartsWith("Assert", StringComparison.Ordinal)))
                               .OrderBy(spec => spec.ElementName, StringComparer.Ordinal).ToList();
            var rows = new JsonArray();
            foreach (var spec in matches.Take(limit))
            {
                var row = new JsonObject();
                row.Add("name", spec.ElementName);
                row.Add("summary", spec.Summary);
                row.Add("headlessCompatible", spec.HeadlessCompatible);
                string path = TestPlanStepExamples.PathFor(spec.ElementName);
                if (path != null) row.Add("examplePath", path);
                rows.Add(row);
            }
            output.Add("total", matches.Count);
            output.Add("matches", rows);
            return output;
        }

        private static JsonObject Describe(ITestPlanStepSpec spec)
        {
            var step = new JsonObject();
            step.Add("name", spec.ElementName);
            step.Add("kind", spec.Kind.ToString());
            step.Add("summary", spec.Summary);
            step.Add("headlessCompatible", spec.HeadlessCompatible);
            var required = new JsonObject();
            var optional = new JsonObject();
            foreach (var attribute in spec.Attributes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                var group = attribute.Value.Required ? required : optional;
                group.Add(attribute.Key, attribute.Value.Type.ToString());
            }
            step.Add("required", required);
            step.Add("optional", optional);
            step.Add("resultPolicy", spec.ResultPolicy.ToString());
            if (spec.AllowedChildKind.HasValue)
            {
                var children = new JsonObject();
                children.Add("kind", spec.AllowedChildKind.Value.ToString());
                children.Add("min", spec.MinimumChildren);
                children.Add("max", spec.MaximumChildren);
                step.Add("children", children);
            }
            string document = TestPlanStepTopics.DocumentFor(spec.ElementName);
            if (document != null) step.Add("documentation", document);
            var example = TestPlanStepExamples.Find(spec.ElementName);
            if (example != null) step.Add("example", example);
            else step.Add("template", BuildTemplate(spec));
            return step;
        }

        private static string BuildTemplate(ITestPlanStepSpec spec)
        {
            // 没有已收录的真实片段时标明占位值；步骤的组合约束仍由计划校验器检查。
            var element = new XElement(spec.ElementName);
            foreach (var attribute in spec.Attributes.Where(pair => pair.Value.Required).OrderBy(pair => pair.Key, StringComparer.Ordinal))
                element.SetAttributeValue(attribute.Key, "TODO");
            if (spec.ResultPolicy == TestPlanResultPolicy.Required)
                element.SetAttributeValue("result", "value");
            if (spec.MinimumChildren > 0)
                element.Add(new XComment(" TODO 填入所需子节点 "));
            return element.ToString(SaveOptions.DisableFormatting);
        }
    }
}
