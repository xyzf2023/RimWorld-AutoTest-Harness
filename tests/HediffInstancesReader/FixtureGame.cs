using System.Collections.Generic;
using RimWorld;

// 仅替代游戏对象与时钟。采样、筛选、计数、差异和完整性检查都由生产源码执行。
namespace Verse
{
    public class Def { public string defName; }
    public class BodyDef : Def { }
    public class BodyPartRecord { public BodyDef body; public int Index; public Def def; public string Label; }
    public class Hediff
    {
        public Pawn pawn;
        public int loadID;
        public Def def;
        public BodyPartRecord Part;
        public float Severity;
        public string GetUniqueLoadID() => "Hediff_" + loadID;
    }
    public class HediffWithComps : Hediff { public List<HediffComp> comps = new(); }
    public class HediffComp { public Hediff parent; }
    public class HediffComp_Disappears : HediffComp { public int ticksToDisappear, disappearsAfterTicks; }
    public class Map { public string GetUniqueLoadID() => "Map_7"; }
    public class WorldInfo { public string seedString = "fixture"; public int persistentRandomValue = 7; }
    public class World { public WorldInfo info = new(); }
    public class TickManager { public int TicksGame; }
    public enum ProgramState { Playing }
    public class Game { public World World = new(); public TickManager tickManager = new(); }
    public static class Current { public static Game Game = new(); public static ProgramState ProgramState; }
    public static class Find
    {
        public static TickManager TickManager => Current.Game.tickManager;
        public static World World => Current.Game.World;
        public static List<Map> Maps = new() { new Map() };
    }
    public class HediffSet { public List<Hediff> hediffs = new(); }
    public class Health { public HediffSet hediffSet = new(); }
    public class Race { public BodyDef body = new() { defName = "Body" }; }
    public class Pawn
    {
        public string Id;
        public Health health = new();
        public Race RaceProps = new();
        public Map MapHeld = Find.Maps[0];
        public Def def = new() { defName = "FixturePawn" }, kindDef;
        public bool Destroyed, Spawned = true, Dead;
        public Faction Faction;
        public bool HostileTo(Faction faction) => false;
        public string GetUniqueLoadID() => Id;
    }
}
namespace RimWorld
{
    public class Faction
    {
        public static Faction OfPlayer = new();
        public Verse.Def def;
        public string GetUniqueLoadID() => "Faction_1";
    }
    public static class PawnsFinder { public static List<Verse.Pawn> All_AliveOrDead = new(); }
}
namespace Verse.AI.Group
{
    public class Lord { public string GetUniqueLoadID() => "Lord_1"; }
    public static class Lords { public static Lord GetLord(this Pawn pawn) => null; }
}
namespace RimWorldAutoTestHarness.Runtime.Environment
{
    public static class PawnFixture { public static Verse.Pawn ResolvePreparedPawn(string id) => null; }
}
namespace RimWorldAutoTestHarness.Tools
{
    internal sealed class NativeToolAttribute : System.Attribute { public NativeToolAttribute(string name) { } }
}
namespace RimWorldAutoTestHarness.Tools.Observation
{
    // 此夹具只调用健康快照接口，编队查询由独立的编队夹具覆盖。
    internal static class LordHealthCount
    {
        public const int DefaultMaxMembers = 256;
        public static object Capture(string lord, string[] defs, string part, string map, int max) =>
            throw new System.NotSupportedException();
    }
}
