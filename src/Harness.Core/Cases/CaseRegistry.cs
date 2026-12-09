using System;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace RimWorldAutoTestHarness.Cases
{
    internal sealed class CaseRegistry
    {
        private readonly Dictionary<string, IAutoTestCase> cases;

        private CaseRegistry(Dictionary<string, IAutoTestCase> cases)
        {
            this.cases = cases;
        }

        public static CaseRegistry Discover()
        {
            Dictionary<string, IAutoTestCase> discovered =
                new Dictionary<string, IAutoTestCase>(StringComparer.OrdinalIgnoreCase);

            List<Type> types = typeof(IAutoTestCase).AllAssignableOfNonAbstract()
                .OrderBy(type => type.FullName, StringComparer.Ordinal)
                .ToList();

            foreach (Type type in types)
            {
                IAutoTestCase testCase;
                try
                {
                    testCase = (IAutoTestCase)Activator.CreateInstance(type);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        "Failed to instantiate AutoTest case type " + type.FullName + ".", ex);
                }

                if (testCase == null)
                {
                    throw new InvalidOperationException(
                        "AutoTest case type " + type.FullName + " instantiated to null.");
                }

                if (string.IsNullOrWhiteSpace(testCase.Id))
                {
                    throw new InvalidOperationException(
                        "AutoTest case type " + type.FullName + " has an empty Id.");
                }

                if (testCase.TimeoutSeconds <= 0)
                {
                    throw new InvalidOperationException(
                        "AutoTest case '" + testCase.Id + "' has a non-positive TimeoutSeconds value.");
                }

                IAutoTestCase existing;
                if (discovered.TryGetValue(testCase.Id, out existing))
                {
                    throw new InvalidOperationException(
                        "Duplicate AutoTest Case ID '" + testCase.Id + "'. Types: " +
                        existing.GetType().FullName + " and " + type.FullName + ".");
                }

                discovered.Add(testCase.Id, testCase);
            }

            return new CaseRegistry(discovered);
        }

        public IReadOnlyList<IAutoTestCase> Select(string mode, IList<string> requestedCaseIds)
        {
            if (string.Equals(mode, "all", StringComparison.OrdinalIgnoreCase))
            {
                List<IAutoTestCase> all = cases.Values
                    .Where(testCase => !(testCase is IExplicitOnlyAutoTestCase))
                    .OrderBy(testCase => testCase.Id, StringComparer.Ordinal)
                    .ToList();

                if (all.Count == 0)
                {
                    throw new InvalidOperationException("AutoTest discovery returned zero runnable cases. Zero-case runs cannot succeed.");
                }

                return all;
            }

            List<IAutoTestCase> selected = new List<IAutoTestCase>();
            foreach (string caseId in requestedCaseIds)
            {
                IAutoTestCase testCase;
                if (!cases.TryGetValue(caseId, out testCase))
                {
                    throw new InvalidOperationException("Requested AutoTest Case ID was not discovered: " + caseId);
                }

                selected.Add(testCase);
            }

            if (selected.Count == 0)
            {
                throw new InvalidOperationException("AutoTest request matched zero cases. Zero-case runs cannot succeed.");
            }

            return selected;
        }

        public int Count
        {
            get { return cases.Count; }
        }
    }
}
