using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldAutoTestHarness.Presets.Data;
using Verse;

namespace RimWorldAutoTestHarness.Presets;

internal static class PawnPresetApplicator
{
    internal static void Apply(PresetRoot preset)
    {
        var templates = preset.pawns.Where(p => p.enabled).ToList();
        if (templates.Count == 0) return;
        var data = Find.GameInitData;
        data.startingPawnCount = templates.Count;
        var pawns = data.startingAndOptionalPawns;
        while (pawns.Count < templates.Count)
            pawns.Add(StartingPawnUtility.NewGeneratedStartingPawn(pawns.Count));

        // 后续由原版 PrepForMapGen 按 startingPawnCount 处理落选人物、关系及随身物品。
        for (int i = 0; i < templates.Count; i++)
        {
            var spec = templates[i];
            var pawn = pawns[i];
            if (!string.IsNullOrWhiteSpace(spec.label))
            {
                string name = spec.label.Trim();
                pawn.Name = pawn.Name is NameTriple triple
                    ? new NameTriple(name, name, string.IsNullOrWhiteSpace(triple.Last) ? name : triple.Last)
                    : new NameSingle(name);
            }
            if (spec.fixedAge)
            {
                if (!float.IsFinite(spec.biologicalAge) || spec.biologicalAge < 0)
                    throw new ArgumentOutOfRangeException(nameof(spec.biologicalAge));
                long ticks = checked((long)((double)spec.biologicalAge * GenDate.TicksPerYear));
                pawn.ageTracker.AgeBiologicalTicks = ticks;
                pawn.ageTracker.AgeChronologicalTicks = ticks;
            }
            Gender gender = StartPresetResolver.ParseEnum<Gender>(spec.gender);
            if (gender != Gender.None && pawn.gender != gender)
            {
                pawn.gender = gender;
                pawn.Drawer?.renderer?.SetAllGraphicsDirty();
                PortraitsCache.SetDirty(pawn);
            }
            if (spec.enableTraitOverrides) ApplyTraits(pawn, spec);
            if (spec.enableSkillOverrides) ApplySkills(pawn, spec);
            foreach (var entry in spec.hediffs.Where(e => e.enabled))
                ApplyHediff(pawn, entry);
        }
    }

    private static T DefFor<T>(string name) where T : Def =>
        StartPresetResolver.FindDef<T>(name) ?? throw new ArgumentException($"未找到 {typeof(T).Name}: {name}");

    private static void ApplyTraits(Pawn pawn, PawnPreset spec)
    {
        var traits = pawn.story?.traits ?? throw new InvalidOperationException($"人物没有特性记录: {pawn}");
        var wanted = spec.traits.Where(t => t.enabled).ToDictionary(t => DefFor<TraitDef>(t.traitDefName));
        // 移除基因赋予的特性会连带删除基因；保留它并在结果中报告不相符的模板。
        foreach (var old in traits.allTraits.ToArray())
            if (old.sourceGene == null && (!wanted.TryGetValue(old.def, out var match) || match.degree != old.Degree))
                traits.RemoveTrait(old);
        foreach (var pair in wanted)
        {
            if (!pair.Key.degreeDatas.Any(d => d.degree == pair.Value.degree))
                throw new ArgumentException($"无效的特性等级: {pair.Key.defName} {pair.Value.degree}");
            if (!traits.HasTrait(pair.Key, pair.Value.degree))
                traits.GainTrait(new Trait(pair.Key, pair.Value.degree));
        }
    }

    private static void ApplySkills(Pawn pawn, PawnPreset spec)
    {
        foreach (var entry in spec.skills.Where(s => s.enabled))
        {
            var skill = pawn.skills?.GetSkill(DefFor<SkillDef>(entry.skillDefName));
            if (skill == null) throw new ArgumentException($"人物缺少技能记录: {pawn} {entry.skillDefName}");
            int maxLevel = spec.allowSkillLevelOver20 ? 999 : SkillRecord.MaxLevel;
            if (entry.level < 0 || entry.level > maxLevel)
                throw new ArgumentOutOfRangeException(nameof(entry.level), $"无效的技能等级: {entry.skillDefName} {entry.level}");
            // 原版 Level getter 合并天赋、工作禁用和等级上限；证据同时提供基础值与游戏有效值。
            if (entry.level > SkillRecord.MaxLevel) skill.levelInt = entry.level;
            else skill.Level = entry.level;
            skill.passion = StartPresetResolver.ParseEnum<Passion>(entry.passion);
        }
    }

    private static void ApplyHediff(Pawn pawn, PawnHediffPreset entry)
    {
        var def = DefFor<HediffDef>(entry.hediffDefName);
        if (entry.useSeverity && (!float.IsFinite(entry.severity) || entry.severity < 0))
            throw new ArgumentOutOfRangeException(nameof(entry.severity));
        var part = ResolvePart(pawn, entry.targetBodyPartDefName);
        var found = pawn.health.hediffSet.hediffs.FirstOrDefault(h => h.def == def && (part == null || h.Part == part));
        if (found == null)
        {
            var added = HediffMaker.MakeHediff(def, pawn, part);
            if (entry.useSeverity) added.Severity = entry.severity;
            pawn.health.AddHediff(added, part);
        }
        else if (entry.useSeverity)
            found.Severity = entry.severity;
    }

    private static BodyPartRecord ResolvePart(Pawn pawn, string selector)
    {
        if (string.IsNullOrWhiteSpace(selector)) return null;
        string[] parts = selector.Split('|');
        bool specific = parts.Length == 3 && parts[0] == "part";
        string defName = specific ? parts[1] : selector;
        var part = pawn.health.hediffSet.GetNotMissingParts().FirstOrDefault(p =>
            string.Equals(p.def.defName, defName, StringComparison.OrdinalIgnoreCase) &&
            (!specific || string.Equals(p.customLabel ?? "", parts[2], StringComparison.OrdinalIgnoreCase)));
        return part ?? throw new ArgumentException($"人物缺少可用的身体部位: {pawn} {selector}");
    }

    internal static void Observe(PresetRoot preset, IReadOnlyList<Pawn> startingPawns, PresetStartReport report)
    {
        var wanted = preset.pawns.Where(p => p.enabled).ToList();
        if (wanted.Count > 0 && wanted.Count != startingPawns.Count)
            report.Fail("starting_pawn_count_mismatch", wanted.Count, startingPawns.Count);
        var facts = new List<object>();
        for (int i = 0; i < startingPawns.Count; i++)
        {
            Pawn pawn = startingPawns[i];
            PawnPreset spec = i < wanted.Count ? wanted[i] : null;
            var traits = pawn.story?.traits?.allTraits ?? new List<Trait>();
            var skills = pawn.skills?.skills ?? new List<SkillRecord>();
            var hediffs = pawn.health.hediffSet.hediffs;
            var id = pawn.GetUniqueLoadID();
            if (spec != null)
            {
                if (pawn.Dead || pawn.Destroyed) report.Fail("starting_pawn_lost", id);
                if (!string.IsNullOrWhiteSpace(spec.label) && pawn.Name?.ToStringShort != spec.label.Trim())
                    report.Fail("pawn_name_mismatch", id, spec.label, pawn.Name?.ToStringShort);
                if (spec.fixedAge && Math.Abs(pawn.ageTracker.AgeBiologicalTicks / (double)GenDate.TicksPerYear - spec.biologicalAge) > 0.0001)
                    report.Fail("pawn_age_mismatch", id, spec.biologicalAge, pawn.ageTracker.AgeBiologicalTicks);
                Gender requested = StartPresetResolver.ParseEnum<Gender>(spec.gender);
                if (requested != Gender.None && pawn.gender != requested) report.Fail("pawn_gender_mismatch", id, spec.gender);
                if (spec.enableTraitOverrides)
                {
                    var expected = spec.traits.Where(t => t.enabled).Select(t => (t.traitDefName, t.degree)).ToHashSet();
                    if (!expected.SetEquals(traits.Select(t => (t.def.defName, t.Degree))))
                        report.Fail("pawn_traits_mismatch", id);
                }
                if (spec.enableSkillOverrides)
                {
                    foreach (var entry in spec.skills.Where(s => s.enabled))
                    {
                        var actual = skills.FirstOrDefault(s => s.def.defName == entry.skillDefName);
                        if (actual?.levelInt != entry.level || actual.passion != StartPresetResolver.ParseEnum<Passion>(entry.passion))
                            report.Fail("pawn_skill_mismatch", id, entry.skillDefName, entry.level, actual?.levelInt);
                    }
                }
                foreach (var entry in spec.hediffs.Where(e => e.enabled))
                {
                    var part = ResolvePart(pawn, entry.targetBodyPartDefName);
                    if (!hediffs.Any(h => h.def.defName == entry.hediffDefName && (part == null || h.Part == part)
                        && (!entry.useSeverity || Math.Abs(h.Severity - entry.severity) < 0.0001f)))
                        report.Fail("pawn_hediff_mismatch", id, entry.hediffDefName, entry.targetBodyPartDefName);
                }
            }
            facts.Add(new {
                presetId = spec?.id, pawnId = id, name = pawn.Name?.ToStringShort,
                gender = pawn.gender.ToString(), biologicalAge = pawn.ageTracker.AgeBiologicalTicks / (double)GenDate.TicksPerYear,
                spawned = pawn.Spawned, dead = pawn.Dead,
                traits = traits.Select(t => new { defName = t.def.defName, degree = t.Degree }).ToArray(),
                skills = skills.Select(s => new { defName = s.def.defName, level = s.levelInt, effectiveLevel = s.Level,
                    passion = s.passion.ToString(), disabled = s.TotallyDisabled }).ToArray(),
                hediffs = hediffs.Select(h => new { defName = h.def.defName, part = h.Part?.def.defName,
                    partLabel = h.Part?.customLabel, severity = h.Severity }).ToArray()
            });
        }
        report.Evidence["pawns"] = facts;
    }
}
