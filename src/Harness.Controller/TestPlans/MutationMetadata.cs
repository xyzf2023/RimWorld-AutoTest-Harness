using System;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    /// <summary>
    /// Orthogonal state domains directly affected by a TestPlan step.
    /// Flags are intentional: a single action may affect several domains at once.
    /// Unknown is fail-safe and must never be treated as a cheap local mutation.
    /// </summary>
    [Flags]
    internal enum MutationDomain
    {
        None = 0,
        Ui = 1 << 0,
        Pawn = 1 << 1,
        Thing = 1 << 2,
        Map = 1 << 3,
        GameTime = 1 << 4,
        GameState = 1 << 5,
        World = 1 << 6,
        ExternalEnvironment = 1 << 7,
        Unknown = 1 << 30
    }

    internal enum ResidueRisk
    {
        None,
        Low,
        Medium,
        High,
        Unknown
    }

    /// <summary>
    /// Low-cost recovery mechanisms that may be sufficient for the direct effect
    /// when the required pre-state/resource identity is available. This is metadata
    /// only; it does not mean the current Runner captures state or performs recovery.
    /// Checkpoint reload and process restart are deliberately not represented here:
    /// those are future Isolation Planner decisions, not step capabilities.
    /// </summary>
    [Flags]
    internal enum RecoveryCapability
    {
        None = 0,
        NormalizeUi = 1 << 0,
        RestoreCapturedState = 1 << 1,
        DestroyCreatedResource = 1 << 2,
        DisposeScope = 1 << 3
    }

    /// <summary>
    /// Resource relationship caused by the step. This replaces a single ownership
    /// enum because one step can both mutate existing state and create a new resource.
    /// </summary>
    [Flags]
    internal enum ResourceEffect
    {
        None = 0,
        MutatesExisting = 1 << 0,
        CreatesHarnessOwned = 1 << 1,
        CreatesExternalArtifact = 1 << 2,
        Unknown = 1 << 30
    }

    /// <summary>
    /// Describes steps that establish a trusted test baseline rather than leaving
    /// ordinary case residue. Future isolation analysis must treat these as boundaries,
    /// not simply union them into the preceding mutation set.
    /// </summary>
    internal enum IsolationBoundaryEffect
    {
        None,
        MayEstablishBaseline,
        ReplacesBaseline
    }

    internal sealed class StepMutationMetadata
    {
        public static readonly StepMutationMetadata PureRead = new StepMutationMetadata(
            MutationDomain.None,
            ResidueRisk.None,
            RecoveryCapability.None,
            ResourceEffect.None,
            IsolationBoundaryEffect.None);

        public MutationDomain Domains { get; }
        public ResidueRisk ResidueRisk { get; }
        public RecoveryCapability Recovery { get; }
        public ResourceEffect ResourceEffect { get; }
        public IsolationBoundaryEffect BoundaryEffect { get; }

        public bool IsPureRead =>
            Domains == MutationDomain.None &&
            ResidueRisk == ResidueRisk.None &&
            Recovery == RecoveryCapability.None &&
            ResourceEffect == ResourceEffect.None &&
            BoundaryEffect == IsolationBoundaryEffect.None;

        public StepMutationMetadata(
            MutationDomain domains,
            ResidueRisk residueRisk,
            RecoveryCapability recovery,
            ResourceEffect resourceEffect,
            IsolationBoundaryEffect boundaryEffect = IsolationBoundaryEffect.None)
        {
            Domains = domains;
            ResidueRisk = residueRisk;
            Recovery = recovery;
            ResourceEffect = resourceEffect;
            BoundaryEffect = boundaryEffect;

            bool hasNoMutationOrBoundary =
                domains == MutationDomain.None &&
                boundaryEffect == IsolationBoundaryEffect.None &&
                resourceEffect == ResourceEffect.None;

            if (hasNoMutationOrBoundary && residueRisk != ResidueRisk.None)
            {
                throw new ArgumentException(
                    "A step with no mutation domain, boundary, or resource effect cannot declare residue risk.");
            }

            if (hasNoMutationOrBoundary && recovery != RecoveryCapability.None)
            {
                throw new ArgumentException(
                    "A step with no mutation domain, boundary, or resource effect cannot declare a recovery capability.");
            }
        }
    }
}
