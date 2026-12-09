using RimWorld;
using Verse;

namespace Verse
{
    internal enum ProgramState { Entry, Playing }
    internal static class Current
    {
        internal static ProgramState ProgramState = ProgramState.Playing;
        internal static Game Game;
    }
    internal static class LongEventHandler { internal static bool AnyEventNowOrWaiting { get; set; } }
    internal static class PlayDataLoader { internal static bool Loaded { get; set; } = true; }
    internal sealed class Game
    {
        public ResearchManager researchManager = new();
        public TickManager tickManager = new();
    }
    internal sealed class TickManager { public int TicksGame = 100; }

    internal class Def
    {
        public string defName;
        public string label = "相同的科研标题";
        public ModContentPack modContentPack = new();
    }
    internal sealed class ModContentPack { public string PackageId => "ludeon.rimworld"; }
    internal static class DefDatabase<T> where T : Def
    {
        public static List<T> AllDefsListForReading { get; } = new();
        public static T GetNamedSilentFail(string name) => AllDefsListForReading.FirstOrDefault(d => d.defName == name);
    }
    internal sealed class ResearchProjectDef : Def
    {
        public float baseCost = 600f;
        public float knowledgeCost;
        public KnowledgeCategoryDef knowledgeCategory;
        public int techprintCount;
        public List<ResearchProjectDef> prerequisites { get; } = new();
        public bool IsFinished => Current.Game.researchManager.GetProgress(this) >= baseCost;
    }
    // 运行时 Def 查询器同时注册以下数据库。夹具仅提供其编译期签名。
    internal sealed class ThingDef : Def
    {
        public Type thingClass { get; set; }
        public List<RecipeDef> recipes { get; set; }
        public List<ResearchProjectDef> researchPrerequisites { get; set; }
    }
    internal sealed class HediffDef : Def
    {
        public Type hediffClass { get; set; }
        public ThingDef spawnThingOnRemoved { get; set; }
    }
    internal sealed class JobDef : Def { public Type driverClass { get; set; } }
    internal sealed class RecipeDef : Def
    {
        public ResearchProjectDef researchPrerequisite { get; set; }
        public List<ResearchProjectDef> researchPrerequisites { get; set; }
        public List<ThingDef> recipeUsers { get; set; }
        public HediffDef addsHediff { get; set; }
    }
}

namespace RimWorld
{
    internal sealed class KnowledgeCategoryDef : Def { }
    internal sealed class ResearchManager
    {
        private Dictionary<ResearchProjectDef, float> progress = new();
        public Dictionary<ResearchProjectDef, float> Input { get => progress; set => progress = value; }
        public ResearchProjectDef Selected;
        public int GetProgressCalls { get; private set; }
        public Action OnReadProject;
        public ResearchProjectDef GetProject(KnowledgeCategoryDef category = null)
        {
            OnReadProject?.Invoke();
            return Selected;
        }

        // 保留原 getter 在查未记录项目时插入零键的行为，以侦测间接调用。
        public float GetProgress(ResearchProjectDef project)
        {
            GetProgressCalls++;
            if (!progress.ContainsKey(project)) progress.Add(project, 0f);
            return progress[project];
        }
    }
}

namespace RimWorldAutoTestHarness.Tools
{
    internal sealed class NativeToolAttribute(string name) : Attribute { public string Name => name; }
}
