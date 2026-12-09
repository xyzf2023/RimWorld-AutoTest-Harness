using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

internal static class ControllerChecks
{
    internal static void Run(Assembly controller, long successId)
    {
        const string ns = "RimWorldAutoTestHarness.Controller.";
        const string producer = "ReadQueuedIncidents";
        var evidence = controller.GetType(ns + "TestPlans.QueuedIncidentEvidence", true);
        var domainType = controller.GetType(ns + "TestPlans.SnapshotComparisonDomain", true);
        var domain = Activator.CreateInstance(domainType, true);
        var parse = controller.GetType(ns + "Bridge.JsonValue", true).GetMethod("Parse", [typeof(string)]);
        object Parse(string json) => parse.Invoke(null, [json]);
        object Checked(string label)
        {
            var row = Program.Samples[label];
            var value = Parse(row.GetRawText());
            Call("ValidateRead", value, row.GetProperty("target").GetString(), row.GetProperty("incidentDef").GetString(), row.GetProperty("limit").GetInt32());
            Domain("RecordSample", producer, value);
            return value;
        }
        object Call(string name, params object[] args) =>
            evidence.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, args);
        object Domain(string name, params object[] args) =>
            domainType.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(domain, args);
        object Verify(object first, object last, string mode = "strictSameGame", object load = null) =>
            Domain("Verify", first, last, mode, load);
        int Outcomes(object start, object end, string kind, long? id = null, bool? retry = null) =>
            (int)Call("CountOutcomes", start, end, kind, id, retry);
        var missing = Checked("withoutHook");
        var scheduled = Checked("scheduled");
        var other = Checked("otherMap");
        var truncated = Checked("truncated");
        var due = Checked("dueBeforeTick");
        var attempts = Checked("firstAttempts");
        var expired = Checked("expired");
        var retried = Checked("retried");
        var queued = Checked("queuedBeforeClear");
        var cleared = Checked("cleared");
        var saved = Checked("beforeFile");
        Program.Check("scheduled and due-only endpoints have equal persisted multisets", Verify(scheduled, due) != null &&
            Call("AssertEqual", scheduled, due) == null);
        Program.Check("count matching preserves both same-key instances", (int)Call("CountMatching", due, 100, 1000, false, true) == 2);
        Program.Check("actual interval separates attempts, retry, expiry, rejection and consumption",
            Outcomes(due, attempts, "attempted") == 4 && Outcomes(due, attempts, "successfullyConsumed") == 1 &&
            Outcomes(due, attempts, "rejectedRemoved") == 1 && Outcomes(due, attempts, "retainedForRetry") == 2 &&
            Outcomes(attempts, expired, "expiredRemoved") == 1 && Outcomes(expired, retried, "successfullyConsumed", successId, true) == 1 &&
            Outcomes(expired, retried, "successfullyConsumed", successId, false) == 0);
        Program.Check("due clock and manual disappearance cannot certify consumption",
            Outcomes(scheduled, due, "successfullyConsumed") == 0 && Outcomes(queued, cleared, "successfullyConsumed") == 0);
        Program.Reject("hook unavailable refuses even exact zero", () => Outcomes(missing, due, "successfullyConsumed"));
        Program.Reject("unknown instance cannot assert zero", () => Outcomes(due, attempts, "rejected", long.MaxValue));
        Program.Reject("truncated rows cannot assert zero", () => Call("CountMatching", truncated, 100, null, true, true));
        Program.Reject("scope mismatch", () => Verify(scheduled, other));
        Program.Reject("out of order", () => Verify(attempts, scheduled));
        Program.Reject("foreign scope selector on read", () => Call("ValidateRead", scheduled, "Map_21", "Flashstorm", 128));
        Program.Reject("observation from another producer (letter) cannot establish queue equality", () =>
        {
            var copy = Parse(Program.Samples["scheduled"].GetRawText());
            Domain("RecordSample", "ReadLetters", copy);
            Verify(copy, due);
        });
        var corrupt = JsonNode.Parse(Program.Samples["scheduled"].GetRawText());
        corrupt["entries"][0]["multiplicity"] = 111;
        Program.Reject("tampered same-key multiplicity", () => Call("ValidateRead", Parse(corrupt.ToJsonString()), "Map_17", "Flashstorm", 128));
        corrupt = JsonNode.Parse(Program.Samples["dueBeforeTick"].GetRawText());
        corrupt["letters"] = JsonSerializer.SerializeToNode(new[] { new { incidentDef = "Flashstorm", gameTick = 100, target = "Map_17" } });
        Program.Check("associated letter at the due tick cannot certify consumption",
            Outcomes(scheduled, Parse(corrupt.ToJsonString()), "successfullyConsumed") == 0);
        corrupt = JsonNode.Parse(Program.Samples["retried"].GetRawText());
        corrupt["execution"]["discardedThrough"] = Program.Samples["expired"].GetProperty("execution").GetProperty("through").GetInt64() + 1;
        Program.Reject("missing interval cannot assert zero", () => Outcomes(expired, Parse(corrupt.ToJsonString()), "rejected"));
        string oldId = Program.Samples["beforeFile"].GetProperty("gameId").GetString();
        string newId = Program.Samples["restoredFromFixtureFile"].GetProperty("gameId").GetString();
        object Json(object value) => Parse(JsonSerializer.Serialize(value));
        var single = new object[] { due, attempts, "retainedForRetry", successId, false, null, null };
        Program.Check("production matcher returns its unique retained event", (int)Call("MatchOutcomes", single) == 1 && single[6] != null);
        var jsonText = (string)single[6].GetType().GetMethod("ToJsonString", Type.EmptyTypes).Invoke(single[6], null);
        var associated = JsonNode.Parse(jsonText);
        var match = Json(new { @event = associated, matchedCount = 1, passed = true });
        Domain("RecordQueuedIncidentMatch", match, attempts);
        var resolved = (long)Domain("ResolveQueuedIncidentMatch", match, expired);
        Program.Check("issued instance reference follows the same rejected row to its successful retry",
            Outcomes(expired, retried, "successfullyConsumed", resolved, true) == 1);
        Program.Reject("future instance reference cannot identify an earlier endpoint", () => Domain("ResolveQueuedIncidentMatch", match, scheduled));
        Program.Reject("copied instance reference has no origin", () => Domain("ResolveQueuedIncidentMatch", Json(new { @event = associated }), expired));
        var save = Json(new { receipt = new { gameId = oldId, ticksGame = Program.Samples["beforeFile"].GetProperty("gameTick").GetInt32(), saveOperationId = "fixture-save" } });
        var output = new object[] { "receipt", null };
        save.GetType().GetMethod("TryGet").Invoke(save, output);
        Domain("RecordSave", save);
        Domain("BeginLoad");
        var load = Json(new { receipt = new { previousGameId = oldId, operationId = "fixture-load" },
            finalSample = new { gameId = newId, ticksGame = 1000 } });
        Domain("RecordLoad", output[1], load);
        var loaded = Checked("restoredFromFixtureFile");
        Program.Reject("similar rows in different Games refuse same-Game comparisons", () => Verify(saved, loaded));
        Program.Reject("reload without registered receipt", () => Verify(saved, loaded, "verifiedReload"));
        Program.Check("synthetic registered receipt authorizes persisted multiset comparison across file reconstruction",
            Verify(saved, loaded, "verifiedReload", load) != null && Call("AssertEqual", saved, loaded) == null);

        var ctxType = controller.GetType(ns + "TestPlans.TestPlanContext", true);
        var context = Activator.CreateInstance(ctxType);
        var stepType = controller.GetType(ns + "TestPlans.TestStepModel", true);
        var execute = controller.GetType(ns + "TestPlans.Steps.StepExecutors", true).GetMethod("ExecuteAsync");
        void Assign(string name, object value, string type) => ctxType.GetMethod("SetResult").Invoke(context, [name, value, type]);
        foreach (var key in new[] { "dueBeforeTick", "firstAttempts", "expired", "retried", "wrongTargetStart", "wrongTargetEnd" })
            Assign(key, Parse(Program.Samples[key].GetRawText()), producer);
        object Execute(XElement element)
        {
            var step = Activator.CreateInstance(stepType);
            stepType.GetField("ElementName").SetValue(step, element.Name.LocalName);
            stepType.GetField("Attributes").SetValue(step, element.Attributes().ToDictionary(a => a.Name.LocalName, a => a.Value));
            return ((Task<object>)execute.Invoke(null, [null, context, step, CancellationToken.None])).GetAwaiter().GetResult();
        }
        var matchStep = XElement.Parse("<AssertQueuedIncidentOutcome before='$dueBeforeTick' after='$firstAttempts' outcome='retainedForRetry' expectedCount='1'/>");
        matchStep.SetAttributeValue("instanceId", successId);
        var result = Execute(matchStep);
        Assign("retrySource", result, matchStep.Name.LocalName);
        var later = XElement.Parse("<AssertQueuedIncidentOutcome before='$expired' after='$retried' outcome='successfullyConsumed' expectedCount='1' instanceFrom='$retrySource' wasRetry='true'/>");
        Program.Check("registered XML outcome executor follows its issued instance reference", Execute(later) != null);
        later.SetAttributeValue("before", "$wrongTargetStart");
        later.SetAttributeValue("after", "$wrongTargetEnd");
        later.SetAttributeValue("expectedCount", "0");
        Program.Reject("registered XML outcome executor refuses cross-target instanceFrom even for expected zero", () => Execute(later));
    }
}
