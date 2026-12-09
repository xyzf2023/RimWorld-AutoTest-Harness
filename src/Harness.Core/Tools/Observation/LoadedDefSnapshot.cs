using System;
using System.Collections.Generic;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class LoadedDefSnapshot
{
    // 只按指定的数据库类型查询；两个库中有同名对象时，各自的结果仍然有效。
    private static readonly Dictionary<string, Func<string, (string status, Def def)>> Readers =
        new(StringComparer.Ordinal)
        {
            [nameof(ThingDef)] = Lookup<ThingDef>,
            [nameof(HediffDef)] = Lookup<HediffDef>,
            [nameof(JobDef)] = Lookup<JobDef>,
            [nameof(RecipeDef)] = Lookup<RecipeDef>,
            [nameof(ResearchProjectDef)] = Lookup<ResearchProjectDef>
        };

    [NativeTool("rimautotest/read_loaded_def", ReadOnly = true)]
    public static object ReadLoadedDef(string defType, string defName, string[] fields = null)
    {
        if (string.IsNullOrWhiteSpace(defType) || defType.Length > 128 || defType != defType.Trim())
            throw new ArgumentException("Invalid defType.");
        if (string.IsNullOrWhiteSpace(defName) || defName.Length > 256 || defName != defName.Trim())
            throw new ArgumentException("Invalid defName.");
        fields ??= Array.Empty<string>();
        if (fields.Length > 16) throw new ArgumentException("At most 16 fields can be requested.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (string field in fields)
        {
            if (!ValidFieldName(field) || !names.Add(field))
                throw new ArgumentException("Expected unique simple field names.");
        }

        var results = new Dictionary<string, object>(StringComparer.Ordinal);
        Def def = null;
        string status;
        if (!Readers.TryGetValue(defType, out var lookup))
            status = "unsupportedType";
        else if (!PlayDataLoader.Loaded)
            status = "insufficientSample";
        else
        {
            (status, def) = lookup(defName);
            if (status == "missing") status = CheckOtherTypes(defType, defName);
            if (status == "found" && string.IsNullOrWhiteSpace(def.modContentPack?.PackageId))
                status = "insufficientSample";
            if (status == "found")
                foreach (string field in fields) results.Add(field, ReadField(def, field));
        }
        bool? exists = status switch { "found" => true, "missing" or "typeMismatch" => false, _ => null };
        return new { success = true, readOnly = true, source = "DefDatabase", defType, defName,
            status, exists, actualType = def?.GetType().FullName, packageId = def?.modContentPack?.PackageId,
            fields = results };
    }

    private static bool ValidFieldName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 64) return false;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c != '_' && !char.IsAsciiLetter(c) && (i == 0 || !char.IsAsciiDigit(c))) return false;
        }
        return true;
    }

    private static string CheckOtherTypes(string defType, string defName)
    {
        foreach (var reader in Readers)
        {
            if (reader.Key == defType) continue;
            var lookup = reader.Value(defName);
            if (lookup.status == "found") return "typeMismatch";
            if (lookup.status != "missing") return lookup.status;
        }
        return "missing";
    }

    internal static (string status, Def def) Lookup<T>(string name) where T : Def
    {
        var named = DefDatabase<T>.GetNamedSilentFail(name);
        T member = null;
        foreach (var candidate in DefDatabase<T>.AllDefsListForReading)
        {
            if (candidate?.defName != name) continue;
            if (member != null) return ("ambiguousIdentity", null);
            member = candidate;
        }
        if (!ReferenceEquals(member, named)) return ("ambiguousIdentity", null);
        return named == null ? ("missing", null) : ("found", named);
    }

    private static object ReadField(Def def, string field) => (def, field) switch
    {
        (ThingDef t, "thingClass") => TypeField(t.thingClass),
        (ThingDef t, "recipes") => References(t.recipes),
        (ThingDef t, "researchPrerequisites") => References(t.researchPrerequisites),
        (HediffDef h, "hediffClass") => TypeField(h.hediffClass),
        (HediffDef h, "spawnThingOnRemoved") => Reference(h.spawnThingOnRemoved),
        (JobDef j, "driverClass") => TypeField(j.driverClass),
        (RecipeDef r, "addsHediff") => Reference(r.addsHediff),
        (RecipeDef r, "recipeUsers") => References(r.recipeUsers),
        (RecipeDef r, "researchPrerequisite") => Reference(r.researchPrerequisite),
        (RecipeDef r, "researchPrerequisites") => References(r.researchPrerequisites),
        (ResearchProjectDef p, "prerequisites") => References(p.prerequisites),
        (_, "thingClass" or "recipes" or "hediffClass" or "spawnThingOnRemoved" or "driverClass" or
            "addsHediff" or "recipeUsers" or "researchPrerequisite" or "researchPrerequisites" or "prerequisites")
            => Field("fieldNotFound", null),
        _ => Field("unauthorizedField", null)
    };

    private static object Field(string status, string kind, object value = null) => new { status, kind, value };

    private static object TypeField(Type type) => type?.FullName == null
        ? Field("unresolvedReference", "type") : Field("ok", "type", type.FullName);

    private static object Identity<T>(T target) where T : Def =>
        new { defType = typeof(T).Name, target.defName, actualType = target.GetType().FullName,
            packageId = target.modContentPack.PackageId };

    private static object Reference<T>(T target) where T : Def
    {
        if (string.IsNullOrWhiteSpace(target?.defName)) return Field("unresolvedReference", "reference");
        var named = Lookup<T>(target.defName);
        if (named.status == "ambiguousIdentity") return Field(named.status, "reference");
        if (!ReferenceEquals(named.def, target)) return Field("unresolvedReference", "reference");
        if (string.IsNullOrWhiteSpace(target.modContentPack?.PackageId)) return Field("insufficientSample", "reference");
        return Field("ok", "reference", Identity(target));
    }

    private static object References<T>(List<T> targets) where T : Def
    {
        if (targets == null) return Field("insufficientSample", "references");
        if (targets.Count > 256) return Field("insufficientSample", "references");
        var entries = new List<object>(targets.Count);
        if (targets.Count == 0) return Field("ok", "references", entries);

        // 只统计本字段涉及的名称，保持原始列表顺序，避免对每个引用重复遍历数据库。
        var members = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (T target in targets)
        {
            if (string.IsNullOrWhiteSpace(target?.defName)) return Field("unresolvedReference", "references");
            members[target.defName] = null;
        }
        foreach (T member in DefDatabase<T>.AllDefsListForReading)
        {
            if (member?.defName == null || !members.TryGetValue(member.defName, out var previous)) continue;
            if (previous != null) return Field("ambiguousIdentity", "references");
            members[member.defName] = member;
        }
        foreach (T target in targets)
        {
            var named = DefDatabase<T>.GetNamedSilentFail(target.defName);
            if (!ReferenceEquals(named, members[target.defName])) return Field("ambiguousIdentity", "references");
            if (!ReferenceEquals(named, target)) return Field("unresolvedReference", "references");
            if (string.IsNullOrWhiteSpace(target.modContentPack?.PackageId)) return Field("insufficientSample", "references");
            entries.Add(Identity(target));
        }
        return Field("ok", "references", entries);
    }
}
