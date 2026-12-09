using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using static RimWorldAutoTestHarness.Tools.VanillaToolCatalog;

namespace RimWorldAutoTestHarness.Tools;

internal static class MapTools
{
    internal const int MaxAreaCells = 4096;

    internal static readonly string[] Names = new[] {
        "list_colonists", "get_map_target_info", "get_cell_info", "get_cells_info", "set_draft",
        "select_pawn", "set_colonist_job_logging", "spawn_thing", "jump_camera_to_cell", "click_cell",
        "list_selected_gizmos", "execute_gizmo", "open_context_menu", "get_context_menu_options",
        "execute_context_menu_option", "close_context_menu", "list_messages", "list_letters"
    }.Select(s => "rimworld/" + s).Concat(ArchitectAndSettings.Names).ToArray();

    internal static object Invoke(string name, JsonElement a)
    {
        if (ArchitectAndSettings.Names.Contains(name)) return ArchitectAndSettings.Invoke(name, a);
        RequirePlayable();
        Map map = Find.CurrentMap;
        switch (name)
        {
            case "rimworld/list_colonists":
                IEnumerable<Map> maps = Flag(a, "currentMapOnly", true) ? new[] { map } : Find.Maps;
                return new { success = true, colonists = maps.SelectMany(m => m.mapPawns.FreeColonistsSpawned).Select(PawnInfo).ToArray() };
            case "rimworld/get_map_target_info":
                string pawnId = Text(a, "pawnId"), thingId = Text(a, "thingId");
                if ((pawnId == null) == (thingId == null)) throw new ArgumentException("Supply one pawnId or thingId.");
                if (pawnId != null) return new { success = true, target = PawnInfo(PawnById(map, pawnId)) };
                var thing = map.listerThings.AllThings.FirstOrDefault(t => t.GetUniqueLoadID() == thingId)
                    ?? throw new InvalidOperationException("Thing is not spawned on the current map: " + thingId);
                return new { success = true, thingId, defName = thing.def.defName, mapId = map.GetUniqueLoadID(),
                    position = Position(thing.Position), label = thing.LabelCap.ToString(), stackCount = thing.stackCount };
            case "rimworld/get_cell_info": return new { success = true, cell = CellInfo(map, Cell(a, map)) };
            case "rimworld/get_cells_info":
                if (a.TryGetProperty("gasType", out _)) return GasDensitySnapshot.Read(a);
                return new { success = true, cells = Area(a, map).Select(c => CellInfo(map, c)).ToArray() };
            case "rimworld/select_pawn":
                var selected = PawnById(map, Text(a, "pawnId"));
                Find.Selector.ClearSelection();
                Find.Selector.Select(selected, false);
                return new { success = Find.Selector.IsSelected(selected), selectionAfter = Selection() };
            case "rimworld/set_draft":
                var pawn = PawnById(map, Text(a, "pawnId"));
                if (pawn.drafter == null) throw new InvalidOperationException("The pawn has no draft controller.");
                pawn.drafter.Drafted = Flag(a, "drafted", true);
                return new { success = true, pawnId = pawn.GetUniqueLoadID(), drafted = pawn.Drafted };
            case "rimworld/set_colonist_job_logging":
                var actor = PawnById(map, Text(a, "pawnId"));
                if (actor.jobs == null) throw new InvalidOperationException("The pawn has no job tracker.");
                actor.jobs.debugLog = Flag(a, "enabled", true);
                return new { success = true, pawnId = actor.GetUniqueLoadID(), enabled = actor.jobs.debugLog, logCursor = AgentJournal.Cursor };
            case "rimworld/spawn_thing": return Spawn(a, map);
            case "rimworld/jump_camera_to_cell":
                var pos = Cell(a, map);
                CameraJumper.TryJump(pos, map);
                return new { success = true, position = Position(pos) };
            case "rimworld/list_selected_gizmos": return Gizmos(null);
            case "rimworld/execute_gizmo": return Gizmos(Text(a, "gizmoId") ?? throw new ArgumentException("gizmoId is required."));
            case "rimworld/get_context_menu_options": return DescribeMenu(ActiveMenu());
            case "rimworld/close_context_menu":
                var opened = ActiveMenu();
                if (opened != null) opened.Close(false);
                return new { success = ActiveMenu() == null, closed = opened != null };
            case "rimworld/execute_context_menu_option":
                var menu = ActiveMenu() ?? throw new InvalidOperationException("No FloatMenu is open.");
                int index = Number(a, "optionIndex", -1);
                var options = MenuOptions(menu);
                if ((uint)index >= (uint)options.Count) throw new ArgumentOutOfRangeException("optionIndex");
                var option = options[index];
                if (option.Disabled || option.action == null) throw new InvalidOperationException("The selected FloatMenu option is disabled.");
                var label = option.Label;
                option.Chosen(menu.givesColonistOrders, menu);
                if (menu.IsOpen) menu.Close(false);
                return new { success = true, label, executedIndex = index, menuId = menu.ID };
            case "rimworld/list_messages":
                var messages = (List<Message>)AccessTools.Field(typeof(Messages), "liveMessages").GetValue(null);
                return new { totalCount = messages.Count, messages = messages.TakeLast(EvidenceLimit(a)).Select(m =>
                    new { id = m.GetUniqueLoadID(), messageType = m.def?.defName, text = m.text }).ToArray() };
            case "rimworld/list_letters":
                var letters = Find.LetterStack.LettersListForReading;
                return new { totalCount = letters.Count, letters = letters.TakeLast(EvidenceLimit(a)).Select(l =>
                    new { id = l.GetUniqueLoadID(), letterType = l.def?.defName, label = l.Label.ToString() }).ToArray() };
            default: throw new ArgumentException("Unknown game tool: " + name);
        }
    }

    private static int EvidenceLimit(JsonElement a) => Math.Clamp(Number(a, "limit", 50), 1, 1000);
    private static object Position(IntVec3 c) => new { c.x, c.z };
    private static Pawn PawnById(Map map, string id) =>
        map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.GetUniqueLoadID() == id)
        ?? throw new InvalidOperationException("Pawn is not spawned on the current map: " + id);

    private static object PawnInfo(Pawn p) => new {
        pawnId = p.GetUniqueLoadID(), name = p.LabelShort, fullName = p.Name?.ToStringFull ?? p.LabelShort,
        kindDef = p.kindDef?.defName, faction = p.Faction?.Name, factionDef = p.Faction?.def?.defName,
        factionIsPlayer = p.Faction == Faction.OfPlayer, mapId = p.Map.GetUniqueLoadID(), mapIndex = p.Map.Index,
        position = Position(p.Position), drafted = p.Drafted, dead = p.Dead, downed = p.Downed, spawned = p.Spawned,
        job = p.CurJobDef?.defName, mentalState = p.MentalStateDef?.defName,
        humanlike = p.RaceProps.Humanlike, animal = p.RaceProps.Animal, mechanoid = p.RaceProps.IsMechanoid, insect = p.RaceProps.Insect
    };

    internal static IntVec3 Cell(JsonElement a, Map map)
        => Cell(a.GetProperty("x").GetInt32(), a.GetProperty("z").GetInt32(), map);

    private static IntVec3 Cell(int x, int z, Map map)
    {
        var c = new IntVec3(x, 0, z);
        if (!c.InBounds(map)) throw new ArgumentOutOfRangeException("cell", "Cell is outside the current map.");
        return c;
    }

    internal static CellRect Area(JsonElement a, Map map)
        => Area(a.GetProperty("x").GetInt32(), a.GetProperty("z").GetInt32(),
            Number(a, "width", 1), Number(a, "height", 1), map);

    internal static CellRect Area(int x, int z, int w, int h, Map map)
    {
        var c = Cell(x, z, map);
        if (w < 1 || h < 1 || (long)w * h > MaxAreaCells || (long)c.x + w > map.Size.x || (long)c.z + h > map.Size.z)
            throw new ArgumentOutOfRangeException("area", "Expected an in-bounds area of 1 to 4096 cells.");
        return new CellRect(c.x, c.z, w, h);
    }

    private static object CellInfo(Map map, IntVec3 c)
    {
        var things = c.GetThingList(map);
        return new { c.x, c.z, terrainDef = c.GetTerrain(map)?.defName, walkable = c.Walkable(map), standable = c.Standable(map),
            thingCount = things.Count, things = things.Select(t => new { thingId = t.GetUniqueLoadID(), defName = t.def.defName }).ToArray(),
            solidThingDefs = things.Where(t => t is not Blueprint).Select(t => t.def.defName).ToArray(),
            blueprintBuildDefs = things.OfType<Blueprint>().Select(t => t.def.entityDefToBuild?.defName).ToArray(),
            designationCount = map.designationManager.AllDesignationsAt(c).Count };
    }

    private static object Spawn(JsonElement a, Map map)
    {
        var c = Cell(a, map);
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Text(a, "defName"))
            ?? throw new ArgumentException("Unknown thing defName.");
        int count = Number(a, "stackCount", 1);
        bool factionless = Flag(a, "factionless");
        if (count < 1 || count > def.stackLimit) throw new ArgumentOutOfRangeException("stackCount");
        if (def.category == ThingCategory.Pawn) throw new ArgumentException("Use the pawn spawning tool for pawn defs.");
        if (!GenAdj.OccupiedRect(c, Rot4.North, def.size).InBounds(map) || GenSpawn.WouldWipeAnythingWith(c, Rot4.North, def, map, null))
            throw new InvalidOperationException("Spawning would displace an existing Thing or cross the map boundary.");
        var value = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
        value.stackCount = count;
        if (def.CanHaveFaction && !factionless) value.SetFactionDirect(Faction.OfPlayer);
        var spawned = GenSpawn.Spawn(value, c, map);
        return new { success = spawned?.Spawned == true, thingId = spawned?.GetUniqueLoadID(), defName = def.defName,
            position = Position(c), gameId = ScenarioIdentity.GameId(Current.Game), factionless = spawned != null && spawned.Faction == null };
    }

    internal static object Selection()
    {
        var objects = Find.Selector.SelectedObjects.Select(o => new { id = (o as ILoadReferenceable)?.GetUniqueLoadID(), type = o.GetType().FullName }).ToArray();
        return new { selectedCount = objects.Length, selectedObjects = objects, selectionFingerprint = Fingerprint() };
    }

    private static string Fingerprint() => string.Join("|", Find.Selector.SelectedObjects
        .Select(o => (o as ILoadReferenceable)?.GetUniqueLoadID() ?? o.GetType().FullName));

    private static object Gizmos(string requested)
    {
        var selected = Find.Selector.SelectedObjects;
        if (selected.Count != 1 || selected[0] is not Thing item)
            throw new InvalidOperationException("Select one pawn or thing for a gizmo operation.");
        string selection = Fingerprint();
        var commands = item.GetGizmos().Select(g => (gizmo: g, reverse: false))
            .Concat(Find.ReverseDesignatorDatabase.AllDesignators.Select(d => (gizmo: (Gizmo)d.CreateReverseDesignationGizmo(item), reverse: true)))
            .Where(v => v.gizmo != null && v.gizmo.Visible);
        var rows = new List<object>();
        var occurrences = new Dictionary<string, int>();
        foreach (var (gizmo, reverse) in commands)
        {
            string label = (gizmo as Command)?.LabelCap;
            string gizmoType = gizmo.GetType().FullName;
            string key = selection + "/" + gizmoType + "/" + reverse + "/" + Uri.EscapeDataString(label ?? "");
            occurrences.TryGetValue(key, out int ordinal);
            occurrences[key] = ++ordinal;
            string id = key + "/" + ordinal;
            rows.Add(new { id, label, gizmoType, disabled = gizmo.Disabled, gizmo.disabledReason, visible = gizmo.Visible,
                reverseDesignator = reverse, selectionFingerprint = selection, hotKeyDef = (gizmo as Command)?.hotKey?.defName });
            if (requested != id) continue;
            if (gizmo.Disabled) throw new InvalidOperationException(gizmo.disabledReason ?? "Gizmo is disabled.");
            gizmo.ProcessInput(new Event { type = EventType.MouseDown, button = 0 });
            return new { success = true, gizmoId = id, selectionChanged = selection != Fingerprint(), selectionAfter = Selection() };
        }
        if (requested != null) throw new InvalidOperationException("The gizmo is no longer present in this selection.");
        return new { success = true, gizmos = rows, selectionFingerprint = selection };
    }

    internal static FloatMenu ActiveMenu() => Find.WindowStack.Windows.OfType<FloatMenu>().LastOrDefault();
    private static List<FloatMenuOption> MenuOptions(FloatMenu menu) =>
        (List<FloatMenuOption>)AccessTools.Field(typeof(FloatMenu), "options").GetValue(menu);

    internal static object DescribeMenu(FloatMenu menu)
    {
        if (menu == null) return new { success = false, menuId = 0, message = "No FloatMenu is open." };
        return new { success = true, menuId = menu.ID, provider = menu.GetType().FullName,
            options = MenuOptions(menu).Select((o,i) => new { index = i, label = o.Label, disabled = o.Disabled,
                hasAction = o.action != null, priority = o.Priority.ToString() }).ToArray() };
    }

}
