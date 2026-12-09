using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

internal static class ControllerChecks
{
    internal static void Run(Assembly controller, Dictionary<string, JsonElement> samples)
    {
        const string ns = "RimWorldAutoTestHarness.Controller.";
        const string producer = "ReadPowerNetwork";
        var parse = controller.GetType(ns + "Bridge.JsonValue", true).GetMethod("Parse", [typeof(string)]);
        var verify = controller.GetType(ns + "TestPlans.PowerNetworkEvidence", true)
            .GetMethod("Verify", BindingFlags.Static | BindingFlags.NonPublic);
        var ctxType = controller.GetType(ns + "TestPlans.TestPlanContext", true);
        var stepType = controller.GetType(ns + "TestPlans.TestStepModel", true);
        var execute = controller.GetType(ns + "TestPlans.Steps.StepExecutors", true).GetMethod("ExecuteAsync");
        var ctx = Activator.CreateInstance(ctxType);
        var setResult = ctxType.GetMethod("SetResult");

        JsonObject Copy(string name) => JsonNode.Parse(samples[name].GetRawText()).AsObject();
        object Validate(string json, JsonObject request)
        {
            var value = parse.Invoke(null, [json]);
            verify.Invoke(null, [value, (string)request["mapId"], (string)request["anchorThingId"], (int)request["limit"]]);
            return value;
        }
        void Register(string name, JsonObject data) =>
            setResult.Invoke(ctx, [name, Validate(data.ToJsonString(), data), producer]);
        object Execute(XElement xml)
        {
            var step = Activator.CreateInstance(stepType);
            stepType.GetField("ElementName").SetValue(step, xml.Name.LocalName);
            stepType.GetField("Attributes").SetValue(step, xml.Attributes().ToDictionary(a => a.Name.LocalName, a => a.Value));
            return ((Task<object>)execute.Invoke(null, [null, ctx, step, CancellationToken.None])).GetAwaiter().GetResult();
        }
        object Relation(string left, string right, string relation) => Execute(new XElement("AssertPowerNetworkRelation",
            new XAttribute("left", "$" + left), new XAttribute("right", "$" + right), new XAttribute("relation", relation)));
        object Range(string actual, string min, string max) => Execute(new XElement("AssertNumberInRange",
            new XAttribute("actual", "$" + actual), new XAttribute("min", min), new XAttribute("max", max)));
        object Domain(string before, string after) => Execute(new XElement("AssertSnapshotDomain",
            new XAttribute("before", "$" + before), new XAttribute("after", "$" + after)));
        object CleanSupply(string name) => Execute(new XElement("AssertFalse", new XAttribute("value", "$" + name + ".unlimitedPower")));
        void ExpectStepError(string label, string kind, Action action)
        {
            try { action(); }
            catch (Exception error)
            {
                while (error is TargetInvocationException && error.InnerException != null) error = error.InnerException;
                if (error.GetType().Name != "TestPlanException") throw;
                Program.Check(label, error.GetType().GetProperty("Kind").GetValue(error)?.ToString() == kind);
                return;
            }
            throw new InvalidOperationException("Unexpected success: " + label);
        }

        foreach (var name in samples.Keys)
            Register(name, Copy(name));
        Program.Check("Controller accepts native samples covering all four observation states",
            samples.Values.Select(row => row.GetProperty("status").GetString()).ToHashSet(StringComparer.Ordinal)
                .SetEquals(["connected", "disconnected", "unobservable", "rebuildPending"]));
        Program.Check("separate anchors have disjoint stable membership", Relation("a", "b", "separate") != null);
        ExpectStepError("separate anchors cannot prove same net", "AssertionFailed", () => Relation("a", "b", "same"));
        Program.Check("joined anchors have the same complete membership", Relation("mergedA", "mergedB", "same") != null);
        ExpectStepError("joined anchors cannot prove separate nets", "AssertionFailed", () => Relation("mergedB", "mergedA", "separate"));
        Program.Check("split anchors have disjoint membership again", Relation("splitA", "splitB", "separate") != null);
        Program.Reject("one anchor cannot corroborate itself", () => Relation("a", "a", "same"));
        Program.Reject("another map cannot prove separated networks", () => Relation("a", "otherMap", "separate"));
        foreach (var name in new[] { "pending", "unobservable", "disconnected", "truncated" })
            Program.Reject(name + " is insufficient for a topology verdict", () => Relation("b", name, "separate"));

        // 下列反例各只更换一个比较条件；其它字段仍通过读口的结构校验。
        foreach (var field in new[] { "gameId", "gameTick" })
        {
            var changed = Copy("b");
            if (field == "gameId") changed[field] = Guid.NewGuid().ToString("N");
            else changed[field] = (int)changed[field] + 1;
            Register("changed", changed);
            Program.Reject("matching scope requires " + field, () => Relation("a", "changed", "separate"));
        }
        var overlap = Copy("mergedB");
        var members = overlap["members"].AsArray();
        var changedRow = members.First(row => (string)row["thingId"] != (string)overlap["anchorThingId"]);
        changedRow["thingId"] = (string)changedRow["thingId"] + "9";
        overlap["members"] = new JsonArray(members.OrderBy(row => (string)row["thingId"], StringComparer.Ordinal)
            .Select(row => row.DeepClone()).ToArray());
        Register("overlap", overlap);
        ExpectStepError("partial overlap cannot prove same net", "StepError", () => Relation("mergedA", "overlap", "same"));
        ExpectStepError("partial overlap cannot prove separate nets", "StepError", () => Relation("mergedA", "overlap", "separate"));
        setResult.Invoke(ctx, ["copy", parse.Invoke(null, [samples["a"].GetRawText()]), null]);
        Program.Reject("a JSON copy with no read origin cannot prove topology", () => Relation("copy", "b", "separate"));

        Program.Check("observed supply is free of unlimitedPower", CleanSupply("a") != null);
        Program.Reject("debug supply fails clean supply precondition", () => CleanSupply("debug"));
        Program.Check("snapshot domain verifies each physical anchor across ticks",
            Domain("a", "halfA") != null && Domain("b", "halfB") != null);
        ExpectStepError("snapshot domain rejects a different physical anchor", "AssertionFailed", () => Domain("a", "halfB"));
        Program.Check("E06 keeps A's original stored energy", Range("halfA.storedEnergy", "$a.storedEnergy", "$a.storedEnergy") != null);
        string half = (samples["b"].GetProperty("storedEnergy").GetDouble() / 2).ToString("R", CultureInfo.InvariantCulture);
        Program.Check("E06 verifies half of B's original stored energy", Range("halfB.storedEnergy", half, half) != null);
        Program.Reject("E06 detects the reduction on B", () => Range("halfB.storedEnergy", "$b.storedEnergy", "$b.storedEnergy"));
        Program.Check("E06 accepts observed net zero", Range("zero.netEnergyGainPerTick", "0", "0") != null);
        Program.Reject("E06 cannot turn unavailable energy into zero", () => Range("disconnected.netEnergyGainPerTick", "0", "0"));

        void RejectChange(string name, string key, Action<JsonObject> change)
        {
            var altered = Copy(key);
            change(altered);
            Program.Reject(name, () => Validate(altered.ToJsonString(), Copy(key)));
        }
        RejectChange("wrong requested anchor", "a", row => row["anchorThingId"] = samples["b"].GetProperty("anchorThingId").GetString());
        RejectChange("wrong requested map", "a", row => row["mapId"] = "Map_99999");
        RejectChange("wrong response limit", "a", row => row["limit"] = 1);
        RejectChange("unlabelled power", "a", row => row.Remove("powerUnit"));
        RejectChange("rate expressed in wrong units", "a", row => row["energyRateUnit"] = "W");
        RejectChange("missing member row", "a", row => row["members"].AsArray().RemoveAt(0));
        RejectChange("duplicate member id", "a", row => row["members"][1]["thingId"] = (string)row["members"][0]["thingId"]);
        RejectChange("a Def name cannot stand in for a member identity", "a",
            row => row["members"][0]["thingId"] = (string)row["members"][0]["defName"]);
        RejectChange("reported available storage disagrees with one observed battery", "a",
            row => row["storedEnergy"] = (double)row["storedEnergy"] + 10);
        RejectChange("missing member power flag", "a", row => row["members"][0].AsObject().Remove("powerOn"));
        RejectChange("pending observation cannot carry zero storage", "pending", row => row["storedEnergy"] = 0);
        RejectChange("non-numeric rate", "a", row => row["netEnergyGainPerTick"] = "0");
        string json = samples["a"].GetRawText().TrimStart();
        Program.Reject("duplicate status is ambiguous", () => Validate("{\"status\":\"connected\"," + json.Substring(1), Copy("a")));
        foreach (var (map, anchor, limit) in new[]
        {
            ("17", "$a.anchorThingId", "128"), ("$a.mapId", "Battery", "128"),
            ("$a.mapId", "$a.anchorThingId", "0"), ("$a.mapId", "$a.anchorThingId", "1025")
        })
        {
            var read = new XElement("ReadPowerNetwork", new XAttribute("mapId", map),
                new XAttribute("anchorThingId", anchor), new XAttribute("limit", limit));
            ExpectStepError("read executor rejects invalid selector or limit before transport: " + read, "StepError", () => Execute(read));
        }
    }
}
