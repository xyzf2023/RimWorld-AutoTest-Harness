using RimWorld.Planet;
using Verse;

namespace Verse
{
    internal enum ProgramState { Entry, Playing }
    internal static class Current
    {
        public static ProgramState ProgramState = ProgramState.Playing;
        public static Game Game;
    }
    internal static class LongEventHandler { public static bool AnyEventNowOrWaiting; }
    internal sealed class TickManager { public int TicksGame = 100; }
    internal sealed class Game
    {
        public World World = new();
        public TickManager tickManager = new();
        public List<Map> Maps = new();
    }
    internal sealed class Map
    {
        public bool Disposed { get; set; }
        public MapPawns mapPawns = new();
    }
    internal sealed class MapPawns { public List<Pawn> AllPawnsSpawned = new(); }
    internal sealed class ThingDef
    {
        public string defName = "Human";
        public bool HasThingIDNumber { get; set; } = true;
    }
    internal sealed class Pawn(int number)
    {
        public int thingIDNumber = number;
        public ThingDef def = new();
        public string Name = "访客";
        public string Kind = "Colonist";
        public bool Dead { get; set; }
        public bool Spawned { get; set; }
        public Map Map { get; set; }
        public Action OnReadId;
        public string GetUniqueLoadID()
        {
            OnReadId?.Invoke();
            return "Thing_" + def.defName + thingIDNumber;
        }
    }
}

namespace RimWorld.Planet
{
    internal sealed class WorldInfo { public string name = "N06-world"; }
    internal sealed class World
    {
        public WorldInfo info = new();
        public WorldPawns worldPawns = new();
    }
    internal sealed class WorldPawns
    {
        private HashSet<Pawn> pawnsAlive = new();
        private HashSet<Pawn> pawnsDead = new();
        private HashSet<Pawn> pawnsMothballed = new();

        // 测试操作直接构造输入状态；观察逻辑只存在于链接进项目的生产代码中。
        public HashSet<Pawn> Alive => pawnsAlive;
        public HashSet<Pawn> Dead => pawnsDead;
        public HashSet<Pawn> Mothballed => pawnsMothballed;
        public void LoseMothballedGroup() => pawnsMothballed = null;
    }
}

namespace RimWorldAutoTestHarness.Tools
{
    internal sealed class NativeToolAttribute(string name) : Attribute { public string Name => name; }
}
