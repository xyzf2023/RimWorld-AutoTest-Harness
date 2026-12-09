using System;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    /// <summary>
    /// Single source of truth for the v1 probe path grammar. Shared by the
    /// request validator (ProbeTool) and the policy loader (ProbePolicyLoader)
    /// so a malformed rule path and a malformed request path fail identically.
    /// The grammar allows only dot-separated ordinary identifiers, no method
    /// calls, indexers, null-conditional, string indexers, wildcards, or
    /// relative segments.
    /// </summary>
    internal static class ProbePathGrammar
    {
        public static bool IsValidPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length > ProbeLimits.MaxPathLength)
            {
                return false;
            }

            if (path.IndexOf('(') >= 0 || path.IndexOf(')') >= 0) return false; // method call
            if (path.IndexOf('[') >= 0 || path.IndexOf(']') >= 0) return false; // indexer
            if (path.IndexOf('?') >= 0) return false;                          // null-conditional
            if (path.IndexOf('"') >= 0) return false;                          // string indexer
            if (string.Equals(path, "*", StringComparison.Ordinal) ||
                string.Equals(path, "**", StringComparison.Ordinal)) return false;
            if (path.IndexOf('*') >= 0) return false;                          // wildcard
            if (path.IndexOf("..", StringComparison.Ordinal) >= 0) return false; // a..b
            if (path[0] == '.') return false;                                  // .foo
            if (path[path.Length - 1] == '.') return false;                    // foo.

            string[] segments = path.Split('.');
            if (segments.Length > ProbeLimits.MaxPathSegments)
            {
                return false;
            }

            foreach (string segment in segments)
            {
                if (!ProbeLimits.IsValidSegment(segment))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
