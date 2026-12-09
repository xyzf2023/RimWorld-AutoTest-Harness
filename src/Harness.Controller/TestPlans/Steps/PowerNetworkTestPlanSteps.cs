using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class PowerNetworkTestPlanSteps
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(new PlanStepSpec("ReadPowerNetwork", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("mapId", PlanAttrType.LiteralOrRef).Required("anchorThingId", PlanAttrType.LiteralOrRef)
            .Optional("limit", PlanAttrType.IntOrRef).WithValidation(ValidateRead)
            .WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Read);
        registry.RegisterExecutable(new PlanStepSpec("AssertPowerNetworkRelation", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
            .Required("left", PlanAttrType.ValueOrRef).Required("right", PlanAttrType.ValueOrRef)
            .Required("relation", PlanAttrType.String).WithValidation((validation, step) =>
            {
                foreach (string side in new[] { "left", "right" })
                    if (step.Attributes.TryGetValue(side, out var raw) && !raw.StartsWith("$", StringComparison.Ordinal))
                        validation.Error("<AssertPowerNetworkRelation " + side + "> requires a sample reference.");
                if (step.Attributes.TryGetValue("relation", out var relation) && relation != "same" && relation != "separate")
                    validation.Error("<AssertPowerNetworkRelation relation> requires same or separate.");
            }).WithMutation(StepMutationMetadata.PureRead), AssertRelation);
    }

    private static bool ExactMapId(string id) => id != null && id.StartsWith("Map_", StringComparison.Ordinal) &&
        int.TryParse(id.Substring(4), NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
        id == "Map_" + number.ToString(CultureInfo.InvariantCulture);

    private static bool ExactThingId(string id) =>
        id != null && id.StartsWith("Thing_", StringComparison.Ordinal) && id.Length > 6 && id.Trim() == id;

    private static void ValidateRead(TestPlanStepValidationContext validation, TestStepModel step)
    {
        if (step.Attributes.TryGetValue("mapId", out var map) && !map.StartsWith("$", StringComparison.Ordinal) && !ExactMapId(map))
            validation.Error("<ReadPowerNetwork mapId> requires a canonical Map_N identity.");
        if (step.Attributes.TryGetValue("anchorThingId", out var id) && !id.StartsWith("$", StringComparison.Ordinal) && !ExactThingId(id))
            validation.Error("<ReadPowerNetwork anchorThingId> requires an exact Thing load ID.");
        if (step.Attributes.TryGetValue("limit", out var raw) && TestPlanValidator.TryParseInt(raw, out long limit) &&
            (limit < 1 || limit > 1024)) validation.Error("<ReadPowerNetwork limit> requires 1..1024.");
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        string map = ctx.ResolveValue(step.Attributes["mapId"]) as string;
        string anchor = ctx.ResolveThingId(step.Attributes["anchorThingId"]);
        int limit = step.Attributes.TryGetValue("limit", out var raw) ? ctx.ResolveInt(raw, "limit") : 128;
        if (!ExactMapId(map) || !ExactThingId(anchor) || limit < 1 || limit > 1024)
            throw new TestPlanException(TestPlanErrorKind.StepError, "Invalid power network map, anchor or limit.");
        var args = new JsonObject();
        args.Add("mapId", map);
        args.Add("anchorThingId", anchor);
        args.Add("limit", limit);
        JsonObject sample = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_power_network", args, ct);
        PowerNetworkEvidence.Verify(sample, map, anchor, limit);
        return sample;
    }

    private static Task<object> AssertRelation(IGameRuntime runtime, TestPlanContext ctx, TestStepModel step, CancellationToken ct)
    {
        JsonObject Endpoint(string side)
        {
            var sample = ctx.ResolveValue(step.Attributes[side]) as JsonObject;
            ctx.SnapshotDomain.RequirePowerNetwork(sample);
            if (GetString(sample, "status") != "connected" || GetBool(sample, "complete") != true)
                throw new TestPlanException(TestPlanErrorKind.StepError, "Power network comparison requires complete, connected samples.");
            return sample;
        }

        var left = Endpoint("left");
        var right = Endpoint("right");
        string leftAnchor = GetString(left, "anchorThingId"), rightAnchor = GetString(right, "anchorThingId");
        if (leftAnchor == rightAnchor || GetString(left, "mapId") != GetString(right, "mapId") ||
            GetString(left, "gameId") != GetString(right, "gameId") || GetInt(left, "gameTick") != GetInt(right, "gameTick"))
            throw new TestPlanException(TestPlanErrorKind.StepError, "Power network comparison requires distinct anchors on the same map, Game and tick.");

        string actual = CompareMembers(left, right);
        if (step.Attributes["relation"] != actual)
            throw new TestPlanException(TestPlanErrorKind.AssertionFailed,
                $"Power networks at {leftAnchor} and {rightAnchor} are {actual}, expected {step.Attributes["relation"]}.");
        var result = new JsonObject();
        result.Add("passed", true);
        result.Add("relation", actual);
        result.Add("gameId", GetString(left, "gameId"));
        result.Add("gameTick", GetInt(left, "gameTick").Value);
        result.Add("mapId", GetString(left, "mapId"));
        result.Add("leftAnchorThingId", leftAnchor);
        result.Add("rightAnchorThingId", rightAnchor);
        return Task.FromResult<object>(result);
    }

    private static string CompareMembers(JsonObject left, JsonObject right)
    {
        left.TryGet("members", out var leftRaw);
        right.TryGet("members", out var rightRaw);
        var leftRows = (JsonArray)leftRaw;
        var rightRows = (JsonArray)rightRaw;
        var defs = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < leftRows.Count; i++)
        {
            var row = (JsonObject)leftRows[i];
            defs.Add(GetString(row, "thingId"), GetString(row, "defName"));
        }
        int shared = 0;
        for (int i = 0; i < rightRows.Count; i++)
        {
            var row = (JsonObject)rightRows[i];
            if (!defs.TryGetValue(GetString(row, "thingId"), out string expectedDef)) continue;
            if (GetString(row, "defName") != expectedDef)
                throw new TestPlanException(TestPlanErrorKind.StepError, "Conflicting Defs for the same power network member.");
            shared++;
        }
        if (shared == 0) return "separate";
        if (shared == leftRows.Count && shared == rightRows.Count) return "same";
        throw new TestPlanException(TestPlanErrorKind.StepError, "Power network member sets partially overlap.");
    }
}
