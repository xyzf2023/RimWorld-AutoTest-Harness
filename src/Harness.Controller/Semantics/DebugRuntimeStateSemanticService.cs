using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class DebugRuntimeStateSemanticService
    {
        public static async Task<JsonObject> ObserveAsync(
            IGameRuntime runtime,
            CancellationToken cancellationToken)
        {
            IDebugRuntimeStateRuntime debugRuntime =
                AgentDebugRuntimeStateRuntime.Resolve(runtime);
            JsonValue raw = await debugRuntime.GetDebugStateAsync(cancellationToken);
            JsonObject result = RequireSuccess(
                raw,
                SemanticErrorKind.DebugRuntimeStateUnavailable,
                "Debug runtime-state observation failed.");

            JsonObject output = NormalizeState(result, "Debug runtime-state observation");
            output.Add("ok", true);
            output.Add("command", "runtime.observe_debug_state");
            return output;
        }

        public static async Task<JsonObject> EnsureAsync(
            IGameRuntime runtime,
            bool? devMode,
            bool? godMode,
            bool? unlimitedPower,
            CancellationToken cancellationToken)
        {
            if (!devMode.HasValue && !godMode.HasValue && !unlimitedPower.HasValue)
                throw new ArgumentException("EnsureDebugState requires devMode, godMode and/or unlimitedPower.");
            if (devMode.HasValue && !devMode.Value && godMode.HasValue && godMode.Value)
                throw new ArgumentException("EnsureDebugState cannot combine devMode=false with godMode=true.");

            IDebugRuntimeStateRuntime debugRuntime =
                AgentDebugRuntimeStateRuntime.Resolve(runtime);
            JsonValue raw = await debugRuntime.EnsureDebugStateAsync(
                devMode,
                godMode,
                unlimitedPower,
                cancellationToken);
            JsonObject result = RequireSuccess(
                raw,
                SemanticErrorKind.DebugRuntimeStateUnavailable,
                "Debug runtime-state mutation failed.");

            bool? verified = SemanticJson.GetBool(result, "verified");
            if (verified != true)
                throw new SemanticException(
                    SemanticErrorKind.DebugRuntimeStateVerificationFailed,
                    "Debug runtime-state mutation did not report verified=true.",
                    result);

            JsonObject beforeRaw = SemanticJson.GetObject(result, "before");
            JsonObject afterRaw = SemanticJson.GetObject(result, "after");
            JsonObject targetRaw = SemanticJson.GetObject(result, "effectiveTarget");
            if (beforeRaw == null || afterRaw == null || targetRaw == null)
                throw new SemanticException(
                    SemanticErrorKind.DebugRuntimeStateVerificationFailed,
                    "Debug runtime-state mutation did not return before/after/effectiveTarget state.",
                    result);

            JsonObject before = NormalizeState(beforeRaw, "Debug runtime-state before snapshot");
            JsonObject after = NormalizeState(afterRaw, "Debug runtime-state after snapshot");
            bool targetDev = RequireBool(targetRaw, "devMode", "Debug runtime-state effective target");
            bool targetGod = RequireBool(targetRaw, "godMode", "Debug runtime-state effective target");
            bool targetUnlimited = RequireBool(targetRaw, "unlimitedPower", "Debug runtime-state effective target");
            bool afterDev = RequireBool(after, "devMode", "Debug runtime-state after snapshot");
            bool afterGod = RequireBool(after, "godMode", "Debug runtime-state after snapshot");
            bool afterUnlimited = RequireBool(after, "unlimitedPower", "Debug runtime-state after snapshot");

            if (afterDev != targetDev || afterGod != targetGod || afterUnlimited != targetUnlimited)
            {
                JsonObject details = new JsonObject();
                details.Add("effectiveTarget", targetRaw);
                details.Add("after", afterRaw);
                throw new SemanticException(
                    SemanticErrorKind.DebugRuntimeStateVerificationFailed,
                    "Debug runtime-state after snapshot does not match the effective target.",
                    details);
            }

            if (godMode == true && (!afterDev || !afterGod))
                throw new SemanticException(
                    SemanticErrorKind.DebugRuntimeStateVerificationFailed,
                    "godMode=true requires the verified after-state to have both DevMode and GodMode enabled.",
                    after);
            if (devMode == false && (afterDev || afterGod))
                throw new SemanticException(
                    SemanticErrorKind.DebugRuntimeStateVerificationFailed,
                    "devMode=false requires the verified after-state to have both DevMode and GodMode disabled.",
                    after);

            JsonObject requested = new JsonObject();
            if (devMode.HasValue) requested.Add("devMode", devMode.Value);
            if (godMode.HasValue) requested.Add("godMode", godMode.Value);
            if (unlimitedPower.HasValue) requested.Add("unlimitedPower", unlimitedPower.Value);

            JsonObject target = new JsonObject();
            target.Add("devMode", targetDev);
            target.Add("godMode", targetGod);
            target.Add("unlimitedPower", targetUnlimited);

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "runtime.ensure_debug_state");
            output.Add("changed", SemanticJson.GetBool(result, "changed") ?? false);
            output.Add("verified", true);
            output.Add("requested", requested);
            output.Add("effectiveTarget", target);
            output.Add("before", before);
            output.Add("after", after);
            output.Add("devMode", afterDev);
            output.Add("godMode", afterGod);
            output.Add(
                "showDevGizmos",
                RequireBool(after, "showDevGizmos", "Debug runtime-state after snapshot"));
            output.Add("unlimitedPower", afterUnlimited);
            return output;
        }

        private static JsonObject NormalizeState(JsonObject source, string context)
        {
            JsonObject output = new JsonObject();
            output.Add("devMode", RequireBool(source, "devMode", context));
            output.Add("godMode", RequireBool(source, "godMode", context));
            output.Add("showDevGizmos", RequireBool(source, "showDevGizmos", context));
            output.Add("unlimitedPower", RequireBool(source, "unlimitedPower", context));
            return output;
        }

        private static bool RequireBool(JsonObject source, string name, string context)
        {
            bool? value = SemanticJson.GetBool(source, name);
            if (!value.HasValue)
                throw new SemanticException(
                    SemanticErrorKind.DebugRuntimeStateVerificationFailed,
                    context + " is missing boolean '" + name + "'.",
                    source);
            return value.Value;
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
