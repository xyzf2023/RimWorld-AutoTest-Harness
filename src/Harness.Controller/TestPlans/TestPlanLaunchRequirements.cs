using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal sealed class TestPlanLaunchRecommendation
    {
        public string RecommendedLaunchMode { get; }
        public string GraphicsRequirement { get; }

        public TestPlanLaunchRecommendation(string requirement)
        {
            GraphicsRequirement = requirement ?? "";
            RecommendedLaunchMode = GraphicsRequirement.Length == 0 ? "Headless" : "NoWindow";
        }
    }

    internal static class TestPlanLaunchRequirements
    {
        private static readonly Regex VisualReadyReference = new Regex(@"\A\$[^.]+\.visualReady\z", RegexOptions.CultureInvariant);

        public static TestPlanLaunchRecommendation Evaluate(TestPlan plan, string headlessProbePolicies)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            Dictionary<string, HashSet<string>> roots = ReadPolicies(headlessProbePolicies);
            if (plan.ObserveFramePerformanceSpecified && plan.ObserveFramePerformance)
                return new TestPlanLaunchRecommendation("TestPlan enables frame performance observation.");
            if (!plan.ObserveFramePerformanceSpecified && !string.IsNullOrWhiteSpace(plan.FramePerformanceBaseline))
                return new TestPlanLaunchRecommendation("TestPlan requests frame performance baseline comparison.");
            if (plan.UsesNamespaces)
                return new TestPlanLaunchRecommendation("TestPlan uses an XML namespace.");

            TestPlanStepRegistry registry = TestPlanStepRegistry.Default;
            foreach (TestCaseModel testCase in plan.Cases)
            {
                foreach (TestPlanPhase phase in new[] { TestPlanPhase.Arrange, TestPlanPhase.Act, TestPlanPhase.Assert, TestPlanPhase.Cleanup })
                {
                    foreach (TestStepModel step in testCase.GetPhase(phase))
                    {
                        string requirement = EvaluateStep(step, roots, registry);
                        if (requirement != null) return new TestPlanLaunchRecommendation(requirement);
                    }
                }
            }
            return new TestPlanLaunchRecommendation("");
        }

        private static string EvaluateStep(TestStepModel step, Dictionary<string, HashSet<string>> roots, TestPlanStepRegistry registry)
        {
            foreach (string value in step.Attributes.Values)
            {
                if (VisualReadyReference.IsMatch(value))
                    return "TestPlan element <" + step.ElementName + "> reads visual readiness from '" + value + "'.";
            }
            if (!registry.TryGet(step.ElementName, out TestPlanStepRegistration registration) || !registration.Spec.HeadlessCompatible)
                return "TestPlan element <" + step.ElementName + "> has no Headless compatibility classification.";
            if (step.ElementName == "ReadProbe" || step.ElementName == "ProbeEquals")
            {
                step.Attributes.TryGetValue("policy", out string policy);
                step.Attributes.TryGetValue("root", out string root);
                if (policy == null || root == null || !roots.TryGetValue(policy, out HashSet<string> allowed) || !allowed.Contains(root))
                    return "TestPlan element <" + step.ElementName + "> uses a probe entry (policy '" + policy + "', root '" + root + "') whose Headless compatibility has not been established.";
            }
            foreach (TestStepModel child in step.Children)
            {
                string requirement = EvaluateStep(child, roots, registry);
                if (requirement != null) return requirement;
            }
            return null;
        }

        private static Dictionary<string, HashSet<string>> ReadPolicies(string input)
        {
            var roots = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
            {
                ["Core"] = new HashSet<string>(new[] { "pawn", "thing", "comp" }, StringComparer.Ordinal)
            };
            if (string.IsNullOrEmpty(input)) return roots;
            string trimmed = input.TrimStart();
            bool inline = trimmed.StartsWith("{", StringComparison.Ordinal) || trimmed.StartsWith("[", StringComparison.Ordinal);
            if (!inline)
            {
                if ((File.GetAttributes(input) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new TestPlanException(TestPlanErrorKind.ValidationError, "Expected a regular Headless Probe policy declaration: " + input);
                AssertRegularDirectoryAncestors(Path.GetDirectoryName(Path.GetFullPath(input)));
            }
            string source = inline ? input : File.ReadAllText(input);
            JsonObject declaration;
            try { declaration = JsonValue.Parse(source, 4) as JsonObject; }
            catch (FormatException ex) { throw new TestPlanException(TestPlanErrorKind.ValidationError, "Invalid Headless Probe policy declaration: " + ex.Message); }
            if (declaration == null || declaration.FirstDuplicateName() != null)
                throw new TestPlanException(TestPlanErrorKind.ValidationError, "Expected a Probe policy id to root list mapping with unique ids.");
            string directory = inline ? null : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(input)), "ProbePolicies");
            HashSet<string> policyIds = inline ? null : ReadPolicyIds(directory);
            var validRoots = new HashSet<string>(new[] { "pawn", "thing", "comp", "game_component", "world_component" }, StringComparer.Ordinal);
            var declarationIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, JsonValue> item in declaration.Members)
            {
                var values = item.Value as JsonArray;
                if (!Regex.IsMatch(item.Key, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant) ||
                    string.Equals(item.Key, "Core", StringComparison.OrdinalIgnoreCase) || !declarationIds.Add(item.Key) || values == null || values.Count == 0 ||
                    (policyIds != null && !policyIds.Contains(item.Key)))
                    throw new TestPlanException(TestPlanErrorKind.ValidationError, "Expected a profile Probe policy id and a nonempty root list for '" + item.Key + "'.");
                var allowed = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < values.Count; i++)
                {
                    if (!values[i].IsString || !validRoots.Contains(values[i].AsString()))
                        throw new TestPlanException(TestPlanErrorKind.ValidationError, "Invalid Headless Probe root for '" + item.Key + "'.");
                    allowed.Add(values[i].AsString());
                }
                roots.Add(item.Key, allowed);
            }
            return roots;
        }

        private static void AssertRegularDirectoryAncestors(string path)
        {
            for (DirectoryInfo directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new TestPlanException(TestPlanErrorKind.ValidationError, "Expected a regular directory: " + directory.FullName);
        }

        private static HashSet<string> ReadPolicyIds(string directory)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (!Directory.Exists(directory))
            {
                if (File.Exists(directory))
                    throw new TestPlanException(TestPlanErrorKind.ValidationError, "Expected a Probe policy directory: " + directory);
                return ids;
            }
            AssertRegularDirectoryAncestors(directory);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in Directory.GetFileSystemEntries(directory))
            {
                string name = Path.GetFileName(path);
                if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                    !Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\.xml\z", RegexOptions.CultureInvariant) ||
                    string.Equals(name, "Core.xml", StringComparison.OrdinalIgnoreCase) || !names.Add(name))
                    throw new TestPlanException(TestPlanErrorKind.ValidationError, "Expected a regular, uniquely named profile Probe policy: " + path);
                ids.Add(Path.GetFileNameWithoutExtension(name));
            }
            return ids;
        }
    }
}
