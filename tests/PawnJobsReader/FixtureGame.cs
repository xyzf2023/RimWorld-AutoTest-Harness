using Verse;
using Verse.AI;

// 夹具只提供 Pawn、作业、时钟和钩子可用性，观察器及 Pawn 定位均链接生产源码。
namespace Verse
{
    public class RecipeDef { public string defName; }

    public class Map(string id)
    {
        public string GetUniqueLoadID() => id;
    }

    public class Thing(string id, int number)
    {
        public int thingIDNumber = number;
        public Map Map;
        public Map MapHeld => Map;
        public bool Destroyed;
        public string GetUniqueLoadID() => id;
    }

    public class Pawn(string id, int number) : Thing(id, number)
    {
        public Pawn_JobTracker jobs = new();
        public Job CurJob => jobs?.curJob;
    }

    public record struct IntVec3(int x, int y, int z)
    {
        public bool IsValid => x >= 0 && z >= 0;
    }

    public readonly struct LocalTargetInfo
    {
        public LocalTargetInfo(Thing thing) { Thing = thing; }
        private readonly bool validCell;
        public LocalTargetInfo(IntVec3 cell) { Cell = cell; validCell = cell.IsValid; }
        public Thing Thing { get; }
        public bool HasThing => Thing != null;
        public IntVec3 Cell { get; }
        public bool IsValid => validCell || HasThing;
    }

    public enum ProgramState { Playing }
    public class World { public object info = new(); }
    public class TickManager { public int TicksGame; }
    public class Game
    {
        public string FixtureId { get; } = Guid.NewGuid().ToString("N");
        public World World = new();
        public TickManager tickManager = new();
        public List<Map> Maps = new();
        public List<Pawn> Pawns = new();
    }
    public static class Current
    {
        public static ProgramState ProgramState;
        public static Game Game = new();
    }
    public static class Find
    {
        public static TickManager TickManager => Current.Game.tickManager;
        public static List<Map> Maps => Current.Game.Maps;
    }
    public static class LongEventHandler { public static bool AnyEventNowOrWaiting; }
}

namespace Verse.AI
{
    public class JobDef { public string defName; }
    public class Job
    {
        public int loadID;
        public JobDef def;
        public RimWorld.Bill bill;
        public LocalTargetInfo targetA, targetB, targetC;
    }
    public class Pawn_JobTracker { public Job curJob; }
    public enum JobCondition { None, Ongoing, Succeeded, Incompletable, InterruptOptional, InterruptForced,
        QueuedNoLongerValid, Errored, ErroredPather }
}

namespace RimWorld
{
    public class Bill(string id, RecipeDef recipeDef)
    {
        public RecipeDef recipe = recipeDef;
        public string GetUniqueLoadID() => id;
    }

    public static class PawnsFinder { public static List<Pawn> All_AliveOrDead => Current.Game.Pawns; }
}

namespace RimWorldAutoTestHarness.Runtime.Environment
{
    public static class PawnFixture { public static Pawn ResolvePreparedPawn(string id) => null; }
}

namespace RimWorldAutoTestHarness.Tools
{
    internal sealed class NativeToolAttribute(string name) : Attribute { public string Name => name; }
    internal static class ScenarioIdentity { internal static string GameId(Game game) => game?.FixtureId; }
}

namespace RimWorldAutoTestHarness.Tools.Observation
{
    internal static class PawnJobPatches
    {
        public static bool Installed = true;
        public static long Generation;
    }
}
