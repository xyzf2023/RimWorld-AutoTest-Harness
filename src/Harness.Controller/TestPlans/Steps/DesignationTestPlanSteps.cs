using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class DesignationTestPlanSteps
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(
            new PlanStepSpec("ReadDesignations", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .WithSingleGameRequest()
                .Required("mapId", PlanAttrType.LiteralOrRef)
                .Required("x", PlanAttrType.IntOrRef).Required("z", PlanAttrType.IntOrRef)
                .Required("width", PlanAttrType.IntOrRef).Required("height", PlanAttrType.IntOrRef)
                .Optional("defName", PlanAttrType.LiteralOrRef).Optional("limit", PlanAttrType.IntOrRef)
                .WithMutation(StepMutationMetadata.PureRead), Read);
        registry.RegisterExecutable(
            new PlanStepSpec("AssertDesignations", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                .Required("actual", PlanAttrType.ValueOrRef).Required("expected", PlanAttrType.ValueOrRef)
                .WithMutation(StepMutationMetadata.PureRead), AssertSet);
        registry.RegisterExecutable(
            new PlanStepSpec("AssertDesignationDelta", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                .Required("before", PlanAttrType.ValueOrRef).Required("after", PlanAttrType.ValueOrRef)
                .Optional("mode", PlanAttrType.LiteralOrRef).Optional("load", PlanAttrType.ValueOrRef)
                .Required("added", PlanAttrType.ValueOrRef).Required("removed", PlanAttrType.ValueOrRef)
                .WithMutation(StepMutationMetadata.PureRead), AssertDelta);
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var args = new JsonObject();
        var a = step.Attributes;
        string Selector(string raw) => raw.StartsWith("$", StringComparison.Ordinal) ? ctx.ResolveString(raw) : raw;
        int Number(string key) => ctx.ResolveInt(a[key], "<ReadDesignations " + key + ">");
        string mapId = Selector(a["mapId"]);
        bool filtered = a.TryGetValue("defName", out string filter);
        string def = filtered ? Selector(filter) : null;
        int x = Number("x"), z = Number("z"), width = Number("width"), height = Number("height");
        int limit = a.ContainsKey("limit") ? Number("limit") : 128;
        if (string.IsNullOrWhiteSpace(mapId) || (filtered && string.IsNullOrWhiteSpace(def)) ||
            limit < 1 || limit > 1024 || x < 0 || z < 0 || width < 1 || height < 1 || (long)width * height > 4096)
            throw new TestPlanException(TestPlanErrorKind.StepError, "Invalid ReadDesignations mapId, rect, defName or limit.");
        args.Add("mapId", mapId);
        args.Add("x", x);
        args.Add("z", z);
        args.Add("width", width);
        args.Add("height", height);
        args.Add("limit", limit);
        if (filtered) args.Add("defName", def);
        var result = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_designations", args, ct);
        try
        {
            var sample = new DesignationEvidence(result);
            if (!SceneObservationTestPlanSteps.MatchesMap(mapId, result) || sample.Rect != (x, z, width, height) ||
                sample.DefName != def || sample.Limit != limit)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "ReadDesignations returned a different scope.", result);
        }
        catch (TestPlanException ex)
        {
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, ex.Message, result);
        }
        return result;
    }

    private static DesignationEvidence CompleteSample(JsonObject source)
    {
        var sample = new DesignationEvidence(source);
        sample.RequireComplete();
        return sample;
    }

    private static Task<object> AssertSet(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var actual = CompleteSample(ctx.ResolveValue(step.Attributes["actual"]) as JsonObject);
        var expected = actual.ParseEntries(PlanRowSet.ExpectedRows(ctx, step.Attributes["expected"]));
        DesignationEvidence.AssertSet("entries", expected, actual.Entries);
        var result = new JsonObject();
        result.Add("passed", true);
        result.Add("matchedCount", actual.Entries.Count);
        return Task.FromResult<object>(result);
    }

    private static Task<object> AssertDelta(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        var beforeJson = ctx.ResolveValue(step.Attributes["before"]) as JsonObject;
        var afterJson = ctx.ResolveValue(step.Attributes["after"]) as JsonObject;
        var before = CompleteSample(beforeJson);
        var after = CompleteSample(afterJson);
        before.CheckSelection(after);
        var domain = SnapshotDomainTestPlanStep.Check(ctx, step, beforeJson, afterJson);
        var added = after.ParseEntries(PlanRowSet.ExpectedRows(ctx, step.Attributes["added"]));
        var removed = before.ParseEntries(PlanRowSet.ExpectedRows(ctx, step.Attributes["removed"]));
        DesignationEvidence.AssertSet("added", added, after.Entries.Except(before.Entries));
        DesignationEvidence.AssertSet("removed", removed, before.Entries.Except(after.Entries));
        var result = new JsonObject();
        result.Add("passed", true);
        result.Add("addedCount", added.Count);
        result.Add("domain", domain);
        result.Add("removedCount", removed.Count);
        return Task.FromResult<object>(result);
    }

}
