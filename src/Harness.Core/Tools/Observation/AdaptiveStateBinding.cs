using System;
using System.Collections.Generic;
using System.Linq;

namespace RimWorldAutoTestHarness.Tools.Observation
{
    /// <summary>
    /// Ranks already-safe/readable snapshot rows and emits a non-authoritative
    /// candidate binding. A unique top score may be recommended for onboarding,
    /// but formal tests must still promote it to a fixed Probe policy binding.
    /// </summary>
    internal static class AdaptiveStateBinding
    {
        public static object Attach(object snapshot, string query)
        {
            Dictionary<string, object> root = snapshot as Dictionary<string, object>;
            if (root == null || !IsSuccess(root)) return snapshot;

            string normalizedQuery = (query ?? string.Empty).Trim();
            if (normalizedQuery.Length == 0)
            {
                root["bindingStatus"] = "NotRequested";
                root["recommendedBinding"] = null;
                return root;
            }

            List<object> entries = root.ContainsKey("entries") ? root["entries"] as List<object> : null;
            if (entries == null)
            {
                root["bindingStatus"] = "NoReadableCandidate";
                root["recommendedBinding"] = null;
                return root;
            }

            List<Dictionary<string, object>> readable = entries
                .OfType<Dictionary<string, object>>()
                .Where(row => Text(row, "state") == "Readable" && Score(row) > 0)
                .OrderByDescending(Score)
                .ThenBy(row => Text(row, "type"), StringComparer.Ordinal)
                .ThenBy(row => Text(row, "path"), StringComparer.Ordinal)
                .ToList();

            if (readable.Count == 0)
            {
                root["bindingStatus"] = "NoReadableCandidate";
                root["recommendedBinding"] = null;
                root["topScore"] = 0;
                root["topCandidateCount"] = 0;
                return root;
            }

            int topScore = Score(readable[0]);
            List<Dictionary<string, object>> top = readable
                .Where(row => Score(row) == topScore)
                .ToList();
            root["topScore"] = topScore;
            root["topCandidateCount"] = top.Count;

            if (top.Count != 1)
            {
                root["bindingStatus"] = "AmbiguousCandidate";
                root["recommendedBinding"] = null;
                root["topCandidates"] = top.Take(8).Select(ToBinding).Cast<object>().ToList();
                return root;
            }

            root["bindingStatus"] = "UniqueCandidate";
            root["recommendedBinding"] = ToBinding(top[0]);
            return root;
        }

        private static Dictionary<string, object> ToBinding(Dictionary<string, object> row)
        {
            Dictionary<string, object> binding = new Dictionary<string, object>();
            Copy(row, binding, "scope");
            Copy(row, binding, "type");
            Copy(row, binding, "path");
            Copy(row, binding, "memberKind");
            Copy(row, binding, "memberType");
            Copy(row, binding, "valueKind");
            Copy(row, binding, "value");
            Copy(row, binding, "safety");
            Copy(row, binding, "relevanceScore");
            binding["authoritative"] = false;
            binding["formalProbeRequired"] = true;
            return binding;
        }

        private static bool IsSuccess(Dictionary<string, object> root)
        {
            object value;
            return root.TryGetValue("success", out value) && value is bool && (bool)value;
        }

        private static int Score(Dictionary<string, object> row)
        {
            object value;
            if (!row.TryGetValue("relevanceScore", out value) || value == null) return 0;
            try { return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        private static string Text(Dictionary<string, object> row, string key)
        {
            object value;
            if (!row.TryGetValue(key, out value) || value == null) return string.Empty;
            return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        }

        private static void Copy(Dictionary<string, object> source, Dictionary<string, object> target, string key)
        {
            object value;
            target[key] = source.TryGetValue(key, out value) ? value : null;
        }
    }
}