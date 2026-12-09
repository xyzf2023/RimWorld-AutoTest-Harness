using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

// 只替代游戏数据对象、查找入口与时钟。实例归属和快照取自生产源码。
namespace Verse
{
    public record Map(string Id) { public string GetUniqueLoadID() => Id; }
    public class Pawn
    {
        public string Id;
        public bool Destroyed;
        public Map MapHeld;
        public Pawn_AbilityTracker abilities;
        public string GetUniqueLoadID() => Id;
    }
    public enum ProgramState { Playing }
    public class Game { public World World = new(); public TickManager tickManager = new(); }
    public class World { public object info = new(); }
    public class TickManager { public int TicksGame; }
    public static class Current { public static Game Game = new(); public static ProgramState ProgramState; }
    public static class Find { public static List<Map> Maps = new(); public static TickManager TickManager => Current.Game.tickManager; }
}
namespace RimWorld
{
    public static class PawnsFinder { public static List<Pawn> All_AliveOrDead = new(); }
    public record AbilityDef(string defName);
    public class Ability(Pawn owner, int id, string defName, bool cooling, int total, int end)
    {
        public Pawn pawn = owner;
        public int Id = id;
        public AbilityDef def = new(defName);
        private bool inCooldown = cooling;
        private int cooldownEndTick = end;
        public int CooldownTicksTotal { get; private set; } = total;
        public int CooldownTicksRemaining => inCooldown ? Math.Max(0, cooldownEndTick - Find.TickManager.TicksGame) : 0;
        public string GetUniqueLoadID() => "Ability_" + Id;
        public void SetCooldown(int ticks)
        {
            inCooldown = true;
            CooldownTicksTotal = ticks;
            cooldownEndTick = Find.TickManager.TicksGame + ticks;
        }
    }
    public class Pawn_AbilityTracker(Pawn owner)
    {
        public Pawn pawn = owner;
        public List<Ability> abilities = new();
        private List<Ability> allAbilitiesCached = new();
        private bool allAbilitiesCachedDirty;
        public List<Ability> AllAbilitiesForReading => throw new InvalidOperationException("Observation called the lazy getter.");
        public void Cache(bool dirty, params Ability[] visible)
        {
            allAbilitiesCached = new(visible);
            allAbilitiesCachedDirty = dirty;
        }
        public bool Dirty => allAbilitiesCachedDirty;
    }
}
namespace RimWorldAutoTestHarness.Tools
{
    internal sealed class NativeToolAttribute(string name) : Attribute { public string Name => name; }
}
namespace RimWorldAutoTestHarness.Runtime.Environment
{
    public static class PawnFixture
    {
        public static Pawn Prepared;
        public static Pawn ResolvePreparedPawn(string id) => Prepared?.Id == id ? Prepared : null;
    }
}
