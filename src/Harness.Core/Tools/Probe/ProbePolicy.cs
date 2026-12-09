using System.Collections.Generic;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    /// <summary>
    /// Parsed, immutable Probe policy. A policy with zero Allow rules authorizes
    /// nothing (deny-by-default). The SHA-256 of the source file is retained for
    /// downstream Runtime evidence; it is computed once at load and never
    /// recomputed for the life of the RimWorld process.
    /// </summary>
    internal sealed class ProbePolicy
    {
        public string Version;
        public string Id;
        public string Sha256;
        public List<ProbePolicyRule> Rules = new List<ProbePolicyRule>();
    }
}
