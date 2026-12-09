using Verse;

namespace Verse
{
    public readonly record struct IntVec3(int x, int y, int z);
    public sealed class CellRect(int x, int z, int width, int height)
    {
        public IEnumerator<IntVec3> GetEnumerator()
        {
            for (int dz = 0; dz < height; dz++)
                for (int dx = 0; dx < width; dx++)
                    yield return new IntVec3(x + dx, 0, z + dz);
        }
    }
    public sealed class Map
    {
        private readonly string id;
        private readonly Dictionary<IntVec3, List<Thing>> thingsByCell = new();
        public readonly DesignationManager designationManager;
        public Map(string id)
        {
            this.id = id;
            designationManager = new(this);
        }
        public string GetUniqueLoadID() => id;
        public void Spawn(Thing thing, params IntVec3[] additionalCells)
        {
            foreach (var cell in additionalCells.Prepend(thing.Position))
            {
                if (!thingsByCell.TryGetValue(cell, out var things)) thingsByCell[cell] = things = new();
                things.Add(thing);
            }
        }
        public IEnumerable<Thing> ThingsAt(IntVec3 cell) =>
            thingsByCell.TryGetValue(cell, out var things) ? things : Array.Empty<Thing>();
    }
    public record Thing(string Id, Map Map, IntVec3 Position)
    {
        public bool Spawned => true;
        public string GetUniqueLoadID() => Id;
    }
    public sealed record Blueprint(string Id, Map Map, IntVec3 Position) : Thing(Id, Map, Position);
    public sealed record LocalTargetInfo(IntVec3 Cell, Thing Thing = null)
    {
        public bool HasThing => Thing != null;
    }
    public sealed record DesignationDef(string defName);
    public sealed record Designation(DesignationDef def, LocalTargetInfo target);

    public sealed class DesignationManager(Map map)
    {
        // 多格物体的指定可由多个占地格检索到；每次调用会复用并清空同一份列表。
        private readonly List<Designation> marks = new();
        private readonly List<Designation> buffer = new();
        public List<Designation> AllDesignationsAt(IntVec3 cell)
        {
            buffer.Clear();
            buffer.AddRange(marks.Where(mark => !mark.target.HasThing && mark.target.Cell == cell));
            foreach (var thing in map.ThingsAt(cell))
                buffer.AddRange(marks.Where(mark => ReferenceEquals(mark.target.Thing, thing)));
            return buffer;
        }
        public void Mark(string name, IntVec3 position, Thing thing = null) =>
            marks.Add(new(new(name), new(position, thing)));
        public void Remove(string name, IntVec3 position) =>
            marks.RemoveAll(mark => mark.def.defName == name && mark.target.Cell == position);
        public void Clear() => marks.Clear();
    }
    public sealed class TickManager { public int TicksGame; }
    public sealed class Game
    {
        public readonly TickManager tickManager = new();
        public readonly List<Map> Maps = new();
    }
    public static class Current { public static Game Game = new(); }
    public static class Find
    {
        public static TickManager TickManager => Current.Game.tickManager;
        public static List<Map> Maps => Current.Game.Maps;
    }
}

namespace RimWorldAutoTestHarness.Tools
{
    internal sealed class NativeToolAttribute(string name) : Attribute { public string Name => name; }
    internal static class MapTools
    {
        // 地图和边界校验是夹具依赖；读取、过滤和截断执行生产实现。
        internal static CellRect Area(int x, int z, int width, int height, Map map)
        {
            if (x < 0 || z < 0 || width < 1 || height < 1 || (long)width * height > 4096 ||
                (long)x + width > 96 || (long)z + height > 96)
                throw new ArgumentOutOfRangeException(nameof(width));
            return new CellRect(x, z, width, height);
        }
    }
}
namespace RimWorldAutoTestHarness.Tools.Observation
{
    internal static class SceneIdentity
    {
        internal static Map FindLoadedMap(string mapId, out bool ambiguous)
        {
            var matches = Find.Maps.Where(map => map.GetUniqueLoadID() == mapId).ToList();
            ambiguous = matches.Count > 1;
            return matches.Count == 1 ? matches[0] : null;
        }
    }
}
