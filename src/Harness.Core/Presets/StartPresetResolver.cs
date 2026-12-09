using System;
using System.Globalization;
using System.IO;
using System.Linq;
using RimWorld;
using Steamworks;
using Verse;
using Verse.Steam;
using RimWorldAutoTestHarness.Presets.Data;

namespace RimWorldAutoTestHarness.Presets
{
    internal static class StartPresetResolver
    {
        internal static Scenario ResolveScenario(StartPreset preset, PresetStartReport report)
        {
            Scenario selected = preset.scenarioSource switch
            {
                PresetScenarioSource.FromDef => FindDef<ScenarioDef>(preset.scenarioId)?.scenario,
                PresetScenarioSource.CustomLocal => LoadLocalScenario(preset, report),
                PresetScenarioSource.SteamWorkshop => LoadWorkshopScenario(preset, report),
                _ => throw new InvalidOperationException($"未知剧本来源 {preset.scenarioSource}。")
            };
            if (selected == null || !selected.enabled || !selected.valid)
                throw new InvalidOperationException($"剧本不可用 {preset.scenarioSource}/{preset.scenarioId}。");

            var copy = selected.CopyForEditing();
            copy.enabled = selected.enabled;
            copy.showInUI = selected.showInUI;
            copy.valid = selected.valid;
            copy.standardAnomalyPlaystyleOnly = selected.standardAnomalyPlaystyleOnly;
            copy.fileName = selected.fileName;
            copy.Category = selected.Category;
            if (preset.scenarioSource == PresetScenarioSource.SteamWorkshop)
                copy.SetPublishedFileId(selected.GetPublishedFileId());
            return copy;
        }

        private static Scenario LoadLocalScenario(StartPreset preset, PresetStartReport report)
        {
            var file = GenFilePaths.AllCustomScenarioFiles.FirstOrDefault(f => SameFileId(f, preset.scenarioId));
            return LoadScenario(file, ScenarioCategory.CustomLocal, report);
        }

        private static Scenario LoadWorkshopScenario(StartPreset preset, PresetStartReport report)
        {
            if (!ulong.TryParse(preset.scenarioWorkshopId, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) || id == 0)
                return null;
            var publishedId = new PublishedFileId_t(id);
            if (WorkshopItems.GetItem(publishedId) is not WorkshopItem_Scenario item || item.Directory == null)
                return null;
            var file = item.Directory.GetFiles("*.rsc").FirstOrDefault(f => f.Extension == ".rsc" && SameFileId(f, preset.scenarioId));
            var selected = LoadScenario(file, ScenarioCategory.SteamWorkshop, report);
            selected?.SetPublishedFileId(publishedId);
            return selected;
        }

        private static Scenario LoadScenario(FileInfo file, ScenarioCategory category, PresetStartReport report) =>
            file == null ? null : report.ReadFile(file, path =>
                GameDataSaveLoader.TryLoadScenario(path, category, out var scenario) ? scenario : null);

        internal static bool SameFileId(FileInfo file, string id) =>
            string.Equals(Path.GetFileNameWithoutExtension(file.Name), id, StringComparison.Ordinal);

        internal static T FindDef<T>(string name) where T : Def =>
            string.IsNullOrWhiteSpace(name) ? null : DefDatabase<T>.GetNamedSilentFail(name);

        internal static T ParseEnum<T>(string raw) where T : struct, Enum
        {
            if (!Enum.GetNames<T>().Contains(raw, StringComparer.OrdinalIgnoreCase) || !Enum.TryParse(raw, true, out T value))
                throw new InvalidOperationException($"无效的 {typeof(T).Name} 值 {raw}。");
            return value;
        }

        internal static void ApplyStoryteller(StartPreset preset, PresetStartReport report)
        {
            var storyteller = FindDef<StorytellerDef>(preset.storytellerDefName);
            if (storyteller == null || !storyteller.listVisible || storyteller.tutorialMode)
                throw new InvalidOperationException($"叙事者不可用 {preset.storytellerDefName}。");
            var difficulty = FindDef<DifficultyDef>(preset.difficultyDefName);
            if (difficulty == null || difficulty.isCustom)
                throw new InvalidOperationException($"难度不可用 {preset.difficultyDefName}。");
            if (storyteller.forcedDifficulty != null && difficulty != storyteller.forcedDifficulty)
            {
                report.Warn("storyteller_forced_difficulty", storyteller.defName, difficulty.defName, storyteller.forcedDifficulty.defName);
                difficulty = storyteller.forcedDifficulty;
            }
            Current.Game.storyteller = new Storyteller(storyteller, difficulty);
            Find.GameInitData.permadeathChosen = true;
            Find.GameInitData.permadeath = preset.permadeath && !storyteller.disablePermadeath;
            if (preset.permadeath && storyteller.disablePermadeath) report.Warn("storyteller_disables_permadeath", storyteller.defName);
        }

        internal static Season ResolveSeason(string raw)
        {
            var season = ParseEnum<Season>(raw);
            return season switch
            {
                Season.Spring or Season.Summer or Season.Fall or Season.Winter => season,
                _ => throw new InvalidOperationException($"开局季节不可用 {raw}。")
            };
        }
    }
}
