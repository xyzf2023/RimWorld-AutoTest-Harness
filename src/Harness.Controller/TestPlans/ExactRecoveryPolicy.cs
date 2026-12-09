namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    /// <summary>
    /// Automatic exact-state recovery is intentionally narrow and all-or-nothing.
    /// The complete effective mutation surface must match one of the explicitly
    /// understood RestoreCapturedState shapes below. Mixed, unknown, resource-
    /// creating, or high-risk surfaces remain excluded.
    /// </summary>
    internal static class ExactRecoveryPolicy
    {
        public static bool CanRecover(TestPlanCaseIsolationAnalysis analysis)
        {
            if (analysis == null ||
                analysis.Requirement != IsolationRequirement.RecoveryProofRequired)
                return false;
            if (analysis.HasUnknown || !analysis.AllEffectiveMutationsHaveRecovery)
                return false;
            if (analysis.AvailableRecovery != RecoveryCapability.RestoreCapturedState)
                return false;
            if (analysis.EffectiveResourceEffects != ResourceEffect.MutatesExisting)
                return false;
            if (analysis.EffectiveMutationNodeCount <= 0)
                return false;

            return IsLegacyLowRiskRuntimeSurface(analysis) ||
                   IsDebugRuntimeStateSurface(analysis);
        }

        private static bool IsLegacyLowRiskRuntimeSurface(
            TestPlanCaseIsolationAnalysis analysis)
        {
            if ((int)analysis.EffectiveResidueRisk > (int)ResidueRisk.Low)
                return false;

            MutationDomain allowedDomains = MutationDomain.Pawn | MutationDomain.GameState;
            return (analysis.EffectiveDomains & ~allowedDomains) == MutationDomain.None;
        }

        private static bool IsDebugRuntimeStateSurface(
            TestPlanCaseIsolationAnalysis analysis)
        {
            if ((int)analysis.EffectiveResidueRisk > (int)ResidueRisk.Medium)
                return false;

            MutationDomain exactDomains =
                MutationDomain.GameState |
                MutationDomain.Ui |
                MutationDomain.ExternalEnvironment;
            return analysis.EffectiveDomains == exactDomains;
        }
    }
}
