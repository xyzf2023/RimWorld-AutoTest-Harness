using RimWorld;
using Verse;

namespace Verse
{
    internal enum ProgramState { Entry, Playing }
    internal sealed class WorldInfo { public string name = "N09-world"; }
    internal sealed class World
    {
        public WorldInfo info = new();
        public GameConditionManager gameConditionManager = new(null);
    }
    internal sealed class TickManager { public int TicksGame = 100; }
    internal sealed class Map
    {
        private readonly int id;
        public GameConditionManager gameConditionManager;
        public Map(int id)
        {
            this.id = id;
            gameConditionManager = new(this);
        }
        public string GetUniqueLoadID() => "Map_" + id;
    }
    internal sealed class Game
    {
        public World World = new();
        public readonly List<Map> Maps = new();
        public TickManager tickManager = new();
    }
    internal static class Current
    {
        public static Game Game;
        public static ProgramState ProgramState = ProgramState.Playing;
    }
    internal static class LongEventHandler { public static bool AnyEventNowOrWaiting; }
}

namespace RimWorld
{
    internal sealed class GameConditionManager(Map map)
    {
        public Map ownerMap = map;
        public List<GameCondition> ActiveConditions = new();
        public GameConditionManager Parent => ownerMap == null ? null : Current.Game.World.gameConditionManager;
    }
    internal sealed class Quest(int id) { public int id = id; }
    internal sealed class GameConditionDef(string name) { public string defName = name; }
    internal sealed class GameCondition
    {
        public int uniqueID;
        public GameConditionDef def;
        public GameConditionManager gameConditionManager;
        public int startTick = 90;
        public bool Permanent;
        public int FixtureDuration = 20;
        public Quest quest;
        // 只提供原版范围查询的输入端点，绝不加载玩家的 ModsConfig。
        public Func<Map, bool> Scope = _ => true;
        public bool CanApplyOnMap(Map map) => Scope(map);
        public string GetUniqueLoadID() => "GameCondition_" + uniqueID;
        public int Duration => Permanent ? throw new InvalidOperationException("永久条件不应读取 Duration") : FixtureDuration;
        public int TicksLeft => Duration - (Current.Game.tickManager.TicksGame - startTick);
    }
}

namespace RimWorldAutoTestHarness.Tools
{
    internal sealed class NativeToolAttribute(string name) : Attribute { public string Name => name; }
}

namespace RimWorldAutoTestHarness.Tools.Observation
{
    internal static class SceneIdentity
    {
        internal static Map FindLoadedMap(string mapId, out bool ambiguous)
        {
            string canonical = mapId != null && int.TryParse(mapId, out int number) ? "Map_" + number : mapId;
            var matches = Current.Game.Maps.Where(map => map.GetUniqueLoadID() == canonical).ToList();
            ambiguous = matches.Count > 1;
            return matches.Count == 1 ? matches[0] : null;
        }
    }
}
