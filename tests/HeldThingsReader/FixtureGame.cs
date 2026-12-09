using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;

// 只提供游戏对象的数据和直接容器接口，边的搜索、校验和截断全部使用生产代码。
namespace Verse
{
    public interface ILoadReferenceable
    {
        string GetUniqueLoadID();
    }

    public interface IThingHolder
    {
        ThingOwner GetDirectlyHeldThings();
    }

    public class ThingOwner : List<Thing>
    {
        public IThingHolder Owner { get; }
        public ThingOwner(IThingHolder owner) => Owner = owner;
        public void Hold(Thing thing)
        {
            Add(thing);
            thing.holdingOwner = this;
        }
    }

    public class ThingDef
    {
        public string defName;
        public ThingCategory category;
    }

    public enum ThingCategory { Pawn, Building, Item }
    public struct IntVec3 { public int x, z; }

    public class Thing : ILoadReferenceable
    {
        public string Id;
        public ThingDef def;
        public int stackCount = 1;
        public bool Destroyed;
        public Map Map;
        public Faction Faction;
        public ThingDef Stuff;
        public string LabelCap => Id;
        public IntVec3 Position;
        public bool Spawned => Map != null;
        public ThingOwner holdingOwner;
        public string GetUniqueLoadID() => Id;
        public T TryGetComp<T>() where T : ThingComp => null;
    }

    public class Pawn : ThingWithComps, IThingHolder
    {
        public bool Dead;
        public bool Downed;
        public ThingDef kindDef;
        public ThingDef CurJobDef;
        public Pawn_InventoryTracker inventory;
        public Pawn_EquipmentTracker equipment;
        public Pawn_CarryTracker carryTracker;
        public Pawn_ApparelTracker apparel;
        public ThingOwner GetDirectlyHeldThings() => null;
    }

    public abstract class FixtureTracker : IThingHolder
    {
        public Pawn pawn;
        public ThingOwner Contents;
        public bool ThrowOnRead;

        protected FixtureTracker(Pawn pawn)
        {
            this.pawn = pawn;
            Contents = new ThingOwner(this);
        }

        public ThingOwner GetDirectlyHeldThings() => ThrowOnRead
            ? throw new System.InvalidOperationException("夹具模拟容器读取失败。")
            : Contents;
    }

    public class Pawn_InventoryTracker : FixtureTracker { public Pawn_InventoryTracker(Pawn pawn) : base(pawn) { } }
    public class Pawn_EquipmentTracker : FixtureTracker { public Pawn_EquipmentTracker(Pawn pawn) : base(pawn) { } }
    public class Pawn_CarryTracker : FixtureTracker { public Pawn_CarryTracker(Pawn pawn) : base(pawn) { } }

    public class MapPawns { public List<Pawn> AllPawnsSpawned = new List<Pawn>(); }

    public class ThingComp
    {
        public ThingWithComps parent;
    }

    public class ThingWithComps : Thing
    {
        public List<ThingComp> AllComps = new List<ThingComp>();
    }

    public class Map : ILoadReferenceable, IThingHolder
    {
        public int uniqueID;
        public bool Disposed;
        public ListerThings listerThings = new ListerThings();
        public MapParent Parent;
        public MapPawns mapPawns = new MapPawns();
        public ThingOwner Contents;
        public ThingOwner GetDirectlyHeldThings() => Contents;
        public string GetUniqueLoadID() => "Map_" + uniqueID;
    }

    public class ListerThings
    {
        public List<Thing> AllThings = new List<Thing>();
    }

    public class Game
    {
        public List<Map> Maps = new List<Map>();
        public TickManager tickManager = new TickManager();
    }

    public static class Current
    {
        public static Game Game;
    }

    public class TickManager
    {
        public int TicksGame;
    }

    public static class Find
    {
        public static Map CurrentMap;
        public static TickManager TickManager => Current.Game?.tickManager;
        public static World World;
        public static WorldObjectsHolder WorldObjects;
    }
}

namespace RimWorld
{
    using Verse;
    public class Pawn_ApparelTracker : FixtureTracker { public Pawn_ApparelTracker(Pawn pawn) : base(pawn) { } }
    public class Faction { public string Name; public ThingDef def; }
    public class CompQuality : ThingComp { public string Quality; }
}

namespace Verse.AI.Group
{
    public class Lord { public object LordJob; public Faction faction; }
    public static class LordUtility { public static Lord GetLord(this Pawn pawn) => null; }
}

namespace RimWorld.Planet
{
    using Verse;

    public class World
    {
        public List<WorldObject> pocketMaps = new List<WorldObject>();
    }

    public class WorldObjectsHolder
    {
        public List<WorldObject> AllWorldObjects = new List<WorldObject>();
    }

    public class WorldObject : ILoadReferenceable
    {
        public string Id;
        public int ID;
        public ThingDef def;
        public Faction Faction;
        public string LabelCap => Id;
        public int Tile;
        public bool Destroyed;
        public virtual string GetUniqueLoadID() => Id;
    }

    public class MapParent : WorldObject
    {
        public Map Map;
    }
}

namespace HeldThingsReaderFixture
{
    using Verse;

    internal sealed class Container : ThingWithComps, IThingHolder
    {
        public ThingOwner Contents { get; }
        public Container() => Contents = new ThingOwner(this);
        public ThingOwner GetDirectlyHeldThings() => Contents;
        public Thing BusinessReference;
    }

    internal sealed class CargoComp : ThingComp, IThingHolder
    {
        public ThingOwner Contents { get; }
        public CargoComp() => Contents = new ThingOwner(this);
        public ThingOwner GetDirectlyHeldThings() => Contents;
    }

    internal sealed class WorldContainer : WorldObject, IThingHolder
    {
        public ThingOwner Contents { get; }
        public WorldContainer() => Contents = new ThingOwner(this);
        public ThingOwner GetDirectlyHeldThings() => Contents;
    }
}
