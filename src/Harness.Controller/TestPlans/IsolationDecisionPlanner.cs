using System;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal enum IsolationDecisionKind
    {
        ContinueSameSession,
        RequireStrongIsolation,
        AbortUntrusted
    }

    internal enum IsolationDecisionReason
    {
        StaticNoIsolationRequired,
        RecoveryProven,
        StrongRecoveryProven,
        StaticStrongIsolationRequired,
        RecoveryNotProven,
        RuntimeIsolationUntrusted,
        MissingRuntimeIsolationEvidence,
        RuntimeEvidenceInconsistent,
        CleanupFailed,
        InvalidCleanupStatus
    }

    internal sealed class IsolationDecision
    {
        public IsolationDecisionKind Kind { get; }
        public IsolationDecisionReason Reason { get; }
        public IsolationRequirement StaticRequirement { get; }
        public RecoveryStatus RuntimeRecoveryStatus { get; }
        public bool RuntimeTrustedAfterCase { get; }
        public string CaseStatus { get; }
        public string CleanupStatus { get; }
        public string Message { get; }

        internal IsolationDecision(
            IsolationDecisionKind kind,
            IsolationDecisionReason reason,
            IsolationRequirement staticRequirement,
            RecoveryStatus runtimeRecoveryStatus,
            bool runtimeTrustedAfterCase,
            string caseStatus,
            string cleanupStatus,
            string message)
        {
            Kind = kind;
            Reason = reason;
            StaticRequirement = staticRequirement;
            RuntimeRecoveryStatus = runtimeRecoveryStatus;
            RuntimeTrustedAfterCase = runtimeTrustedAfterCase;
            CaseStatus = caseStatus;
            CleanupStatus = cleanupStatus;
            Message = message;
        }

        public JsonObject ToJsonObject()
        {
            JsonObject output = new JsonObject();
            output.Add("kind", Kind.ToString());
            output.Add("reason", Reason.ToString());
            output.Add("staticRequirement", StaticRequirement.ToString());
            output.Add("runtimeRecoveryStatus", RuntimeRecoveryStatus.ToString());
            output.Add("runtimeTrustedAfterCase", RuntimeTrustedAfterCase);
            output.Add("caseStatus", CaseStatus);
            output.Add("cleanupStatus", CleanupStatus);
            output.Add("message", Message);
            return output;
        }
    }

    /// <summary>
    /// Combines B2 static requirements with B3/M3 runtime recovery evidence.
    /// Static Strong remains authoritative by default. M3-A3 introduces one narrow
    /// exception: a runtime result may continue the same session only when the
    /// ledger explicitly marks StrongIsolationRecoveryProven after the dedicated
    /// ResourceRecoveryPolicy covered the complete strong surface and every owned
    /// resource received a verified ResourceRemoved proof. A generic
    /// Strong+trusted result is still insufficient.
    /// </summary>
    internal static class IsolationDecisionPlanner
    {
        public static IsolationDecision Decide(
            TestPlanCaseIsolationAnalysis staticAnalysis,
            TestPlanCaseIsolationRuntimeResult runtimeIsolation,
            string caseStatus,
            string cleanupStatus)
        {
            if (staticAnalysis == null)
                throw new ArgumentNullException("staticAnalysis");

            if (!string.Equals(cleanupStatus, "PASS", StringComparison.Ordinal) &&
                !string.Equals(cleanupStatus, "ERROR", StringComparison.Ordinal))
            {
                return Build(
                    IsolationDecisionKind.AbortUntrusted,
                    IsolationDecisionReason.InvalidCleanupStatus,
                    staticAnalysis,
                    runtimeIsolation,
                    caseStatus,
                    cleanupStatus,
                    "Cleanup status is not a recognized trusted terminal state.");
            }

            if (string.Equals(cleanupStatus, "ERROR", StringComparison.Ordinal))
            {
                return Build(
                    IsolationDecisionKind.AbortUntrusted,
                    IsolationDecisionReason.CleanupFailed,
                    staticAnalysis,
                    runtimeIsolation,
                    caseStatus,
                    cleanupStatus,
                    "Explicit Cleanup failed; the current environment must not be reused.");
            }

            if (staticAnalysis.Requirement == IsolationRequirement.StrongIsolationRequired)
            {
                bool verifiedStrongRecovery =
                    runtimeIsolation != null &&
                    runtimeIsolation.StaticRequirement == IsolationRequirement.StrongIsolationRequired &&
                    runtimeIsolation.StrongIsolationRecoveryProven &&
                    runtimeIsolation.TrustedAfterCase &&
                    runtimeIsolation.RecoveryStatus == RecoveryStatus.Proven;

                if (verifiedStrongRecovery)
                {
                    return Build(
                        IsolationDecisionKind.ContinueSameSession,
                        IsolationDecisionReason.StrongRecoveryProven,
                        staticAnalysis,
                        runtimeIsolation,
                        caseStatus,
                        cleanupStatus,
                        "The complete Strong isolation surface was covered by the dedicated Harness-owned resource recovery policy and verified ResourceRemoved proof.");
                }

                return Build(
                    IsolationDecisionKind.RequireStrongIsolation,
                    IsolationDecisionReason.StaticStrongIsolationRequired,
                    staticAnalysis,
                    runtimeIsolation,
                    caseStatus,
                    cleanupStatus,
                    "B2 static analysis requires strong isolation; no dedicated complete Strong recovery proof authorizes same-session reuse.");
            }

            if (runtimeIsolation == null)
            {
                return Build(
                    IsolationDecisionKind.RequireStrongIsolation,
                    IsolationDecisionReason.MissingRuntimeIsolationEvidence,
                    staticAnalysis,
                    null,
                    caseStatus,
                    cleanupStatus,
                    "Runtime isolation evidence is missing; shared-session reuse is not proven safe.");
            }

            if (runtimeIsolation.StaticRequirement != staticAnalysis.Requirement)
            {
                return Build(
                    IsolationDecisionKind.RequireStrongIsolation,
                    IsolationDecisionReason.RuntimeEvidenceInconsistent,
                    staticAnalysis,
                    runtimeIsolation,
                    caseStatus,
                    cleanupStatus,
                    "Runtime isolation evidence was produced for a different static isolation requirement.");
            }

            if (runtimeIsolation.TrustedAfterCase &&
                runtimeIsolation.RecoveryStatus == RecoveryStatus.Failed)
            {
                return Build(
                    IsolationDecisionKind.RequireStrongIsolation,
                    IsolationDecisionReason.RuntimeEvidenceInconsistent,
                    staticAnalysis,
                    runtimeIsolation,
                    caseStatus,
                    cleanupStatus,
                    "Runtime isolation evidence simultaneously reports trusted state and failed recovery.");
            }

            if (!runtimeIsolation.TrustedAfterCase)
            {
                IsolationDecisionReason reason =
                    staticAnalysis.Requirement == IsolationRequirement.RecoveryProofRequired
                        ? IsolationDecisionReason.RecoveryNotProven
                        : IsolationDecisionReason.RuntimeIsolationUntrusted;
                return Build(
                    IsolationDecisionKind.RequireStrongIsolation,
                    reason,
                    staticAnalysis,
                    runtimeIsolation,
                    caseStatus,
                    cleanupStatus,
                    "Runtime evidence does not prove the current environment safe for reuse.");
            }

            if (staticAnalysis.Requirement == IsolationRequirement.None)
            {
                return Build(
                    IsolationDecisionKind.ContinueSameSession,
                    IsolationDecisionReason.StaticNoIsolationRequired,
                    staticAnalysis,
                    runtimeIsolation,
                    caseStatus,
                    cleanupStatus,
                    "No effective isolation residue remains and runtime evidence is trusted.");
            }

            if (staticAnalysis.Requirement == IsolationRequirement.RecoveryProofRequired &&
                runtimeIsolation.RecoveryStatus == RecoveryStatus.Proven)
            {
                return Build(
                    IsolationDecisionKind.ContinueSameSession,
                    IsolationDecisionReason.RecoveryProven,
                    staticAnalysis,
                    runtimeIsolation,
                    caseStatus,
                    cleanupStatus,
                    "Required low-cost recovery was proven and the environment is trusted after the TestCase.");
            }

            return Build(
                IsolationDecisionKind.RequireStrongIsolation,
                IsolationDecisionReason.RecoveryNotProven,
                staticAnalysis,
                runtimeIsolation,
                caseStatus,
                cleanupStatus,
                "RecoveryProofRequired was not satisfied by a Proven runtime recovery result.");
        }

        private static IsolationDecision Build(
            IsolationDecisionKind kind,
            IsolationDecisionReason reason,
            TestPlanCaseIsolationAnalysis staticAnalysis,
            TestPlanCaseIsolationRuntimeResult runtimeIsolation,
            string caseStatus,
            string cleanupStatus,
            string message)
        {
            RecoveryStatus recoveryStatus = runtimeIsolation == null
                ? RecoveryStatus.NotAttempted
                : runtimeIsolation.RecoveryStatus;
            bool trusted = runtimeIsolation != null && runtimeIsolation.TrustedAfterCase;

            return new IsolationDecision(
                kind,
                reason,
                staticAnalysis.Requirement,
                recoveryStatus,
                trusted,
                caseStatus,
                cleanupStatus,
                message);
        }
    }
}
