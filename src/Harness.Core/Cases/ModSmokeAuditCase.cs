using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using RimWorldAutoTestHarness.IO;
using Verse;

namespace RimWorldAutoTestHarness.Cases
{
    /// <summary>
    /// 免写用例的内置自动冒烟巡检：验证当前 Profile 下游戏进入 Playing、推进 60 tick 无卡死、
    /// 统计各活跃 MOD 加载的 Def 清单、执行全域静默 Def 故障自检（成本表与配方完整性），
    /// 并核对运行窗口内无新增错误日志。
    /// </summary>
    internal sealed class ModSmokeAuditCase : AutoTestCaseBase, IExplicitOnlyAutoTestCase
    {
        private const int SmokeTicks = 60;
        private const int MaxErrorSamples = 8;
        private const int MaxSilentIssueSamples = 64;

        private int tickStart;
        private int tickEnd;
        private int baselineErrorCount;
        private int baselineWarningCount;
        private bool changedPauseState;
        private bool previousPaused;
        private ModSmokeAuditReport report;

        // 用例发现通过反射调用公开的无参构造函数。
        public ModSmokeAuditCase() { }

        public override string Id => "Harness.Smoke.ModAudit";
        public override string DisplayName => "Harness Mod Smoke Audit";
        public override string Category => "Smoke";
        public override int TimeoutSeconds => 60;

        protected override IEnumerable<TestYield> Arrange(AutoTestCaseContext context)
        {
            TestAssert.Equal(ProgramState.Playing, Current.ProgramState, "RimWorld 应处于 ProgramState.Playing 状态。");
            TestAssert.NotNull(Current.Game, "Current.Game 不应为空。");
            TestAssert.NotNull(Find.CurrentMap, "Find.CurrentMap 不应为空。");

            CountLogMessages(out baselineErrorCount, out baselineWarningCount, null);

            if (Find.TickManager != null && Find.TickManager.Paused)
            {
                previousPaused = true;
                changedPauseState = true;
                Find.TickManager.TogglePaused();
            }

            yield break;
        }

        protected override IEnumerable<TestYield> Act(AutoTestCaseContext context)
        {
            tickStart = context.CurrentGameTick;
            yield return context.WaitTicks(SmokeTicks);
            tickEnd = context.CurrentGameTick;

            List<string> newErrors = new List<string>();
            int endErrorCount;
            int endWarningCount;
            CountLogMessages(out endErrorCount, out endWarningCount, newErrors);

            report = BuildReport(context, endErrorCount, endWarningCount, newErrors);
        }

        protected override IEnumerable<TestYield> Assert(AutoTestCaseContext context)
        {
            string receiptFileName = "ModSmokeAudit.json";
            string receiptPath = Path.Combine(context.OutputDirectory, receiptFileName);
            JsonFile.WriteAtomic(receiptPath, report);
            context.AttachStageReceipt(receiptFileName);

            TestAssert.True(
                tickEnd - tickStart >= SmokeTicks,
                "自动冒烟应至少推进 " + SmokeTicks + " tick，实际推进 " + (tickEnd - tickStart) + " tick。");

            if (report.NewErrorCount > 0)
            {
                string preview = report.ErrorSamples != null && report.ErrorSamples.Count > 0
                    ? " 示例：" + string.Join(" | ", report.ErrorSamples)
                    : string.Empty;
                TestAssert.True(false, "自动冒烟期间检测到 " + report.NewErrorCount + " 条新增错误日志。" + preview);
            }

            if (report.NonOfficialSilentIssueCount > 0)
            {
                List<string> previewItems = report.SilentDefIssues
                    .Where(issue => !issue.Official)
                    .Take(5)
                    .Select(issue => issue.PackageId + ":" + issue.DefName + "(" + issue.Issue + ")")
                    .ToList();
                string preview = previewItems.Count > 0 ? " 示例：" + string.Join(" | ", previewItems) : string.Empty;
                TestAssert.True(
                    false,
                    "全域静默 Def 自检在非官方 MOD 中发现 " + report.NonOfficialSilentIssueCount +
                    " 处成本表/配方异常（详见 ModSmokeAudit.json）。" + preview);
            }

            yield break;
        }

        protected override IEnumerable<TestYield> Cleanup(AutoTestCaseContext context)
        {
            if (changedPauseState && Find.TickManager != null && Find.TickManager.Paused != previousPaused)
            {
                Find.TickManager.TogglePaused();
            }

            yield break;
        }

        private ModSmokeAuditReport BuildReport(
            AutoTestCaseContext context,
            int endErrorCount,
            int endWarningCount,
            List<string> errorSamples)
        {
            Dictionary<string, ModAuditEntry> byPackage = new Dictionary<string, ModAuditEntry>(StringComparer.OrdinalIgnoreCase);
            List<ModContentPack> runningMods = LoadedModManager.RunningModsListForReading;
            if (runningMods != null)
            {
                foreach (ModContentPack mod in runningMods)
                {
                    if (mod == null || string.IsNullOrWhiteSpace(mod.PackageId)) continue;
                    if (!byPackage.ContainsKey(mod.PackageId))
                    {
                        byPackage[mod.PackageId] = new ModAuditEntry
                        {
                            PackageId = mod.PackageId,
                            Name = mod.Name ?? mod.PackageId,
                            Official = mod.IsOfficialMod
                        };
                    }
                }
            }

            AccumulateDefs(DefDatabase<ThingDef>.AllDefsListForReading, byPackage, entry => entry.ThingDefCount++);
            AccumulateDefs(DefDatabase<RecipeDef>.AllDefsListForReading, byPackage, entry => entry.RecipeDefCount++);
            AccumulateDefs(DefDatabase<ResearchProjectDef>.AllDefsListForReading, byPackage, entry => entry.ResearchDefCount++);

            int totalSilentIssues;
            int nonOfficialSilentIssues;
            bool silentIssuesTruncated;
            List<SilentDefIssue> silentIssues = ScanSilentDefIssues(
                out totalSilentIssues,
                out nonOfficialSilentIssues,
                out silentIssuesTruncated);

            int newErrors = Math.Max(0, endErrorCount - baselineErrorCount);
            int newWarnings = Math.Max(0, endWarningCount - baselineWarningCount);

            return new ModSmokeAuditReport
            {
                RunId = context.RunId,
                CaseId = Id,
                TicksAdvanced = tickEnd - tickStart,
                ActiveModCount = byPackage.Count,
                TotalThingDefs = DefDatabase<ThingDef>.DefCount,
                TotalRecipeDefs = DefDatabase<RecipeDef>.DefCount,
                TotalResearchDefs = DefDatabase<ResearchProjectDef>.DefCount,
                BaselineErrorCount = baselineErrorCount,
                NewErrorCount = newErrors,
                BaselineWarningCount = baselineWarningCount,
                NewWarningCount = newWarnings,
                SilentDefIssueCount = totalSilentIssues,
                NonOfficialSilentIssueCount = nonOfficialSilentIssues,
                SilentDefIssuesTruncated = silentIssuesTruncated,
                SilentDefIssues = silentIssues,
                ErrorSamples = errorSamples,
                Mods = byPackage.Values
                    .OrderBy(m => m.Official ? 0 : 1)
                    .ThenBy(m => m.PackageId, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            };
        }

        // 扫描 ThingDef 成本/产物列表与 RecipeDef 原料/产物，揪出不报红字但静默失效的 XML 数据坑。
        private static List<SilentDefIssue> ScanSilentDefIssues(
            out int totalCount,
            out int nonOfficialCount,
            out bool truncated)
        {
            List<SilentDefIssue> issues = new List<SilentDefIssue>();
            int total = 0;
            int nonOfficial = 0;
            bool isTruncated = false;

            void Record(Def def, string defType, string field, string issueText)
            {
                bool official = def != null && def.modContentPack != null && def.modContentPack.IsOfficialMod;
                string packageId = def != null && def.modContentPack != null && !string.IsNullOrWhiteSpace(def.modContentPack.PackageId)
                    ? def.modContentPack.PackageId
                    : "unknown";
                string defName = def != null && !string.IsNullOrWhiteSpace(def.defName) ? def.defName : "<unnamed>";

                total++;
                if (!official) nonOfficial++;
                if (issues.Count < MaxSilentIssueSamples)
                {
                    issues.Add(new SilentDefIssue
                    {
                        PackageId = packageId,
                        Official = official,
                        DefType = defType,
                        DefName = defName,
                        Field = field,
                        Issue = issueText
                    });
                }
                else
                {
                    isTruncated = true;
                }
            }

            void CheckCountList(Def owner, string defType, string field, List<ThingDefCountClass> list)
            {
                if (list == null) return;
                for (int i = 0; i < list.Count; i++)
                {
                    ThingDefCountClass item = list[i];
                    if (item == null)
                    {
                        Record(owner, defType, field + "[" + i + "]", "条目为空");
                        continue;
                    }
                    if (item.thingDef == null)
                    {
                        Record(owner, defType, field + "[" + i + "]", "thingDef 为空（成本或产物静默丢失）");
                    }
                    if (item.count <= 0)
                    {
                        Record(owner, defType, field + "[" + i + "]", "count <= 0（实际值为 " + item.count + "）");
                    }
                }
            }

            List<ThingDef> thingDefs = DefDatabase<ThingDef>.AllDefsListForReading;
            if (thingDefs != null)
            {
                foreach (ThingDef thingDef in thingDefs)
                {
                    if (thingDef == null) continue;
                    CheckCountList(thingDef, "ThingDef", "costList", thingDef.costList);
                    CheckCountList(thingDef, "ThingDef", "butcherProducts", thingDef.butcherProducts);
                    CheckCountList(thingDef, "ThingDef", "smeltProducts", thingDef.smeltProducts);
                }
            }

            List<RecipeDef> recipeDefs = DefDatabase<RecipeDef>.AllDefsListForReading;
            if (recipeDefs != null)
            {
                foreach (RecipeDef recipeDef in recipeDefs)
                {
                    if (recipeDef == null) continue;
                    if (recipeDef.ingredients != null)
                    {
                        for (int i = 0; i < recipeDef.ingredients.Count; i++)
                        {
                            IngredientCount ingredient = recipeDef.ingredients[i];
                            if (ingredient == null)
                            {
                                Record(recipeDef, "RecipeDef", "ingredients[" + i + "]", "原料条目为空");
                                continue;
                            }
                            if (ingredient.filter == null)
                            {
                                Record(recipeDef, "RecipeDef", "ingredients[" + i + "]", "原料 filter 为空");
                            }
                        }
                    }

                    CheckCountList(recipeDef, "RecipeDef", "products", recipeDef.products);
                }
            }

            totalCount = total;
            nonOfficialCount = nonOfficial;
            truncated = isTruncated;
            return issues;
        }

        private static void AccumulateDefs<TDef>(
            List<TDef> defs,
            Dictionary<string, ModAuditEntry> byPackage,
            Action<ModAuditEntry> increment)
            where TDef : Def
        {
            if (defs == null) return;
            foreach (TDef def in defs)
            {
                if (def == null || def.modContentPack == null || string.IsNullOrWhiteSpace(def.modContentPack.PackageId))
                    continue;
                ModAuditEntry entry;
                if (byPackage.TryGetValue(def.modContentPack.PackageId, out entry))
                {
                    increment(entry);
                }
            }
        }

        private void CountLogMessages(out int errors, out int warnings, List<string> newErrorSamples)
        {
            errors = 0;
            warnings = 0;
            IEnumerable<LogMessage> messages = Log.Messages;
            if (messages == null) return;

            int seenErrors = 0;
            foreach (LogMessage message in messages)
            {
                if (message == null) continue;
                if (message.type == LogMessageType.Error)
                {
                    seenErrors++;
                    errors++;
                    if (newErrorSamples != null && seenErrors > baselineErrorCount && newErrorSamples.Count < MaxErrorSamples)
                    {
                        string text = message.text ?? string.Empty;
                        int newline = text.IndexOf('\n');
                        if (newline >= 0) text = text.Substring(0, newline);
                        text = text.Trim();
                        if (text.Length > 200) text = text.Substring(0, 200) + "...";
                        newErrorSamples.Add(text);
                    }
                }
                else if (message.type == LogMessageType.Warning)
                {
                    warnings++;
                }
            }
        }

        [DataContract]
        private sealed class ModSmokeAuditReport
        {
            [DataMember(Name = "runId")] public string RunId;
            [DataMember(Name = "caseId")] public string CaseId;
            [DataMember(Name = "ticksAdvanced")] public int TicksAdvanced;
            [DataMember(Name = "activeModCount")] public int ActiveModCount;
            [DataMember(Name = "totalThingDefs")] public int TotalThingDefs;
            [DataMember(Name = "totalRecipeDefs")] public int TotalRecipeDefs;
            [DataMember(Name = "totalResearchDefs")] public int TotalResearchDefs;
            [DataMember(Name = "baselineErrorCount")] public int BaselineErrorCount;
            [DataMember(Name = "newErrorCount")] public int NewErrorCount;
            [DataMember(Name = "baselineWarningCount")] public int BaselineWarningCount;
            [DataMember(Name = "newWarningCount")] public int NewWarningCount;
            [DataMember(Name = "silentDefIssueCount")] public int SilentDefIssueCount;
            [DataMember(Name = "nonOfficialSilentIssueCount")] public int NonOfficialSilentIssueCount;
            [DataMember(Name = "silentDefIssuesTruncated")] public bool SilentDefIssuesTruncated;
            [DataMember(Name = "silentDefIssues")] public List<SilentDefIssue> SilentDefIssues;
            [DataMember(Name = "errorSamples")] public List<string> ErrorSamples;
            [DataMember(Name = "mods")] public List<ModAuditEntry> Mods;
        }

        [DataContract]
        private sealed class SilentDefIssue
        {
            [DataMember(Name = "packageId")] public string PackageId;
            [DataMember(Name = "official")] public bool Official;
            [DataMember(Name = "defType")] public string DefType;
            [DataMember(Name = "defName")] public string DefName;
            [DataMember(Name = "field")] public string Field;
            [DataMember(Name = "issue")] public string Issue;
        }

        [DataContract]
        private sealed class ModAuditEntry
        {
            [DataMember(Name = "packageId")] public string PackageId;
            [DataMember(Name = "name")] public string Name;
            [DataMember(Name = "official")] public bool Official;
            [DataMember(Name = "thingDefCount")] public int ThingDefCount;
            [DataMember(Name = "recipeDefCount")] public int RecipeDefCount;
            [DataMember(Name = "researchDefCount")] public int ResearchDefCount;
        }
    }
}
