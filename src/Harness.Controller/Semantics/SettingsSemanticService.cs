using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class SettingsSemanticService
    {
        public static async Task<JsonValue> GetAsync(
            IGameRuntime runtime,
            string modId,
            string settingPath,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                throw new ArgumentException("--mod is required for mod-settings-get.");
            }

            JsonObject result = SemanticJson.ResultObject(
                await runtime.GetModSettingsAsync(modId, cancellationToken),
                "get_mod_settings returned a non-object result.");

            JsonObject settings = SemanticJson.GetObject(result, "settings") ?? result;
            JsonValue value = string.IsNullOrWhiteSpace(settingPath)
                ? (JsonValue)settings
                : SemanticJson.GetPathValue(settings, settingPath);

            if (value == null)
            {
                JsonObject details = new JsonObject();
                details.Add("modId", modId);
                details.Add("setting", settingPath);
                throw new SemanticException(
                    SemanticErrorKind.SettingNotFound,
                    "Setting '" + settingPath + "' was not found in mod '" + modId + "'.",
                    details);
            }

            return value;
        }

        public static async Task<JsonObject> SetAsync(
            IGameRuntime runtime,
            string modId,
            string settingPath,
            JsonValue requested,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                throw new ArgumentException("--mod is required for mod-settings-set.");
            }

            if (string.IsNullOrWhiteSpace(settingPath))
            {
                throw new ArgumentException("--setting is required for mod-settings-set.");
            }

            JsonValue before = await GetAsync(runtime, modId, settingPath, cancellationToken);

            JsonObject values = new JsonObject();
            values.Add(settingPath, requested);
            JsonObject updateResult = SemanticJson.ResultObject(
                await runtime.UpdateModSettingsAsync(modId, values, cancellationToken),
                "update_mod_settings returned a non-object result.");

            JsonValue after = await GetAsync(runtime, modId, settingPath, cancellationToken);

            if (!SemanticJson.SameJsonValue(after, requested))
            {
                JsonObject details = new JsonObject();
                details.Add("modId", modId);
                details.Add("setting", settingPath);
                details.Add("before", before);
                details.Add("requested", requested);
                details.Add("after", after);
                throw new SemanticException(
                    SemanticErrorKind.SettingVerificationFailed,
                    "update_mod_settings reported success but the setting value did not change as requested.",
                    details);
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "mod.settings.set");
            output.Add("modId", modId);
            output.Add("setting", settingPath);
            output.Add("before", before);
            output.Add("requested", requested);
            output.Add("after", after);
            output.Add("changed", !SemanticJson.SameJsonValue(before, requested));
            output.Add("verified", true);
            return output;
        }
    }
}
