using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldAutoTestHarness.Presets.Data;
using Verse;

namespace RimWorldAutoTestHarness.Presets
{
    internal sealed class PresetSupplies
    {
        private const int MaxStacks = 2048;
        private readonly List<Entry> entries = new List<Entry>();
        private readonly Dictionary<Thing, int> originalStackCounts = new Dictionary<Thing, int>();

        internal PresetSupplies(SuppliesPreset preset, PresetStartReport report)
        {
            long stacks = 0;
            foreach (var item in preset.items)
            {
                var entry = new Entry(item);
                entries.Add(entry);
                var def = StartPresetResolver.FindDef<ThingDef>(item.thingDefName);
                if (!IsSupply(def) || item.count <= 0)
                {
                    report.Fail("invalid_supply", item.thingDefName, item.count);
                    continue;
                }

                ThingDef stuff = null;
                if (def.MadeFromStuff)
                {
                    stuff = StartPresetResolver.FindDef<ThingDef>(item.stuffDefName);
                    if (string.IsNullOrWhiteSpace(item.stuffDefName)) stuff = GenStuff.DefaultStuffFor(def);
                    if (stuff?.stuffProps?.CanMake(def) != true)
                    {
                        report.Fail("invalid_supply_stuff", def.defName, item.stuffDefName);
                        continue;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(item.stuffDefName))
                {
                    report.Fail("supply_has_no_stuff", def.defName, item.stuffDefName);
                    continue;
                }
                entry.Quality = StartPresetResolver.ParseEnum<QualityCategory>(item.quality);
                entry.HasQuality = def.HasComp(typeof(CompQuality));
                if (!entry.HasQuality && entry.Quality != QualityCategory.Normal)
                {
                    report.Fail("supply_has_no_quality", def.defName, item.quality);
                    continue;
                }

                entry.Def = def;
                entry.Stuff = stuff;
                entry.StackLimit = def.Minifiable ? 1 : Math.Max(1, def.stackLimit);
                stacks += ((long)item.count + entry.StackLimit - 1) / entry.StackLimit;
            }
            if (stacks > MaxStacks)
                throw new InvalidOperationException($"开局物资需要 {stacks} 个物品堆，最多允许 {MaxStacks} 个。");
        }

        private static bool IsSupply(ThingDef def) => def?.thingClass != null &&
            !typeof(Corpse).IsAssignableFrom(def.thingClass) && !typeof(MinifiedThing).IsAssignableFrom(def.thingClass) &&
            !def.destroyOnDrop && ((def.category == ThingCategory.Item && def.scatterableOnMapGen) ||
                                  (def.category == ThingCategory.Building && def.Minifiable));

        internal void Place(Map map, IntVec3 spot, PresetStartReport report)
        {
            foreach (var entry in entries.Where(x => x.Def != null))
            {
                try { PlaceEntry(entry, map, spot); }
                catch (Exception ex) { report.Fail("supply_placement_failed", entry.Def.defName, ex.Message); }
            }
        }

        private void PlaceEntry(Entry entry, Map map, IntVec3 spot)
        {
            int remaining = entry.Request.count;
            while (remaining > 0)
            {
                Thing thing = null;
                try
                {
                    int count = Math.Min(remaining, entry.StackLimit);
                    thing = ThingMaker.MakeThing(entry.Def, entry.Stuff);
                    thing.TryGetComp<CompQuality>()?.SetQuality(entry.Quality, ArtGenerationContext.Outsider);
                    if (entry.Def.IsIngestible && entry.Def.ingestible.IsMeal && Faction.OfPlayer.ideos?.PrimaryIdeo is Ideo ideology)
                        FoodUtility.GenerateGoodIngredients(thing, ideology);
                    thing.stackCount = count;
                    if (entry.Def.Minifiable) thing = thing.MakeMinified();
                    // 原版回调会报告部分合堆和最终放置，保留首次合堆前的数量供读回核对。
                    if (!GenPlace.TryPlaceThing(thing, spot, map, ThingPlaceMode.Near, (placed, added) =>
                    {
                        originalStackCounts.TryAdd(placed, placed.stackCount - added);
                        entry.Placements[placed] = entry.Placements.GetValueOrDefault(placed) + added;
                    })) break;
                    remaining -= count;
                }
                finally
                {
                    if (thing is { Destroyed: false, Spawned: false }) thing.Destroy(DestroyMode.Vanish);
                }
            }
        }

        internal void Observe(Map map, PresetStartReport report)
        {
            var available = originalStackCounts.ToDictionary(x => x.Key,
                x => x.Key.Spawned && x.Key.Map == map ? Math.Max(0, x.Key.stackCount - x.Value) : 0);
            report.Evidence["supplies"] = entries.Select(entry =>
            {
                var stacks = new List<object>();
                int placedCount = 0;
                foreach (var (stack, placed) in entry.Placements)
                {
                    if (available[stack] <= 0) continue;
                    var inner = stack is MinifiedThing minified ? minified.InnerThing : stack;
                    if (inner?.def != entry.Def || inner.Stuff != entry.Stuff) continue;
                    var quality = inner.TryGetComp<CompQuality>()?.Quality;
                    if (entry.HasQuality && quality != entry.Quality) continue;
                    int verified = Math.Min(placed, available[stack]);
                    available[stack] -= verified;
                    placedCount += verified;
                    stacks.Add(new { thingId = stack.GetUniqueLoadID(), count = verified, stuffDefName = inner.Stuff?.defName,
                        quality = quality?.ToString(), minified = stack is MinifiedThing });
                }
                if (entry.Def != null && placedCount != entry.Request.count)
                    report.Fail("supply_count_mismatch", entry.Def.defName, entry.Request.count, placedCount);
                return new { thingDefName = entry.Request.thingDefName, requestedCount = entry.Request.count, placedCount, stacks };
            }).ToArray();
        }

        private sealed class Entry(SupplyPreset request)
        {
            public readonly SupplyPreset Request = request;
            public readonly Dictionary<Thing, int> Placements = new Dictionary<Thing, int>();
            public ThingDef Def;
            public ThingDef Stuff;
            public QualityCategory Quality;
            public bool HasQuality;
            public int StackLimit;
        }
    }
}
