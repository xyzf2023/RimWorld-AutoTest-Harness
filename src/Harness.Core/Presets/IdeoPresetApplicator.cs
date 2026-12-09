using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using RimWorld;
using Verse;
using RimWorldAutoTestHarness.Presets.Data;

namespace RimWorldAutoTestHarness.Presets
{
    internal static class IdeoPresetApplicator
    {
        private static bool MemesCompatible(MemeDef first, MemeDef second) => first == second ||
            first.exclusionTags == null || second.exclusionTags == null || !first.exclusionTags.Intersect(second.exclusionTags).Any();

        public static Ideo Apply(IdeoPreset preset, PresetStartReport report)
        {
            if (preset.mode == PresetIdeoMode.Automatic) return null;
            if (!ModsConfig.IdeologyActive)
            {
                report.Fail("ideology_dlc_required");
                return null;
            }
            var faction = Faction.OfPlayer;
            var previous = faction?.ideos?.PrimaryIdeo;
            Ideo created = null;
            try
            {
                if (faction?.ideos == null) throw Invalid("玩家派系无法设置文化");
                if (preset.mode == PresetIdeoMode.File)
                {
                    // 从原版枚举结果匹配，不能把设置中的任意路径交给载入器。
                    var file = GenFilePaths.AllCustomIdeoFiles.FirstOrDefault(f => StartPresetResolver.SameFileId(f, preset.fileName));
                    if (file == null)
                        throw Invalid($"未找到文化文件 {preset.fileName}");
                    created = report.ReadFile(file, path =>
                    {
                        ValidateFileDefs(path);
                        return GameDataSaveLoader.TryLoadIdeo(path, out var loaded)
                            ? loaded : throw Invalid($"文化文件无法载入 {preset.fileName}");
                    });
                    created = IdeoGenerator.InitLoadedIdeo(created);
                }
                else if (preset.mode == PresetIdeoMode.Custom)
                {
                    created = Generate(preset, faction.def);
                }
                else throw Invalid(preset.mode.ToString());

                Validate(created, faction.def);
                created.primaryFactionColor = faction.Color;
                Find.IdeoManager.Add(created);
                faction.ideos.SetPrimary(created);
                Find.IdeoManager.SortIdeos();
                foreach (var ideo in Find.IdeoManager.IdeosListForReading) ideo.initialPlayerIdeo = false;
                created.initialPlayerIdeo = true;
                return created;
            }
            catch (Exception ex)
            {
                if (previous != null) faction.ideos.SetPrimary(previous);
                if (created != null && created != previous && Find.IdeoManager.IdeosListForReading.Contains(created))
                    Find.IdeoManager.Remove(created);
                report.Fail("ideology_application_failed", preset.mode.ToString(), ex.Message);
                return null;
            }
        }

        private static Ideo Generate(IdeoPreset preset, FactionDef faction)
        {
            var required = (faction.requiredMemes ?? new List<MemeDef>()).Distinct().ToList();
            var chosen = new List<MemeDef>(required);
            void AddMeme(string name, MemeCategory category)
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                var def = StartPresetResolver.FindDef<MemeDef>(name);
                if (def == null || def.category != category) throw Invalid(name);
                if (!chosen.Contains(def)) chosen.Add(def);
            }
            AddMeme(preset.structureMemeDefName, MemeCategory.Structure);
            foreach (string name in preset.memeDefNames) AddMeme(name, MemeCategory.Normal);
            ValidateMemes(chosen, faction, false);

            List<MemeDef> forced = null;
            if (chosen.Count > required.Count)
            {
                // 原版 forcedMemes 非空时不再自动补普通模因。
                if (!chosen.Any(x => x.category == MemeCategory.Normal))
                {
                    var candidates = DefDatabase<MemeDef>.AllDefs.Where(x => x.category == MemeCategory.Normal &&
                        IdeoUtility.IsMemeAllowedFor(x, faction) && chosen.All(y => MemesCompatible(x, y))).ToList();
                    if (candidates.Count == 0) throw Invalid("没有合适的普通模因");
                    chosen.Add(candidates.RandomElement());
                }
                // 同样显式补结构模因，避免原版在选择结构时尚未考虑 forcedMemes。
                if (!chosen.Any(x => x.category == MemeCategory.Structure))
                {
                    var candidates = DefDatabase<MemeDef>.AllDefs.Where(x => x.category == MemeCategory.Structure &&
                        IdeoUtility.IsMemeAllowedFor(x, faction) && chosen.All(y => MemesCompatible(x, y))).ToList();
                    if (candidates.Count == 0) throw Invalid("没有合适的结构模因");
                    chosen.Add(candidates.RandomElement());
                }
                forced = chosen.Except(required).ToList();
            }
            var parms = new IdeoGenerationParms(faction, forcedMemes: forced);
            var ideo = IdeoGenerator.GenerateIdeo(parms);
            ideo.solid = true;
            if (!string.IsNullOrWhiteSpace(preset.cultureDefName))
            {
                var culture = StartPresetResolver.FindDef<CultureDef>(preset.cultureDefName);
                if (culture == null) throw Invalid(preset.cultureDefName);
                if (ideo.culture != culture)
                {
                    ideo.culture = culture;
                    ideo.foundation.RandomizePlace();
                    ideo.foundation.RandomizeStyles();
                    if (ideo.foundation is IdeoFoundation_Deity deity) deity.GenerateDeities();
                    ideo.RegenerateDescription(force: true);
                }
            }
            if (preset.styleDefNames.Count > IdeoFoundation.MaxStyleCategories) throw Invalid("风格数量超限");
            if (preset.styleDefNames.Count > 0)
            {
                ideo.thingStyleCategories.Clear();
                foreach (string name in preset.styleDefNames.Distinct())
                {
                    var style = StartPresetResolver.FindDef<StyleCategoryDef>(name);
                    if (style == null || style.fixedIdeoOnly) throw Invalid(name);
                    ideo.thingStyleCategories.Add(new ThingStyleCategoryWithPriority(style, 3 - ideo.thingStyleCategories.Count));
                }
                ideo.SortStyleCategories();
            }
            ideo.style.ResetStylesForThingDef();
            ideo.style.RecalculateAvailableStyleItems();
            if (!string.IsNullOrWhiteSpace(preset.name)) ideo.name = preset.name.Trim();
            return ideo;
        }

        private static void ValidateMemes(List<MemeDef> memes, FactionDef faction, bool complete)
        {
            int normals = memes.Count(x => x != null && x.category == MemeCategory.Normal);
            int structures = memes.Count(x => x != null && x.category == MemeCategory.Structure);
            if (normals > IdeoFoundation.MemeCountRangeAbsolute.max || structures > 1 ||
                (complete && (normals < IdeoFoundation.MemeCountRangeAbsolute.min || structures != 1)))
                throw Invalid("模因数量超限或缺少必要模因");
            foreach (var meme in memes)
                if (meme == null || !IdeoUtility.IsMemeAllowedFor(meme, faction) ||
                    memes.Any(other => other != null && !MemesCompatible(meme, other)))
                    throw Invalid(meme?.defName ?? "null");
        }

        private static void Validate(Ideo ideo, FactionDef faction)
        {
            if (ideo == null || string.IsNullOrWhiteSpace(ideo.name) || ideo.culture == null || ideo.style == null)
                throw Invalid("文化信息不完整");
            ValidateMemes(ideo.memes, faction, !ideo.classicMode);
            if (faction.requiredMemes != null && faction.requiredMemes.Any(x => !ideo.memes.Contains(x)))
                throw Invalid("缺少派系必要模因");
            if (ideo.PreceptsListForReading.Any(x => x == null || x.def == null) ||
                ideo.FirstIncompatiblePreceptPair().First != null || ideo.FirstRitualMissingTarget() != null ||
                ideo.FirstConsumableBuildingMissingRitual() != null)
                throw Invalid("戒律互斥或缺少仪式配置");
        }

        private static void ValidateFileDefs(string path)
        {
            // 原版载入会删除缺失模因/戒律并随机补文化，预先检查避免静默改变测试条件。
            var root = XDocument.Load(path).Root?.Element("ideo");
            if (root == null) throw Invalid(path);
            CheckFileDef<CultureDef>(root.Element("culture"));
            foreach (var node in root.Element("memes")?.Elements("li") ?? Enumerable.Empty<XElement>()) CheckFileDef<MemeDef>(node);
            foreach (var node in root.Element("precepts")?.Elements("li") ?? Enumerable.Empty<XElement>()) CheckFileDef<PreceptDef>(node.Element("def"));
            foreach (var node in root.Element("thingStyleCategories")?.Elements("li") ?? Enumerable.Empty<XElement>()) CheckFileDef<StyleCategoryDef>(node.Element("category"));
        }

        private static void CheckFileDef<T>(XElement node) where T : Def
        {
            if (node == null || StartPresetResolver.FindDef<T>(node.Value.Trim()) == null) throw Invalid(node?.Value ?? typeof(T).Name);
        }

        private static Exception Invalid(string value) => new InvalidOperationException($"无效的文化配置：{value}。");
    }
}
