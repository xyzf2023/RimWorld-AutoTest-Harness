using Verse;
using Verse.AI.Group;

// 内存夹具只提供游戏对象与时钟。成员校验、观察范围、事件历史和游标均使用生产代码。
namespace Verse
{
    public class Map(string id)
    {
        public bool Disposed;
        public LordManager lordManager = new();
        public string GetUniqueLoadID() => id;
    }

    public class Pawn(string id)
    {
        public Lord lord;
        public Map Map;
        public bool Spawned => Map != null;
        public bool Destroyed;
        public IntVec3 Position;
        public Map MapHeld => Map;
        public string GetUniqueLoadID() => id;
    }

    public record struct IntVec3(int x, int y, int z);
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
        public static Game Game = new();
        public static ProgramState ProgramState;
    }

    public static class Find
    {
        public static List<Map> Maps => Current.Game.Maps;
        public static TickManager TickManager => Current.Game.tickManager;
    }
    public static class LongEventHandler { public static bool AnyEventNowOrWaiting; }
}

namespace Verse.AI.Group
{
    public class LordManager { public List<Lord> lords = new(); }
    public class LordToil { }
    public class Lord(string id, Map map)
    {
        public Map Map => map;
        public LordToil CurLordToil = new();
        public List<Pawn> ownedPawns = new();
        public string GetUniqueLoadID() => id;
    }
    public static class LordUtility { public static Lord GetLord(this Pawn pawn) => pawn.lord; }
    public enum PawnLostCondition { Undefined, ExitedMap, ForcedToJoinOtherLord, Killed }
}

namespace RimWorld
{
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
    internal static class LordMembershipPatches
    {
        public static bool Installed = true;
        public static long Generation;
    }
}
