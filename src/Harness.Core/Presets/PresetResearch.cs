using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldAutoTestHarness.Presets.Data;
using Verse;

namespace RimWorldAutoTestHarness.Presets
{
    internal sealed class PresetResearch
    {
        private HashSet<ResearchProjectDef> finishedBefore;
        private readonly string[] requested;

        internal PresetResearch(ResearchPreset preset)
        {
            requested = preset.mode switch
            {
                PresetResearchMode.Unchanged => Array.Empty<string>(),
                PresetResearchMode.Selected => preset.projectDefNames.Distinct(StringComparer.Ordinal).ToArray(),
                PresetResearchMode.All => DefDatabase<ResearchProjectDef>.AllDefs.Select(x => x.defName).ToArray(),
                _ => throw new InvalidOperationException($"无效的开局研究模式 {preset.mode}。")
            };
        }

        internal void Apply(PresetStartReport report)
        {
            if (requested.Length == 0) return;
            finishedBefore = DefDatabase<ResearchProjectDef>.AllDefs.Where(x => x.IsFinished).ToHashSet();
            var checkedProjects = new HashSet<ResearchProjectDef>();
            foreach (string name in requested)
            {
                var project = StartPresetResolver.FindDef<ResearchProjectDef>(name);
                if (project == null)
                {
                    report.Fail("research_missing", name);
                    continue;
                }
                if (project.IsFinished) continue;
                // 防止第三方 Def 的循环前置关系递归进入原版完成逻辑。
                if (!Acyclic(project, new HashSet<ResearchProjectDef>(), checkedProjects))
                {
                    report.Fail("invalid_research_dependencies", name);
                    continue;
                }
                try { Find.ResearchManager.FinishProject(project, doCompletionDialog: false, researcher: null, doCompletionLetter: false); }
                catch (Exception ex) { report.Fail("research_completion_failed", name, ex.Message); }
            }
        }

        internal void Observe(PresetStartReport report)
        {
            var projects = requested.Select(name =>
            {
                var project = StartPresetResolver.FindDef<ResearchProjectDef>(name);
                bool finished = project?.IsFinished == true;
                if (project != null && !finished) report.Fail("research_not_finished", name);
                return new { projectDefName = name, finished, wasFinished = project != null && finishedBefore?.Contains(project) == true };
            }).ToArray();
            var newlyFinishedProjects = finishedBefore == null ? Array.Empty<string>() : DefDatabase<ResearchProjectDef>.AllDefs
                .Where(project => project.IsFinished && !finishedBefore.Contains(project)).Select(project => project.defName).ToArray();
            report.Evidence["research"] = new { projects, newlyFinishedProjects };
        }

        private static bool Acyclic(ResearchProjectDef project, HashSet<ResearchProjectDef> active, HashSet<ResearchProjectDef> done)
        {
            if (done.Contains(project)) return true;
            if (!active.Add(project)) return false;
            if (project.prerequisites != null && project.prerequisites.Any(x => x == null || !Acyclic(x, active, done))) return false;
            active.Remove(project);
            done.Add(project);
            return true;
        }
    }
}
