using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class DeveloperActionChildrenSemanticService
    {
        public static async Task<JsonObject> ListAsync(
            IGameRuntime runtime,
            string parentPath,
            string category,
            string label,
            int? maxEntries,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(parentPath))
                throw new ArgumentException("Developer action child discovery requires an exact parentPath.");
            if (maxEntries.HasValue && maxEntries.Value <= 0)
                throw new ArgumentOutOfRangeException("maxEntries");

            IDeveloperActionChildrenRuntime developerRuntime =
                AgentDeveloperActionChildrenRuntime.Resolve(runtime);
            JsonValue raw = await developerRuntime.ListDeveloperActionChildrenAsync(
                parentPath,
                category,
                label,
                maxEntries,
                cancellationToken);
            JsonObject result = RequireSuccess(
                raw,
                SemanticErrorKind.DeveloperActionUnavailable,
                "Developer action child discovery failed.");

            bool? completeValue = SemanticJson.GetBool(result, "complete");
            if (!completeValue.HasValue)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Developer action child discovery did not report whether the directed result is complete.",
                    result);

            bool? parentFoundValue = SemanticJson.GetBool(result, "parentFound");
            if (!parentFoundValue.HasValue)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Developer action child discovery did not report parentFound.",
                    result);

            int? matchCountValue = SemanticJson.GetInt(result, "matchCount");
            int? returnedCountValue = SemanticJson.GetInt(result, "returnedCount");
            if (!matchCountValue.HasValue || !returnedCountValue.HasValue)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Developer action child discovery did not return matchCount/returnedCount.",
                    result);

            bool? resultTruncatedValue = SemanticJson.GetBool(result, "resultTruncated");
            if (!resultTruncatedValue.HasValue)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Developer action child discovery did not report resultTruncated.",
                    result);
            bool resultTruncated = resultTruncatedValue.Value;

            if (!completeValue.Value || resultTruncated)
            {
                JsonObject details = new JsonObject();
                details.Add("parentPath", parentPath);
                details.Add("parentFound", parentFoundValue.Value);
                details.Add("complete", completeValue.Value);
                details.Add("matchCount", matchCountValue.Value);
                details.Add("returnedCount", returnedCountValue.Value);
                details.Add("resultTruncated", resultTruncated);
                bool? childrenTruncated = SemanticJson.GetBool(result, "childrenTruncated");
                if (childrenTruncated.HasValue)
                    details.Add("childrenTruncated", childrenTruncated.Value);
                int? directChildCount = SemanticJson.GetInt(result, "directChildCount");
                if (directChildCount.HasValue)
                    details.Add("directChildCount", directChildCount.Value);
                int? examinedCount = SemanticJson.GetInt(result, "examinedCount");
                if (examinedCount.HasValue)
                    details.Add("examinedCount", examinedCount.Value);
                string incompleteReason = SemanticJson.GetString(result, "incompleteReason");
                if (!string.IsNullOrEmpty(incompleteReason))
                    details.Add("incompleteReason", incompleteReason);
                if (!string.IsNullOrEmpty(category)) details.Add("category", category);
                if (!string.IsNullOrEmpty(label)) details.Add("label", label);

                throw new SemanticException(
                    SemanticErrorKind.DeveloperActionUnavailable,
                    "Developer action child discovery was incomplete; the direct-child set cannot be treated as authoritative.",
                    details);
            }

            JsonValue actions;
            if (!result.TryGet("actions", out actions) || !actions.IsArray)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Developer action child discovery did not return an actions array.",
                    result);
            if (actions.AsArray().Count != returnedCountValue.Value)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Developer action child discovery returnedCount does not match the actions array length.",
                    result);

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "fixture.list_developer_action_children");
            output.Add("parentPath", parentPath);
            output.Add("parentFound", parentFoundValue.Value);
            output.Add("complete", true);
            output.Add("matchCount", matchCountValue.Value);
            output.Add("returnedCount", returnedCountValue.Value);
            if (!string.IsNullOrEmpty(category)) output.Add("requestedCategory", category);
            if (!string.IsNullOrEmpty(label)) output.Add("requestedLabel", label);

            CopyInt(result, output, "parentMatchCount");
            CopyInt(result, output, "directChildCount");
            CopyInt(result, output, "examinedCount");

            JsonValue parent;
            if (result.TryGet("parent", out parent) && parent.IsObject)
                output.Add("parent", parent);
            output.Add("actions", actions);
            return output;
        }

        private static void CopyInt(JsonObject source, JsonObject target, string name)
        {
            int? value = SemanticJson.GetInt(source, name);
            if (value.HasValue) target.Add(name, value.Value);
        }

        private static JsonObject RequireSuccess(
            JsonValue raw,
            SemanticErrorKind errorKind,
            string message)
        {
            JsonObject result = SemanticJson.ResultObject(raw, message);
            bool? success = SemanticJson.GetBool(result, "success");
            if (success != true)
            {
                JsonObject error = SemanticJson.GetObject(result, "error");
                string detail = SemanticJson.GetString(error, "message");
                throw new SemanticException(
                    errorKind,
                    string.IsNullOrEmpty(detail) ? message : detail,
                    result);
            }
            return result;
        }
    }
}
