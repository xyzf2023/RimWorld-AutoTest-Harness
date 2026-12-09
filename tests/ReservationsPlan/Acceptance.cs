using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using RimWorldAutoTestHarness.Controller.TestPlans;
using RimWorldAutoTestHarness.Controller.TestPlans.Steps;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;

namespace ReservationsPlan;

internal static class Acceptance
{
    private static readonly JsonArray Checks = new();
    private static string output;

    private static void Main(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("Expected reader JSON and a new output directory.");
        output = Path.GetFullPath(args[1]);
        if (Directory.Exists(output)) throw new IOException("Output directory already exists: " + output);
        Directory.CreateDirectory(output);
        string path = Path.GetFullPath(args[0]);
        var reader = JsonValue.Parse(File.ReadAllText(path)).AsObject();
        if (GetBool(reader, "gameStarted") != false || !reader.TryGet("error", out var error) || !error.IsNull)
            throw new InvalidDataException("Expected a completed offline reader report.");
        var captures = GetObject(reader, "samples");
        var first = GetObject(captures, "firstOwner");
        var second = GetObject(captures, "secondOwner");
        var empty = GetObject(captures, "empty");
        var cell = GetObject(captures, "cell");
        var row = Row(first);
        string pawn = GetString(row, "claimantId"), other = GetString(Row(second), "claimantId");
        if (pawn == other || GetString(GetObject(first, "target"), "thingId") != GetString(GetObject(second, "target"), "thingId"))
            throw new InvalidDataException("Expected different owners of the same Thing.");

        Case("ownership_changes", "PASS",
            Read(first, "before"), Match("before", 1, pawn, "selected"), Match("before", 0, other),
            Read(second, "later"), Match("later", 0, pawn, job: "$selected.first.jobId"),
            Match("later", 1, other, job: GetInt(Row(second), "jobId").Value.ToString()));
        var quantity = Match("held", 1, pawn);
        quantity.SetAttributeValue("stackCount", GetInt(row, "stackCount"));
        quantity.SetAttributeValue("maxPawns", GetInt(row, "maxPawns"));
        Case("quantity", "PASS", Read(first), quantity);
        Case("unreserved", "PASS", Read(empty), Match("held", 0));
        Case("cell", "PASS", Read(cell), Match("held", GetInt(cell, "totalCount").Value));
        Case("wrong_owner", "AssertionFailed", Read(first), Match("held", 1, other));
        var wrongQuantity = new XElement(quantity);
        wrongQuantity.SetAttributeValue("stackCount", GetInt(row, "stackCount").Value == 1 ? 2 : 1);
        Case("wrong_quantity", "AssertionFailed", Read(first), wrongQuantity);
        Case("another_target_cannot_prove_release", "TestPlanStepError", Read(first), Match("held", 1, pawn, "found"),
            Read(cell, "later"), Match("later", 0, pawn, job: "$found.first.jobId"));
        Case("unsigned_job_id", "TestPlanStepError", Read(first), Match("held", 0, pawn, job: "$held.totalCount"));
        var changedMap = Copy(cell);
        Set(changedMap, "mapId", "Map_9876");
        Set(GetObject(changedMap, "target"), "mapId", "Map_9876");
        if (GetInt(cell, "totalCount") > 0)
            Case("same_cell_on_another_map", "TestPlanStepError", Read(cell), Match("held", GetInt(cell, "totalCount").Value, result: "found"),
                Read(changedMap, "later"), Match("later", 0, job: "$found.first.jobId"));
        var changedLayer = Copy(second);
        Set(changedLayer, "layer", "OtherLayer");
        Set(Row(changedLayer), "layer", "OtherLayer");
        Case("same_thing_on_another_layer", "TestPlanStepError", Read(first), Match("held", 1, pawn, "found"),
            Read(changedLayer, "later"), Match("later", 0, job: "$found.first.jobId"));
        Case("partial_rows_cannot_prove_absence", "TestPlanStepError", Read(GetObject(captures, "truncated")), Match("held", 0, other));
        var shared = GetObject(captures, "partial");
        Case("shared_stack", "PASS", Read(shared), Match("held", 2), Match("held", 1, pawn), Match("held", 1, other));

        Case("n01_job", "PASS", BeginJob(first, pawn), Read(first),
            Match("held", 1, pawn, job: "$jobs.baseline.job.jobId"));
        Case("n01_wrong_pawn", "TestPlanStepError", BeginJob(first, other), Read(first),
            Match("held", 0, pawn, job: "$jobs.baseline.job.jobId"));
        Case("n01_wrong_game", "TestPlanStepError", BeginJob(first, pawn, Guid.NewGuid().ToString("N")), Read(first),
            Match("held", 0, pawn, job: "$jobs.baseline.job.jobId"));

        void Damaged(string name, Action<JsonObject> change) =>
            Case(name, "SemanticVerificationFailed", Read(first, change: change), Match("held", 0));
        Damaged("missing_rows", s => s.Remove("entries"));
        Damaged("invalid_game_identity", s => Set(s, "gameId", "invalid"));
        Damaged("row_count_mismatch", s => Set(s, "totalCount", 0));
        Damaged("wrong_map", s => Set(s, "mapId", "Map_9876"));
        Damaged("wrong_thing", s => Set(GetObject(s, "target"), "thingId", "Other_9876"));
        Damaged("wrong_layer", s => Set(s, "layer", "OtherLayer"));
        Damaged("row_from_another_layer", s => Set(Row(s), "layer", "OtherLayer"));
        Damaged("missing_owner", s => Row(s).Remove("claimantId"));
        Damaged("missing_job", s => Row(s).Remove("jobId"));
        Damaged("inconsistent_coverage", s => Set(s, "complete", false));
        Damaged("can_reserve_only", s => { s.Remove("entries"); s.Add("canReserve", true); });
        foreach (string attributes in new[] { "thingId='A' x='1' z='2'", "x='1'", "thingId='A' limit='0'", "thingId='A' limit='1025'" })
            Case("invalid_xml_" + Checks.Count, "TestPlanValidationError",
                XElement.Parse("<ReadReservations mapId='Map_1' " + attributes + " result='held'/>"));
        var report = new JsonObject();
        report.Add("scope", "production XML parser, validator, registered executors, context and result summary with in-process native receipt replay");
        report.Add("readerEvidence", path);
        report.Add("gameStarted", false);
        report.Add("checks", Checks);
        report.Add("passed", Checks.Count);
        File.WriteAllText(Path.Combine(output, "summary.json"), report.ToJsonString());
        Console.WriteLine("Reservations XML " + Checks.Count + " checks passed. " + output);
    }

    private static XElement Read(JsonObject sample, string result = "held", Action<JsonObject> change = null)
    {
        var target = GetObject(sample, "target");
        var request = new JsonObject();
        request.Add("mapId", GetString(sample, "mapId"));
        request.Add("limit", GetInt(sample, "limit").Value);
        if (GetString(sample, "layer") is string layer) request.Add("layer", layer);
        if (GetString(target, "kind") == "thing") request.Add("thingId", GetString(target, "thingId"));
        else
        {
            request.Add("x", GetInt(target, "x").Value);
            request.Add("z", GetInt(target, "z").Value);
        }
        var reply = Copy(sample);
        change?.Invoke(reply);
        PlanNativeTool.Replay("rimautotest/read_reservations", request, reply);
        return new XElement("ReadReservations", new XAttribute("result", result),
            request.Members.Select(f => new XAttribute(f.Key, f.Value.IsString ? f.Value.AsString() : f.Value.ToJsonString())));
    }

    // 此夹具只提供 N01 起点的回执；作业 ID 仍由正式 N01 步骤登记后供 N02 引用。
    private static XElement BeginJob(JsonObject sample, string pawn, string game = null)
    {
        var job = new JsonObject();
        job.Add("jobId", GetInt(Row(sample), "jobId").Value);
        job.Add("jobDef", GetString(Row(sample), "jobDef"));
        foreach (string slot in new[] { "targetA", "targetB", "targetC" }) job.Add(slot, GetObject(sample, "target"));
        int tick = GetInt(sample, "gameTick").Value;
        var boundary = new JsonObject();
        boundary.Add("gameTick", tick);
        boundary.Add("pawnId", pawn);
        boundary.Add("mapId", GetString(sample, "mapId"));
        boundary.Add("job", job);
        boundary.Add("gameId", game ?? GetString(sample, "gameId"));
        var cursor = new JsonObject();
        cursor.Add("epoch", "fixture");
        cursor.Add("sequence", 0);
        cursor.Add("ticksGame", tick);
        var reply = JsonValue.Parse("{\"success\":true,\"count\":0,\"events\":[],\"complete\":true,\"truncated\":false,\"samplingGap\":false,\"beforeBaselineKnown\":false,\"issue\":null}").AsObject();
        reply.Add("after", cursor);
        reply.Add("cursor", cursor);
        reply.Add("baseline", boundary);
        reply.Add("endpoint", boundary);
        var request = new JsonObject();
        request.Add("pawnId", pawn);
        PlanNativeTool.Replay("rimautotest/begin_pawn_jobs", request, reply);
        return new XElement("BeginPawnJobs", new XAttribute("pawnId", pawn), new XAttribute("result", "jobs"));
    }

    private static XElement Match(string actual, int expected, string pawn = null, string result = null, string job = null)
    {
        var step = new XElement("AssertReservation", new XAttribute("actual", "$" + actual), new XAttribute("expectedCount", expected));
        step.SetAttributeValue("claimantId", pawn);
        step.SetAttributeValue("jobId", job);
        step.SetAttributeValue("result", result);
        return step;
    }

    private static JsonObject Row(JsonObject sample)
    {
        if (!sample.TryGet("entries", out var entries) || entries.AsArray().Count != 1)
            throw new InvalidDataException("Expected exactly one captured reservation row.");
        return entries.AsArray()[0].AsObject();
    }

    private static void Set(JsonObject obj, string field, object value)
    {
        obj.Remove(field);
        obj.Add(field, JsonValue.FromObject(value));
    }

    private static JsonObject Copy(JsonObject sample) => JsonValue.Parse(sample.ToJsonString()).AsObject();

    private static void Case(string name, string expected, params XElement[] steps)
    {
        string path = Path.Combine(output, name + ".xml");
        new XElement("TestPlan", new XAttribute("version", 1),
            new XElement("TestCase", new XAttribute("id", name), new XElement("Act", steps))).Save(path);
        string status = "PASS", message = null;
        try
        {
            var plan = TestPlanParser.Parse(path);
            TestPlanValidator.Validate(plan);
            var context = new TestPlanContext();
            foreach (var step in plan.Cases.Single().Act)
            {
                object value = StepExecutors.ExecuteAsync(null, context, step, CancellationToken.None).GetAwaiter().GetResult();
                if (step.Attributes.TryGetValue("result", out string key)) context.SetResult(key, value, step.ElementName);
                var summary = TestPlanResultSummary.Build(value, step.ElementName);
                if (step.ElementName == "ReadReservations" || step.ElementName == "AssertReservation")
                    foreach (var field in ((JsonObject)value).Members)
                        if (!summary.TryGet(field.Key, out var stored) || field.Value.ToJsonString() != stored.ToJsonString())
                            throw new InvalidDataException("Missing result summary field " + field.Key + " in " + step.ElementName);
            }
        }
        catch (TestPlanException ex) { status = ex.ErrorKindName; message = ex.Message; }
        catch (SemanticException ex) { status = ex.Kind.ToString(); message = ex.Message; }
        if (PlanNativeTool.Pending != 0 || status != expected)
            throw new InvalidDataException(name + " expected " + expected + ", got " + status +
                " (" + message + "), pending native calls " + PlanNativeTool.Pending);
        var check = new JsonObject();
        check.Add("case", name);
        check.Add("outcome", status);
        Checks.Add(check);
    }
}
