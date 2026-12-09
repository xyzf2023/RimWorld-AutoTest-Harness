namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    /// <summary>
    /// M3-A3 resource recovery is intentionally all-or-nothing. A Strong case may
    /// enter automatic owned-resource recovery only when the complete B2 effective
    /// mutation surface is exactly the SpawnThing-style resource surface:
    /// Thing/Map + CreatesHarnessOwned + DestroyCreatedResource. Any UI, Pawn,
    /// GameTime/GameState, World, external artifact, Unknown, or mixed recovery
    /// capability disables resource recovery for the whole case.
    /// </summary>
    internal static class ResourceRecoveryPolicy
    {
        public static bool CanRecover(TestPlanCaseIsolationAnalysis analysis)
        {
            if (analysis == null ||
                analysis.Requirement != IsolationRequirement.StrongIsolationRequired)
                return false;

            if (analysis.HasUnknown ||
                analysis.EffectiveResidueRisk == ResidueRisk.Unknown)
                return false;

            MutationDomain allowedDomains = MutationDomain.Thing | MutationDomain.Map;
            if ((analysis.EffectiveDomains & ~allowedDomains) != MutationDomain.None)
                return false;
            if ((analysis.EffectiveDomains & allowedDomains) == MutationDomain.None)
                return false;

            if (analysis.AvailableRecovery != RecoveryCapability.DestroyCreatedResource)
                return false;

            if (analysis.EffectiveResourceEffects != ResourceEffect.CreatesHarnessOwned)
                return false;

            if (!analysis.AllEffectiveMutationsHaveRecovery)
                return false;

            return analysis.EffectiveMutationNodeCount > 0;
        }
    }
}
