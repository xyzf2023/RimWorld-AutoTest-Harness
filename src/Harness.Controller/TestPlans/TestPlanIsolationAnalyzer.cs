using System;
using System.Collections.Generic;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal enum IsolationRequirement
    {
        None,
        RecoveryProofRequired,
        StrongIsolationRequired
    }

    internal sealed class TestPlanPhaseIsolationAnalysis
    {
        public TestPlanPhase Phase { get; }
        public MutationDomain Domains { get; internal set; }
        public ResidueRisk ResidueRisk { get; internal set; }
        public RecoveryCapability Recovery { get; internal set; }
        public ResourceEffect ResourceEffects { get; internal set; }
        public int NodeCount { get; internal set; }
        public int MutationNodeCount { get; internal set; }
        public int MayEstablishBaselineCount { get; internal set; }
        public int ReplacesBaselineCount { get; internal set; }
        public bool HasUnknown { get; internal set; }

        public TestPlanPhaseIsolationAnalysis(TestPlanPhase phase)
        {
            Phase = phase;
            ResidueRisk = ResidueRisk.None;
        }

        internal JsonObject ToJsonObject()
        {
            JsonObject output = new JsonObject();
            output.Add("phase", Phase.ToString());
            output.Add("domains", TestPlanIsolationAnalyzer.DomainArray(Domains));
            output.Add("residueRisk", ResidueRisk.ToString());
            output.Add("recoveryCapabilities", TestPlanIsolationAnalyzer.RecoveryArray(Recovery));
            output.Add("resourceEffects", TestPlanIsolationAnalyzer.ResourceArray(ResourceEffects));
            output.Add("nodeCount", NodeCount);
            output.Add("mutationNodeCount", MutationNodeCount);
            output.Add("mayEstablishBaselineCount", MayEstablishBaselineCount);
            output.Add("replacesBaselineCount", ReplacesBaselineCount);
            output.Add("hasUnknown", HasUnknown);
            return output;
        }
    }

    internal sealed class TestPlanCaseIsolationAnalysis
    {
        public string CaseId { get; internal set; }
        public MutationDomain EffectiveDomains { get; internal set; }
        public ResidueRisk EffectiveResidueRisk { get; internal set; }
        public RecoveryCapability AvailableRecovery { get; internal set; }
        public ResourceEffect EffectiveResourceEffects { get; internal set; }
        public bool HasUnknown { get; internal set; }
        public bool AllEffectiveMutationsHaveRecovery { get; internal set; }
        public int EffectiveMutationNodeCount { get; internal set; }
        public int MayEstablishBaselineCount { get; internal set; }
        public int BaselineReplacementCount { get; internal set; }
        public IsolationRequirement Requirement { get; internal set; }
        public List<string> Reasons { get; } = new List<string>();
        public List<TestPlanPhaseIsolationAnalysis> Phases { get; } =
            new List<TestPlanPhaseIsolationAnalysis>();

        public JsonObject ToJsonObject()
        {
            JsonObject output = new JsonObject();
            output.Add("id", CaseId);
            output.Add("requirement", Requirement.ToString());
            output.Add("effectiveDomains", TestPlanIsolationAnalyzer.DomainArray(EffectiveDomains));
            output.Add("effectiveResidueRisk", EffectiveResidueRisk.ToString());
            output.Add("availableRecoveryCapabilities", TestPlanIsolationAnalyzer.RecoveryArray(AvailableRecovery));
            output.Add("effectiveResourceEffects", TestPlanIsolationAnalyzer.ResourceArray(EffectiveResourceEffects));
            output.Add("hasUnknown", HasUnknown);
            output.Add("allEffectiveMutationsHaveRecovery", AllEffectiveMutationsHaveRecovery);
            output.Add("effectiveMutationNodeCount", EffectiveMutationNodeCount);
            output.Add("mayEstablishBaselineCount", MayEstablishBaselineCount);
            output.Add("baselineReplacementCount", BaselineReplacementCount);

            JsonArray reasons = new JsonArray();
            foreach (string reason in Reasons)
            {
                reasons.Add(new JsonString(reason));
            }
            output.Add("reasons", reasons);

            JsonObject phases = new JsonObject();
            foreach (TestPlanPhaseIsolationAnalysis phase in Phases)
            {
                phases.Add(phase.Phase.ToString().ToLowerInvariant(), phase.ToJsonObject());
            }
            output.Add("phases", phases);
            return output;
        }
    }

    internal sealed class TestPlanIsolationAnalysis
    {
        public string SourcePath { get; internal set; }
        public List<TestPlanCaseIsolationAnalysis> Cases { get; } =
            new List<TestPlanCaseIsolationAnalysis>();

        public JsonObject ToJsonObject()
        {
            JsonArray cases = new JsonArray();
            int none = 0;
            int recovery = 0;
            int strong = 0;

            foreach (TestPlanCaseIsolationAnalysis testCase in Cases)
            {
                cases.Add(testCase.ToJsonObject());
                switch (testCase.Requirement)
                {
                    case IsolationRequirement.None:
                        none++;
                        break;
                    case IsolationRequirement.RecoveryProofRequired:
                        recovery++;
                        break;
                    case IsolationRequirement.StrongIsolationRequired:
                        strong++;
                        break;
                }
            }

            JsonObject summary = new JsonObject();
            summary.Add("testCaseCount", Cases.Count);
            summary.Add("none", none);
            summary.Add("recoveryProofRequired", recovery);
            summary.Add("strongIsolationRequired", strong);

            JsonObject output = new JsonObject();
            output.Add("source", SourcePath);
            output.Add("summary", summary);
            output.Add("cases", cases);
            return output;
        }
    }

    /// <summary>
    /// Pure static isolation analysis. It consumes only parsed TestPlan structure and
    /// Registry mutation metadata. It never calls Agent, captures runtime state,
    /// proves Cleanup coverage, or performs recovery.
    /// </summary>
    internal static class TestPlanIsolationAnalyzer
    {
        private sealed class Aggregate
        {
            public MutationDomain Domains;
            public ResidueRisk ResidueRisk = ResidueRisk.None;
            public RecoveryCapability Recovery;
            public ResourceEffect ResourceEffects;
            public int MutationNodeCount;
            public bool AllMutationsHaveRecovery = true;
            public bool HasUnknown;

            // ReplacesBaseline establishes a new game-state baseline, but it cannot
            // delete filesystem/config/save artifacts. Keep a conservative external
            // sub-aggregate so those effects survive game baseline replacement.
            private MutationDomain externalDomains;
            private ResidueRisk externalResidueRisk = ResidueRisk.None;
            private RecoveryCapability externalRecovery;
            private ResourceEffect externalResourceEffects;
            private int externalMutationNodeCount;
            private bool allExternalMutationsHaveRecovery = true;
            private bool externalHasUnknown;

            public bool HasMutation =>
                Domains != MutationDomain.None || ResourceEffects != ResourceEffect.None;

            public void ClearGameStatePreservingExternal()
            {
                Domains = externalDomains;
                ResidueRisk = externalResidueRisk;
                Recovery = externalRecovery;
                ResourceEffects = externalResourceEffects;
                MutationNodeCount = externalMutationNodeCount;
                AllMutationsHaveRecovery = allExternalMutationsHaveRecovery;
                HasUnknown = externalHasUnknown;
            }

            public void Merge(StepMutationMetadata metadata)
            {
                MergeInto(
                    metadata,
                    ref Domains,
                    ref ResidueRisk,
                    ref Recovery,
                    ref ResourceEffects,
                    ref MutationNodeCount,
                    ref AllMutationsHaveRecovery,
                    ref HasUnknown);

                if (IsExternal(metadata))
                {
                    // Preserve the whole metadata entry conservatively. If a future
                    // step mixes external and game domains, retaining extra domains
                    // after Load is safer than incorrectly declaring them clean.
                    MergeInto(
                        metadata,
                        ref externalDomains,
                        ref externalResidueRisk,
                        ref externalRecovery,
                        ref externalResourceEffects,
                        ref externalMutationNodeCount,
                        ref allExternalMutationsHaveRecovery,
                        ref externalHasUnknown);
                }
            }

            private static void MergeInto(
                StepMutationMetadata metadata,
                ref MutationDomain domains,
                ref ResidueRisk residueRisk,
                ref RecoveryCapability recovery,
                ref ResourceEffect resourceEffects,
                ref int mutationNodeCount,
                ref bool allMutationsHaveRecovery,
                ref bool hasUnknown)
            {
                domains |= metadata.Domains;
                resourceEffects |= metadata.ResourceEffect;
                recovery |= metadata.Recovery;
                if ((int)metadata.ResidueRisk > (int)residueRisk)
                {
                    residueRisk = metadata.ResidueRisk;
                }

                bool hasMutation =
                    metadata.Domains != MutationDomain.None ||
                    metadata.ResourceEffect != ResourceEffect.None;
                if (hasMutation)
                {
                    mutationNodeCount++;
                    if (metadata.Recovery == RecoveryCapability.None)
                    {
                        allMutationsHaveRecovery = false;
                    }
                }

                if ((metadata.Domains & MutationDomain.Unknown) != 0 ||
                    (metadata.ResourceEffect & ResourceEffect.Unknown) != 0 ||
                    metadata.ResidueRisk == ResidueRisk.Unknown)
                {
                    hasUnknown = true;
                }
            }

            private static bool IsExternal(StepMutationMetadata metadata)
            {
                return (metadata.Domains & MutationDomain.ExternalEnvironment) != 0 ||
                       (metadata.ResourceEffect & ResourceEffect.CreatesExternalArtifact) != 0;
            }
        }

        public static TestPlanIsolationAnalysis Analyze(
            TestPlan plan,
            TestPlanStepRegistry registry = null)
        {
            if (plan == null) throw new ArgumentNullException("plan");
            registry = registry ?? TestPlanStepRegistry.Default;

            TestPlanIsolationAnalysis output = new TestPlanIsolationAnalysis();
            output.SourcePath = plan.SourcePath;

            foreach (TestCaseModel testCase in plan.Cases)
            {
                output.Cases.Add(AnalyzeCase(testCase, registry));
            }

            return output;
        }

        private static TestPlanCaseIsolationAnalysis AnalyzeCase(
            TestCaseModel testCase,
            TestPlanStepRegistry registry)
        {
            TestPlanCaseIsolationAnalysis output = new TestPlanCaseIsolationAnalysis();
            output.CaseId = testCase.Id;
            Aggregate effective = new Aggregate();

            foreach (TestPlanPhase phase in new[]
            {
                TestPlanPhase.Arrange,
                TestPlanPhase.Act,
                TestPlanPhase.Assert,
                TestPlanPhase.Cleanup
            })
            {
                List<TestStepModel> steps = testCase.GetPhase(phase);
                TestPlanPhaseIsolationAnalysis phaseAnalysis = AnalyzePhase(phase, steps, registry);
                output.Phases.Add(phaseAnalysis);

                foreach (TestStepModel step in steps)
                {
                    MergeEffective(step, registry, effective, output);
                }
            }

            output.EffectiveDomains = effective.Domains;
            output.EffectiveResidueRisk = effective.ResidueRisk;
            output.AvailableRecovery = effective.Recovery;
            output.EffectiveResourceEffects = effective.ResourceEffects;
            output.HasUnknown = effective.HasUnknown;
            output.AllEffectiveMutationsHaveRecovery = effective.AllMutationsHaveRecovery;
            output.EffectiveMutationNodeCount = effective.MutationNodeCount;
            output.Requirement = Classify(effective, output.Reasons);

            if (output.BaselineReplacementCount > 0)
            {
                output.Reasons.Add(
                    "A ReplacesBaseline boundary cleared game-state mutations before the latest baseline replacement; external-environment effects remain effective.");
            }
            if (output.MayEstablishBaselineCount > 0)
            {
                output.Reasons.Add(
                    "A MayEstablishBaseline boundary was observed; it is reported but does not erase preceding mutation state.");
            }

            return output;
        }

        private static TestPlanPhaseIsolationAnalysis AnalyzePhase(
            TestPlanPhase phase,
            List<TestStepModel> steps,
            TestPlanStepRegistry registry)
        {
            TestPlanPhaseIsolationAnalysis output = new TestPlanPhaseIsolationAnalysis(phase);
            foreach (TestStepModel step in steps)
            {
                MergePhase(step, registry, output);
            }
            return output;
        }

        private static void MergePhase(
            TestStepModel step,
            TestPlanStepRegistry registry,
            TestPlanPhaseIsolationAnalysis output)
        {
            StepMutationMetadata metadata = registry.Get(step.ElementName).Spec.Mutation;
            output.NodeCount++;
            output.Domains |= metadata.Domains;
            output.ResourceEffects |= metadata.ResourceEffect;
            output.Recovery |= metadata.Recovery;
            if ((int)metadata.ResidueRisk > (int)output.ResidueRisk)
            {
                output.ResidueRisk = metadata.ResidueRisk;
            }
            if (metadata.Domains != MutationDomain.None ||
                metadata.ResourceEffect != ResourceEffect.None)
            {
                output.MutationNodeCount++;
            }
            if (metadata.BoundaryEffect == IsolationBoundaryEffect.MayEstablishBaseline)
            {
                output.MayEstablishBaselineCount++;
            }
            else if (metadata.BoundaryEffect == IsolationBoundaryEffect.ReplacesBaseline)
            {
                output.ReplacesBaselineCount++;
            }
            if ((metadata.Domains & MutationDomain.Unknown) != 0 ||
                (metadata.ResourceEffect & ResourceEffect.Unknown) != 0 ||
                metadata.ResidueRisk == ResidueRisk.Unknown)
            {
                output.HasUnknown = true;
            }

            foreach (TestStepModel child in step.Children)
            {
                MergePhase(child, registry, output);
            }
        }

        private static void MergeEffective(
            TestStepModel step,
            TestPlanStepRegistry registry,
            Aggregate effective,
            TestPlanCaseIsolationAnalysis output)
        {
            StepMutationMetadata metadata = registry.Get(step.ElementName).Spec.Mutation;

            if (metadata.BoundaryEffect == IsolationBoundaryEffect.ReplacesBaseline)
            {
                effective.ClearGameStatePreservingExternal();
                output.BaselineReplacementCount++;
            }
            else
            {
                if (metadata.BoundaryEffect == IsolationBoundaryEffect.MayEstablishBaseline)
                {
                    output.MayEstablishBaselineCount++;
                }
                effective.Merge(metadata);
            }

            foreach (TestStepModel child in step.Children)
            {
                MergeEffective(child, registry, effective, output);
            }
        }

        private static IsolationRequirement Classify(
            Aggregate effective,
            List<string> reasons)
        {
            if (!effective.HasMutation)
            {
                reasons.Add("No effective mutation remains after baseline-boundary processing.");
                return IsolationRequirement.None;
            }

            if (effective.HasUnknown)
            {
                reasons.Add("Unknown mutation, residue, or resource metadata is present.");
                return IsolationRequirement.StrongIsolationRequired;
            }

            if (effective.ResidueRisk == ResidueRisk.High ||
                effective.ResidueRisk == ResidueRisk.Unknown)
            {
                reasons.Add("Effective residue risk is High or Unknown.");
                return IsolationRequirement.StrongIsolationRequired;
            }

            if (!effective.AllMutationsHaveRecovery)
            {
                reasons.Add("At least one effective mutation has no declared low-cost recovery capability.");
                return IsolationRequirement.StrongIsolationRequired;
            }

            reasons.Add(
                "Known mutations remain and declare recovery capabilities, but B2 does not prove pre-state capture or Cleanup coverage.");
            return IsolationRequirement.RecoveryProofRequired;
        }

        internal static JsonArray DomainArray(MutationDomain domains)
        {
            JsonArray output = new JsonArray();
            foreach (MutationDomain value in Enum.GetValues(typeof(MutationDomain)))
            {
                if (value == MutationDomain.None) continue;
                if ((domains & value) == value)
                {
                    output.Add(new JsonString(value.ToString()));
                }
            }
            return output;
        }

        internal static JsonArray RecoveryArray(RecoveryCapability recovery)
        {
            JsonArray output = new JsonArray();
            foreach (RecoveryCapability value in Enum.GetValues(typeof(RecoveryCapability)))
            {
                if (value == RecoveryCapability.None) continue;
                if ((recovery & value) == value)
                {
                    output.Add(new JsonString(value.ToString()));
                }
            }
            return output;
        }

        internal static JsonArray ResourceArray(ResourceEffect effects)
        {
            JsonArray output = new JsonArray();
            foreach (ResourceEffect value in Enum.GetValues(typeof(ResourceEffect)))
            {
                if (value == ResourceEffect.None) continue;
                if ((effects & value) == value)
                {
                    output.Add(new JsonString(value.ToString()));
                }
            }
            return output;
        }
    }
}
