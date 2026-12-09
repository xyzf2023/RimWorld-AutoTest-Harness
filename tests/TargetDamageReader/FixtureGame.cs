using Verse;

// 只替代游戏对象及钩点状态。区间、游标、同局令牌与结算分类使用生产代码。
namespace Verse
{
    public class Game
    {
        public readonly TickManager tickManager = new();
        public readonly List<Map> Maps = new();
    }
    public class TickManager { public int TicksGame; }
    public static class Current { public static Game Game = new(); }
    public static class Find { public static TickManager TickManager => Current.Game.tickManager; }
    public static class LongEventHandler { public static bool AnyEventNowOrWaiting { get; set; } }
    public class Map(string id)
    {
        public bool Disposed { get; set; }
        public List<Thing> Things { get; } = new();
        public string GetUniqueLoadID() => id;
    }
    public class Thing(string id, int number, Map map)
    {
        public int thingIDNumber = number;
        public Map Map { get; set; } = map;
        public bool Destroyed { get; set; }
        public bool Spawned => !Destroyed && Map != null;
        public string GetUniqueLoadID() => id;
    }
    public class Pawn(string id, int number, Map map) : Thing(id, number, map)
    {
        public bool Dead { get; set; }
        public Map MapHeld { get; set; } = map;
    }
    public record DamageDef(string defName);
    public record struct DamageInfo(DamageDef Def, float Amount, Thing Instigator);
}

namespace RimWorldAutoTestHarness.Tools
{
    internal sealed class NativeToolAttribute(string name) : Attribute { public string Name => name; }
}

namespace RimWorldAutoTestHarness.Tools.Observation
{
    internal static class TargetDamagePatches
    {
        internal static bool Installed = true;
        internal static long Generation;
    }
    internal static class PawnObservationTarget
    {
        public static void RequireGame()
        {
            if (Current.Game == null) throw new InvalidOperationException("No active game.");
        }
    }
    internal static class SceneIdentity
    {
        internal static Map FindLoadedMap(string id, out bool ambiguous)
        {
            var matches = Current.Game.Maps.Where(m => m.GetUniqueLoadID() == id && !m.Disposed).ToArray();
            ambiguous = matches.Length > 1;
            return matches.Length == 1 ? matches[0] : null;
        }
        internal static IEnumerable<Thing> LiveMapThings(Map map) => map.Things.Where(t => t.Spawned);
    }
}
