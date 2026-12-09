using System;
using System.IO;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using RimWorldAutoTestHarness.Controller.TestPlans;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;
using static BillsPlan.Acceptance;

namespace BillsPlan;

// 合成存读档边界回执，由与生产步骤相同的回执验证器核验。样本来自离线 Core 报告。
internal static class ScenarioFixture
{
    internal static void Save(TestPlanContext ctx, TestStepModel step, JsonObject sample)
    {
        if (!ctx.ResolveBool(step.Attributes["captureReceipt"], "captureReceipt"))
            throw new InvalidDataException("跨档示例需保存回执。");
        string saveId = Guid.NewGuid().ToString("N");
        string name = ctx.ResolveString(step.Attributes["name"]);
        var fields = Obj(("operationId", saveId), ("saveOperationId", saveId), ("runId", "n13-offline"),
            ("processId", 1713), ("processStartUtc", "2026-11-20T08:00:00.0000000Z"),
            ("saveName", name), ("byteEvidence", "writtenSave"), ("sha256", new string('A', 64)),
            ("gameId", GetString(sample, "gameId")), ("mapId", GetString(sample, "mapId")), ("ticksGame", GetInt(sample, "gameTick")));
        var saved = ScenarioReceipt.VerifySaveReply(Obj(("success", true), ("receipt", fields)), name, saveId);
        var output = Obj(("receipt", saved));
        ctx.SnapshotDomain.RecordSave(output);
        ctx.SetResult(step.Attributes["result"], output, step.ElementName);
    }

    internal static void Load(TestPlanContext ctx, TestStepModel step, JsonObject sample)
    {
        var saved = (JsonObject)ctx.ResolveValue(step.Attributes["expectedReceipt"]);
        string name = ctx.ResolveString(step.Attributes["name"]);
        ScenarioReceipt.VerifyExpectedSave(saved, name);
        ctx.SnapshotDomain.BeginLoad();
        string operation = Guid.NewGuid().ToString("N");
        string game = GetString(sample, "gameId"), map = GetString(sample, "mapId");
        int tick = GetInt(sample, "gameTick").Value;
        var fields = JsonValue.Parse(saved.ToJsonString()).AsObject();
        Set(fields, "operationId", operation);
        Set(fields, "byteEvidence", "lockedScribeInput");
        Set(fields, "gameId", game);
        fields.Add("previousGameId", GetString(saved, "gameId"));
        fields.Add("callbackGameId", game);
        fields.Add("callbackMapId", map);
        fields.Add("callbackTicksGame", tick);
        var loaded = ScenarioReceipt.VerifyLoadReply(Obj(("success", true), ("receipt", fields)), saved, operation);
        var state = Obj(("gameId", game), ("currentMapId", map), ("paused", true), ("playable", true));
        var final = ScenarioReceipt.VerifyCurrentGame(loaded, Obj(("ticksGame", tick), ("state", state)));
        var output = Obj(("receipt", loaded), ("finalSample", final), ("verified", true));
        ctx.SnapshotDomain.RecordLoad(saved, output);
        ctx.SetResult(step.Attributes["result"], output, step.ElementName);
    }
}
