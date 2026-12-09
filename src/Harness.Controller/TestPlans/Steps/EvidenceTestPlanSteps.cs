using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class EvidenceTestPlanSteps
    {
        private const int DefaultLogLimit = 500;

        internal static void Register(TestPlanStepRegistry registry)
        {
            registry.RegisterExecutable(
                UiEvidenceSpec()
                    .WithValidation(ValidateUiEvidence)
                    .WithMutation(StepMutationMetadata.PureRead),
                CaptureUiEvidence);

            registry.RegisterExecutable(
                new PlanStepSpec(
                        "CaptureLogCursor",
                        TestPlanStepKind.Executable,
                        TestPlanResultPolicy.Required)
                    .Optional("limit", PlanAttrType.IntOrRef)
                    .WithValidation(ValidateLogLimit)
                    .WithMutation(StepMutationMetadata.PureRead),
                CaptureLogCursor);

            registry.RegisterExecutable(
                new PlanStepSpec(
                        "CaptureRelevantLogs",
                        TestPlanStepKind.Executable,
                        TestPlanResultPolicy.Required)
                    .Required("name", PlanAttrType.LiteralOrRef)
                    .Optional("afterSequence", PlanAttrType.LiteralOrRef)
                    .Optional("limit", PlanAttrType.IntOrRef)
                    .WithValidation(ValidateRelevantLogs)
                    .WithMutation(StepMutationMetadata.PureRead),
                CaptureRelevantLogs);
        }

        private static PlanStepSpec UiEvidenceSpec()
        {
            return new PlanStepSpec(
                    "CaptureUiEvidence",
                    TestPlanStepKind.Executable,
                    TestPlanResultPolicy.Required)
                .Required("name", PlanAttrType.LiteralOrRef)
                .Required("target", PlanAttrType.LiteralOrRef)
                .Optional("surfaceId", PlanAttrType.LiteralOrRef)
                .Optional("windowType", PlanAttrType.LiteralOrRef)
                .Optional("windowLayer", PlanAttrType.LiteralOrRef)
                .Optional("windowTitle", PlanAttrType.LiteralOrRef)
                .Optional("surfaceKind", PlanAttrType.LiteralOrRef)
                .Optional("controlKind", PlanAttrType.LiteralOrRef)
                .Optional("source", PlanAttrType.LiteralOrRef)
                .Optional("role", PlanAttrType.LiteralOrRef)
                .Optional("label", PlanAttrType.LiteralOrRef)
                .Optional("stableText", PlanAttrType.LiteralOrRef)
                .Optional("valueText", PlanAttrType.LiteralOrRef)
                .Optional("actionable", PlanAttrType.BoolOrRef)
                .Optional("enabled", PlanAttrType.BoolOrRef)
                .Optional("isChecked", PlanAttrType.BoolOrRef)
                .Optional("atTop", PlanAttrType.BoolOrRef)
                .Optional("atBottom", PlanAttrType.BoolOrRef)
                .Optional("ordinal", PlanAttrType.IntOrRef)
                .Optional("clipPadding", PlanAttrType.IntOrRef);
        }

        private static void ValidateUiEvidence(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            ValidateLiteralEvidenceName(context, step);
            ValidateLiteralRange(context, step, "clipPadding", 0, 64);
            TestPlanStepValidation.ValidatePositiveLiteralIndex(context, step, "ordinal");
            ValidateNonBlankLiteral(context, step,
                "target", "surfaceId", "windowType", "windowLayer", "windowTitle",
                "surfaceKind", "controlKind", "source", "role", "label",
                "stableText", "valueText");

            string target;
            if (!step.Attributes.TryGetValue("target", out target) ||
                target.StartsWith("$", StringComparison.Ordinal))
                return;

            target = target.Trim().ToLowerInvariant();
            if (target != "surface" && target != "window" && target != "control")
            {
                context.Error("<CaptureUiEvidence target> must be surface, window, or control in TestCase '" +
                    context.CaseId + "'.");
                return;
            }

            if (target == "surface")
            {
                if (!step.Attributes.ContainsKey("surfaceId"))
                    context.Error("<CaptureUiEvidence target=\"surface\"> requires exact surfaceId in TestCase '" +
                        context.CaseId + "'.");
                if (HasAny(step, "windowType", "windowLayer", "windowTitle", "surfaceKind",
                    "controlKind", "source", "role", "label", "stableText", "valueText",
                    "actionable", "enabled", "isChecked", "atTop", "atBottom", "ordinal"))
                {
                    context.Error("<CaptureUiEvidence target=\"surface\"> accepts only exact surfaceId selector identity in TestCase '" +
                        context.CaseId + "'.");
                }
                return;
            }

            if (target == "window")
            {
                if (!HasAny(step, "surfaceId", "windowType", "windowLayer", "windowTitle"))
                    context.Error("<CaptureUiEvidence target=\"window\"> requires a stable window selector in TestCase '" +
                        context.CaseId + "'.");
                if (HasAny(step, "surfaceKind", "controlKind", "source", "role", "label",
                    "stableText", "valueText", "actionable", "enabled", "isChecked", "atTop", "atBottom"))
                {
                    context.Error("<CaptureUiEvidence target=\"window\"> cannot include control-only selector fields in TestCase '" +
                        context.CaseId + "'.");
                }
                return;
            }

            if (!HasAny(step, "surfaceId", "windowType", "windowLayer", "windowTitle",
                "surfaceKind", "controlKind", "source", "role", "label", "stableText", "valueText"))
            {
                context.Error("<CaptureUiEvidence target=\"control\"> requires a stable control identity selector in TestCase '" +
                    context.CaseId + "'.");
            }
        }

        private static void ValidateLogLimit(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            ValidateLiteralRange(context, step, "limit", 1, 500);
        }

        private static void ValidateRelevantLogs(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            ValidateLiteralEvidenceName(context, step);
            ValidateLogLimit(context, step);
            string raw;
            long value;
            if (step.Attributes.TryGetValue("afterSequence", out raw) &&
                !raw.StartsWith("$", StringComparison.Ordinal) &&
                (!TestPlanValidator.TryParseInt(raw, out value) || value < 0))
            {
                context.Error("<CaptureRelevantLogs afterSequence> must be a non-negative integer or result reference in TestCase '" +
                    context.CaseId + "'.");
            }
        }

        private static void ValidateLiteralEvidenceName(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            string raw;
            if (step.Attributes.TryGetValue("name", out raw) &&
                !raw.StartsWith("$", StringComparison.Ordinal) &&
                !EvidenceArtifactStore.IsSafeEvidenceName(raw))
            {
                context.Error("<" + step.ElementName + " name> is not a safe evidence leaf name in TestCase '" +
                    context.CaseId + "'.");
            }
        }

        private static void ValidateLiteralRange(
            TestPlanStepValidationContext context,
            TestStepModel step,
            string attribute,
            int minimum,
            int maximum)
        {
            string raw;
            long value;
            if (step.Attributes.TryGetValue(attribute, out raw) &&
                !raw.StartsWith("$", StringComparison.Ordinal) &&
                TestPlanValidator.TryParseInt(raw, out value) &&
                (value < minimum || value > maximum))
            {
                context.Error("<" + step.ElementName + " " + attribute + "> must be between " +
                    minimum + " and " + maximum + " in TestCase '" + context.CaseId + "'.");
            }
        }

        private static void ValidateNonBlankLiteral(
            TestPlanStepValidationContext context,
            TestStepModel step,
            params string[] attributes)
        {
            for (int i = 0; i < attributes.Length; i++)
            {
                string raw;
                if (step.Attributes.TryGetValue(attributes[i], out raw) &&
                    !raw.StartsWith("$", StringComparison.Ordinal) &&
                    string.IsNullOrWhiteSpace(raw))
                {
                    context.Error("<" + step.ElementName + " " + attributes[i] +
                        "> must be non-empty in TestCase '" + context.CaseId + "'.");
                }
            }
        }

        internal static async Task<object> CaptureUiEvidence(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            string evidenceName = RequiredEvidenceName(context, step);
            string targetKind = context.ResolveString(step.Attributes["target"]);
            RequireRuntimeTargetShape(step, targetKind);
            int clipPadding = OptionalInt(context, step, "clipPadding") ?? 8;
            if (clipPadding < 0 || clipPadding > 64)
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "<CaptureUiEvidence clipPadding> must resolve between 0 and 64.");

            UiWindowSelector windowSelector = ResolveWindowSelector(context, step);
            UiControlSelector controlSelector = ResolveControlSelector(context, step);
            string surfaceId = OptionalString(context, step, "surfaceId");
            UiEvidenceTarget fresh = await UiSemanticService.ResolveEvidenceTargetAsync(
                runtime,
                targetKind,
                surfaceId,
                windowSelector,
                controlSelector,
                cancellationToken);

            string screenshotPath = EvidenceArtifactStore.NewArtifactPath(
                context, "UiEvidence", evidenceName, ".png");
            string layoutPath = EvidenceArtifactStore.NewArtifactPath(
                context, "UiEvidence", evidenceName, ".layout.json");
            string bridgeFileName = "rath-" +
                (evidenceName.Length <= 32 ? evidenceName : evidenceName.Substring(0, 32)) + "-" +
                fresh.Layout.CaptureId.ToString(CultureInfo.InvariantCulture) + "-" +
                Guid.NewGuid().ToString("N");

            JsonObject screenshot = SemanticJson.ResultObject(
                await AgentUiInteractionRuntime.ResolveEvidence(runtime).TakeScreenshotAsync(
                    bridgeFileName,
                    true,
                    fresh.TargetId,
                    clipPadding,
                    true,
                    cancellationToken),
                "take_screenshot returned a non-object result.");
            if (SemanticJson.GetBool(screenshot, "success") == false)
                throw new SemanticException(
                    SemanticErrorKind.ActionRejected,
                    "take_screenshot rejected the freshly resolved UI evidence target.",
                    screenshot);

            string echoedTarget = SemanticJson.GetString(screenshot, "clipTargetId");
            if (!string.Equals(echoedTarget, fresh.TargetId, StringComparison.Ordinal) ||
                SemanticJson.GetBool(screenshot, "clipped") == false)
            {
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "take_screenshot did not confirm clipping to the freshly resolved UI target.",
                    screenshot);
            }

            string sourcePath = SemanticJson.GetString(screenshot, "path");
            if (string.IsNullOrWhiteSpace(sourcePath) || !Path.IsPathRooted(sourcePath))
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "take_screenshot did not return an absolute saved-file path.",
                    screenshot);
            sourcePath = Path.GetFullPath(sourcePath);
            if (!string.Equals(
                Path.GetFileNameWithoutExtension(sourcePath),
                bridgeFileName,
                StringComparison.OrdinalIgnoreCase))
            {
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "take_screenshot returned a path that does not match the Harness-generated unique file name.",
                    screenshot);
            }
            if (!File.Exists(sourcePath))
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "take_screenshot reported a path that does not exist: " + sourcePath,
                    screenshot);
            long sourceSize = new FileInfo(sourcePath).Length;
            if (sourceSize <= 0)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "take_screenshot produced an empty evidence file: " + sourcePath,
                    screenshot);

            bool screenshotCopied = false;
            try
            {
                File.Copy(sourcePath, screenshotPath, false);
                screenshotCopied = true;
                if (!File.Exists(screenshotPath) || new FileInfo(screenshotPath).Length != sourceSize)
                    throw new IOException("Copied UI evidence did not preserve the screenshot file size.");
                File.Delete(sourcePath);
                if (File.Exists(sourcePath))
                    throw new IOException("The temporary bridge screenshot could not be removed after evidence copy.");

                JsonObject layout = fresh.Layout.ToJsonObject();
                layout.Add("freshCapture", true);
                JsonObject evidence = new JsonObject();
                evidence.Add("version", 1);
                evidence.Add("ok", true);
                evidence.Add("command", "capture_ui_evidence");
                evidence.Add("evidenceKind", "ui");
                evidence.Add("caseId", context.CaseId);
                evidence.Add("name", evidenceName);
                evidence.Add("capturedAtUtc", DateTime.UtcNow.ToString("o"));
                evidence.Add("targetKind", fresh.TargetKind);
                evidence.Add("captureId", fresh.Layout.CaptureId);
                evidence.Add("targetId", fresh.TargetId);
                evidence.Add("selector", fresh.Selector);
                evidence.Add("target", fresh.Target);
                evidence.Add("layout", layout);
                evidence.Add("path", screenshotPath);
                evidence.Add("screenshotPath", screenshotPath);
                evidence.Add("layoutPath", layoutPath);
                evidence.Add("sizeBytes", sourceSize);
                evidence.Add("fileExists", true);
                evidence.Add("freshCapture", true);
                evidence.Add("freshResolved", true);
                evidence.Add("auxiliary", true);
                evidence.Add("bridgeSourceRemoved", true);
                evidence.Add("screenshotMetadata", ScreenshotMetadata(screenshot));
                EvidenceArtifactStore.WriteNewJson(layoutPath, evidence);
                return evidence;
            }
            catch
            {
                if (screenshotCopied && File.Exists(screenshotPath))
                    File.Delete(screenshotPath);
                throw;
            }
        }

        internal static async Task<object> CaptureLogCursor(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            int limit = ResolveLogLimit(context, step);
            LogCapture capture = await ReadLogsAsync(
                runtime, limit, null, cancellationToken);

            JsonObject result = new JsonObject();
            result.Add("ok", true);
            result.Add("command", "capture_log_cursor");
            result.Add("capturedAtUtc", DateTime.UtcNow.ToString("o"));
            result.Add("sequence", capture.MaxSequence);
            result.Add("cursorSequence", capture.MaxSequence);
            result.Add("entryCount", capture.Entries.Count);
            result.Add("limit", limit);
            result.Add("bounded", true);
            return result;
        }

        internal static async Task<object> CaptureRelevantLogs(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            string evidenceName = RequiredEvidenceName(context, step);
            int limit = ResolveLogLimit(context, step);
            long afterSequence = ResolveAfterSequence(context, step);
            string after = afterSequence.ToString(CultureInfo.InvariantCulture);

            LogCapture capture = await ReadLogsAsync(
                runtime, limit, after, cancellationToken);

            string evidencePath = EvidenceArtifactStore.NewArtifactPath(
                context, "CaseEvidence", evidenceName, ".logs.json");
            JsonObject result = new JsonObject();
            result.Add("version", 1);
            result.Add("ok", true);
            result.Add("command", "capture_relevant_logs");
            result.Add("evidenceKind", "logs");
            result.Add("caseId", context.CaseId);
            result.Add("name", evidenceName);
            result.Add("capturedAtUtc", DateTime.UtcNow.ToString("o"));
            result.Add("afterSequence", afterSequence);
            result.Add("maxSequence", capture.MaxSequence);
            result.Add("entryCount", capture.Entries.Count);
            result.Add("returnedCount", capture.Entries.Count);
            result.Add("newErrorCount", capture.ErrorCount);
            result.Add("limit", limit);
            result.Add("bounded", true);
            result.Add("entries", capture.Entries);
            result.Add("path", evidencePath);
            result.Add("evidencePath", evidencePath);
            EvidenceArtifactStore.WriteNewJson(evidencePath, result);
            return result;
        }

        private static async Task<LogCapture> ReadLogsAsync(
            IGameRuntime runtime,
            int limit,
            string afterSequence,
            CancellationToken cancellationToken)
        {
            JsonObject raw = SemanticJson.ResultObject(
                await runtime.ListLogsAsync(limit, afterSequence, cancellationToken),
                "list_logs returned a non-object result.");
            if (SemanticJson.GetBool(raw, "success") == false)
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "list_logs rejected bounded evidence capture.",
                    raw);

            long threshold = 0;
            if (!string.IsNullOrEmpty(afterSequence))
                long.TryParse(afterSequence, NumberStyles.Integer, CultureInfo.InvariantCulture, out threshold);
            JsonArray normalized = new JsonArray();
            long maxSequence = threshold;
            int errors = 0;
            JsonValue logs;
            if (raw.TryGet("logs", out logs) && logs.IsArray)
            {
                JsonArray source = logs.AsArray();
                for (int i = 0; i < source.Count && normalized.Count < limit; i++)
                {
                    if (!source[i].IsObject) continue;
                    EvidenceLogEntry entry = ParseLogEntry(source[i].AsObject());
                    if (entry == null || entry.Sequence <= threshold) continue;
                    normalized.Add(entry.ToJsonObject());
                    if (entry.Sequence > maxSequence) maxSequence = entry.Sequence;
                    if (string.Equals(entry.Level, "error", StringComparison.OrdinalIgnoreCase)) errors++;
                }
            }
            return new LogCapture
            {
                Entries = normalized,
                MaxSequence = maxSequence,
                ErrorCount = errors
            };
        }

        private static EvidenceLogEntry ParseLogEntry(JsonObject item)
        {
            EvidenceLogEntry entry = EvidenceLogEntry.Parse(item);
            if (entry != null && entry.Sequence > 0) return entry;
            long? sequence = SemanticJson.GetLong(item, "sequence");
            if (!sequence.HasValue) return null;
            return new EvidenceLogEntry
            {
                Sequence = sequence.Value,
                EntryId = SemanticJson.GetString(item, "entryId"),
                Level = SemanticJson.GetString(item, "level"),
                Message = SemanticJson.GetString(item, "message"),
                OperationId = SemanticJson.GetString(item, "operationId"),
                Source = SemanticJson.GetString(item, "source"),
                TimestampUtc = SemanticJson.GetString(item, "timestampUtc")
            };
        }

        private static JsonObject ScreenshotMetadata(JsonObject screenshot)
        {
            JsonObject output = new JsonObject();
            string[] names =
            {
                "success", "capturedAtUtc", "sizeBytes", "clipped", "clipTargetId",
                "clipTargetKind", "clipTargetLabel", "clipPadding", "clipRect",
                "requestedFileName", "suppressMessage"
            };
            for (int i = 0; i < names.Length; i++)
            {
                JsonValue value;
                if (screenshot.TryGet(names[i], out value)) output.Add(names[i], value);
            }
            return output;
        }

        private static int ResolveLogLimit(TestPlanContext context, TestStepModel step)
        {
            int limit = OptionalInt(context, step, "limit") ?? DefaultLogLimit;
            if (limit < 1 || limit > 500)
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "<" + step.ElementName + " limit> must resolve between 1 and 500.");
            return limit;
        }

        private static long ResolveAfterSequence(TestPlanContext context, TestStepModel step)
        {
            if (!step.Attributes.ContainsKey("afterSequence"))
                return context.LogBaselineSequence;
            string value = context.ResolveString(step.Attributes["afterSequence"]);
            long parsed;
            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) || parsed < 0)
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "<CaptureRelevantLogs afterSequence> must resolve to a non-negative integer.");
            return parsed;
        }

        private static void RequireRuntimeTargetShape(TestStepModel step, string targetKind)
        {
            string kind = string.IsNullOrWhiteSpace(targetKind)
                ? string.Empty
                : targetKind.Trim().ToLowerInvariant();
            if (kind != "surface" && kind != "window" && kind != "control")
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "<CaptureUiEvidence target> must resolve to surface, window, or control.");
            if (kind == "surface")
            {
                if (!step.Attributes.ContainsKey("surfaceId") ||
                    HasAny(step, "windowType", "windowLayer", "windowTitle", "surfaceKind",
                        "controlKind", "source", "role", "label", "stableText", "valueText",
                        "actionable", "enabled", "isChecked", "atTop", "atBottom", "ordinal"))
                {
                    throw new TestPlanException(
                        TestPlanErrorKind.StepError,
                        "<CaptureUiEvidence target=\"surface\"> requires only an exact surfaceId selector.");
                }
            }
            else if (kind == "window" && HasAny(step, "surfaceKind", "controlKind", "source",
                "role", "label", "stableText", "valueText", "actionable", "enabled",
                "isChecked", "atTop", "atBottom"))
            {
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "<CaptureUiEvidence target=\"window\"> cannot include control-only selector fields.");
            }
        }

        private static string RequiredEvidenceName(TestPlanContext context, TestStepModel step)
        {
            string value = context.ResolveString(step.Attributes["name"]);
            if (!EvidenceArtifactStore.IsSafeEvidenceName(value))
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "<" + step.ElementName + " name> did not resolve to a safe evidence leaf name.");
            return value;
        }

        private static UiWindowSelector ResolveWindowSelector(TestPlanContext context, TestStepModel step)
        {
            return new UiWindowSelector
            {
                SurfaceId = OptionalString(context, step, "surfaceId"),
                WindowType = OptionalString(context, step, "windowType"),
                WindowLayer = OptionalString(context, step, "windowLayer"),
                WindowTitle = OptionalString(context, step, "windowTitle"),
                Ordinal = OptionalInt(context, step, "ordinal")
            };
        }

        private static UiControlSelector ResolveControlSelector(TestPlanContext context, TestStepModel step)
        {
            return new UiControlSelector
            {
                SurfaceId = OptionalString(context, step, "surfaceId"),
                WindowType = OptionalString(context, step, "windowType"),
                WindowLayer = OptionalString(context, step, "windowLayer"),
                WindowTitle = OptionalString(context, step, "windowTitle"),
                SurfaceKind = OptionalString(context, step, "surfaceKind"),
                ControlKind = OptionalString(context, step, "controlKind"),
                Source = OptionalString(context, step, "source"),
                Role = OptionalString(context, step, "role"),
                Label = OptionalString(context, step, "label"),
                StableText = OptionalString(context, step, "stableText"),
                ValueText = OptionalString(context, step, "valueText"),
                Actionable = OptionalBool(context, step, "actionable"),
                Enabled = OptionalBool(context, step, "enabled"),
                IsChecked = OptionalBool(context, step, "isChecked"),
                AtTop = OptionalBool(context, step, "atTop"),
                AtBottom = OptionalBool(context, step, "atBottom"),
                Ordinal = OptionalInt(context, step, "ordinal")
            };
        }

        private static string OptionalString(TestPlanContext context, TestStepModel step, string name)
        {
            return step.Attributes.ContainsKey(name) ? context.ResolveString(step.Attributes[name]) : null;
        }

        private static int? OptionalInt(TestPlanContext context, TestStepModel step, string name)
        {
            return step.Attributes.ContainsKey(name)
                ? (int?)context.ResolveInt(step.Attributes[name], "<" + step.ElementName + " " + name + ">")
                : null;
        }

        private static bool? OptionalBool(TestPlanContext context, TestStepModel step, string name)
        {
            return step.Attributes.ContainsKey(name)
                ? (bool?)context.ResolveBool(step.Attributes[name], "<" + step.ElementName + " " + name + ">")
                : null;
        }

        private static bool HasAny(TestStepModel step, params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
                if (step.Attributes.ContainsKey(names[i])) return true;
            return false;
        }

        private sealed class LogCapture
        {
            public JsonArray Entries;
            public long MaxSequence;
            public int ErrorCount;
        }
    }
}
