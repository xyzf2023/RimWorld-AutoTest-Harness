using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using RimWorld;
using Verse;

internal static class PowerFixture
{
    private static T Blank<T>() where T : class
    {
        var value = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(value);
        return value;
    }

    private static FieldInfo Field<T>(string name) => typeof(T).GetField(name,
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new MissingFieldException(typeof(T).Name, name);

    private static void Set<T>(T obj, string name, object value) => Field<T>(name).SetValue(obj, value);
    private static void Tick(int value) => Set(Current.Game.tickManager, "ticksGameInt", value);

    private static Map AddMap(int id)
    {
        var map = Blank<Map>();
        map.uniqueID = id;
        map.listerThings = new ListerThings(ListerThingsUse.Global);
        map.powerNetManager = new PowerNetManager(map);
        Current.Game.Maps.Add(map);
        return map;
    }

    private static Building Put(Map map, int id, string defName, CompPower component = null)
    {
        var thing = Blank<Building>();
        thing.thingIDNumber = id;
        thing.def = Blank<ThingDef>();
        thing.def.defName = defName;
        thing.def.category = ThingCategory.Building;
        // 所有设备故意位于同一格，判定网络必须检查真实登记和归属。
        Set<Thing>(thing, "positionInt", new IntVec3(5, 0, 5));
        Set<Thing>(thing, "mapIndexOrState", (sbyte)Current.Game.Maps.IndexOf(map));
        if (component != null)
        {
            component.parent = thing;
            Set<ThingWithComps>(thing, "comps", new List<ThingComp> { component });
        }
        map.listerThings.AllThings.Add(thing);
        return thing;
    }

    private static CompPowerTransmitter Conduit(Map map, int id)
    {
        var comp = new CompPowerTransmitter { props = new CompProperties_Power { transmitsPower = true } };
        Put(map, id, "PowerConduit", comp);
        return comp;
    }

    private static CompPowerBattery Battery(Map map, int id)
    {
        var comp = new CompPowerBattery { props = new CompProperties_Battery { storedEnergyMax = 100f } };
        Put(map, id, "Battery", comp);
        Set(comp, "storedEnergy", 40f);
        return comp;
    }

    private static CompPowerTrader Trader(Map map, int id, float watts)
    {
        var props = new CompProperties_Power { transmitsPower = watts > 0 };
        Set(props, "basePowerConsumption", -watts);
        var comp = new CompPowerTrader { props = props };
        Put(map, id, watts > 0 ? "Generator" : "Lamp", comp);
        Set(comp, "powerOnInt", true);
        comp.PowerOutput = watts;
        return comp;
    }

    private static PowerNet Register(Map map, params CompPower[] transmitters)
    {
        // 只登记内存中的原版电网。图形和地图格子初始化由实机验收覆盖。
        var net = new PowerNet(transmitters) { powerNetManager = map.powerNetManager };
        map.powerNetManager.AllNetsListForReading.Add(net);
        return net;
    }

    private static void Attach(CompPower child, CompPower parent)
    {
        child.connectParent = parent;
        (parent.connectChildren ??= new List<CompPower>()).Add(child);
    }

    private static string[] Members(JsonElement s) => s.GetProperty("members").EnumerateArray()
        .Select(row => row.GetProperty("thingId").GetString()).ToArray();
    private static string Id(CompPower c) => c.parent.GetUniqueLoadID();
    private static bool Matches(JsonElement sample, params CompPower[] expected) =>
        Members(sample).SequenceEqual(expected.Select(Id).OrderBy(x => x, StringComparer.Ordinal));
    private static bool Near(double actual, double expected) => Math.Abs(actual - expected) <= 0.000001;

    internal static void Run(Assembly candidate)
    {
        // 夹具中的建筑没有催眠状态。固定这一个 DLC 查询，避免加载正式 ModsConfig。
        var scope = new Harmony("rath.tests.n05.no-hypnosis");
        var getter = AccessTools.PropertyGetter(typeof(StunHandler), "Hypnotized");
        var prefix = AccessTools.Method(typeof(PowerFixture), nameof(NoHypnosis));
        scope.Patch(getter, prefix: new HarmonyMethod(prefix));
        try { ReadNetworks(candidate); }
        finally { scope.Unpatch(getter, prefix); }
    }

    private static bool NoHypnosis(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static void ReadNetworks(Assembly candidate)
    {
        const string tool = "rimautotest/read_power_network";
        var catalog = candidate.GetType("RimWorldAutoTestHarness.Tools.NativeToolCatalog", true);
        Program.Check("native tool registered once", ((string[])catalog.GetProperty("Names").GetValue(null)).Count(n => n == tool) == 1);
        var invoke = catalog.GetMethod("InvokeAsync", [typeof(string), typeof(JsonElement)]);
        JsonElement Read(object request)
        {
            var task = (Task<object>)invoke.Invoke(null, [tool, JsonSerializer.SerializeToElement(request)]);
            return JsonSerializer.SerializeToElement(task.GetAwaiter().GetResult());
        }
        JsonElement Sample(string name, Building anchor, int limit = 128)
        {
            var sample = Read(new { mapId = anchor.Map.GetUniqueLoadID(), anchorThingId = anchor.GetUniqueLoadID(), limit });
            Program.Samples.Add(name, sample);
            return sample;
        }

        Current.Game = Blank<Game>();
        Set(Current.Game, "maps", new List<Map>());
        Current.Game.tickManager = Blank<TickManager>();
        Current.ProgramState = ProgramState.Playing;
        Tick(100);
        var map = AddMap(17);
        var other = AddMap(21);
        var anchorA = Conduit(map, 101);
        var anchorB = Conduit(map, 102);
        var batteryA = Battery(map, 103);
        var batteryB = Battery(map, 104);
        var generator = Trader(map, 105, 240);
        var consumer = Trader(map, 106, -60);
        Attach(batteryA, anchorA);
        Attach(consumer, anchorA);
        Attach(batteryB, anchorB);
        var netA = Register(map, anchorA, generator);
        var netB = Register(map, anchorB);
        var otherAnchor = Conduit(other, 201);
        Register(other, otherAnchor);

        var a = Sample("a", (Building)anchorA.parent);
        var b = Sample("b", (Building)anchorB.parent);
        Program.Check("same cell and independent networks retain exact map-local members",
            Matches(a, anchorA, batteryA, generator, consumer) && Matches(b, anchorB, batteryB));
        Program.Check("signed trader watts produce original Wd per tick with an active source",
            Near(a.GetProperty("netEnergyGainPerTick").GetDouble(), 180f * CompPower.WattsToWattDaysPerTick) &&
            a.GetProperty("hasActivePowerSource").GetBoolean() && a.GetProperty("hasPowerSource").GetBoolean() &&
            a.GetProperty("members").EnumerateArray().Single(r => r.GetProperty("thingId").GetString() == Id(consumer))
                .GetProperty("powerOutputWatts").GetSingle() == -60f);
        Program.Check("A and B report their own battery's energy and capacity", new[] { a, b }.All(s =>
            s.GetProperty("storedEnergy").GetSingle() == 40f && s.GetProperty("batteryCount").GetInt32() == 1 &&
            s.GetProperty("members").EnumerateArray().Count(r => r.GetProperty("batteryCapacity").ValueKind == JsonValueKind.Number &&
                r.GetProperty("batteryCapacity").GetSingle() == 100f && r.GetProperty("batteryStoredEnergy").GetSingle() == 40f) == 1));
        var otherMap = Sample("otherMap", (Building)otherAnchor.parent);
        Program.Check("different map resolves only its own registration", Matches(otherMap, otherAnchor) &&
            otherMap.GetProperty("mapId").GetString() != a.GetProperty("mapId").GetString());
        Program.Reject("anchor from another map", () => Read(new { mapId = other.GetUniqueLoadID(), anchorThingId = Id(anchorA) }));
        Program.Reject("unknown map", () => Read(new { mapId = "Map_999", anchorThingId = Id(anchorA) }));
        Program.Reject("zero limit", () => Read(new { mapId = map.GetUniqueLoadID(), anchorThingId = Id(anchorA), limit = 0 }));
        Program.Reject("oversize limit", () => Read(new { mapId = map.GetUniqueLoadID(), anchorThingId = Id(anchorA), limit = 1025 }));
        var truncated = Sample("truncated", (Building)anchorA.parent, 1);
        Program.Check("limit retains true cardinality and exposes truncation",
            truncated.GetProperty("totalCount").GetInt32() == 4 && Members(truncated).Length == 1 &&
            truncated.GetProperty("truncated").GetBoolean() && !truncated.GetProperty("complete").GetBoolean());

        var orphan = Conduit(map, 110);
        var noPower = Put(map, 111, "Wall");
        var disconnected = Sample("disconnected", (Building)orphan.parent);
        var unobservable = Sample("unobservable", noPower);
        Program.Check("spawned power component without net differs from missing power component",
            disconnected.GetProperty("status").GetString() == "disconnected" && unobservable.GetProperty("status").GetString() == "unobservable" &&
            disconnected.GetProperty("netEnergyGainPerTick").ValueKind == JsonValueKind.Null);
        Register(map, orphan);
        var zero = Sample("zero", (Building)orphan.parent);
        Program.Check("actual empty supply reports numeric zero", Matches(zero, orphan) &&
            zero.GetProperty("netEnergyGainPerTick").GetDouble() == 0 && zero.GetProperty("storedEnergy").GetDouble() == 0);

        var queue = (IList)Field<PowerNetManager>("delayedActions").GetValue(map.powerNetManager);
        queue.Add(RuntimeHelpers.GetUninitializedObject(queue.GetType().GetGenericArguments().Single()));
        var pending = Sample("pending", (Building)anchorA.parent);
        Program.Check("pending queue suppresses stale network and remains untouched by read",
            queue.Count == 1 && pending.GetProperty("status").GetString() == "rebuildPending" && Members(pending).Length == 0);
        queue.Clear();
        DebugSettings.unlimitedPower = true;
        try
        {
            var debug = Sample("debug", (Building)anchorA.parent);
            Program.Check("unlimitedPower contamination is explicit and reflected in original rate",
                debug.GetProperty("unlimitedPower").GetBoolean() &&
                debug.GetProperty("netEnergyGainPerTick").GetDouble() > a.GetProperty("netEnergyGainPerTick").GetDouble());
        }
        finally { DebugSettings.unlimitedPower = false; }

        Tick(101);
        Set(batteryB, "storedEnergy", 20f);
        var halfA = Sample("halfA", (Building)anchorA.parent);
        var halfB = Sample("halfB", (Building)anchorB.parent);
        Program.Check("only B's stored energy halves", halfA.GetProperty("storedEnergy").GetSingle() == 40 &&
            halfB.GetProperty("storedEnergy").GetSingle() == 20 && Matches(halfA, anchorA, batteryA, generator, consumer));

        var live = map.powerNetManager.AllNetsListForReading;
        live.Remove(netA);
        live.Remove(netB);
        var merged = Register(map, anchorA, anchorB, generator);
        Tick(102);
        var ma = Sample("mergedA", (Building)anchorA.parent);
        var mb = Sample("mergedB", (Building)anchorB.parent);
        Program.Check("rebuilt joint network gives both distinct anchors identical six members",
            Matches(ma, anchorA, anchorB, batteryA, batteryB, generator, consumer) && Members(ma).SequenceEqual(Members(mb)));
        live.Remove(merged);
        Register(map, anchorA, generator);
        netB = Register(map, anchorB);
        Tick(103);
        var sa = Sample("splitA", (Building)anchorA.parent);
        var sb = Sample("splitB", (Building)anchorB.parent);
        Program.Check("split reconstructs separate networks without changing anchor identities",
            Members(sa).SequenceEqual(Members(a)) && Members(sb).SequenceEqual(Members(b)) &&
            ma.GetProperty("gameId").GetString() == a.GetProperty("gameId").GetString());
        live.Remove(netB);
        anchorB.connectChildren.Remove(batteryB);
        batteryB.connectParent = null;
        var replacement = Battery(map, 108);
        Attach(replacement, anchorB);
        Register(map, anchorB);
        var replaced = Sample("replacedB", (Building)anchorB.parent);
        Program.Check("same-Def replacement battery is a different stable ID", Matches(replaced, anchorB, replacement) &&
            !Members(replaced).Contains(Id(batteryB)));

        var multi = Conduit(map, 112);
        var extraTrader = new CompPowerTrader { props = new CompProperties_Power(), parent = multi.parent };
        extraTrader.PowerOutput = -30;
        multi.parent.AllComps.Add(extraTrader);
        Register(map, multi);
        var twoRoles = Sample("multiRole", (Building)multi.parent);
        var row = twoRoles.GetProperty("members")[0];
        Program.Check("separate trader component on a transmitter is registered once under the physical owner",
            extraTrader.PowerNet == null && Matches(twoRoles, multi) && row.GetProperty("powerOutputWatts").GetSingle() == -30f &&
            !row.GetProperty("powerOn").GetBoolean() && twoRoles.GetProperty("netEnergyGainPerTick").GetDouble() == 0);

        Tick(104);
        Set(consumer, "powerOnInt", false);
        var off = Sample("consumerOff", (Building)anchorA.parent);
        var offRow = off.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("thingId").GetString() == Id(consumer));
        Program.Check("disabled load retains signed watts but contributes nothing to net energy gain",
            !offRow.GetProperty("powerOn").GetBoolean() && offRow.GetProperty("powerOutputWatts").GetSingle() == -60f &&
            Matches(off, anchorA, generator, consumer, batteryA) &&
            Near(off.GetProperty("netEnergyGainPerTick").GetDouble(), 240f * CompPower.WattsToWattDaysPerTick));
        Tick(105);
        Set(consumer, "powerOnInt", true);
        var on = Sample("consumerOn", (Building)anchorA.parent);
        Program.Check("enabled load restores original net energy gain with the same stable members",
            Members(on).SequenceEqual(Members(off)) && Near(on.GetProperty("netEnergyGainPerTick").GetDouble(),
                a.GetProperty("netEnergyGainPerTick").GetDouble()));

        var sourceBattery = Battery(map, 113);
        sourceBattery.Props.transmitsPower = true;
        var stunnable = new CompStunnable { parent = sourceBattery.parent };
        stunnable.Initialize(new CompProperties());
        sourceBattery.parent.AllComps.Add(stunnable);
        // 复现 PostSpawnSetup 完成后的原版组件绑定，避免触发完整地图注册。
        Set(sourceBattery, "stunnableComp", stunnable);
        Register(map, sourceBattery);
        var source = (Building)sourceBattery.parent;
        bool Stored(JsonElement s, bool emp, float available) => Matches(s, sourceBattery) &&
            s.GetProperty("members")[0].GetProperty("batteryStunnedByEMP").GetBoolean() == emp &&
            s.GetProperty("members")[0].GetProperty("batteryStoredEnergy").GetSingle() == 40f &&
            s.GetProperty("storedEnergy").GetSingle() == available && s.GetProperty("hasPowerSource").GetBoolean() &&
            s.GetProperty("hasActivePowerSource").GetBoolean() == (available > 0);
        Program.Check("unstunned battery supplies its 40 Wd", Stored(Sample("empBefore", source), false, 40f));
        Set(stunnable.StunHandler, "stunTicksLeft", 12);
        Program.Check("a non-EMP stun does not disable stored power", Stored(Sample("nonEmpStun", source), false, 40f));
        Tick(106);
        Set(stunnable.StunHandler, "stunFromEMP", true);
        Program.Check("EMP excludes stored energy from available supply without erasing the battery",
            Stored(Sample("empActive", source), true, 0f));
        Tick(107);
        stunnable.StunHandler.StopStun();
        Program.Check("original StopStun restores the same battery's available supply",
            Stored(Sample("empCleared", source), false, 40f));

        var manager = other.powerNetManager;
        other.powerNetManager = null;
        var missing = Sample("missingManager", (Building)otherAnchor.parent);
        Program.Check("missing manager makes pending state and measurements unobservable",
            missing.GetProperty("status").GetString() == "unobservable" &&
            missing.GetProperty("pendingActionCount").ValueKind == JsonValueKind.Null &&
            missing.GetProperty("storedEnergy").ValueKind == JsonValueKind.Null);
        other.powerNetManager = manager;

        // 故意破坏登记。读口不能让坏证据看起来像断网、零值或完整集合。
        object Request(CompPower c, int limit = 128) => new { mapId = map.GetUniqueLoadID(), anchorThingId = Id(c), limit };
        var currentB = anchorB.PowerNet;
        currentB.powerComps.Add(extraTrader);
        Program.Reject("registered role cannot also belong to another net", () => Read(Request(multi)));
        currentB.powerComps.Remove(extraTrader);
        currentB.batteryComps.Remove(replacement);
        Program.Reject("missing battery registration invalidates a bounded read", () => Read(Request(anchorB, 1)));
        currentB.batteryComps.Add(replacement);
        anchorB.transNet = null;
        Program.Reject("a lingering physical registration cannot fabricate a disconnected reading", () => Read(Request(anchorB)));
        anchorB.transNet = currentB;
        currentB.connectors.Remove(replacement);
        Program.Reject("child link without reciprocal network registration", () => Read(Request(anchorB)));
        currentB.connectors.Add(replacement);
        var wrongMap = Conduit(other, 202);
        wrongMap.transNet = currentB;
        currentB.transmitters.Add(wrongMap);
        Program.Reject("cross-map physical membership", () => Read(Request(anchorB)));
        currentB.transmitters.Remove(wrongMap);
        wrongMap.transNet = null;
        Set(replacement, "storedEnergy", float.NaN);
        Program.Reject("nonfinite physical measurements", () => Read(Request(anchorB)));
        Set(replacement, "storedEnergy", 40f);
        Conduit(map, 102);
        Program.Reject("two physical entities sharing one anchor load ID", () => Read(Request(anchorB)));
    }
}
