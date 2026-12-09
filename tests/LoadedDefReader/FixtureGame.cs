namespace Verse
{
    public class ModContentPack
    {
        public string PackageId { get; init; }
    }

    public class Def
    {
        public string defName;
        public ModContentPack modContentPack;
        public string label;
    }

    public class ThingDef : Def
    {
        public Type thingClass;
        public List<RecipeDef> recipes;
        public List<ResearchProjectDef> researchPrerequisites;
    }

    public class HediffDef : Def
    {
        public Type hediffClass;
        public ThingDef spawnThingOnRemoved;
    }

    public class JobDef : Def
    {
        public Type driverClass;
    }

    public class RecipeDef : Def
    {
        public ResearchProjectDef researchPrerequisite;
        public List<ResearchProjectDef> researchPrerequisites;
        public List<ThingDef> recipeUsers;
        public HediffDef addsHediff;
    }

    public class ResearchProjectDef : Def
    {
        public List<ResearchProjectDef> prerequisites;
    }

    public static class DefDatabase<T> where T : Def
    {
        public static List<T> AllDefsListForReading { get; } = new();

        public static T GetNamedSilentFail(string name) =>
            AllDefsListForReading.FirstOrDefault(def => def?.defName == name);
    }

    public static class PlayDataLoader
    {
        public static bool Loaded { get; set; }
    }
}

namespace Verse.AI
{
    public class JobDriver_HaulToCell { }
}

namespace RimWorldAutoTestHarness.Tools
{
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class NativeToolAttribute(string name) : Attribute
    {
        public string Name => name;
    }
}
