using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class LoadedDefTestPlanStep
{
    private static readonly Regex FieldName = new Regex(@"\A[A-Za-z_][A-Za-z_0-9]{0,63}\z");

    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(
            new PlanStepSpec("ReadLoadedDef", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
                .Required("defType", PlanAttrType.LiteralOrRef)
                .Required("defName", PlanAttrType.LiteralOrRef)
                .Optional("fields", PlanAttrType.LiteralOrRef)
                .WithValidation(ValidateLiterals)
                .WithSingleGameRequest()
                .WithMutation(StepMutationMetadata.PureRead), Read);
    }

    private static void ValidateLiterals(TestPlanStepValidationContext context, TestStepModel step)
    {
        foreach (string key in new[] { "defType", "defName", "fields" })
        {
            if (!step.Attributes.TryGetValue(key, out string raw) || raw.StartsWith("$", StringComparison.Ordinal))
                continue;
            try
            {
                if (key == "fields") ParseFields(raw);
                else ValidateSelector(key, raw);
            }
            catch (TestPlanException ex)
            {
                context.Error(ex.Message);
            }
        }
    }

    private static void ValidateSelector(string key, string value)
    {
        int max = key == "defType" ? 128 : 256;
        if (string.IsNullOrWhiteSpace(value) || value.Trim() != value || value.Length > max)
            throw new TestPlanException(TestPlanErrorKind.StepError,
                "<ReadLoadedDef " + key + "> requires 1.." + max + " characters without surrounding whitespace.");
    }

    private static string[] ParseFields(string raw)
    {
        string[] fields = raw.Split(',').Select(name => name.Trim()).ToArray();
        if (fields.Length > 16 || fields.Any(name => !FieldName.IsMatch(name)) ||
            new HashSet<string>(fields, StringComparer.Ordinal).Count != fields.Length)
            throw new TestPlanException(TestPlanErrorKind.StepError,
                "<ReadLoadedDef fields> requires 1..16 distinct simple field names of up to 64 characters.");
        return fields;
    }

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext context, TestStepModel step,
        CancellationToken ct)
    {
        string Resolve(string key)
        {
            string raw = step.Attributes[key];
            if (!raw.StartsWith("$", StringComparison.Ordinal)) return raw;
            return context.ResolveValue(raw) as string ?? throw new TestPlanException(TestPlanErrorKind.StepError,
                "<ReadLoadedDef " + key + "> must resolve to a string.");
        }

        string defType = Resolve("defType");
        string defName = Resolve("defName");
        ValidateSelector("defType", defType);
        ValidateSelector("defName", defName);
        string[] fields = step.Attributes.ContainsKey("fields") ? ParseFields(Resolve("fields")) : Array.Empty<string>();
        var args = new JsonObject();
        args.Add("defType", defType);
        args.Add("defName", defName);
        if (fields.Length > 0)
        {
            var names = new JsonArray();
            foreach (string field in fields) names.Add(new JsonString(field));
            args.Add("fields", names);
        }

        JsonObject result = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_loaded_def", args, ct);
        LoadedDefEvidence.Verify(result, defType, defName, fields);
        return result;
    }
}
