using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Tools;

internal static class ArchitectAndSettings
{
    internal static readonly string[] Names =
    {
        "rimworld/list_architect_categories", "rimworld/list_architect_designators", "rimworld/apply_architect_designator",
        "rimworld/list_mod_settings_surfaces", "rimworld/get_mod_settings", "rimworld/update_mod_settings"
    };

    private static readonly FieldInfo ModSettingsField = AccessTools.Field(typeof(Mod), "modSettings");
    private static readonly JsonSerializerOptions SettingJson = new() { Converters = { new JsonStringEnumConverter() } };
    private sealed record Setting(object Owner, FieldInfo Field);
    private sealed record Choice(string Id, Designator Tool);

    internal static object Invoke(string name, JsonElement args)
    {
        if (name == "rimworld/list_mod_settings_surfaces")
            return new { success = true, surfaces = LoadedModManager.ModHandles.Where(m => ModSettingsField.GetValue(m) is ModSettings)
                .Select(m => new { modId = m.Content.PackageId, name = m.Content.Name, type = m.GetType().FullName }).ToArray() };
        if (name == "rimworld/get_mod_settings" || name == "rimworld/update_mod_settings")
            return Settings(name, args);

        VanillaToolCatalog.RequirePlayable();
        var categories = DefDatabase<DesignationCategoryDef>.AllDefsListForReading.Where(c => c.Visible).ToArray();
        if (name == "rimworld/list_architect_categories")
            return new { success = true, categories = categories.Select(c =>
                new { id = CategoryId(c), c.defName, label = c.LabelCap.ToString() }).ToArray() };
        if (name == "rimworld/list_architect_designators")
        {
            string id = VanillaToolCatalog.Text(args, "categoryId");
            var category = categories.SingleOrDefault(c => CategoryId(c) == id || c.defName == id)
                ?? throw new ArgumentException("Unknown architect category.");
            return new { success = true, categoryId = CategoryId(category), designators = Choices(category).Select(c => new
            {
                id = c.Id, label = c.Tool.LabelCap, kind = c.Tool is Designator_Build ? "build" : "designator",
                actionable = !c.Tool.Disabled, disabledReason = c.Tool.disabledReason
            }).ToArray() };
        }
        if (name != "rimworld/apply_architect_designator") throw new ArgumentException("Unknown architect tool.");
        string designatorId = VanillaToolCatalog.Text(args, "designatorId");
        var selected = categories.SelectMany(Choices).SingleOrDefault(c => c.Id == designatorId)?.Tool;
        if (selected == null || selected.Disabled) throw new ArgumentException("The requested designator is unavailable.");
        var area = MapTools.Area(args, Find.CurrentMap);
        var accepted = new List<IntVec3>();
        var rejected = new List<object>();
        foreach (var cell in area)
        {
            AcceptanceReport report = selected.CanDesignateCell(cell);
            if (report.Accepted) accepted.Add(cell);
            else rejected.Add(new { cell.x, cell.z, reason = report.Reason });
        }
        bool dryRun = VanillaToolCatalog.Flag(args, "dryRun");
        if (!dryRun && accepted.Count > 0)
        {
            selected.DesignateMultiCell(accepted);
            if (VanillaToolCatalog.Flag(args, "keepSelected")) Find.DesignatorManager.Select(selected);
        }
        return new { success = true, designatorId, dryRun, acceptedCellCount = accepted.Count,
            rejectedCellCount = rejected.Count, rejectedCells = rejected };
    }

    private static string CategoryId(DesignationCategoryDef cat) => "architect-category:" + cat.defName.ToLowerInvariant();

    private static IEnumerable<Choice> Choices(DesignationCategoryDef cat)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in cat.ResolvedAllowedDesignators.Where(d => d.Visible))
        {
            IEnumerable<Designator> children = entry is Designator_Dropdown group ? group.Elements : new[] { entry };
            foreach (var tool in children.Where(d => d.Visible))
            {
                string suffix = tool is Designator_Build build ? "build-" + build.PlacingDef.defName +
                    (build.styleDef == null ? "" : "-" + build.styleDef.defName) +
                    (build.sourcePrecept == null ? "" : "-" + build.sourcePrecept.GetUniqueLoadID()) : tool.GetType().FullName;
                string basis = "architect-designator:" + cat.defName.ToLowerInvariant() + ":" + suffix.ToLowerInvariant();
                string id = basis;
                for (int i = 2; !keys.Add(id); i++) id = basis + "-" + i;
                yield return new Choice(id, tool);
            }
        }
    }

    private static object Settings(string name, JsonElement args)
    {
        string id = VanillaToolCatalog.Text(args, "modId") ?? throw new ArgumentException("modId is required.");
        var mod = LoadedModManager.ModHandles.SingleOrDefault(m => string.Equals(m.Content.PackageId, id, StringComparison.OrdinalIgnoreCase)
            && ModSettingsField.GetValue(m) is ModSettings) ?? throw new ArgumentException("No loaded ModSettings instance for " + id);
        object root = ModSettingsField.GetValue(mod);
        var fields = new Dictionary<string, Setting>(StringComparer.Ordinal);
        var snapshot = new Dictionary<string, object>(StringComparer.Ordinal);
        ReadFields(root, root.GetType().Assembly, "", snapshot, fields, new HashSet<object>(ReferenceEqualityComparer.Instance));
        if (name == "rimworld/get_mod_settings") return new { success = true, modId = id, settings = snapshot };
        var values = args.GetProperty("values");
        if (values.ValueKind != JsonValueKind.Object) throw new ArgumentException("values must be a JSON object.");
        var changes = new Dictionary<string, (Setting setting, object oldValue, object newValue)>(StringComparer.Ordinal);
        foreach (var value in values.EnumerateObject())
        {
            if (!fields.TryGetValue(value.Name, out var setting) || setting.Field.IsInitOnly || setting.Field.IsLiteral)
                throw new ArgumentException("Unknown or read-only setting: " + value.Name);
            if (value.Value.ValueKind == JsonValueKind.Null && setting.Field.FieldType.IsValueType)
                throw new ArgumentException("A value is required for " + value.Name);
            changes.Add(value.Name, (setting, setting.Field.GetValue(setting.Owner),
                value.Value.Deserialize(setting.Field.FieldType, SettingJson)));
        }
        if (changes.Count == 0) throw new ArgumentException("At least one setting is required.");
        try
        {
            foreach (var c in changes.Values) c.setting.Field.SetValue(c.setting.Owner, c.newValue);
            if (VanillaToolCatalog.Flag(args, "write", true)) mod.WriteSettings();
        }
        catch
        {
            foreach (var c in changes.Values) c.setting.Field.SetValue(c.setting.Owner, c.oldValue);
            throw;
        }
        return new { success = true, modId = id, updated = changes.Keys.ToArray() };
    }

    // Traverse only public settings data owned by this mod. Never evaluate properties
    // or follow references into game objects when building the set of writable paths.
    private static void ReadFields(object obj, Assembly settingsAssembly, string prefix, Dictionary<string, object> data,
        Dictionary<string, Setting> fields, HashSet<object> ancestors)
    {
        if (ancestors.Count >= 8 || !ancestors.Add(obj)) return;
        try
        {
            var flags = BindingFlags.Public | BindingFlags.Instance;
            if (prefix.Length == 0) flags |= BindingFlags.Static | BindingFlags.FlattenHierarchy;
            foreach (var field in obj.GetType().GetFields(flags))
            {
                var type = field.FieldType;
                if (type.IsPointer || type.IsByRef || type == typeof(IntPtr) || type == typeof(UIntPtr)) continue;
                string path = prefix + field.Name;
                if (type.IsEnum || type.IsPrimitive || type == typeof(string) || type == typeof(decimal))
                {
                    object value = field.GetValue(obj);
                    data.Add(field.Name, type.IsEnum ? value.ToString() : value);
                    fields.Add(path, new Setting(obj, field));
                    if (fields.Count > 4096) throw new InvalidOperationException("Settings surface exceeds 4096 fields.");
                }
                else if (type.IsClass && type.Assembly == settingsAssembly && field.GetValue(obj) is object child)
                {
                    var nested = new Dictionary<string, object>(StringComparer.Ordinal);
                    ReadFields(child, settingsAssembly, path + ".", nested, fields, ancestors);
                    if (nested.Count != 0) data.Add(field.Name, nested);
                }
            }
        }
        finally { ancestors.Remove(obj); }
    }
}
