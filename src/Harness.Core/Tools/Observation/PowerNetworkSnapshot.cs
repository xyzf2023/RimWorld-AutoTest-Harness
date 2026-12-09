using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class PowerNetworkSnapshot
{
    // 原版没有只读的重建完成标志。只观察本图待处理队列，不主动重建或推进 tick。
    private static readonly FieldInfo DelayedActions = typeof(PowerNetManager).GetField("delayedActions",
        BindingFlags.Instance | BindingFlags.NonPublic);

    [NativeTool("rimautotest/read_power_network", ReadOnly = true)]
    public static object ReadPowerNetwork(string mapId, string anchorThingId, int limit = 128)
    {
        if (limit is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(limit), "limit must be 1..1024.");
        if (string.IsNullOrWhiteSpace(anchorThingId)) throw new ArgumentException("Expected an exact anchorThingId.");
        if (Current.ProgramState != ProgramState.Playing) throw new InvalidOperationException("A loaded game is required.");
        var moment = new SnapshotMoment(Current.Game);
        var map = SceneIdentity.FindLoadedMap(mapId, out _);
        if (map == null || map.GetUniqueLoadID() != mapId) throw new ArgumentException("Expected one exact loaded map ID.");

        // 同一实例可以有多个电力组件；有相同 ID 的不同实例不能充当同一物理锚点。
        var things = new Dictionary<string, Thing>(StringComparer.Ordinal);
        foreach (var thing in SceneIdentity.LiveMapThings(map))
        {
            if (thing.Map != map || thing.thingIDNumber < 0 || thing.def?.HasThingIDNumber != true ||
                string.IsNullOrWhiteSpace(thing.def.defName)) continue;
            string id = thing.GetUniqueLoadID();
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (!things.TryAdd(id, thing)) things[id] = null;
        }
        if (!things.TryGetValue(anchorThingId, out var anchor) || anchor == null)
            throw new InvalidOperationException("Anchor missing or ambiguous on this map: " + anchorThingId);

        var manager = map.powerNetManager;
        if (manager != null && !ReferenceEquals(manager.map, map))
            throw new InvalidOperationException("Power manager belongs to another map.");
        int? pending = manager == null ? null : (DelayedActions?.GetValue(manager) as ICollection)?.Count;
        var comps = (anchor as ThingWithComps)?.AllComps.OfType<CompPower>().ToList();
        string status = "unobservable";
        var members = new List<object>();
        int? totalCount = null, batteryCount = null;
        float? gain = null, stored = null;
        bool? source = null, active = null;
        if (pending > 0) status = "rebuildPending";
        else if (pending == 0 && manager.AllNetsListForReading != null && comps?.Count > 0)
        {
            var net = ResolveNetwork(manager, map, anchor, comps);
            status = net == null ? "disconnected" : "connected";
            if (net != null)
            {
                totalCount = ReadMembers(net, things, anchor, limit, members);
                gain = Finite(net.CurrentEnergyGainRate());
                stored = Finite(net.CurrentStoredEnergy());
                source = net.hasPowerSource;
                active = net.HasActivePowerSource;
                batteryCount = net.batteryComps.Count;
            }
        }
        return new { success = true, readOnly = true, gameId = moment.VerifiedGameId(), gameTick = moment.Tick,
            mapId, anchorThingId, limit, status, pendingActionCount = pending, unlimitedPower = DebugSettings.unlimitedPower,
            totalCount, complete = totalCount == members.Count, truncated = totalCount > members.Count, members,
            netEnergyGainPerTick = gain, energyRateUnit = "Wd/tick", hasPowerSource = source, hasActivePowerSource = active,
            batteryCount, storedEnergy = stored, energyUnit = "Wd", powerUnit = "W" };
    }

    private static PowerNet ResolveNetwork(PowerNetManager manager, Map map, Thing anchor, List<CompPower> comps)
    {
        PowerNet resolved = null;
        foreach (var comp in comps)
        {
            if (!ReferenceEquals(comp.parent, anchor)) throw new InvalidOperationException("Invalid anchor component owner.");
            var candidate = comp.PowerNet;
            if (candidate == null) continue;
            if (resolved != null && !ReferenceEquals(resolved, candidate))
                throw new InvalidOperationException("Anchor points to multiple networks.");
            resolved = candidate;
        }

        // 核对正向解析和管理器登记，防止失效的挂接引用或重复登记被解释为接网或断网。
        var owners = new HashSet<Thing>(ReferenceEqualityComparer.Instance) { anchor };
        if (resolved != null)
        {
            RequireLists(resolved, manager, map);
            foreach (var comp in resolved.transmitters) owners.Add(comp?.parent);
            foreach (var comp in resolved.connectors) owners.Add(comp?.parent);
        }
        int registrations = 0;
        foreach (var net in manager.AllNetsListForReading)
        {
            RequireLists(net, manager, map);
            if (ReferenceEquals(net, resolved)) registrations++;
            else if (HasOwner(net.transmitters, owners) || HasOwner(net.connectors, owners) ||
                HasOwner(net.powerComps, owners) || HasOwner(net.batteryComps, owners))
                throw new InvalidOperationException("Member is registered on an unexpected network.");
        }
        if (resolved != null && registrations != 1) throw new InvalidOperationException("Anchor network registration is not unique.");
        return resolved;
    }

    private static void RequireLists(PowerNet net, PowerNetManager manager, Map map)
    {
        if (net?.powerNetManager != manager || net.Map != map || net.transmitters == null ||
            net.connectors == null || net.powerComps == null || net.batteryComps == null)
            throw new InvalidOperationException("Invalid map network registry.");
    }

    private static bool HasOwner(IEnumerable<CompPower> components, HashSet<Thing> owners)
    {
        foreach (var comp in components)
        {
            if (comp?.parent == null) throw new InvalidOperationException("Missing registered power component.");
            if (owners.Contains(comp.parent)) return true;
        }
        return false;
    }

    private static int ReadMembers(PowerNet net, Dictionary<string, Thing> things, Thing anchor, int limit, List<object> rows)
    {
        var members = new SortedDictionary<string, ThingWithComps>(StringComparer.Ordinal);
        var transmitters = new HashSet<ThingWithComps>(ReferenceEqualityComparer.Instance);
        var connectors = new HashSet<ThingWithComps>(ReferenceEqualityComparer.Instance);
        void Add(CompPower comp, HashSet<ThingWithComps> role)
        {
            var parent = comp?.parent;
            if (parent?.def?.HasThingIDNumber != true || parent.thingIDNumber < 0 || string.IsNullOrWhiteSpace(parent.def.defName))
                throw new InvalidOperationException("Physical network member has no stable identity.");
            string id = parent.GetUniqueLoadID();
            if (!things.TryGetValue(id, out var indexed) || !ReferenceEquals(indexed, parent) ||
                !parent.AllComps.Contains(comp) || !ReferenceEquals(comp.PowerNet, net) || !role.Add(parent))
                throw new InvalidOperationException("Invalid physical network member: " + id);
            members[id] = parent;
        }
        var linked = new HashSet<CompPower>(ReferenceEqualityComparer.Instance);
        foreach (var comp in net.transmitters)
        {
            if (!ReferenceEquals(comp?.transNet, net)) throw new InvalidOperationException("Invalid transmitter link.");
            Add(comp, transmitters);
            if (comp.connectChildren == null) continue;
            foreach (var child in comp.connectChildren)
                if (!ReferenceEquals(child?.connectParent, comp) || !linked.Add(child))
                    throw new InvalidOperationException("Invalid transmitter child link.");
        }
        foreach (var comp in net.connectors)
        {
            if (!linked.Remove(comp)) throw new InvalidOperationException("Connector has no matching transmitter link.");
            Add(comp, connectors);
        }
        if (linked.Count != 0) throw new InvalidOperationException("Linked connector is missing from network registry.");
        if (!members.ContainsKey(anchor.GetUniqueLoadID()))
            throw new InvalidOperationException("Resolved anchor is missing from physical network members.");

        // 原版按父物件登记 trader 和 battery。额外角色组件不一定自己持有挂接引用。
        var traders = RolesByOwner(net.powerComps);
        var batteries = RolesByOwner(net.batteryComps);
        foreach (var (id, parent) in members)
        {
            traders.Remove(parent, out var trader);
            batteries.Remove(parent, out var battery);
            if (parent.AllComps.Any(c => c is CompPowerTrader) != (trader != null) ||
                parent.AllComps.Any(c => c is CompPowerBattery) != (battery != null))
                throw new InvalidOperationException("Missing trader or battery registration: " + id);
            float? output = trader == null ? null : Finite(trader.PowerOutput);
            float? stored = battery == null ? null : Finite(battery.StoredEnergy);
            if (battery != null && battery.Props == null) throw new InvalidOperationException("Battery properties are unavailable.");
            float? capacity = battery == null ? null : Finite(battery.Props.storedEnergyMax);
            if (rows.Count < limit)
                rows.Add(new { thingId = id, defName = parent.def.defName, transmitter = transmitters.Contains(parent),
                    connector = connectors.Contains(parent), powerOn = trader?.PowerOn, powerOutputWatts = output,
                    batteryStoredEnergy = stored, batteryCapacity = capacity, batteryStunnedByEMP = battery?.StunnedByEMP });
        }
        if (traders.Count != 0 || batteries.Count != 0) throw new InvalidOperationException("Role registered without a physical member.");
        return members.Count;
    }

    private static Dictionary<ThingWithComps, T> RolesByOwner<T>(IEnumerable<T> components) where T : CompPower
    {
        var roles = new Dictionary<ThingWithComps, T>(ReferenceEqualityComparer.Instance);
        foreach (var comp in components)
        {
            var parent = comp?.parent;
            if (parent == null || !parent.AllComps.Contains(comp) || !roles.TryAdd(parent, comp))
                throw new InvalidOperationException("Invalid or duplicate network role registration.");
        }
        return roles;
    }

    private static float Finite(float value) => float.IsFinite(value) ? value :
        throw new InvalidOperationException("A power network measurement is not finite.");
}
