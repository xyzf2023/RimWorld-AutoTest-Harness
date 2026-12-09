using System;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal static class LoadedDefEvidence
{
    internal static void Verify(JsonObject result, string defType, string defName, string[] fields)
    {
        void Require(bool valid, string detail)
        {
            if (!valid)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "Invalid ReadLoadedDef evidence: " + detail + ".", result);
        }

        Require(SemanticJson.GetBool(result, "success") == true && SemanticJson.GetBool(result, "readOnly") == true &&
            SemanticJson.GetString(result, "source") == "DefDatabase", "sample header");
        Require(SemanticJson.GetString(result, "defType") == defType &&
            SemanticJson.GetString(result, "defName") == defName, "different requested identity");
        string status = SemanticJson.GetString(result, "status");
        bool supported = defType == "ThingDef" || defType == "HediffDef" || defType == "JobDef" ||
            defType == "RecipeDef" || defType == "ResearchProjectDef";
        Require(supported == (status != "unsupportedType"), "status contradicts the type policy");
        bool? expectedExists;
        switch (status)
        {
            case "found": expectedExists = true; break;
            case "missing":
            case "typeMismatch": expectedExists = false; break;
            case "unsupportedType":
            case "ambiguousIdentity":
            case "insufficientSample": expectedExists = null; break;
            default: throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                "Unknown ReadLoadedDef status.", result);
        }

        Require(result.TryGet("exists", out JsonValue exists) && (expectedExists.HasValue
            ? exists.IsBool && exists.AsBool() == expectedExists.Value : exists.IsNull), "existence contradicts status");
        JsonObject samples = SemanticJson.GetObject(result, "fields");
        Require(samples != null, "missing field samples");
        if (status != "found")
        {
            Require(samples.Count == 0, "field values without a resolved Def");
            if (status == "insufficientSample")
            {
                Require((IsAbsent(result, "actualType") || HasText(result, "actualType")) &&
                    (IsAbsent(result, "packageId") || (result.TryGetString("packageId", out string id) &&
                    string.IsNullOrWhiteSpace(id))), "invalid partial identity");
            }
            else
                Require(IsAbsent(result, "actualType") && IsAbsent(result, "packageId"),
                    "resolved identity without a matching Def");
            return;
        }

        Require(HasText(result, "actualType") && HasText(result, "packageId"), "missing loaded identity");
        Require(samples.Count == fields.Length, "wrong number of field samples");
        foreach (string field in fields)
        {
            JsonObject sample = SemanticJson.GetObject(samples, field);
            Require(sample != null, "missing requested field " + field);
            string fieldStatus = SemanticJson.GetString(sample, "status");
            sample.TryGet("value", out JsonValue value);
            var policy = FieldPolicy(field);
            bool allowed = policy.owner == defType || (field == "researchPrerequisites" && defType == "ThingDef");
            if (!allowed)
            {
                Require(fieldStatus == (policy.owner == null ? "unauthorizedField" : "fieldNotFound") &&
                    IsAbsent(sample, "kind") && IsAbsent(sample, "value"), "field policy for " + field);
                continue;
            }

            Require(SemanticJson.GetString(sample, "kind") == policy.kind, "wrong kind for " + field);
            switch (fieldStatus)
            {
                case "ok":
                    Require(MatchesValue(value, policy.kind, policy.referenceType),
                        "wrong value or reference type for " + field);
                    break;
                case "unresolvedReference":
                    Require(IsAbsent(sample, "value"), "unexpected value for " + fieldStatus);
                    break;
                case "ambiguousIdentity":
                case "insufficientSample":
                    Require(policy.kind != "type" && IsAbsent(sample, "value"), "invalid " + fieldStatus);
                    break;
                default:
                    Require(false, "unknown field status for " + field);
                    break;
            }
        }
    }

    private static (string owner, string kind, string referenceType) FieldPolicy(string field) => field switch
    {
        "thingClass" => ("ThingDef", "type", null),
        "hediffClass" => ("HediffDef", "type", null),
        "driverClass" => ("JobDef", "type", null),
        "recipes" => ("ThingDef", "references", "RecipeDef"),
        "spawnThingOnRemoved" => ("HediffDef", "reference", "ThingDef"),
        "researchPrerequisite" => ("RecipeDef", "reference", "ResearchProjectDef"),
        "researchPrerequisites" => ("RecipeDef", "references", "ResearchProjectDef"),
        "addsHediff" => ("RecipeDef", "reference", "HediffDef"),
        "recipeUsers" => ("RecipeDef", "references", "ThingDef"),
        "prerequisites" => ("ResearchProjectDef", "references", "ResearchProjectDef"),
        _ => (null, null, null)
    };

    private static bool MatchesValue(JsonValue value, string kind, string referenceType) => kind switch
    {
        "type" => value != null && value.IsString && !string.IsNullOrWhiteSpace(value.AsString()),
        "reference" => MatchesReference(value, referenceType),
        "references" => MatchesReferences(value, referenceType),
        _ => false
    };

    private static bool MatchesReferences(JsonValue value, string defType)
    {
        if (!(value is JsonArray rows) || rows.Count > 256) return false;
        for (int i = 0; i < rows.Count; i++)
            if (!MatchesReference(rows[i], defType)) return false;
        return true;
    }

    private static bool MatchesReference(JsonValue value, string defType)
    {
        return value is JsonObject reference && SemanticJson.GetString(reference, "defType") == defType &&
            HasText(reference, "defName") && HasText(reference, "actualType") && HasText(reference, "packageId");
    }

    private static bool HasText(JsonObject value, string key) =>
        !string.IsNullOrWhiteSpace(SemanticJson.GetString(value, key));

    private static bool IsAbsent(JsonObject value, string key) =>
        !value.TryGet(key, out JsonValue member) || member.IsNull;
}
