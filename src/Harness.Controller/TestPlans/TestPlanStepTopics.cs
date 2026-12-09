using System;
using System.Collections.Generic;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal static class TestPlanStepTopics
    {
        private const string PlanDocument = "docs/TEST_PLAN_XML_V1.md";

        // 主题只描述已注册步骤的用途；参数以步骤注册表为准。
        private static readonly (string Keywords, string Elements, string Document)[] Topics =
        {
            ("尸体|遗体", "ReadCorpses|AssertCorpseDelta|SpawnCorpse", "#corpse-identity"),
            ("作业|工作任务", "ObservePawnJob|PawnJobState|BeginPawnJobs|ReadPawnJobs|EndPawnJobs|AssertPawnJobEvent", ":268"),
            ("存档|保存游戏", "SaveScenario|LoadScenario", ":120"),
            ("保存", "SaveScenario", ":120"),
            ("读档|加载存档", "LoadScenario", ":120"),
            ("气体|烟雾", "ReadGasDensity", "#e07"),
            ("电网|供电|电力|建筑", "ReadPowerNetwork|AssertPowerNetworkRelation", ":383"),
            ("健康|伤病|疾病|损伤状态", "SnapshotPawnHealth|ReadHediffInstances|AssertHediffRemainingTicks|DiffPawnHealth|AssertPawnHealth|CountLordHealth", ":668"),
            ("身体能力", "ReadPawnCapacity", ":728"),
            ("技能|能力冷却", "SnapshotPawnAbilities", ":745"),
            ("菜单|右键菜单", "OpenFloatMenu|FindFloatMenuOption|ChooseFloatMenuOption|CloseFloatMenu|FloatMenuOptionState", ":876"),
            ("窗口|界面控件|界面", "CaptureUiLayout|FindWindow|FindUiControl|SnapshotUiControl|ClickUiControl|ScrollUiControl|FocusUiControl|ClearText|TypeText|PressAccept|PressCancel|CloseWindow|WindowState|UiControlState", null),
            ("窗口|界面控件|界面", "CaptureUiEvidence", "docs/specs/GENERIC_UI_EVIDENCE.md:5"),
            ("指令按钮|指令", "FindGizmo|InvokeGizmo|GizmoState", ":772"),
            ("目标器", "SnapshotTargeterState|ChooseLoadedWorldMap|ClickMapTargetCell|ClickWorldTarget|CancelCurrentTargeter|TargeterState", ":795"),
            ("主按钮", "ActivateMainButton", "#e10"),
            ("实体差异|场景差异", "SnapshotScene|DiffScene", ":191"),
            ("状态面|状态发现|状态快照|状态差异", "DiscoverStateSurface|SnapshotStateSurface|DiffStateSurface", "docs/specs/ADAPTIVE_STATE_SURFACE.md"),
            ("任务信号|信号", "BeginQuestSignals|ReadQuestSignals|EndQuestSignals|SelectQuestSignal|SelectQuestSignalPart", "#n14"),
            ("任务|任务集合", "SnapshotQuests|AssertQuests|AssertQuestDelta", ":223"),
            ("预订|预约", "ReadReservations|AssertReservation", ":287"),
            ("伤害", "BeginTargetDamage|ReadTargetDamage|EndTargetDamage|AssertTargetDamage", ":320"),
            ("事件排程|排队事件", "ReadQueuedIncidents|AssertQueuedIncidents|AssertQueuedIncidentsEqual|AssertQueuedIncidentOutcome", ":353"),
            ("世界角色|世界名册", "ReadWorldPawnMembership", ":408"),
            ("科研|研究", "ReadResearch", ":424"),
            ("账单|配方单", "ReadBills|SelectBill", "#n13"),
            ("资源计数|资源栏", "ReadCountedResource", "#n15"),
            ("游戏条件", "ReadGameConditions|AssertGameCondition", ":489"),
            ("群组|成员归属", "BeginLordMembership|ReadLordMembership|EndLordMembership", ":514"),
            ("标记", "ReadDesignations|AssertDesignations|AssertDesignationDelta", ":538"),
            ("持有物|持有关系|物品", "ReadHeldThings|AssertHeldThings|AssertHeldThingTransfer", ":555"),
            ("信件|来信", "CaptureLetterCursor|ReadReceivedLetters", ":638"),
            ("社会关系|人物关系", "ReadDirectPawnRelations|AssertDirectPawnRelations", "#n10"),
            ("派系关系|外交", "ReadFactionRelation", "#n11"),
            ("财富", "ReadPlayerWealth|ArrangePlayerWealth|RemovePlayerWealthFixture", ":624"),
            ("定义|加载的Def", "ReadLoadedDef", ":142"),
            ("快照归属", "AssertSnapshotDomain", ":169"),
            ("等待", "WaitUntil|WaitTicks|PawnAt|PawnDrafted|PawnKindExists|ProbeEquals|GizmoState|FloatMenuOptionState|GameTicksAtLeast|TargeterState|PawnJobState|WindowState|UiControlState", ":890"),
            ("角色|人物|小人|殖民者", "FindPawn|SnapshotPawn|Draft|MovePawn|ObservePawnReachability", ":97"),
            ("角色夹具|人物夹具", "PreparePawn|SpawnPreparedPawn|ReadPawnFixture|RemovePawnFixture", ":624"),
            ("生成物体|场景布置|物品|建筑", "FindWalkableCell|SpawnThing|RemoveOwnedThing", ":97"),
            ("暂停|游戏时间|推进时间|时间", "EnsureGameReady|Pause|StepTicks|WaitTicks", ":97"),
            ("探针", "ReadProbe|ProbeEquals", ":615"),
            ("日志", "AssertNoErrorLog", ":953"),
            ("日志", "CaptureLogCursor|CaptureRelevantLogs", null),
            ("开发者动作", "FindDeveloperAction|InvokeDeveloperAction", "docs/specs/GENERIC_DEVELOPER_ACTION_FIXTURE.md:81"),
            ("调试状态", "ObserveDebugState|EnsureDebugState", "docs/specs/GENERIC_DEBUG_RUNTIME_STATE.md:49"),
            ("断言", "AssertTrue|AssertFalse|AssertEquals|AssertNumberInRange|AssertPawnPosition|AssertThingAbsent|AssertNoErrorLog", ":953")
        };

        internal static HashSet<string> FindNames(string query)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(query)) return names;
            query = query.Trim();
            int longest = 0;
            foreach (var topic in Topics)
            {
                int topicLongest = 0;
                foreach (string keyword in topic.Keywords.Split('|'))
                    if (keyword.Length > topicLongest && query.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                        topicLongest = keyword.Length;
                if (topicLongest == 0 || topicLongest < longest) continue;
                if (topicLongest > longest)
                {
                    names.Clear();
                    longest = topicLongest;
                }
                foreach (string name in topic.Elements.Split('|')) names.Add(name);
            }
            return names;
        }

        internal static string DocumentFor(string elementName)
        {
            if (string.IsNullOrWhiteSpace(elementName)) return null;
            foreach (var topic in Topics)
                if (topic.Document != null && ContainsElement(topic.Elements, elementName))
                    return topic.Document.StartsWith(":", StringComparison.Ordinal) || topic.Document.StartsWith("#", StringComparison.Ordinal)
                        ? PlanDocument + topic.Document : topic.Document;
            return null;
        }

        private static bool ContainsElement(string elements, string elementName)
        {
            foreach (string element in elements.Split('|'))
                if (string.Equals(element, elementName, StringComparison.Ordinal)) return true;
            return false;
        }
    }
}
