using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class GizmoSemanticService
    {
        public static async Task<JsonObject> FindAsync(
            IGameRuntime runtime,
            string pawnId,
            string thingId,
            string label,
            string gizmoType,
            bool? reverseDesignator,
            int? ordinal,
            CancellationToken cancellationToken)
        {
            bool byLabel = !string.IsNullOrWhiteSpace(label);
            bool byType = !string.IsNullOrWhiteSpace(gizmoType);
            if (byLabel == byType)
                throw new ArgumentException("FindGizmo requires exactly one of label or gizmoType.");
            if (ordinal.HasValue && ordinal.Value <= 0)
                throw new ArgumentOutOfRangeException("ordinal", "FindGizmo ordinal must be positive.");

            await PrepareSelectionAsync(runtime, pawnId, thingId, cancellationToken);
            JsonArray gizmos = await ReadGizmosAsync(runtime, cancellationToken);
            string field = byLabel ? "label" : "gizmoType";
            string expected = byLabel ? label : gizmoType;
            JsonObject match = FindUnique(gizmos, field, expected, reverseDesignator, ordinal);

            if (match == null)
            {
                JsonObject missing = new JsonObject();
                missing.Add("ok", true);
                missing.Add("command", "interaction.find_gizmo");
                AddActorIdentity(missing, pawnId, thingId);
                missing.Add(byLabel ? "requestedLabel" : "requestedGizmoType", expected);
                if (reverseDesignator.HasValue) missing.Add("requestedReverseDesignator", reverseDesignator.Value);
                if (ordinal.HasValue) missing.Add("requestedOrdinal", ordinal.Value);
                missing.Add("found", false);
                missing.Add("enabled", false);
                return missing;
            }

            JsonObject output = Normalize(match);
            output.Add("ok", true);
            output.Add("command", "interaction.find_gizmo");
            AddActorIdentity(output, pawnId, thingId);
            output.Add(byLabel ? "requestedLabel" : "requestedGizmoType", expected);
            if (reverseDesignator.HasValue) output.Add("requestedReverseDesignator", reverseDesignator.Value);
            if (ordinal.HasValue) output.Add("requestedOrdinal", ordinal.Value);
            output.Add("found", true);
            return output;
        }

        public static async Task<JsonObject> InvokeAsync(
            IGameRuntime runtime,
            string pawnId,
            string thingId,
            string gizmoId,
            string label,
            CancellationToken cancellationToken)
        {
            bool byId = !string.IsNullOrWhiteSpace(gizmoId);
            bool byLabel = !string.IsNullOrWhiteSpace(label);
            if (byId == byLabel)
                throw new ArgumentException("InvokeGizmo requires exactly one of gizmoId or label.");

            await PrepareSelectionAsync(runtime, pawnId, thingId, cancellationToken);
            JsonArray gizmos = await ReadGizmosAsync(runtime, cancellationToken);
            JsonObject match = FindUnique(gizmos, byId ? "id" : "label", byId ? gizmoId : label, null, null);
            if (match == null)
            {
                JsonObject details = new JsonObject();
                details.Add(byId ? "gizmoId" : "label", byId ? gizmoId : label);
                AddActorIdentity(details, pawnId, thingId);
                throw new SemanticException(
                    SemanticErrorKind.GizmoNotFound,
                    "The requested visible gizmo was not found.",
                    details);
            }

            if (SemanticJson.GetBool(match, "disabled") ?? false)
            {
                throw new SemanticException(
                    SemanticErrorKind.GizmoDisabled,
                    SemanticJson.GetString(match, "disabledReason") ?? "The requested gizmo is disabled.",
                    Normalize(match));
            }

            string resolvedId = SemanticJson.GetString(match, "id");
            if (string.IsNullOrEmpty(resolvedId))
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "Matched gizmo did not contain an id.");

            IInteractionRuntime interaction = AgentInteractionRuntime.Resolve(runtime);
            JsonValue raw = await interaction.ExecuteGizmoAsync(resolvedId, cancellationToken);
            JsonObject result = RequireSuccess(raw, SemanticErrorKind.ActionRejected, "execute_gizmo failed.");

            JsonObject output = Normalize(match);
            output.Add("ok", true);
            output.Add("command", "interaction.invoke_gizmo");
            AddActorIdentity(output, pawnId, thingId);
            output.Add("executed", true);
            bool? changed = SemanticJson.GetBool(result, "selectionChanged");
            if (changed.HasValue) output.Add("selectionChanged", changed.Value);
            string operationId = SemanticJson.GetOperationId(raw);
            if (!string.IsNullOrEmpty(operationId)) output.Add("operationId", operationId);
            return output;
        }

        private static async Task PrepareSelectionAsync(
            IGameRuntime runtime,
            string pawnId,
            string thingId,
            CancellationToken cancellationToken)
        {
            bool pawn = !string.IsNullOrWhiteSpace(pawnId);
            bool thing = !string.IsNullOrWhiteSpace(thingId);
            if (pawn && thing)
                throw new ArgumentException("A gizmo actor cannot be both pawn and thing.");

            if (pawn)
            {
                await PawnSemanticService.SnapshotAsync(runtime, pawnId, cancellationToken);
                await runtime.SelectPawnAsync(pawnId, cancellationToken);
                return;
            }

            if (!thing) return;

            IInteractionRuntime interaction = AgentInteractionRuntime.Resolve(runtime);
            JsonObject targetResult = await CallStageAsync(
                "get_map_target_info",
                () => interaction.GetThingMapTargetInfoAsync(thingId, cancellationToken),
                SemanticErrorKind.SemanticVerificationFailed,
                "get_map_target_info failed while resolving Thing selection target.");

            string resolvedThingId = SemanticJson.GetString(targetResult, "thingId");
            JsonObject position = SemanticJson.GetObject(targetResult, "position");
            int? x = SemanticJson.GetInt(position, "x");
            int? z = SemanticJson.GetInt(position, "z");
            if (!string.Equals(resolvedThingId, thingId, StringComparison.OrdinalIgnoreCase) ||
                !x.HasValue || !z.HasValue)
            {
                JsonObject details = new JsonObject();
                details.Add("thingId", thingId);
                details.Add("resolvedThingId", resolvedThingId);
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "Thing target resolution did not return the requested stable id and map position.",
                    details);
            }

            await CallStageAsync(
                "jump_camera_to_cell",
                () => interaction.JumpCameraToCellAsync(x.Value, z.Value, cancellationToken),
                SemanticErrorKind.ActionRejected,
                "jump_camera_to_cell failed while preparing a visible Thing click target.");

            JsonObject click = await CallStageAsync(
                "click_cell",
                () => interaction.ClickCellAsync(x.Value, z.Value, "left", cancellationToken),
                SemanticErrorKind.ActionRejected,
                "Live left click failed while selecting Thing '" + thingId + "'.");

            VerifyThingSelectedFromClick(click, thingId);
        }

        private static void VerifyThingSelectedFromClick(JsonObject click, string thingId)
        {
            JsonObject selectionAfter = SemanticJson.GetObject(click, "selectionAfter");
            if (selectionAfter == null)
            {
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "click_cell did not return selectionAfter for Thing selection verification.");
            }

            JsonValue selectedValue;
            if (!selectionAfter.TryGet("selectedObjects", out selectedValue) || !selectedValue.IsArray)
            {
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "click_cell selectionAfter did not return selectedObjects.");
            }

            JsonArray selectedObjects = selectedValue.AsArray();
            for (int i = 0; i < selectedObjects.Count; i++)
            {
                if (!selectedObjects[i].IsObject) continue;
                JsonObject selected = selectedObjects[i].AsObject();
                string selectedId = SemanticJson.GetString(selected, "id");
                if (string.Equals(selectedId, thingId, StringComparison.OrdinalIgnoreCase))
                    return;
            }

            JsonObject details = new JsonObject();
            details.Add("thingId", thingId);
            int? selectedCount = SemanticJson.GetInt(selectionAfter, "selectedCount");
            if (selectedCount.HasValue) details.Add("selectedCount", selectedCount.Value);
            details.Add("selectionFingerprint", SemanticJson.GetString(selectionAfter, "selectionFingerprint"));
            throw new SemanticException(
                SemanticErrorKind.SemanticVerificationFailed,
                "Live left click completed but the requested Thing was not selected.",
                details);
        }

        private static async Task<JsonArray> ReadGizmosAsync(
            IGameRuntime runtime,
            CancellationToken cancellationToken)
        {
            IInteractionRuntime interaction = AgentInteractionRuntime.Resolve(runtime);
            JsonObject result = await CallStageAsync(
                "list_selected_gizmos",
                () => interaction.ListSelectedGizmosAsync(cancellationToken),
                SemanticErrorKind.ActionRejected,
                "list_selected_gizmos failed.");
            JsonValue value;
            if (!result.TryGet("gizmos", out value) || !value.IsArray)
                throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed,
                    "list_selected_gizmos did not return a gizmos array.");
            return value.AsArray();
        }

        private static JsonObject FindUnique(
            JsonArray items,
            string field,
            string expected,
            bool? reverseDesignator,
            int? ordinal)
        {
            JsonObject match = null;
            int matches = 0;
            string candidates = string.Empty;
            for (int i = 0; i < items.Count; i++)
            {
                if (!items[i].IsObject) continue;
                JsonObject candidate = items[i].AsObject();
                if (!string.Equals(SemanticJson.GetString(candidate, field), expected, StringComparison.Ordinal)) continue;

                if (reverseDesignator.HasValue)
                {
                    bool? actual = SemanticJson.GetBool(candidate, "reverseDesignator");
                    if (!actual.HasValue || actual.Value != reverseDesignator.Value) continue;
                }

                if (ordinal.HasValue)
                {
                    int? actual = SemanticJson.GetInt(candidate, "ordinal");
                    if (!actual.HasValue || actual.Value != ordinal.Value) continue;
                }

                matches++;
                if (match == null) match = candidate;
                if (matches <= 6)
                {
                    if (candidates.Length > 0) candidates += "; ";
                    candidates += CandidateText(candidate);
                }
            }

            if (matches > 1)
            {
                string selector = field + " '" + expected + "'";
                if (reverseDesignator.HasValue)
                    selector += ", reverseDesignator=" + reverseDesignator.Value.ToString().ToLowerInvariant();
                if (ordinal.HasValue)
                    selector += ", ordinal=" + ordinal.Value;
                if (matches > 6) candidates += "; ...";
                throw new SemanticException(
                    SemanticErrorKind.AmbiguousGizmo,
                    "Multiple visible gizmos matched " + selector + ". Candidates: " + candidates);
            }
            return match;
        }

        private static string CandidateText(JsonObject candidate)
        {
            int? ordinal = SemanticJson.GetInt(candidate, "ordinal");
            bool? reverse = SemanticJson.GetBool(candidate, "reverseDesignator");
            bool? disabled = SemanticJson.GetBool(candidate, "disabled");
            return "{ordinal=" + (ordinal.HasValue ? ordinal.Value.ToString() : "?") +
                   ", reverseDesignator=" + (reverse.HasValue ? reverse.Value.ToString().ToLowerInvariant() : "?") +
                   ", disabled=" + (disabled.HasValue ? disabled.Value.ToString().ToLowerInvariant() : "?") +
                   ", label='" + (SemanticJson.GetString(candidate, "label") ?? string.Empty) + "'}";
        }

        private static void AddActorIdentity(JsonObject output, string pawnId, string thingId)
        {
            if (!string.IsNullOrEmpty(pawnId)) output.Add("pawnId", pawnId);
            if (!string.IsNullOrEmpty(thingId)) output.Add("thingId", thingId);
        }

        private static JsonObject Normalize(JsonObject source)
        {
            JsonObject output = new JsonObject();
            output.Add("id", SemanticJson.GetString(source, "id"));
            output.Add("label", SemanticJson.GetString(source, "label"));
            output.Add("gizmoType", SemanticJson.GetString(source, "gizmoType"));
            output.Add("selectionFingerprint", SemanticJson.GetString(source, "selectionFingerprint"));
            int? ordinal = SemanticJson.GetInt(source, "ordinal");
            if (ordinal.HasValue) output.Add("ordinal", ordinal.Value);
            bool disabled = SemanticJson.GetBool(source, "disabled") ?? false;
            output.Add("disabled", disabled);
            output.Add("enabled", !disabled);
            output.Add("disabledReason", SemanticJson.GetString(source, "disabledReason"));
            bool? visible = SemanticJson.GetBool(source, "visible");
            if (visible.HasValue) output.Add("visible", visible.Value);
            bool? supportsRightClick = SemanticJson.GetBool(source, "supportsRightClick");
            if (supportsRightClick.HasValue) output.Add("supportsRightClick", supportsRightClick.Value);
            bool? reverseDesignator = SemanticJson.GetBool(source, "reverseDesignator");
            if (reverseDesignator.HasValue) output.Add("reverseDesignator", reverseDesignator.Value);
            int? groupSize = SemanticJson.GetInt(source, "groupSize");
            if (groupSize.HasValue) output.Add("groupSize", groupSize.Value);
            output.Add("hotKeyDef", SemanticJson.GetString(source, "hotKeyDef"));
            return output;
        }

        private static async Task<JsonObject> CallStageAsync(
            string stage,
            Func<Task<JsonValue>> call,
            SemanticErrorKind failureKind,
            string fallback)
        {
            try
            {
                JsonValue raw = await call();
                return RequireSuccess(raw, failureKind, fallback);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not BridgeRequestTimeoutException)
            {
                SemanticException semantic = ex as SemanticException;
                JsonObject details = new JsonObject();
                details.Add("stage", stage);
                details.Add("exceptionType", ex.GetType().FullName);
                if (semantic != null)
                {
                    details.Add("innerKind", semantic.Kind.ToString());
                    if (semantic.Details != null) details.Add("innerDetails", semantic.Details);
                }
                throw new SemanticException(
                    semantic != null ? semantic.Kind : SemanticErrorKind.SemanticVerificationFailed,
                    "Interaction stage '" + stage + "' failed: " + ex.Message,
                    details);
            }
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
