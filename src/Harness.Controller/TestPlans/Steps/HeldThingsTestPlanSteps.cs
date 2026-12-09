using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class HeldThingsTestPlanSteps
    {
        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                new PlanStepSpec("ReadHeldThings", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                    .WithSingleGameRequest()
                    .Required("anchorId", PlanAttrType.LiteralOrRef)
                    .Optional("mapId", PlanAttrType.LiteralOrRef)
                    .Optional("holderSlot", PlanAttrType.LiteralOrRef)
                    .Optional("maxDepth", PlanAttrType.IntOrRef)
                    .Optional("maxMembers", PlanAttrType.IntOrRef)
                    .WithValidation((context, step) =>
                    {
                        ValidateBound(context, step, "maxDepth", 2);
                        ValidateBound(context, step, "maxMembers", 1024);
                    })
                    .WithMutation(StepMutationMetadata.PureRead), Read);
            registry.RegisterExecutable(
                new PlanStepSpec("AssertHeldThings", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Required("actual", PlanAttrType.ValueOrRef)
                    .Optional("expected", PlanAttrType.ValueOrRef)
                    .Optional("mode", PlanAttrType.LiteralOrRef)
                    .Optional("load", PlanAttrType.ValueOrRef)
                    .Optional("parentId", PlanAttrType.LiteralOrRef)
                    .Optional("childId", PlanAttrType.LiteralOrRef)
                    .Optional("present", PlanAttrType.BoolOrRef)
                    .Optional("empty", PlanAttrType.BoolOrRef)
                    .WithValidation((context, step) =>
                    {
                        var a = step.Attributes;
                        bool edge = a.ContainsKey("parentId") || a.ContainsKey("childId") || a.ContainsKey("present");
                        if ((a.ContainsKey("expected") ? 1 : 0) + (a.ContainsKey("empty") ? 1 : 0) + (edge ? 1 : 0) != 1 ||
                            (edge && (!a.ContainsKey("parentId") || !a.ContainsKey("childId"))))
                            context.Error("<AssertHeldThings> requires expected, empty, or both parentId and childId.");
                        if (!a.ContainsKey("expected") && (a.ContainsKey("mode") || a.ContainsKey("load")))
                            context.Error("<AssertHeldThings> comparison mode and load require an expected snapshot.");
                    })
                    .WithMutation(StepMutationMetadata.PureRead), Assert);
            registry.RegisterExecutable(
                new PlanStepSpec("AssertHeldThingTransfer", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                    .Required("sourceBefore", PlanAttrType.ValueOrRef).Required("sourceAfter", PlanAttrType.ValueOrRef)
                    .Required("targetBefore", PlanAttrType.ValueOrRef).Required("targetAfter", PlanAttrType.ValueOrRef)
                    .Required("childId", PlanAttrType.LiteralOrRef)
                    .Optional("mode", PlanAttrType.LiteralOrRef).Optional("load", PlanAttrType.ValueOrRef)
                    .WithMutation(StepMutationMetadata.PureRead), AssertTransfer);
        }

        private static void ValidateBound(TestPlanStepValidationContext context, TestStepModel step, string name, int max)
        {
            if (step.Attributes.TryGetValue(name, out string raw) && TestPlanValidator.TryParseInt(raw, out long n) &&
                (n < 1 || n > max))
                context.Error("<ReadHeldThings " + name + "> must be 1.." + max + ".");
        }

        private static async Task<object> Read(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            string anchor = Identity(context, step, "anchorId");
            string slot = Identity(context, step, "holderSlot");
            string map = Identity(context, step, "mapId");
            int depth = Bound(context, step, "maxDepth", 1, 2);
            int members = Bound(context, step, "maxMembers", 128, 1024);

            var scene = AgentSceneObservationRuntime.Resolve(runtime);
            JsonObject result = SemanticJson.ResultObject(await scene.ReadHeldThingsAsync(anchor, map, slot, depth, members, ct),
                "ReadHeldThings returned a non-object payload.");
            HeldThingsEvidence evidence;
            try
            {
                evidence = HeldThingsEvidence.Parse(result);
            }
            catch (TestPlanException ex)
            {
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, ex.Message, result);
            }
            if (evidence.Anchor != anchor || ((slot != null || evidence.IsPawnSlot) && evidence.Slot != slot) ||
                (map != null && !SceneObservationTestPlanSteps.MatchesMap(map, result)) ||
                SemanticJson.GetInt(result, "maxDepth") != depth || SemanticJson.GetInt(result, "maxMembers") != members)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "ReadHeldThings returned a different selection for '" + anchor + "'.", result);
            return result;
        }

        private static int Bound(TestPlanContext context, TestStepModel step, string name, int fallback, int max)
        {
            if (!step.Attributes.TryGetValue(name, out string raw)) return fallback;
            int value = context.ResolveInt(raw, "<ReadHeldThings " + name + ">");
            if (value < 1 || value > max)
                throw new TestPlanException(TestPlanErrorKind.StepError, name + " must be 1.." + max + ".");
            return value;
        }

        private static Task<object> Assert(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
        {
            var after = context.ResolveValue(step.Attributes["actual"]) as JsonObject;
            HeldThingsEvidence actual = HeldThingsEvidence.Parse(after);
            if (actual.IsPawnSlot) context.SnapshotDomain.HeldSampleSequence(after, true);
            var result = new JsonObject();
            if (step.Attributes.TryGetValue("expected", out string expected))
            {
                var before = context.ResolveValue(expected) as JsonObject;
                var baseline = HeldThingsEvidence.Parse(before);
                if (baseline.IsPawnSlot || actual.IsPawnSlot || step.Attributes.ContainsKey("mode") || step.Attributes.ContainsKey("load"))
                    result.Add("domain", SnapshotDomainTestPlanStep.Check(context, step, before, after));
                else
                {
                    // 旧计划仅比较持有关系，保留跨档读取和按内容断言。
                    var domain = new JsonObject();
                    domain.Add("mode", "legacyContent");
                    domain.Add("verdict", "unverified");
                    result.Add("domain", domain);
                }
                actual.Compare(baseline);
            }
            else if (step.Attributes.TryGetValue("empty", out string rawEmpty))
            {
                bool empty = context.ResolveBool(rawEmpty, "<AssertHeldThings empty>");
                actual.CheckEmpty(empty);
                result.Add("empty", empty);
            }
            else
            {
                string parent = Identity(context, step, "parentId");
                string child = Identity(context, step, "childId");
                bool present = !step.Attributes.TryGetValue("present", out string raw) ||
                    context.ResolveBool(raw, "<AssertHeldThings present>");
                actual.CheckEdge(parent, child, present);
                result.Add("parentId", parent);
                result.Add("childId", child);
                result.Add("present", present);
            }
            result.Add("anchorId", actual.Anchor);
            result.Add("holderSlot", actual.Slot);
            result.Add("passed", true);
            return Task.FromResult<object>(result);
        }

        private static Task<object> AssertTransfer(IGameRuntime runtime, TestPlanContext context, TestStepModel step,
            CancellationToken cancellationToken)
        {
            JsonObject Sample(string name) => context.ResolveValue(step.Attributes[name]) as JsonObject;
            JsonObject from = Sample("sourceBefore"), fromAfter = Sample("sourceAfter");
            JsonObject to = Sample("targetBefore"), toAfter = Sample("targetAfter");
            var provenance = context.SnapshotDomain;
            long lastBefore = Math.Max(provenance.HeldSampleSequence(from, false), provenance.HeldSampleSequence(to, false));
            long firstAfter = Math.Min(provenance.HeldSampleSequence(fromAfter, true), provenance.HeldSampleSequence(toAfter, true));
            if (lastBefore >= firstAfter)
                throw new TestPlanException(TestPlanErrorKind.AssertionFailed, "Both initial slot samples must precede both final samples.");
            var sourceDomain = SnapshotDomainTestPlanStep.Check(context, step, from, fromAfter);
            var targetDomain = SnapshotDomainTestPlanStep.Check(context, step, to, toAfter);
            var result = HeldThingsEvidence.Transfer(HeldThingsEvidence.Parse(from), HeldThingsEvidence.Parse(fromAfter),
                HeldThingsEvidence.Parse(to), HeldThingsEvidence.Parse(toAfter), Identity(context, step, "childId"));
            result.Add("domain", sourceDomain);
            result.Add("targetDomain", targetDomain);
            return Task.FromResult<object>(result);
        }

        private static string Identity(TestPlanContext context, TestStepModel step, string name)
        {
            if (!step.Attributes.TryGetValue(name, out string raw)) return null;
            object resolved = raw.StartsWith("$", StringComparison.Ordinal) ? context.ResolveValue(raw) : raw;
            string value = resolved as string;
            if (name == "mapId" && resolved is long index)
                value = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(value))
                throw new TestPlanException(TestPlanErrorKind.StepError, "<" + step.ElementName + " " + name + "> requires an ID or slot.");
            return value;
        }
    }
}
