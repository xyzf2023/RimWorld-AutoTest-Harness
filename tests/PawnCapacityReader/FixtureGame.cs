using Verse;
using System.Runtime.CompilerServices;

namespace Verse
{
    public record Map(string Id) { public string GetUniqueLoadID() => Id; }
    public class BodyDef : Def { public Func<bool> CanHaveCapacity = () => true; }
    public class PawnCapacityDef : Def { }
    public static class PawnCapacityUtility
    {
        public static bool BodyCanEverDoCapacity(BodyDef body, PawnCapacityDef def) => body.CanHaveCapacity();
    }
    public class RaceProperties { public BodyDef body = new() { defName = "Human" }; }
    public class Pawn
    {
        public string Id;
        public string Label = "Alex";
        public Map MapHeld;
        public bool Destroyed;
        public bool Dead => health.Dead;
        public RaceProperties RaceProps = new();
        public Pawn_HealthTracker health;
        public string GetUniqueLoadID() => Id;
    }
    public class Pawn_HealthTracker(Pawn owner)
    {
        public bool Dead;
        public List<string> Hediffs = new();
        public PawnCapacitiesHandler capacities = new(owner);
    }
    // 用可控的函数提供最终读数；夹具不实现原版的健康、基因或能力计算公式。
    public class PawnCapacitiesHandler(Pawn owner)
    {
        private readonly Pawn pawn = owner;
        private readonly Dictionary<PawnCapacityDef, float> cache = new();
        private readonly HashSet<PawnCapacityDef> calculating = new();
        public Func<PawnCapacityDef, float> Evaluate = _ => 1f;
        // 模拟其他补丁在原版死亡早退前调用依赖或重入。
        public Action<PawnCapacityDef> BeforeLevel;
        public int Calls;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public float GetLevel(PawnCapacityDef def)
        {
            Calls++;
            BeforeLevel?.Invoke(def);
            if (pawn.Dead || calculating.Contains(def)) return 0f;
            if (!cache.TryGetValue(def, out float result))
            {
                calculating.Add(def);
                try { result = Evaluate(def); }
                finally { calculating.Remove(def); cache[def] = result; }
            }
            return result;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Notify_CapacityLevelsDirty() => cache.Clear();
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Clear() => cache.Clear();
    }
    public enum ProgramState { Playing, Entry }
    public class Game { public World World = new(); public TickManager tickManager = new(); }
    public class World { public object info = new(); }
    public class TickManager { public int TicksGame; }
    public static class Current { public static Game Game = new(); public static ProgramState ProgramState; }
    public static class Find { public static List<Map> Maps = new(); public static TickManager TickManager => Current.Game?.tickManager; }
}
namespace RimWorld
{
    public static class PawnsFinder { public static List<Pawn> All_AliveOrDead = new(); }
}
namespace RimWorldAutoTestHarness.Runtime.Environment
{
    public static class PawnFixture { public static Pawn ResolvePreparedPawn(string id) => null; }
}
