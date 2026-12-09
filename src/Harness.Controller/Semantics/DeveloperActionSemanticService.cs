using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class DeveloperActionSemanticService
    {
        public static async Task<JsonObject> FindAsync(
            IGameRuntime runtime,
            string category,
            string label,
            string path,
            int? maxEntries,
            CancellationToken cancellationToken)
        {
            bool byLabel = !string.IsNullOrWhiteSpace(label);
            bool byPath = !string.IsNullOrWhiteSpace(path);
            if (byLabel == byPath)
                throw new ArgumentException("FindDeveloperAction requires exactly one of label or path.");
            if (maxEntries.HasValue && maxEntries.Value <= 0)
                throw new ArgumentOutOfRangeException("maxEntries");

            IDeveloperActionRuntime developerRuntime =
                AgentDeveloperActionRuntime.Resolve(runtime);
            JsonValue raw = await developerRuntime.ListDeveloperActionsAsync(
                category,
                label,
                path,
                maxEntries,
                cancellationToken);
            JsonObject result = RequireSuccess(
                raw,
                SemanticErrorKind.DeveloperActionUnavailable,
                "Developer action discovery failed.");

            bool? completeValue = SemanticJson.GetBool(result, "complete");
            if (!completeValue.HasValue)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Developer action discovery did not report whether the catalog result is complete.",
                    result);

            int? matchCountValue = SemanticJson.GetInt(result, "matchCount");
            if (!matchCountValue.HasValue)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Developer action discovery did not return matchCount.");
            int matchCount = matchCountValue.Value;

            if (!completeValue.Value)
            {
                JsonObject details = new JsonObject();
                details.Add("matchCount", matchCount);
                details.Add("complete", false);
                bool? catalogTruncated = SemanticJson.GetBool(result, "catalogTruncated");
                if (catalogTruncated.HasValue)
                    details.Add("catalogTruncated", catalogTruncated.Value);
                int? visitedCount = SemanticJson.GetInt(result, "visitedCount");
                if (visitedCount.HasValue)
                    details.Add("visitedCount", visitedCount.Value);
                string incompleteReason = SemanticJson.GetString(result, "incompleteReason");
                if (!string.IsNullOrEmpty(incompleteReason))
                    details.Add("incompleteReason", incompleteReason);
                if (!string.IsNullOrEmpty(category)) details.Add("category", category);
                details.Add(byLabel ? "label" : "path", byLabel ? label : path);
                throw new SemanticException(
                    SemanticErrorKind.DeveloperActionUnavailable,
                    "Developer action discovery was incomplete; selector uniqueness cannot be proven.",
                    details);
            }

            if (matchCount > 1)
            {
                JsonObject details = new JsonObject();
                details.Add("matchCount", matchCount);
                if (!string.IsNullOrEmpty(category)) details.Add("category", category);
                details.Add(byLabel ? "label" : "path", byLabel ? label : path);
                throw new SemanticException(
                    SemanticErrorKind.AmbiguousDeveloperAction,
                    "Developer action selector matched " + matchCount + " nodes; selection is fail-closed.",
                    details);
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "fixture.find_developer_action");
            output.Add("matchCount", matchCount);
            output.Add("complete", true);
            if (!string.IsNullOrEmpty(category)) output.Add("requestedCategory", category);
            output.Add(byLabel ? "requestedLabel" : "requestedPath", byLabel ? label : path);

            if (matchCount == 0)
            {
                output.Add("found", false);
                output.Add("visible", false);
                output.Add("active", false);
                output.Add("executable", false);
                return output;
            }

            JsonObject candidate = ReadSingleCandidate(result);
            CopyCandidate(candidate, output);
            output.Add("found", true);
            return output;
        }

        public static async Task<JsonObject> InvokeAsync(
            IGameRuntime runtime,
            string path,
            string policy,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("InvokeDeveloperAction requires an exact path.");
            if (string.IsNullOrWhiteSpace(policy))
                throw new ArgumentException("InvokeDeveloperAction requires a policy id.");

            JsonObject candidate = await FindAsync(
                runtime,
                null,
                null,
                path,
                8,
                cancellationToken);
            if (!(SemanticJson.GetBool(candidate, "found") ?? false))
                throw new SemanticException(
                    SemanticErrorKind.DeveloperActionNotFound,
                    "The requested developer action was not found.",
                    candidate);
            if (!(SemanticJson.GetBool(candidate, "visible") ?? false) ||
                !(SemanticJson.GetBool(candidate, "active") ?? false) ||
                !(SemanticJson.GetBool(candidate, "executable") ?? false))
                throw new SemanticException(
                    SemanticErrorKind.DeveloperActionUnavailable,
                    "The requested developer action is not a visible, active, executable vanilla Action node.",
                    candidate);

            IDeveloperActionRuntime developerRuntime =
                AgentDeveloperActionRuntime.Resolve(runtime);
            JsonValue raw = await developerRuntime.ExecuteDeveloperActionAsync(
                path,
                policy,
                cancellationToken);
            JsonObject result;
            try
            {
                result = RequireSuccess(
                    raw,
                    SemanticErrorKind.ActionRejected,
                    "Developer action execution failed.");
            }
            catch (SemanticException ex)
            {
                JsonObject rawObject = raw != null && raw.IsObject ? raw.AsObject() : null;
                JsonObject error = SemanticJson.GetObject(rawObject, "error");
                string code = SemanticJson.GetString(error, "code");
                if (string.Equals(code, "PolicyDenied", StringComparison.Ordinal) ||
                    string.Equals(code, "PolicyInvalid", StringComparison.Ordinal))
                {
                    throw new SemanticException(
                        SemanticErrorKind.DeveloperActionDenied,
                        ex.Message,
                        rawObject);
                }
                throw;
            }

            JsonObject output = new JsonObject();
            CopyCandidate(candidate, output);
            output.Add("ok", true);
            output.Add("command", "fixture.invoke_developer_action");
            output.Add("executed", SemanticJson.GetBool(result, "executed") ?? false);
            string policyId = SemanticJson.GetString(result, "policyId");
            string policyVersion = SemanticJson.GetString(result, "policyVersion");
            string policySha256 = SemanticJson.GetString(result, "policySha256");
            if (!string.IsNullOrEmpty(policyId)) output.Add("policyId", policyId);
            if (!string.IsNullOrEmpty(policyVersion)) output.Add("policyVersion", policyVersion);
            if (!string.IsNullOrEmpty(policySha256)) output.Add("policySha256", policySha256);
            return output;
        }

        private static JsonObject ReadSingleCandidate(JsonObject result)
        {
            JsonValue value;
            if (!result.TryGet("actions", out value) || !value.IsArray || value.AsArray().Count != 1)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Developer action discovery reported one match but did not return exactly one candidate.");
            JsonValue item = value.AsArray()[0];
            if (!item.IsObject)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Developer action candidate is not an object.");
            return item.AsObject();
        }

        private static void CopyCandidate(JsonObject source, JsonObject target)
        {
            CopyString(source, target, "path");
            CopyString(source, target, "label");
            CopyString(source, target, "category");
            CopyString(source, target, "actionType");
            CopyBool(source, target, "visible");
            CopyBool(source, target, "active");
            CopyBool(source, target, "hasChildren");
            CopyBool(source, target, "executable");
        }

        private static void CopyString(JsonObject source, JsonObject target, string name)
        {
            string value = SemanticJson.GetString(source, name);
            if (value != null) target.Add(name, value);
        }

        private static void CopyBool(JsonObject source, JsonObject target, string name)
        {
            bool? value = SemanticJson.GetBool(source, name);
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
