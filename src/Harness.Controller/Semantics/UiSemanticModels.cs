using System;
using System.Collections.Generic;
using System.Globalization;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal sealed class UiRectSnapshot
    {
        public double X;
        public double Y;
        public double Width;
        public double Height;

        public double Area => Math.Max(0d, Width) * Math.Max(0d, Height);
        public double CenterX => X + (Width / 2d);
        public double CenterY => Y + (Height / 2d);

        public bool Contains(double x, double y)
        {
            return x >= X && x <= X + Width && y >= Y && y <= Y + Height;
        }

        public double IntersectionArea(UiRectSnapshot other)
        {
            if (other == null) return 0d;
            double width = Math.Min(X + Width, other.X + other.Width) - Math.Max(X, other.X);
            double height = Math.Min(Y + Height, other.Y + other.Height) - Math.Max(Y, other.Y);
            return width <= 0d || height <= 0d ? 0d : width * height;
        }

        public JsonObject ToJsonObject()
        {
            JsonObject result = new JsonObject();
            result.Add("x", JsonValue.FromObject(X));
            result.Add("y", JsonValue.FromObject(Y));
            result.Add("width", JsonValue.FromObject(Width));
            result.Add("height", JsonValue.FromObject(Height));
            return result;
        }
    }

    internal sealed class UiScrollSnapshot
    {
        public double OffsetX;
        public double OffsetY;
        public double MaxOffsetX;
        public double MaxOffsetY;
        public bool CanScrollX;
        public bool CanScrollY;
        public bool AtLeft;
        public bool AtRight;
        public bool AtTop;
        public bool AtBottom;
        public UiRectSnapshot ViewportScreenRect;
        public UiRectSnapshot ContentRect;

        public JsonObject ToJsonObject()
        {
            JsonObject result = new JsonObject();
            result.Add("offsetX", JsonValue.FromObject(OffsetX));
            result.Add("offsetY", JsonValue.FromObject(OffsetY));
            result.Add("maxOffsetX", JsonValue.FromObject(MaxOffsetX));
            result.Add("maxOffsetY", JsonValue.FromObject(MaxOffsetY));
            result.Add("canScrollX", CanScrollX);
            result.Add("canScrollY", CanScrollY);
            result.Add("atLeft", AtLeft);
            result.Add("atRight", AtRight);
            result.Add("atTop", AtTop);
            result.Add("atBottom", AtBottom);
            if (ViewportScreenRect != null) result.Add("viewportScreenRect", ViewportScreenRect.ToJsonObject());
            if (ContentRect != null) result.Add("contentRect", ContentRect.ToJsonObject());
            return result;
        }
    }

    internal sealed class UiWindowSelector
    {
        public string SurfaceId;
        public string WindowType;
        public string WindowLayer;
        public string WindowTitle;
        public int? Ordinal;

        public bool HasIdentity =>
            !string.IsNullOrWhiteSpace(SurfaceId) ||
            !string.IsNullOrWhiteSpace(WindowType) ||
            !string.IsNullOrWhiteSpace(WindowLayer) ||
            !string.IsNullOrWhiteSpace(WindowTitle);

        public JsonObject ToJsonObject()
        {
            JsonObject result = new JsonObject();
            Add(result, "surfaceId", SurfaceId);
            Add(result, "windowType", WindowType);
            Add(result, "windowLayer", WindowLayer);
            Add(result, "windowTitle", WindowTitle);
            if (Ordinal.HasValue) result.Add("ordinal", Ordinal.Value);
            return result;
        }

        private static void Add(JsonObject target, string name, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) target.Add(name, value.Trim());
        }
    }

    internal sealed class UiControlSelector
    {
        public string SurfaceId;
        public string WindowType;
        public string WindowLayer;
        public string WindowTitle;
        public string SurfaceKind;
        public string ControlKind;
        public string Source;
        public string Role;
        public string Label;
        public string StableText;
        public string ValueText;
        public bool? Actionable;
        public bool? Enabled;
        public bool? IsChecked;
        public bool? AtTop;
        public bool? AtBottom;
        public int? Ordinal;

        public bool HasIdentity =>
            !string.IsNullOrWhiteSpace(SurfaceId) ||
            !string.IsNullOrWhiteSpace(WindowType) ||
            !string.IsNullOrWhiteSpace(WindowLayer) ||
            !string.IsNullOrWhiteSpace(WindowTitle) ||
            !string.IsNullOrWhiteSpace(SurfaceKind) ||
            !string.IsNullOrWhiteSpace(ControlKind) ||
            !string.IsNullOrWhiteSpace(Source) ||
            !string.IsNullOrWhiteSpace(Role) ||
            !string.IsNullOrWhiteSpace(Label) ||
            !string.IsNullOrWhiteSpace(StableText) ||
            !string.IsNullOrWhiteSpace(ValueText);

        public JsonObject ToJsonObject()
        {
            JsonObject result = new JsonObject();
            Add(result, "surfaceId", SurfaceId);
            Add(result, "windowType", WindowType);
            Add(result, "windowLayer", WindowLayer);
            Add(result, "windowTitle", WindowTitle);
            Add(result, "surfaceKind", SurfaceKind);
            Add(result, "controlKind", ControlKind);
            Add(result, "source", Source);
            Add(result, "role", Role);
            Add(result, "label", Label);
            Add(result, "stableText", StableText);
            Add(result, "valueText", ValueText);
            Add(result, "actionable", Actionable);
            Add(result, "enabled", Enabled);
            Add(result, "isChecked", IsChecked);
            Add(result, "atTop", AtTop);
            Add(result, "atBottom", AtBottom);
            if (Ordinal.HasValue) result.Add("ordinal", Ordinal.Value);
            return result;
        }

        private static void Add(JsonObject target, string name, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) target.Add(name, value.Trim());
        }

        private static void Add(JsonObject target, string name, bool? value)
        {
            if (value.HasValue) target.Add(name, value.Value);
        }
    }

    internal sealed class UiWindowSnapshot
    {
        public int Index;
        public int Id;
        public string Type;
        public string Title;
        public string Layer;
        public bool IsOpen;
        public bool GetsInput;
        public bool CloseOnAccept;
        public bool CloseOnCancel;
        public bool ForcePause;
        public bool PreventCameraMotion;
        public bool AbsorbInputAroundWindow;
        public UiRectSnapshot Rect;

        public string SurfaceTargetId => "window:" + Id.ToString(CultureInfo.InvariantCulture) + ":" + Type;

        public JsonObject ToJsonObject()
        {
            JsonObject result = new JsonObject();
            result.Add("index", Index);
            result.Add("id", Id);
            result.Add("surfaceId", SurfaceTargetId);
            result.Add("type", Type);
            result.Add("title", Title);
            result.Add("layer", Layer);
            result.Add("windowType", Type);
            result.Add("windowTitle", Title);
            result.Add("windowLayer", Layer);
            result.Add("isOpen", IsOpen);
            result.Add("getsInput", GetsInput);
            result.Add("closeOnAccept", CloseOnAccept);
            result.Add("closeOnCancel", CloseOnCancel);
            result.Add("forcePause", ForcePause);
            result.Add("preventCameraMotion", PreventCameraMotion);
            result.Add("absorbInputAroundWindow", AbsorbInputAroundWindow);
            if (Rect != null) result.Add("rect", Rect.ToJsonObject());
            return result;
        }
    }

    internal sealed class UiStateSnapshot
    {
        public string ProgramState;
        public string FocusedWindowType;
        public string TopWindowType;
        public int WindowCount;
        public readonly List<UiWindowSnapshot> Windows = new List<UiWindowSnapshot>();
    }

    internal sealed class UiControlSnapshot
    {
        public int SurfaceIndex;
        public int ElementIndex;
        public string SurfaceId;
        public string SurfaceKind;
        public string WindowType;
        public string WindowTitle;
        public string WindowLayer;
        public int? WindowId;
        public string TargetId;
        public string Kind;
        public string Source;
        public string Role;
        public string Label;
        public string ValueText;
        public bool Actionable;
        public bool ClipCapable;
        public bool? IsChecked;
        public bool? Disabled;
        public int Depth;
        public string ParentTargetId;
        public UiRectSnapshot Rect;
        public UiRectSnapshot ScreenRect;
        public UiScrollSnapshot Scroll;
        public string StableText;
        public bool StableTextDerived;
        public string StableTextSourceTargetId;
        public bool StableTextAssociationAmbiguous;

        public bool Enabled => Disabled != true;

        public JsonObject ToJsonObject()
        {
            JsonObject result = new JsonObject();
            result.Add("targetId", TargetId);
            result.Add("surfaceId", SurfaceId);
            result.Add("surfaceKind", SurfaceKind);
            result.Add("windowType", WindowType);
            result.Add("windowTitle", WindowTitle);
            result.Add("windowLayer", WindowLayer);
            if (WindowId.HasValue) result.Add("windowId", WindowId.Value);
            result.Add("kind", Kind);
            result.Add("source", Source);
            result.Add("role", Role);
            result.Add("label", Label);
            result.Add("valueText", ValueText);
            result.Add("stableText", StableText);
            result.Add("stableTextDerived", StableTextDerived);
            result.Add("stableTextAssociationAmbiguous", StableTextAssociationAmbiguous);
            result.Add("stableTextSourceTargetId", StableTextSourceTargetId);
            result.Add("actionable", Actionable);
            result.Add("enabled", Enabled);
            result.Add("clipCapable", ClipCapable);
            if (IsChecked.HasValue) result.Add("isChecked", IsChecked.Value);
            else result.Add("isChecked", JsonValue.Null);
            if (Disabled.HasValue) result.Add("disabled", Disabled.Value);
            else result.Add("disabled", JsonValue.Null);
            result.Add("depth", Depth);
            result.Add("parentTargetId", ParentTargetId);
            if (Rect != null) result.Add("rect", Rect.ToJsonObject());
            if (ScreenRect != null) result.Add("screenRect", ScreenRect.ToJsonObject());
            if (Scroll != null) result.Add("scroll", Scroll.ToJsonObject());
            return result;
        }
    }

    internal sealed class UiSurfaceSnapshot
    {
        public int Index;
        public string CaptureTargetId;
        public string SurfaceTargetId;
        public string SurfaceKind;
        public string Type;
        public string Title;
        public string Label;
        public string SemanticKind;
        public UiRectSnapshot Rect;
        public UiRectSnapshot ScreenRect;
        public int? WindowId;
        public string WindowLayer;
        public readonly List<UiControlSnapshot> Controls = new List<UiControlSnapshot>();

        public JsonObject ToJsonObject()
        {
            JsonObject result = new JsonObject();
            result.Add("captureTargetId", CaptureTargetId);
            result.Add("surfaceId", SurfaceTargetId);
            result.Add("surfaceKind", SurfaceKind);
            result.Add("type", Type);
            result.Add("title", Title);
            result.Add("label", Label);
            result.Add("semanticKind", SemanticKind);
            if (WindowId.HasValue) result.Add("windowId", WindowId.Value);
            result.Add("windowLayer", WindowLayer);
            if (Rect != null) result.Add("rect", Rect.ToJsonObject());
            if (ScreenRect != null) result.Add("screenRect", ScreenRect.ToJsonObject());
            JsonArray controls = new JsonArray();
            for (int i = 0; i < Controls.Count; i++) controls.Add(Controls[i].ToJsonObject());
            result.Add("controls", controls);
            result.Add("controlCount", Controls.Count);
            return result;
        }
    }

    internal sealed class UiLayoutSnapshot
    {
        public int CaptureId;
        public long CapturedFrame;
        public string CapturedAtUtc;
        public readonly List<UiSurfaceSnapshot> Surfaces = new List<UiSurfaceSnapshot>();

        public IEnumerable<UiControlSnapshot> Controls
        {
            get
            {
                for (int i = 0; i < Surfaces.Count; i++)
                    for (int j = 0; j < Surfaces[i].Controls.Count; j++)
                        yield return Surfaces[i].Controls[j];
            }
        }

        public JsonObject ToJsonObject()
        {
            JsonObject result = new JsonObject();
            result.Add("captureId", CaptureId);
            result.Add("capturedFrame", CapturedFrame);
            result.Add("capturedAtUtc", CapturedAtUtc);
            JsonArray surfaces = new JsonArray();
            for (int i = 0; i < Surfaces.Count; i++) surfaces.Add(Surfaces[i].ToJsonObject());
            result.Add("surfaces", surfaces);
            result.Add("surfaceCount", Surfaces.Count);
            return result;
        }
    }

    /// <summary>
    /// One strict target resolved from one fresh layout capture for immediate
    /// evidence use. This object is deliberately not stored in TestPlanContext;
    /// capture-scoped target ids must be consumed before another layout read.
    /// </summary>
    internal sealed class UiEvidenceTarget
    {
        public string TargetKind;
        public string TargetId;
        public JsonObject Selector;
        public JsonObject Target;
        public UiLayoutSnapshot Layout;
    }

    internal static class UiSnapshotParser
    {
        internal static UiStateSnapshot ParseState(JsonValue raw)
        {
            JsonObject root = RequireSuccessfulObject(raw, "get_ui_state returned an invalid UI state payload.");
            UiStateSnapshot state = new UiStateSnapshot
            {
                ProgramState = SemanticJson.GetString(root, "programState"),
                FocusedWindowType = SemanticJson.GetString(root, "focusedWindowType"),
                TopWindowType = SemanticJson.GetString(root, "topWindowType"),
                WindowCount = SemanticJson.GetInt(root, "windowCount") ?? 0
            };

            JsonArray windows = GetArray(root, "windows");
            if (windows == null) return state;
            for (int i = 0; i < windows.Count; i++)
            {
                if (!windows[i].IsObject) continue;
                JsonObject item = windows[i].AsObject();
                UiWindowSnapshot window = new UiWindowSnapshot
                {
                    Index = SemanticJson.GetInt(item, "index") ?? i,
                    Id = SemanticJson.GetInt(item, "id") ?? -1,
                    Type = SemanticJson.GetString(item, "type"),
                    Title = SemanticJson.GetString(item, "title"),
                    Layer = SemanticJson.GetString(item, "layer"),
                    IsOpen = SemanticJson.GetBool(item, "isOpen") ?? true,
                    GetsInput = SemanticJson.GetBool(item, "getsInput") ?? false,
                    CloseOnAccept = SemanticJson.GetBool(item, "closeOnAccept") ?? false,
                    CloseOnCancel = SemanticJson.GetBool(item, "closeOnCancel") ?? false,
                    ForcePause = SemanticJson.GetBool(item, "forcePause") ?? false,
                    PreventCameraMotion = SemanticJson.GetBool(item, "preventCameraMotion") ?? false,
                    AbsorbInputAroundWindow = SemanticJson.GetBool(item, "absorbInputAroundWindow") ?? false,
                    Rect = ParseRect(SemanticJson.GetObject(item, "rect"))
                };
                if (!string.IsNullOrWhiteSpace(window.Type)) state.Windows.Add(window);
            }
            return state;
        }

        internal static UiLayoutSnapshot ParseLayout(JsonValue raw, UiStateSnapshot state)
        {
            JsonObject root = RequireSuccessfulObject(raw, "get_ui_layout returned an invalid UI layout payload.");
            UiLayoutSnapshot layout = new UiLayoutSnapshot
            {
                CaptureId = SemanticJson.GetInt(root, "captureId") ?? 0,
                CapturedFrame = SemanticJson.GetLong(root, "capturedFrame") ?? 0,
                CapturedAtUtc = SemanticJson.GetString(root, "capturedAtUtc")
            };

            if (layout.CaptureId <= 0)
                throw new SemanticException(SemanticErrorKind.UiLayoutUnavailable,
                    "Agent returned a UI layout without a positive captureId.");

            JsonArray surfaces = GetArray(root, "surfaces");
            if (surfaces == null) return layout;
            for (int i = 0; i < surfaces.Count; i++)
            {
                if (!surfaces[i].IsObject) continue;
                JsonObject item = surfaces[i].AsObject();
                UiSurfaceSnapshot surface = new UiSurfaceSnapshot
                {
                    Index = i,
                    CaptureTargetId = SemanticJson.GetString(item, "captureTargetId"),
                    SurfaceTargetId = SemanticJson.GetString(item, "surfaceTargetId"),
                    SurfaceKind = SemanticJson.GetString(item, "surfaceKind"),
                    Type = SemanticJson.GetString(item, "type"),
                    Title = SemanticJson.GetString(item, "title"),
                    Label = SemanticJson.GetString(item, "label"),
                    SemanticKind = SemanticJson.GetString(item, "semanticKind"),
                    Rect = ParseRect(SemanticJson.GetObject(item, "rect")),
                    ScreenRect = ParseRect(SemanticJson.GetObject(item, "screenRect"))
                };
                AttachWindow(surface, state);

                JsonArray elements = GetArray(item, "elements");
                if (elements != null)
                {
                    for (int j = 0; j < elements.Count; j++)
                    {
                        if (!elements[j].IsObject) continue;
                        UiControlSnapshot control = ParseControl(elements[j].AsObject(), surface, j);
                        if (!string.IsNullOrWhiteSpace(control.TargetId)) surface.Controls.Add(control);
                    }
                }
                AssociateStableText(surface.Controls);
                layout.Surfaces.Add(surface);
            }
            return layout;
        }

        internal static void MergeSemanticTextFields(UiLayoutSnapshot layout, JsonValue raw)
        {
            if (layout == null || raw == null)
                return;

            JsonObject root = RequireSuccessfulObject(
                raw,
                "read_ui_semantic_state returned an invalid UI semantic payload.");
            int semanticFrame = SemanticJson.GetInt(root, "capturedFrame") ?? 0;
            JsonArray surfaces = GetArray(root, "surfaces");
            if (surfaces == null)
                return;

            for (int i = 0; i < surfaces.Count; i++)
            {
                if (!surfaces[i].IsObject) continue;
                JsonObject semanticSurface = surfaces[i].AsObject();
                string surfaceId = SemanticJson.GetString(semanticSurface, "surfaceTargetId");
                UiSurfaceSnapshot surface = FindUniqueSurface(layout, surfaceId);
                if (surface == null) continue;

                JsonArray fields = GetArray(semanticSurface, "fields");
                if (fields == null) continue;
                for (int j = 0; j < fields.Count; j++)
                {
                    if (!fields[j].IsObject) continue;
                    JsonObject field = fields[j].AsObject();
                    UiRectSnapshot screenRect = ParseRect(SemanticJson.GetObject(field, "screenRect"));
                    string kind = SemanticJson.GetString(field, "kind") ?? "text_field";
                    if (screenRect == null || !string.Equals(kind, "text_field", StringComparison.OrdinalIgnoreCase))
                        continue;

                    UiControlSnapshot duplicate = FindTextFieldAt(surface, screenRect);
                    if (duplicate != null)
                        continue;

                    string source = SemanticJson.GetString(field, "source");
                    string valueText = SemanticJson.GetString(field, "valueText") ?? string.Empty;
                    UiControlSnapshot control = new UiControlSnapshot
                    {
                        SurfaceIndex = surface.Index,
                        ElementIndex = surface.Controls.Count,
                        SurfaceId = surface.SurfaceTargetId,
                        SurfaceKind = surface.SurfaceKind,
                        WindowType = surface.Type,
                        WindowTitle = surface.Title,
                        WindowLayer = surface.WindowLayer,
                        WindowId = surface.WindowId,
                        TargetId = "semantic-text:" + semanticFrame.ToString(CultureInfo.InvariantCulture) +
                            ":" + surface.Index.ToString(CultureInfo.InvariantCulture) +
                            ":" + j.ToString(CultureInfo.InvariantCulture),
                        Kind = "text_field",
                        Source = source,
                        Role = "textbox",
                        ValueText = valueText,
                        StableText = valueText,
                        Actionable = false,
                        ClipCapable = false,
                        Depth = 0,
                        ScreenRect = screenRect
                    };
                    surface.Controls.Add(control);
                }
            }
        }

        private static UiSurfaceSnapshot FindUniqueSurface(UiLayoutSnapshot layout, string surfaceId)
        {
            if (string.IsNullOrWhiteSpace(surfaceId)) return null;
            UiSurfaceSnapshot match = null;
            for (int i = 0; i < layout.Surfaces.Count; i++)
            {
                UiSurfaceSnapshot candidate = layout.Surfaces[i];
                if (!string.Equals(candidate.SurfaceTargetId, surfaceId, StringComparison.Ordinal)) continue;
                if (match != null)
                    throw new SemanticException(
                        SemanticErrorKind.AmbiguousUiWindow,
                        "Companion semantic text observation matched duplicate Agent surfaces: " + surfaceId + ".");
                match = candidate;
            }
            return match;
        }

        private static UiControlSnapshot FindTextFieldAt(
            UiSurfaceSnapshot surface,
            UiRectSnapshot screenRect)
        {
            for (int i = 0; i < surface.Controls.Count; i++)
            {
                UiControlSnapshot candidate = surface.Controls[i];
                if (!string.Equals(candidate.Kind, "text_field", StringComparison.OrdinalIgnoreCase) ||
                    candidate.ScreenRect == null)
                    continue;
                if (Math.Abs(candidate.ScreenRect.X - screenRect.X) <= 1.25d &&
                    Math.Abs(candidate.ScreenRect.Y - screenRect.Y) <= 1.25d &&
                    Math.Abs(candidate.ScreenRect.Width - screenRect.Width) <= 1.25d &&
                    Math.Abs(candidate.ScreenRect.Height - screenRect.Height) <= 1.25d)
                    return candidate;
            }
            return null;
        }

        private static UiControlSnapshot ParseControl(JsonObject item, UiSurfaceSnapshot surface, int elementIndex)
        {
            string kind = SemanticJson.GetString(item, "kind");
            string source = SemanticJson.GetString(item, "source");
            string label = SemanticJson.GetString(item, "label");
            string valueText = SemanticJson.GetString(item, "valueText");
            return new UiControlSnapshot
            {
                SurfaceIndex = surface.Index,
                ElementIndex = elementIndex,
                SurfaceId = surface.SurfaceTargetId,
                SurfaceKind = surface.SurfaceKind,
                WindowType = surface.Type,
                WindowTitle = surface.Title,
                WindowLayer = surface.WindowLayer,
                WindowId = surface.WindowId,
                TargetId = SemanticJson.GetString(item, "targetId"),
                Kind = kind,
                Source = source,
                Role = DeriveRole(kind, source),
                Label = label,
                ValueText = valueText,
                Actionable = SemanticJson.GetBool(item, "actionable") ?? false,
                ClipCapable = SemanticJson.GetBool(item, "clipCapable") ?? false,
                IsChecked = SemanticJson.GetBool(item, "isChecked"),
                Disabled = SemanticJson.GetBool(item, "disabled"),
                Depth = SemanticJson.GetInt(item, "depth") ?? 0,
                ParentTargetId = SemanticJson.GetString(item, "parentTargetId"),
                Rect = ParseRect(SemanticJson.GetObject(item, "rect")),
                ScreenRect = ParseRect(SemanticJson.GetObject(item, "screenRect")),
                Scroll = ParseScroll(SemanticJson.GetObject(item, "scroll")),
                StableText = FirstNonBlank(label, valueText)
            };
        }

        private static void AttachWindow(UiSurfaceSnapshot surface, UiStateSnapshot state)
        {
            int windowId;
            string type;
            if (state == null) return;
            if (TryParseWindowSurfaceId(surface.SurfaceTargetId, out windowId, out type))
            {
                surface.WindowId = windowId;
                for (int i = 0; i < state.Windows.Count; i++)
                {
                    UiWindowSnapshot window = state.Windows[i];
                    if (window.Id == windowId && string.Equals(window.Type, type, StringComparison.Ordinal))
                    {
                        AttachWindowMetadata(surface, window);
                        return;
                    }
                }
                return;
            }

            // Main-tab and other named surfaces do not embed a Window ID. Join only
            // when their exact CLR type identifies one open window; otherwise leave
            // metadata unknown so a layer selector fails closed.
            UiWindowSnapshot unique = null;
            for (int i = 0; i < state.Windows.Count; i++)
            {
                UiWindowSnapshot candidate = state.Windows[i];
                if (!candidate.IsOpen || !string.Equals(candidate.Type, surface.Type, StringComparison.Ordinal))
                    continue;
                if (unique != null) return;
                unique = candidate;
            }
            if (unique != null) AttachWindowMetadata(surface, unique);
        }

        private static void AttachWindowMetadata(UiSurfaceSnapshot surface, UiWindowSnapshot window)
        {
            surface.WindowId = window.Id;
            surface.WindowLayer = window.Layer;
            if (string.IsNullOrWhiteSpace(surface.Title)) surface.Title = window.Title;
        }

        private static bool TryParseWindowSurfaceId(string surfaceId, out int id, out string type)
        {
            id = -1;
            type = null;
            if (string.IsNullOrWhiteSpace(surfaceId)) return false;
            string[] parts = surfaceId.Split(':');
            if (parts.Length != 3 || !string.Equals(parts[0], "window", StringComparison.Ordinal) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out id) ||
                string.IsNullOrWhiteSpace(parts[2])) return false;
            type = parts[2];
            return true;
        }

        private static void AssociateStableText(List<UiControlSnapshot> controls)
        {
            for (int i = 0; i < controls.Count; i++)
            {
                UiControlSnapshot action = controls[i];
                if (!action.Actionable || !string.IsNullOrWhiteSpace(action.StableText) || action.ScreenRect == null)
                    continue;

                LabelCandidate best = null;
                bool ambiguous = false;
                for (int j = 0; j < controls.Count; j++)
                {
                    UiControlSnapshot visible = controls[j];
                    if (ReferenceEquals(action, visible) || visible.Actionable || visible.ScreenRect == null) continue;
                    string text = FirstNonBlank(visible.Label, visible.ValueText);
                    if (string.IsNullOrWhiteSpace(text)) continue;

                    double intersection = action.ScreenRect.IntersectionArea(visible.ScreenRect);
                    bool centerContained = action.ScreenRect.Contains(
                        visible.ScreenRect.CenterX, visible.ScreenRect.CenterY);
                    double coverage = visible.ScreenRect.Area <= 0d ? 0d : intersection / visible.ScreenRect.Area;
                    if (!centerContained && coverage < 0.5d) continue;

                    double dx = action.ScreenRect.CenterX - visible.ScreenRect.CenterX;
                    double dy = action.ScreenRect.CenterY - visible.ScreenRect.CenterY;
                    LabelCandidate candidate = new LabelCandidate
                    {
                        Control = visible,
                        Text = text.Trim(),
                        CenterContained = centerContained,
                        Coverage = coverage,
                        DistanceSquared = (dx * dx) + (dy * dy)
                    };
                    int comparison = CompareCandidate(candidate, best);
                    if (comparison > 0)
                    {
                        best = candidate;
                        ambiguous = false;
                    }
                    else if (comparison == 0 && best != null &&
                        !string.Equals(candidate.Text, best.Text, StringComparison.Ordinal))
                    {
                        ambiguous = true;
                    }
                }

                if (best != null && !ambiguous)
                {
                    action.StableText = best.Text;
                    action.StableTextDerived = true;
                    action.StableTextSourceTargetId = best.Control.TargetId;
                }
                else if (ambiguous)
                {
                    action.StableTextAssociationAmbiguous = true;
                }
            }
        }

        private static int CompareCandidate(LabelCandidate left, LabelCandidate right)
        {
            if (right == null) return 1;
            if (left.CenterContained != right.CenterContained) return left.CenterContained ? 1 : -1;
            double coverageDelta = left.Coverage - right.Coverage;
            if (Math.Abs(coverageDelta) > 0.0001d) return coverageDelta > 0d ? 1 : -1;
            double distanceDelta = right.DistanceSquared - left.DistanceSquared;
            if (Math.Abs(distanceDelta) > 0.01d) return distanceDelta > 0d ? 1 : -1;
            return 0;
        }

        private static string DeriveRole(string kind, string source)
        {
            string text = ((kind ?? string.Empty) + " " + (source ?? string.Empty)).ToLowerInvariant();
            if (text.Contains("checkbox") || text.Contains("toggle")) return "checkbox";
            if (text.Contains("button")) return "button";
            if (text.Contains("text_field") || text.Contains("textfield")) return "textbox";
            if (text.Contains("scroll")) return "scroll";
            if (text.Contains("slider")) return "slider";
            if (text.Contains("label")) return "label";
            if (text.Contains("tab")) return "tab";
            return string.IsNullOrWhiteSpace(kind) ? "unknown" : kind.Trim().ToLowerInvariant();
        }

        private static UiScrollSnapshot ParseScroll(JsonObject item)
        {
            if (item == null) return null;
            return new UiScrollSnapshot
            {
                OffsetX = GetDouble(item, "offsetX") ?? 0d,
                OffsetY = GetDouble(item, "offsetY") ?? 0d,
                MaxOffsetX = GetDouble(item, "maxOffsetX") ?? 0d,
                MaxOffsetY = GetDouble(item, "maxOffsetY") ?? 0d,
                CanScrollX = SemanticJson.GetBool(item, "canScrollX") ?? false,
                CanScrollY = SemanticJson.GetBool(item, "canScrollY") ?? false,
                AtLeft = SemanticJson.GetBool(item, "atLeft") ?? false,
                AtRight = SemanticJson.GetBool(item, "atRight") ?? false,
                AtTop = SemanticJson.GetBool(item, "atTop") ?? false,
                AtBottom = SemanticJson.GetBool(item, "atBottom") ?? false,
                ViewportScreenRect = ParseRect(SemanticJson.GetObject(item, "viewportScreenRect")),
                ContentRect = ParseRect(SemanticJson.GetObject(item, "contentRect"))
            };
        }

        private static UiRectSnapshot ParseRect(JsonObject item)
        {
            if (item == null) return null;
            return new UiRectSnapshot
            {
                X = GetDouble(item, "x") ?? 0d,
                Y = GetDouble(item, "y") ?? 0d,
                Width = GetDouble(item, "width") ?? 0d,
                Height = GetDouble(item, "height") ?? 0d
            };
        }

        private static double? GetDouble(JsonObject item, string name)
        {
            JsonValue raw;
            double result;
            if (item != null && item.TryGet(name, out raw) && raw.IsNumber &&
                double.TryParse(((JsonNumber)raw).Raw, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out result)) return result;
            return null;
        }

        private static JsonArray GetArray(JsonObject item, string name)
        {
            JsonValue raw;
            return item != null && item.TryGet(name, out raw) && raw.IsArray ? raw.AsArray() : null;
        }

        private static JsonObject RequireSuccessfulObject(JsonValue raw, string message)
        {
            JsonObject root = SemanticJson.ResultObject(raw, message);
            bool? success = SemanticJson.GetBool(root, "success");
            if (success.HasValue && !success.Value)
                throw new SemanticException(SemanticErrorKind.UiLayoutUnavailable, message, root);
            return root;
        }

        private static string FirstNonBlank(string first, string second)
        {
            if (!string.IsNullOrWhiteSpace(first)) return first.Trim();
            return string.IsNullOrWhiteSpace(second) ? null : second.Trim();
        }

        private sealed class LabelCandidate
        {
            public UiControlSnapshot Control;
            public string Text;
            public bool CenterContained;
            public double Coverage;
            public double DistanceSquared;
        }
    }
}
