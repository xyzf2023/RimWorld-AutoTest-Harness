using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class FloatMenuSemanticService
    {
        public static async Task<JsonObject> OpenAsync(
            IGameRuntime runtime,
            string pawnId,
            int x,
            int z,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(pawnId))
                throw new ArgumentException("OpenFloatMenu requires a pawn actor.");

            await PawnSemanticService.SnapshotAsync(runtime, pawnId, cancellationToken);
            await runtime.SelectPawnAsync(pawnId, cancellationToken);

            JsonValue raw = await runtime.OpenContextMenuAtCellAsync(x, z, cancellationToken);
            JsonObject result = RequireSuccess(
                raw,
                SemanticErrorKind.FloatMenuNotOpen,
                "open_context_menu failed.");
            long menuId = SemanticJson.GetLong(result, "menuId") ?? 0;
            if (menuId <= 0)
            {
                JsonObject details = new JsonObject();
                details.Add("pawnId", pawnId);
                details.Add("target", SemanticJson.PositionObject(x, z));
                details.Add("message", SemanticJson.GetString(result, "message"));
                throw new SemanticException(
                    SemanticErrorKind.FloatMenuNotOpen,
                    "The right-click was dispatched but no FloatMenu remained open.",
                    details);
            }

            JsonArray options = NormalizeOptions(result);
            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "interaction.open_float_menu");
            output.Add("pawnId", pawnId);
            output.Add("target", SemanticJson.PositionObject(x, z));
            output.Add("menuId", menuId);
            output.Add("provider", SemanticJson.GetString(result, "provider"));
            output.Add("targetLabel", SemanticJson.GetString(result, "target"));
            output.Add("optionCount", options.Count);
            output.Add("options", options);
            string operationId = SemanticJson.GetOperationId(raw);
            if (!string.IsNullOrEmpty(operationId)) output.Add("operationId", operationId);
            return output;
        }

        public static async Task<JsonObject> FindOptionAsync(
            IGameRuntime runtime,
            string label,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(label))
                throw new ArgumentException("A non-empty FloatMenu option label is required.");

            JsonObject menu = await ReadMenuAsync(runtime, cancellationToken);
            bool menuOpen = SemanticJson.GetBool(menu, "success") ?? false;
            if (!menuOpen)
            {
                JsonObject closed = new JsonObject();
                closed.Add("ok", true);
                closed.Add("command", "interaction.find_float_menu_option");
                closed.Add("requestedLabel", label);
                closed.Add("menuOpen", false);
                closed.Add("found", false);
                closed.Add("enabled", false);
                closed.Add("matchCount", 0);
                return closed;
            }

            JsonArray options = NormalizeOptions(menu);
            JsonObject match = FindUniqueLabel(options, label);
            if (match == null)
            {
                JsonObject missing = new JsonObject();
                missing.Add("ok", true);
                missing.Add("command", "interaction.find_float_menu_option");
                missing.Add("requestedLabel", label);
                missing.Add("menuOpen", true);
                long? menuId = SemanticJson.GetLong(menu, "menuId");
                if (menuId.HasValue) missing.Add("menuId", menuId.Value);
                missing.Add("found", false);
                missing.Add("enabled", false);
                missing.Add("matchCount", 0);
                return missing;
            }

            JsonObject output = NormalizeOption(match);
            output.Add("ok", true);
            output.Add("command", "interaction.find_float_menu_option");
            output.Add("requestedLabel", label);
            output.Add("menuOpen", true);
            long? resolvedMenuId = SemanticJson.GetLong(menu, "menuId");
            if (resolvedMenuId.HasValue) output.Add("menuId", resolvedMenuId.Value);
            output.Add("found", true);
            output.Add("matchCount", 1);
            return output;
        }

        public static async Task<JsonObject> ChooseAsync(
            IGameRuntime runtime,
            int? optionIndex,
            string label,
            CancellationToken cancellationToken)
        {
            bool byIndex = optionIndex.HasValue;
            bool byLabel = !string.IsNullOrWhiteSpace(label);
            if (byIndex == byLabel)
                throw new ArgumentException("ChooseFloatMenuOption requires exactly one of optionIndex or label.");
            if (byIndex && optionIndex.Value <= 0)
                throw new ArgumentOutOfRangeException("optionIndex", "FloatMenu optionIndex is 1-based and must be greater than zero.");

            JsonObject menu = await ReadMenuAsync(runtime, cancellationToken);
            if (!(SemanticJson.GetBool(menu, "success") ?? false))
                throw new SemanticException(
                    SemanticErrorKind.FloatMenuNotOpen,
                    SemanticJson.GetString(menu, "message") ?? "No FloatMenu is currently open.");

            JsonArray options = NormalizeOptions(menu);
            JsonObject match = byIndex
                ? FindUniqueIndex(options, optionIndex.Value)
                : FindUniqueLabel(options, label);
            if (match == null)
            {
                JsonObject details = new JsonObject();
                if (byIndex) details.Add("optionIndex", optionIndex.Value);
                else details.Add("label", label);
                throw new SemanticException(
                    SemanticErrorKind.FloatMenuOptionNotFound,
                    byIndex
                        ? "FloatMenu option index " + optionIndex.Value + " was not found."
                        : "FloatMenu option label '" + label + "' was not found.",
                    details);
            }

            bool disabled = SemanticJson.GetBool(match, "disabled") ?? false;
            bool hasAction = SemanticJson.GetBool(match, "hasAction") ?? false;
            if (disabled || !hasAction)
                throw new SemanticException(
                    SemanticErrorKind.FloatMenuOptionDisabled,
                    "The requested FloatMenu option is disabled or has no executable action.",
                    NormalizeOption(match));

            int resolvedIndex = SemanticJson.GetInt(match, "index") ?? -1;
            if (resolvedIndex <= 0)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Matched FloatMenu option did not contain a valid 1-based index.");

            IInteractionRuntime interaction = AgentInteractionRuntime.Resolve(runtime);
            JsonValue raw = await interaction.ExecuteContextMenuOptionAsync(resolvedIndex, cancellationToken);
            JsonObject result = RequireSuccess(raw, SemanticErrorKind.ActionRejected,
                "execute_context_menu_option failed.");

            JsonObject output = NormalizeOption(match);
            output.Add("ok", true);
            output.Add("command", "interaction.choose_float_menu_option");
            output.Add("executed", true);
            int? executedIndex = SemanticJson.GetInt(result, "executedIndex");
            if (executedIndex.HasValue) output.Add("executedIndex", executedIndex.Value);
            string executedLabel = SemanticJson.GetString(result, "label");
            if (!string.IsNullOrEmpty(executedLabel)) output.Add("executedLabel", executedLabel);
            string operationId = SemanticJson.GetOperationId(raw);
            if (!string.IsNullOrEmpty(operationId)) output.Add("operationId", operationId);
            return output;
        }

        public static async Task<JsonObject> CloseAsync(
            IGameRuntime runtime,
            CancellationToken cancellationToken)
        {
            IInteractionRuntime interaction = AgentInteractionRuntime.Resolve(runtime);
            RequireSuccess(await interaction.CloseContextMenuAsync(cancellationToken),
                SemanticErrorKind.ActionRejected, "close_context_menu failed.");
            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "interaction.close_float_menu");
            output.Add("closed", true);
            return output;
        }

        private static async Task<JsonObject> ReadMenuAsync(
            IGameRuntime runtime,
            CancellationToken cancellationToken)
        {
            IInteractionRuntime interaction = AgentInteractionRuntime.Resolve(runtime);
            JsonValue raw = await interaction.GetContextMenuOptionsAsync(cancellationToken);
            if (raw == null || !raw.IsObject)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "get_context_menu_options returned a non-object result.");
            return raw.AsObject();
        }

        private static JsonArray NormalizeOptions(JsonObject menu)
        {
            JsonArray output = new JsonArray();
            JsonValue value;
            if (menu == null || !menu.TryGet("options", out value) || !value.IsArray)
                return output;
            JsonArray source = value.AsArray();
            for (int i = 0; i < source.Count; i++)
                if (source[i].IsObject) output.Add(NormalizeOption(source[i].AsObject()));
            return output;
        }

        private static JsonObject FindUniqueLabel(JsonArray options, string label)
        {
            JsonObject match = null;
            for (int i = 0; i < options.Count; i++)
            {
                if (!options[i].IsObject) continue;
                JsonObject candidate = options[i].AsObject();
                if (!string.Equals(SemanticJson.GetString(candidate, "label"), label, StringComparison.Ordinal)) continue;
                if (match != null)
                    throw new SemanticException(SemanticErrorKind.AmbiguousFloatMenuOption,
                        "Multiple FloatMenu options have the exact label '" + label + "'.");
                match = candidate;
            }
            return match;
        }

        private static JsonObject FindUniqueIndex(JsonArray options, int index)
        {
            JsonObject match = null;
            for (int i = 0; i < options.Count; i++)
            {
                if (!options[i].IsObject) continue;
                JsonObject candidate = options[i].AsObject();
                int? candidateIndex = SemanticJson.GetInt(candidate, "index");
                if (!candidateIndex.HasValue || candidateIndex.Value != index) continue;
                if (match != null)
                    throw new SemanticException(SemanticErrorKind.AmbiguousFloatMenuOption,
                        "Multiple FloatMenu options reported index " + index + ".");
                match = candidate;
            }
            return match;
        }

        private static JsonObject NormalizeOption(JsonObject source)
        {
            JsonObject output = new JsonObject();
            int? index = SemanticJson.GetInt(source, "index");
            if (index.HasValue) output.Add("index", index.Value);
            output.Add("label", SemanticJson.GetString(source, "label"));
            bool disabled = SemanticJson.GetBool(source, "disabled") ?? false;
            bool hasAction = SemanticJson.GetBool(source, "hasAction") ?? false;
            output.Add("disabled", disabled);
            output.Add("hasAction", hasAction);
            output.Add("enabled", !disabled && hasAction);
            output.Add("priority", SemanticJson.GetString(source, "priority"));
            return output;
        }

        private static JsonObject RequireSuccess(JsonValue raw, SemanticErrorKind kind, string fallback)
        {
            if (raw == null || !raw.IsObject)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, fallback);
            JsonObject obj = raw.AsObject();
            if (!(SemanticJson.GetBool(obj, "success") ?? false))
                throw new SemanticException(kind, SemanticJson.GetString(obj, "message") ?? fallback, obj);
            return obj;
        }
    }
}
