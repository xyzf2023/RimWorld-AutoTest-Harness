using System;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    /// <summary>
    /// v1 CLR full-name grammar shared by direct Probe requests and policy rules.
    /// It intentionally matches the Controller TestPlan TypeLiteral grammar:
    /// dot-separated ordinary identifiers only. Wildcards, assembly-qualified
    /// names, generics, nested-type syntax, paths and expressions are not part of
    /// the v1 public surface.
    /// </summary>
    internal static class ProbeTypeGrammar
    {
        public static bool IsValidTypeFullName(string typeName)
        {
            if (string.IsNullOrEmpty(typeName) || typeName.Length > ProbeLimits.MaxTypeNameLength)
            {
                return false;
            }

            if (typeName.IndexOf('*') >= 0 || typeName.IndexOfAny(new[] { '\\', '/', ':', ',', '[', ']', '+', '`' }) >= 0)
            {
                return false;
            }

            string[] segments = typeName.Split('.');
            if (segments.Length == 0)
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
