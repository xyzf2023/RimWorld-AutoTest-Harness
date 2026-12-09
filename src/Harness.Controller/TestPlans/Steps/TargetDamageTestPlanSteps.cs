using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class TargetDamageTestPlanSteps
{
    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(
            new PlanStepSpec("BeginTargetDamage", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .Required("mapId", PlanAttrType.LiteralOrRef).Required("targetIds", PlanAttrType.LiteralOrRefList)
                .WithValidation((v, step) =>
                {
                    if (step.Attributes.TryGetValue("targetIds", out var raw) && !ValidTargets(Tokens(raw)))
                        v.Error("<BeginTargetDamage targetIds> requires 1..16 distinct non-empty IDs or references.");
                })
                .WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Begin);
        RegisterInterval(registry, "ReadTargetDamage", "rimautotest/read_target_damage");
        RegisterInterval(registry, "EndTargetDamage", "rimautotest/end_target_damage");
        registry.RegisterExecutable(
            new PlanStepSpec("AssertTargetDamage", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
                .Required("interval", PlanAttrType.ValueOrRef).Required("targetId", PlanAttrType.LiteralOrRef)
                .Required("outcome", PlanAttrType.String).Optional("sequence", PlanAttrType.IntOrRef)
                .Optional("damageDef", PlanAttrType.LiteralOrRef).Optional("instigatorId", PlanAttrType.LiteralOrRef)
                .WithValidation(ValidateMatch).WithMutation(StepMutationMetadata.PureRead), Match);
    }

    private static string[] Tokens(string raw) => raw.Split(',').Select(item => item.Trim()).ToArray();

    private static bool ValidTargets(string[] ids) => ids.Length >= 1 && ids.Length <= 16 &&
        ids.All(id => !string.IsNullOrWhiteSpace(id)) && new HashSet<string>(ids, StringComparer.Ordinal).Count == ids.Length;

    private static string ResolveText(TestPlanContext context, string raw)
    {
        string text = raw.StartsWith("$", StringComparison.Ordinal) ? context.ResolveValue(raw) as string : raw;
        if (string.IsNullOrWhiteSpace(text))
            throw new TestPlanException(TestPlanErrorKind.StepError, "Expected a non-empty string for " + raw + ".");
        return text;
    }

    private static async Task<object> Begin(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        string mapId = ResolveText(context, step.Attributes["mapId"]);
        var ids = Tokens(step.Attributes["targetIds"]).Select(token => ResolveText(context, token)).ToArray();
        if (!ValidTargets(ids))
            throw new TestPlanException(TestPlanErrorKind.StepError, "Expected 1..16 distinct resolved target IDs.");
        var targets = new JsonArray();
        foreach (string id in ids) targets.Add(new JsonString(id));
        var args = new JsonObject();
        args.Add("mapId", mapId);
        args.Add("targetIds", targets);
        var result = await PlanNativeTool.CallAsync(runtime, "rimautotest/begin_target_damage", args, ct);
        context.TargetDamage.AcceptBegin(result, mapId, targets);
        return result;
    }

    private static void RequireReference(TestPlanStepValidationContext v, TestStepModel step, string key)
    {
        if (step.Attributes.TryGetValue(key, out var raw) && !raw.StartsWith("$", StringComparison.Ordinal))
            v.Error("<" + step.ElementName + " " + key + "> requires a result reference.");
    }

    private static void RegisterInterval(TestPlanStepRegistry registry, string name, string tool)
    {
        registry.RegisterExecutable(
            new PlanStepSpec(name, TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .Required("cursor", PlanAttrType.ValueOrRef).WithValidation((v, s) => RequireReference(v, s, "cursor"))
                .WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead),
            async (runtime, context, step, ct) =>
            {
                var cursor = context.ResolveValue(step.Attributes["cursor"]) as JsonObject;
                var scope = context.TargetDamage.ScopeForCursor(cursor);
                var args = new JsonObject();
                args.Add("cursor", cursor);
                var result = await PlanNativeTool.CallAsync(runtime, tool, args, ct);
                context.TargetDamage.AcceptInterval(result, cursor, scope);
                return result;
            });
    }

    private static void ValidateMatch(TestPlanStepValidationContext v, TestStepModel step)
    {
        RequireReference(v, step, "interval");
        TestPlanStepValidation.ValidatePositiveLiteralIndex(v, step, "sequence");
        if (!step.Attributes.TryGetValue("outcome", out var outcome)) return;
        switch (outcome)
        {
            case "noCall":
                if (step.Attributes.ContainsKey("sequence") || step.Attributes.ContainsKey("damageDef") || step.Attributes.ContainsKey("instigatorId"))
                    v.Error("A noCall assertion covers all calls for the target and does not accept event filters.");
                break;
            case "applied":
            case "zero":
            case "absorbed":
            case "skippedDestroyed":
            case "skippedZero": break;
            default: v.Error("Unknown target damage outcome: " + outcome); break;
        }
    }

    private static Task<object> Match(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        var a = step.Attributes;
        var interval = context.ResolveValue(a["interval"]) as JsonObject;
        if (!context.TargetDamage.IsVerifiedInterval(interval))
            throw new TestPlanException(TestPlanErrorKind.StepError, "AssertTargetDamage requires a verified ReadTargetDamage or EndTargetDamage interval.");
        var scope = GetObject(interval, "baseline");
        string target = ResolveText(context, a["targetId"]);
        if (!TargetDamageEvidence.Contains(TargetDamageEvidence.ArrayField(scope, "targetIds"), target))
            throw new TestPlanException(TestPlanErrorKind.AssertionFailed, "Target was outside the observed set: " + target);

        string outcome = a["outcome"];
        string def = a.TryGetValue("damageDef", out var defRef) ? ResolveText(context, defRef) : null;
        string source = a.TryGetValue("instigatorId", out var srcRef) ? ResolveText(context, srcRef) : null;
        long? sequence = null;
        if (a.TryGetValue("sequence", out var seqRef))
        {
            if (!TestPlanValidator.TryParseInt(context.ResolveString(seqRef), out var n) || n < 1)
                throw new TestPlanException(TestPlanErrorKind.StepError, "sequence must resolve to a positive integer.");
            sequence = n;
        }

        var events = TargetDamageEvidence.ArrayField(interval, "events");
        JsonObject matched = null;
        int count = 0;
        for (int i = 0; i < events.Count; i++)
        {
            var row = (JsonObject)events[i];
            if (GetString(row, "targetId") != target) continue;
            if (outcome != "noCall" && (GetString(row, "outcome") != outcome ||
                (sequence.HasValue && GetLong(row, "sequence") != sequence) ||
                (def != null && GetString(row, "damageDef") != def) ||
                (source != null && GetString(row, "instigatorId") != source))) continue;
            count++;
            matched = row;
        }
        int expected = outcome == "noCall" ? 0 : 1;
        if (count != expected)
            throw new TestPlanException(TestPlanErrorKind.AssertionFailed,
                "Expected " + expected + " matching TakeDamage calls for " + target + " (" + outcome + "), found " + count + ".");
        var result = new JsonObject();
        result.Add("passed", true);
        result.Add("gameId", GetString(scope, "gameId"));
        result.Add("mapId", GetString(scope, "mapId"));
        result.Add("targetId", target);
        result.Add("outcome", outcome);
        result.Add("matchCount", count);
        result.Add("event", (JsonValue)matched ?? JsonValue.Null);
        return Task.FromResult<object>(result);
    }
}
