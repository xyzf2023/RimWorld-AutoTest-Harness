using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using RimWorldAutoTestHarness.Presets.Data;

namespace RimWorldAutoTestHarness.Presets
{
    internal static class FactionPresetResolver
    {
        private static bool Editable(FactionDef def) => def.maxConfigurableAtWorldCreation > 0 && def.displayInFactionSelection && !def.isPlayer;

        private static List<FactionDef> DefaultFactions()
        {
            var result = new List<FactionDef>();
            var configurable = FactionGenerator.ConfigurableFactions.Where(x => !x.isPlayer).ToList();
            foreach (var def in configurable)
                for (int i = 0; i < def.startingCountAtWorldCreation; i++) result.Add(def);
            foreach (var def in configurable)
                if (def.replacesFaction != null) result.RemoveAll(x => x == def.replacesFaction);
            // 自定义列表会绕过 FactionGenerator 的 requiredCount 分支。
            // 补回不可配置的必要 NPC；玩家派系由剧本负责创建。
            var defs = DefDatabase<FactionDef>.AllDefs.ToList();
            foreach (var def in defs.Where(x => !x.isPlayer && x.maxConfigurableAtWorldCreation <= 0))
            {
                if (defs.Any(x => x.requiredCountAtGameStart > 0 && x.replacesFaction == def)) continue;
                for (int i = result.Count(x => x == def); i < def.requiredCountAtGameStart; i++) result.Add(def);
            }
            return result;
        }

        public static List<FactionDef> Resolve(WorldPreset preset, PresetStartReport report)
        {
            if (!preset.overrideFactions) return null;
            var result = DefaultFactions().Where(x => !Editable(x)).ToList();
            var seen = new HashSet<string>();
            foreach (var entry in preset.factions)
            {
                var def = StartPresetResolver.FindDef<FactionDef>(entry.factionDefName);
                if (def == null || !Editable(def))
                {
                    report.Fail("faction_not_configurable", entry.factionDefName);
                    continue;
                }
                if (!seen.Add(def.defName))
                {
                    report.Fail("duplicate_faction", def.defName);
                    continue;
                }
                int count = Math.Max(0, Math.Min(entry.count, def.maxConfigurableAtWorldCreation));
                if (!def.hidden) count = Math.Min(count, Math.Max(0, 12 - result.Count(x => !x.hidden)));
                if (count != entry.count) report.Fail("faction_count_limit", def.defName, entry.count, count);
                for (int i = 0; i < count; i++) result.Add(def);
            }
            return result;
        }
    }
}
