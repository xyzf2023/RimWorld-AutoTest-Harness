using System;
using System.Collections.Generic;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal enum MutationExecutionOutcome
    {
        Prepared,
        CaptureFailed,
        Succeeded,
        FailedPossiblyMutated,
        SupersededByBaseline
    }

    internal enum RecoveryProofKind
    {
        None,
        ExactRestore,
        NormalizedState,
        ResourceRemoved
    }

    internal enum RecoveryStatus
    {
        NotRequired,
        NotAttempted,
        Pending,
        Proven,
        Failed,
        Unsupported,
        SupersededByBaseline
    }

    /// <summary>
    /// Bounded pre-state captured by a recovery adapter. It intentionally stores
    /// stable identifiers and a compact JSON summary only; Controller never retains
    /// Verse/RimWorld runtime object instances.
    /// </summary>
    internal sealed class CapturedPreState
    {
        public string StableTargetId { get; set; }
        public string StateKind { get; set; }
        public JsonObject Summary { get; set; }
    }

    /// <summary>
    /// Stable identity for a resource created by a TestCase. M3-A1 records the
    /// identity; M3-A3 updates RecoveryStatus only when the linked creator mutation
    /// receives an actual verified ResourceRemoved proof.
    /// </summary>
    internal sealed class OwnedResourceRecord
    {
        public int Epoch { get; set; }
        public string StableId { get; set; }
        public string ResourceKind { get; set; }
        public MutationDomain Domains { get; set; }
        public ResourceEffect ResourceEffect { get; set; }
        public string CreatedByElement { get; set; }
        public TestPlanPhase CreatedInPhase { get; set; }
        public int CreatedByStepIndex { get; set; }
        public RecoveryStatus RecoveryStatus { get; set; } = RecoveryStatus.NotAttempted;
    }

    internal sealed class RecoveryProof
    {
        public RecoveryProofKind Kind { get; set; } = RecoveryProofKind.None;
        public RecoveryStatus Status { get; set; } = RecoveryStatus.NotAttempted;
        public string VerificationSummary { get; set; }
    }

    /// <summary>
    /// One observed top-level executable step with mutation/boundary metadata.
    /// A failed mutating call is conservatively FailedPossiblyMutated: exceptions
    /// do not prove that the game-side effect never happened.
    /// </summary>
    internal sealed class MutationRecord
    {
        public int Epoch { get; internal set; }
        public TestPlanPhase Phase { get; internal set; }
        public int StepIndex { get; internal set; }
        public string Element { get; internal set; }
        public MutationDomain Domains { get; internal set; }
        public ResidueRisk ResidueRisk { get; internal set; }
        public RecoveryCapability RecoveryCapability { get; internal set; }
        public ResourceEffect ResourceEffect { get; internal set; }
        public IsolationBoundaryEffect BoundaryEffect { get; internal set; }
        public bool RecoveryAdapterAvailable { get; internal set; }
        public MutationExecutionOutcome Outcome { get; internal set; } = MutationExecutionOutcome.Prepared;
        public CapturedPreState CapturedPreState { get; internal set; }
        public string CaptureFailureSummary { get; internal set; }
        public RecoveryProof RecoveryProof { get; internal set; } = new RecoveryProof();
        public List<OwnedResourceRecord> OwnedResources { get; } = new List<OwnedResourceRecord>();
    }

    internal sealed class TestPlanCaseIsolationRuntimeResult
    {
        public IsolationRequirement StaticRequirement { get; internal set; }
        public RecoveryStatus RecoveryStatus { get; internal set; }
        public bool TrustedAfterCase { get; internal set; }
        public bool StrongIsolationRecoveryProven { get; internal set; }
        public int CurrentEpoch { get; internal set; }
        public string LedgerCoverage { get; internal set; }
        public string ExactRecoveryCoverage { get; internal set; }
        public string ResourceRecoveryCoverage { get; internal set; }
        public List<MutationRecord> Mutations { get; } = new List<MutationRecord>();
        public List<OwnedResourceRecord> OwnedResources { get; } = new List<OwnedResourceRecord>();

        public JsonObject ToJsonObject()
        {
            JsonObject output = new JsonObject();
            output.Add("staticRequirement", StaticRequirement.ToString());
            output.Add("recoveryStatus", RecoveryStatus.ToString());
            output.Add("trustedAfterCase", TrustedAfterCase);
            output.Add("strongIsolationRecoveryProven", StrongIsolationRecoveryProven);
            output.Add("currentEpoch", CurrentEpoch);
            output.Add("ledgerCoverage", LedgerCoverage);
            output.Add("exactRecoveryCoverage", ExactRecoveryCoverage);
            output.Add("resourceRecoveryCoverage", ResourceRecoveryCoverage);
            output.Add("mutationCount", Mutations.Count);
            output.Add("ownedResourceCount", OwnedResources.Count);

            JsonArray mutations = new JsonArray();
            foreach (MutationRecord mutation in Mutations)
            {
                JsonObject item = new JsonObject();
                item.Add("epoch", mutation.Epoch);
                item.Add("phase", mutation.Phase.ToString());
                item.Add("stepIndex", mutation.StepIndex);
                item.Add("element", mutation.Element);
                item.Add("domains", TestPlanIsolationAnalyzer.DomainArray(mutation.Domains));
                item.Add("residueRisk", mutation.ResidueRisk.ToString());
                item.Add("recoveryCapabilities", TestPlanIsolationAnalyzer.RecoveryArray(mutation.RecoveryCapability));
                item.Add("resourceEffects", TestPlanIsolationAnalyzer.ResourceArray(mutation.ResourceEffect));
                item.Add("boundaryEffect", mutation.BoundaryEffect.ToString());
                item.Add("recoveryAdapterAvailable", mutation.RecoveryAdapterAvailable);
                item.Add("outcome", mutation.Outcome.ToString());
                if (mutation.CapturedPreState != null)
                {
                    JsonObject capture = new JsonObject();
                    capture.Add("stableTargetId", mutation.CapturedPreState.StableTargetId);
                    capture.Add("stateKind", mutation.CapturedPreState.StateKind);
                    if (mutation.CapturedPreState.Summary != null)
                        capture.Add("summary", mutation.CapturedPreState.Summary);
                    item.Add("capturedPreState", capture);
                }
                if (!string.IsNullOrEmpty(mutation.CaptureFailureSummary))
                    item.Add("captureFailure", mutation.CaptureFailureSummary);

                JsonArray ownedIds = new JsonArray();
                foreach (OwnedResourceRecord resource in mutation.OwnedResources)
                    ownedIds.Add(new JsonString(resource.StableId));
                item.Add("ownedResourceIds", ownedIds);

                JsonObject proof = new JsonObject();
                proof.Add("kind", mutation.RecoveryProof.Kind.ToString());
                proof.Add("status", mutation.RecoveryProof.Status.ToString());
                if (!string.IsNullOrEmpty(mutation.RecoveryProof.VerificationSummary))
                    proof.Add("verificationSummary", mutation.RecoveryProof.VerificationSummary);
                item.Add("recoveryProof", proof);
                mutations.Add(item);
            }
            output.Add("mutations", mutations);

            JsonArray resources = new JsonArray();
            foreach (OwnedResourceRecord resource in OwnedResources)
            {
                JsonObject item = new JsonObject();
                item.Add("epoch", resource.Epoch);
                item.Add("stableId", resource.StableId);
                item.Add("resourceKind", resource.ResourceKind);
                item.Add("domains", TestPlanIsolationAnalyzer.DomainArray(resource.Domains));
                item.Add("resourceEffects", TestPlanIsolationAnalyzer.ResourceArray(resource.ResourceEffect));
                item.Add("createdByElement", resource.CreatedByElement);
                item.Add("createdInPhase", resource.CreatedInPhase.ToString());
                item.Add("createdByStepIndex", resource.CreatedByStepIndex);
                item.Add("recoveryStatus", resource.RecoveryStatus.ToString());
                resources.Add(item);
            }
            output.Add("ownedResources", resources);
            return output;
        }
    }

    /// <summary>
    /// Per-TestCase runtime isolation ledger. Exact Draft/Pause recovery and
    /// M3-A3 Harness-owned resource removal are both proof-driven. Static Strong
    /// remains authoritative unless the dedicated ResourceRecoveryPolicy covers the
    /// complete effective surface and every linked runtime effect is Proven.
    /// </summary>
    internal sealed class MutationLedger
    {
        private readonly List<MutationRecord> mutations = new List<MutationRecord>();
        private readonly List<OwnedResourceRecord> ownedResources = new List<OwnedResourceRecord>();

        public string CaseId { get; }
        public int CurrentEpoch { get; private set; }
        public IReadOnlyList<MutationRecord> Mutations => mutations;
        public IReadOnlyList<OwnedResourceRecord> OwnedResources => ownedResources;

        public MutationLedger(string caseId)
        {
            CaseId = caseId;
        }

        public MutationRecord BeginStep(
            TestPlanPhase phase,
            int stepIndex,
            TestPlanStepRegistration registration)
        {
            if (registration == null) throw new ArgumentNullException("registration");
            StepMutationMetadata metadata = registration.Spec.Mutation;
            if (metadata.IsPureRead)
                return null;

            MutationRecord record = new MutationRecord
            {
                Epoch = CurrentEpoch,
                Phase = phase,
                StepIndex = stepIndex,
                Element = registration.Spec.ElementName,
                Domains = metadata.Domains,
                ResidueRisk = metadata.ResidueRisk,
                RecoveryCapability = metadata.Recovery,
                ResourceEffect = metadata.ResourceEffect,
                BoundaryEffect = metadata.BoundaryEffect,
                RecoveryAdapterAvailable = registration.RecoveryAdapter != null,
                Outcome = MutationExecutionOutcome.Prepared
            };

            bool hasDirectMutation =
                metadata.Domains != MutationDomain.None ||
                metadata.ResourceEffect != ResourceEffect.None;
            if (!hasDirectMutation)
                record.RecoveryProof.Status = RecoveryStatus.NotRequired;
            else if (metadata.Recovery == RecoveryCapability.None)
                record.RecoveryProof.Status = RecoveryStatus.Unsupported;

            mutations.Add(record);
            return record;
        }

        public void MarkCaptured(MutationRecord record, CapturedPreState captured)
        {
            if (record == null) return;
            if (captured == null)
                throw new ArgumentNullException("captured");
            record.CapturedPreState = captured;
        }

        public void MarkCaptureFailed(MutationRecord record, Exception exception)
        {
            if (record == null || record.Outcome != MutationExecutionOutcome.Prepared) return;
            record.Outcome = MutationExecutionOutcome.CaptureFailed;
            record.CaptureFailureSummary = exception == null ?
                "Pre-state capture failed." :
                exception.GetType().Name + ": " + exception.Message;
            record.RecoveryProof = new RecoveryProof
            {
                Kind = RecoveryProofKind.None,
                Status = RecoveryStatus.Failed,
                VerificationSummary = "Mutation was not executed because required pre-state capture failed."
            };
        }

        // Preserved B3.1 overload for reflection regressions and generic manual ledger tests.
        public OwnedResourceRecord RecordOwnedResource(
            string stableId,
            string resourceKind,
            MutationDomain domains,
            ResourceEffect resourceEffect,
            TestPlanPhase phase,
            string createdByElement)
        {
            return RecordOwnedResourceCore(
                null,
                stableId,
                resourceKind,
                domains,
                resourceEffect,
                phase,
                createdByElement,
                0);
        }

        /// <summary>
        /// Records a resource and links it to the exact creator MutationRecord, so
        /// A3 recovery proof/status cannot accidentally be applied to another
        /// SpawnThing in the same phase.
        /// </summary>
        public OwnedResourceRecord RecordOwnedResource(
            MutationRecord owner,
            string stableId,
            string resourceKind)
        {
            if (owner == null) throw new ArgumentNullException("owner");
            if (!mutations.Contains(owner))
                throw new InvalidOperationException("Owned resource creator mutation is not part of this ledger.");

            return RecordOwnedResourceCore(
                owner,
                stableId,
                resourceKind,
                owner.Domains,
                owner.ResourceEffect,
                owner.Phase,
                owner.Element,
                owner.StepIndex);
        }

        private OwnedResourceRecord RecordOwnedResourceCore(
            MutationRecord owner,
            string stableId,
            string resourceKind,
            MutationDomain domains,
            ResourceEffect resourceEffect,
            TestPlanPhase phase,
            string createdByElement,
            int createdByStepIndex)
        {
            if (string.IsNullOrWhiteSpace(stableId))
                throw new ArgumentException("Owned resource stableId must be non-empty.", "stableId");
            if (string.IsNullOrWhiteSpace(resourceKind))
                throw new ArgumentException("Owned resource kind must be non-empty.", "resourceKind");

            OwnedResourceRecord resource = new OwnedResourceRecord
            {
                Epoch = CurrentEpoch,
                StableId = stableId,
                ResourceKind = resourceKind,
                Domains = domains,
                ResourceEffect = resourceEffect,
                CreatedByElement = createdByElement,
                CreatedInPhase = phase,
                CreatedByStepIndex = createdByStepIndex,
                RecoveryStatus = RecoveryStatus.NotAttempted
            };
            ownedResources.Add(resource);
            if (owner != null)
                owner.OwnedResources.Add(resource);
            return resource;
        }

        public void MarkSucceeded(MutationRecord record)
        {
            if (record == null) return;
            record.Outcome = MutationExecutionOutcome.Succeeded;

            if (record.BoundaryEffect == IsolationBoundaryEffect.ReplacesBaseline)
            {
                SupersedeCurrentGameEpoch(record);
                CurrentEpoch++;
            }
        }

        public void MarkFailed(MutationRecord record)
        {
            if (record == null || record.Outcome != MutationExecutionOutcome.Prepared) return;
            record.Outcome = MutationExecutionOutcome.FailedPossiblyMutated;
        }

        public void MarkRecoveryPending(MutationRecord record)
        {
            if (record == null) return;
            RecoveryProofKind kind = RecoveryKindFor(record);
            record.RecoveryProof = new RecoveryProof
            {
                Kind = kind,
                Status = RecoveryStatus.Pending,
                VerificationSummary = kind == RecoveryProofKind.ResourceRemoved
                    ? "Automatic Harness-owned resource removal is in progress."
                    : "Automatic exact recovery is in progress."
            };
            foreach (OwnedResourceRecord resource in record.OwnedResources)
                resource.RecoveryStatus = RecoveryStatus.Pending;
        }

        public void ApplyRecoveryProof(MutationRecord record, RecoveryProof proof)
        {
            if (record == null) return;
            record.RecoveryProof = proof ?? new RecoveryProof
            {
                Kind = RecoveryKindFor(record),
                Status = RecoveryStatus.Failed,
                VerificationSummary = "Recovery adapter returned no proof."
            };

            foreach (OwnedResourceRecord resource in record.OwnedResources)
                resource.RecoveryStatus = record.RecoveryProof.Status;
        }

        public void MarkRecoveryFailed(MutationRecord record, Exception exception)
        {
            if (record == null) return;
            record.RecoveryProof = new RecoveryProof
            {
                Kind = RecoveryKindFor(record),
                Status = RecoveryStatus.Failed,
                VerificationSummary = exception == null ?
                    "Automatic recovery failed." :
                    exception.GetType().Name + ": " + exception.Message
            };
            foreach (OwnedResourceRecord resource in record.OwnedResources)
                resource.RecoveryStatus = RecoveryStatus.Failed;
        }

        public TestPlanCaseIsolationRuntimeResult BuildResult(
            TestPlanCaseIsolationAnalysis staticAnalysis)
        {
            if (staticAnalysis == null) throw new ArgumentNullException("staticAnalysis");

            TestPlanCaseIsolationRuntimeResult result = new TestPlanCaseIsolationRuntimeResult();
            result.StaticRequirement = staticAnalysis.Requirement;
            result.CurrentEpoch = CurrentEpoch;
            result.LedgerCoverage = "ExecutableStepsOnly";
            result.ExactRecoveryCoverage = "Draft,Pause";
            result.ResourceRecoveryCoverage = "SpawnThing";

            foreach (MutationRecord mutation in mutations)
                result.Mutations.Add(mutation);
            foreach (OwnedResourceRecord resource in ownedResources)
                result.OwnedResources.Add(resource);

            bool unresolvedRuntimeEffect = HasUnresolvedRuntimeEffect();
            bool exactCoverage = ExactRecoveryPolicy.CanRecover(staticAnalysis);
            bool resourceCoverage = ResourceRecoveryPolicy.CanRecover(staticAnalysis);
            bool staticRequirementCovered = exactCoverage || resourceCoverage;

            if (staticAnalysis.Requirement == IsolationRequirement.None && !unresolvedRuntimeEffect)
            {
                result.RecoveryStatus = RecoveryStatus.NotRequired;
                result.TrustedAfterCase = true;
            }
            else if (staticRequirementCovered &&
                !unresolvedRuntimeEffect &&
                AllEffectiveRecoveryProven())
            {
                result.RecoveryStatus = RecoveryStatus.Proven;
                result.TrustedAfterCase = true;
                result.StrongIsolationRecoveryProven =
                    resourceCoverage &&
                    staticAnalysis.Requirement == IsolationRequirement.StrongIsolationRequired;
            }
            else if (HasFailedRecovery())
            {
                result.RecoveryStatus = RecoveryStatus.Failed;
                result.TrustedAfterCase = false;
            }
            else
            {
                result.RecoveryStatus = RecoveryStatus.NotAttempted;
                result.TrustedAfterCase = false;
            }

            return result;
        }

        private void SupersedeCurrentGameEpoch(MutationRecord replacementRecord)
        {
            foreach (MutationRecord mutation in mutations)
            {
                if (ReferenceEquals(mutation, replacementRecord)) continue;
                if (mutation.Epoch != CurrentEpoch) continue;
                if (IsExternal(mutation.Domains, mutation.ResourceEffect)) continue;
                mutation.Outcome = MutationExecutionOutcome.SupersededByBaseline;
                mutation.RecoveryProof.Status = RecoveryStatus.SupersededByBaseline;
            }

            foreach (OwnedResourceRecord resource in ownedResources)
            {
                if (resource.Epoch != CurrentEpoch) continue;
                if (IsExternal(resource.Domains, resource.ResourceEffect)) continue;
                resource.RecoveryStatus = RecoveryStatus.SupersededByBaseline;
            }
        }

        private bool HasUnresolvedRuntimeEffect()
        {
            foreach (MutationRecord mutation in mutations)
            {
                if (mutation.Outcome == MutationExecutionOutcome.SupersededByBaseline)
                    continue;
                if (mutation.BoundaryEffect == IsolationBoundaryEffect.ReplacesBaseline &&
                    mutation.Outcome == MutationExecutionOutcome.Succeeded)
                    continue;

                if (mutation.Outcome == MutationExecutionOutcome.CaptureFailed)
                    return true;

                bool hasMutation =
                    mutation.Domains != MutationDomain.None ||
                    mutation.ResourceEffect != ResourceEffect.None;
                if (hasMutation && mutation.RecoveryProof.Status != RecoveryStatus.Proven)
                    return true;
            }

            foreach (OwnedResourceRecord resource in ownedResources)
            {
                if (resource.RecoveryStatus == RecoveryStatus.SupersededByBaseline ||
                    resource.RecoveryStatus == RecoveryStatus.Proven)
                    continue;
                return true;
            }

            return false;
        }

        private bool AllEffectiveRecoveryProven()
        {
            bool anyEffective = false;
            foreach (MutationRecord mutation in mutations)
            {
                if (mutation.Outcome == MutationExecutionOutcome.SupersededByBaseline)
                    continue;
                if (mutation.Outcome == MutationExecutionOutcome.CaptureFailed)
                    return false;
                if (mutation.BoundaryEffect == IsolationBoundaryEffect.ReplacesBaseline &&
                    mutation.Outcome == MutationExecutionOutcome.Succeeded)
                    continue;
                if (mutation.Domains == MutationDomain.None &&
                    mutation.ResourceEffect == ResourceEffect.None)
                    continue;

                anyEffective = true;
                if (mutation.RecoveryProof.Status != RecoveryStatus.Proven)
                    return false;
            }

            foreach (OwnedResourceRecord resource in ownedResources)
            {
                if (resource.RecoveryStatus == RecoveryStatus.SupersededByBaseline)
                    continue;
                anyEffective = true;
                if (resource.RecoveryStatus != RecoveryStatus.Proven)
                    return false;
            }

            return anyEffective;
        }

        private bool HasFailedRecovery()
        {
            foreach (MutationRecord mutation in mutations)
                if (mutation.RecoveryProof.Status == RecoveryStatus.Failed)
                    return true;
            foreach (OwnedResourceRecord resource in ownedResources)
                if (resource.RecoveryStatus == RecoveryStatus.Failed)
                    return true;
            return false;
        }

        private static RecoveryProofKind RecoveryKindFor(MutationRecord record)
        {
            if (record != null &&
                (record.RecoveryCapability & RecoveryCapability.DestroyCreatedResource) != 0)
                return RecoveryProofKind.ResourceRemoved;
            return RecoveryProofKind.ExactRestore;
        }

        private static bool IsExternal(MutationDomain domains, ResourceEffect resourceEffect)
        {
            return (domains & MutationDomain.ExternalEnvironment) != 0 ||
                   (resourceEffect & ResourceEffect.CreatesExternalArtifact) != 0;
        }
    }
}
