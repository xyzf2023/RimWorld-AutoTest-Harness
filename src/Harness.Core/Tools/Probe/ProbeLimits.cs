using System.Text.RegularExpressions;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    internal static class ProbeLimits
    {
        public const int MaxPathLength = 512;
        public const int MaxPathSegments = 8;
        public const int MaxTypeNameLength = 512;
        public const int MaxStringLength = 2048;
        public const int MaxErrorProvenanceLength = 512;
        public const int MaxCollectionElements = 64;
        public const int MaxPayloadBytes = 64 * 1024;
        public const int MaxPolicyIdLength = 64;

        public static readonly Regex PolicyIdPattern = new Regex(
            @"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$",
            RegexOptions.Compiled);

        public static readonly Regex SegmentPattern = new Regex(
            @"^[A-Za-z_][A-Za-z0-9_]*$",
            RegexOptions.Compiled);

        public static bool IsValidPolicyId(string policyId)
        {
            return !string.IsNullOrEmpty(policyId) && PolicyIdPattern.IsMatch(policyId);
        }

        public static bool IsValidSegment(string segment)
        {
            return !string.IsNullOrEmpty(segment) && SegmentPattern.IsMatch(segment);
        }
    }
}
