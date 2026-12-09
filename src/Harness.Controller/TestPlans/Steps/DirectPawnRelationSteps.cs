using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;
using static RimWorldAutoTestHarness.Controller.Semantics.SemanticJson;
using Entry = (string Pawn, string Other, string Def, string Direction, int StartTicks, bool Reflexive);

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps;

internal static class DirectPawnRelationSteps
{
    private const int MaxLimit = 1024;

    internal static void Register(TestPlanStepRegistry registry)
    {
        registry.RegisterExecutable(new PlanStepSpec("ReadDirectPawnRelations", TestPlanStepKind.Executable, TestPlanResultPolicy.Required)
            .Required("pawnId", PlanAttrType.PawnOrRef).Optional("otherPawnId", PlanAttrType.PawnOrRef)
            .Optional("defName", PlanAttrType.LiteralOrRef).Optional("limit", PlanAttrType.IntOrRef)
            .WithValidation(ValidateRead).WithSingleGameRequest().WithMutation(StepMutationMetadata.PureRead), Read);
        registry.RegisterExecutable(new PlanStepSpec("AssertDirectPawnRelations", TestPlanStepKind.Executable, TestPlanResultPolicy.Optional)
            .Required("actual", PlanAttrType.ValueOrRef).Required("expected", PlanAttrType.ValueOrRef)
            .WithValidation(ValidateAssert).WithMutation(StepMutationMetadata.PureRead), AssertSet);
    }

    private static bool ExactDef(string value) => !string.IsNullOrWhiteSpace(value) && value == value.Trim();

    private static void ValidateRead(TestPlanStepValidationContext validation, TestStepModel step)
    {
        foreach (string key in new[] { "pawnId", "otherPawnId" })
            if (step.Attributes.TryGetValue(key, out var id) && !id.StartsWith("$", StringComparison.Ordinal) &&
                !WorldPawnMembershipTestPlanStep.ValidPawnId(id))
                validation.Error("<ReadDirectPawnRelations " + key + "> 需要 Pawn 的精确 Thing 加载标识。");
        if (step.Attributes.TryGetValue("defName", out var def) && !ExactDef(def))
            validation.Error("<ReadDirectPawnRelations defName> 需要精确的关系 Def 名。");
        if (step.Attributes.TryGetValue("limit", out var raw) && TestPlanValidator.TryParseInt(raw, out long limit) &&
            (limit < 1 || limit > MaxLimit))
            validation.Error("<ReadDirectPawnRelations limit> 需要 1 至 1024。");
    }

    private static void ValidateAssert(TestPlanStepValidationContext validation, TestStepModel step)
    {
        if (step.Attributes.TryGetValue("actual", out var actual) && !actual.StartsWith("$", StringComparison.Ordinal))
            validation.Error("<AssertDirectPawnRelations actual> 需要当前用例的读取结果引用。");
        if (!step.Attributes.TryGetValue("expected", out var expected)) return;
        if (expected.StartsWith("$", StringComparison.Ordinal))
        {
            if (!IsEntriesReference(expected))
                validation.Error("<AssertDirectPawnRelations expected> 需要行数组或较早采样的 $变量.entries。");
            return;
        }
        try
        {
            if (!(JsonValue.Parse(expected, 4) is JsonArray rows) || rows.Count > MaxLimit)
                validation.Error("<AssertDirectPawnRelations expected> 需要最多 1024 行的数组。");
        }
        catch (FormatException ex) { validation.Error(ex.Message); }
    }

    private static bool IsEntriesReference(string raw) =>
        raw.EndsWith(".entries", StringComparison.Ordinal) && raw.IndexOf('.') == raw.Length - ".entries".Length;

    private static async Task<object> Read(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        string pawn = context.ResolvePawnId(step.Attributes["pawnId"]);
        string other = step.Attributes.TryGetValue("otherPawnId", out var rawOther) ? context.ResolvePawnId(rawOther) : null;
        string def = null;
        if (step.Attributes.TryGetValue("defName", out var rawDef))
            def = rawDef.StartsWith("$", StringComparison.Ordinal) ? context.ResolveValue(rawDef) as string : rawDef;
        int limit = step.Attributes.TryGetValue("limit", out var rawLimit) ? context.ResolveInt(rawLimit, "limit") : 128;
        if (!WorldPawnMembershipTestPlanStep.ValidPawnId(pawn) ||
            (rawOther != null && (!WorldPawnMembershipTestPlanStep.ValidPawnId(other) || pawn == other)) ||
            (rawDef != null && !ExactDef(def)) || limit < 1 || limit > MaxLimit)
            throw new TestPlanException(TestPlanErrorKind.StepError, "直接关系采样的选择器或扫描预算无效。");

        var args = new JsonObject();
        args.Add("pawnId", pawn);
        if (other != null) args.Add("otherPawnId", other);
        if (def != null) args.Add("defName", def);
        args.Add("limit", limit);
        var sample = await PlanNativeTool.CallAsync(runtime, "rimautotest/read_direct_pawn_relations", args, ct);
        Verify(sample, pawn, other, def, limit);
        return sample;
    }

    private static void Verify(JsonObject sample, string pawn, string other, string def, int limit)
    {
        bool Echo(string key, string selector) => sample.TryGet(key, out var value) &&
            (selector == null ? value.IsNull : value.IsString && value.AsString() == selector);
        string map = GetString(sample, "mapId");
        string game = GetString(sample, "gameId");
        if (sample == null || sample.FirstDuplicateName() != null || GetBool(sample, "success") != true ||
            GetBool(sample, "readOnly") != true || game?.Length != 32 || !Guid.TryParseExact(game, "N", out var guid) ||
            guid == Guid.Empty || !(GetInt(sample, "gameTick") >= 0) ||
            map == null || !map.StartsWith("Map_", StringComparison.Ordinal) ||
            !int.TryParse(map.Substring(4), NumberStyles.None, CultureInfo.InvariantCulture, out int id) ||
            map != "Map_" + id.ToString(CultureInfo.InvariantCulture) ||
            GetString(sample, "pawnId") != pawn || !Echo("otherPawnId", other) || !Echo("defName", def) ||
            GetInt(sample, "limit") != limit)
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "直接关系采样域或选择器与请求不符。", sample);

        int? scanned = GetInt(sample, "scannedCount");
        bool? truncated = GetBool(sample, "truncated");
        if (!scanned.HasValue || scanned < 0 || scanned > limit || !truncated.HasValue ||
            GetBool(sample, "complete") != !truncated.Value || (truncated.Value && scanned != limit) ||
            !sample.TryGet("entries", out var raw) || !(raw is JsonArray entries) ||
            entries.Count > scanned || (other == null && def == null && entries.Count != scanned))
            throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, "直接关系扫描计数或完整性标志矛盾。", sample);
        try { ReadRows(entries, pawn, other, def); }
        catch (TestPlanException ex) { throw new SemanticException(SemanticErrorKind.SemanticVerificationFailed, ex.Message, sample); }
    }

    private static HashSet<Entry> ReadRows(JsonArray rows, string pawn, string other, string def)
    {
        var result = new HashSet<Entry>();
        var keys = new HashSet<(string, string)>();
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i] as JsonObject;
            string target = GetString(row, "otherPawnId");
            string name = GetString(row, "defName");
            int? tick = GetInt(row, "startTicks");
            bool? reflexive = GetBool(row, "reflexive");
            if (row == null || row.FirstDuplicateName() != null || row.Members.Count() != 6 ||
                GetString(row, "pawnId") != pawn || !WorldPawnMembershipTestPlanStep.ValidPawnId(target) || pawn == target ||
                (other != null && target != other) || !ExactDef(name) || (def != null && name != def) ||
                GetString(row, "direction") != "outgoing" || !tick.HasValue || !reflexive.HasValue || !keys.Add((target, name)))
                throw new TestPlanException(TestPlanErrorKind.AssertionFailed, "直接关系行 " + i + " 的身份、方向、字段或唯一性无效。");
            result.Add((pawn, target, name, "outgoing", tick.Value, reflexive.Value));
        }
        return result;
    }

    private static Task<object> AssertSet(IGameRuntime runtime, TestPlanContext context, TestStepModel step, CancellationToken ct)
    {
        var sample = context.ResolveValue(step.Attributes["actual"]) as JsonObject;
        context.SnapshotDomain.RequireCompleteDirectRelations(sample);
        string raw = step.Attributes["expected"];
        if (raw.StartsWith("$", StringComparison.Ordinal))
        {
            if (!IsEntriesReference(raw))
                throw new TestPlanException(TestPlanErrorKind.StepError, "期望集合需要较早采样的 entries 引用。");
            var earlier = context.GetVariable(raw.Substring(1, raw.IndexOf('.') - 1)) as JsonObject;
            context.SnapshotDomain.RequireCompleteDirectRelations(earlier);
            context.SnapshotDomain.Verify(earlier, sample);
        }
        string pawn = GetString(sample, "pawnId"), other = GetString(sample, "otherPawnId"), def = GetString(sample, "defName");
        var expected = ReadRows(PlanRowSet.ExpectedRows(context, raw), pawn, other, def);
        sample.TryGet("entries", out var observed);
        var actual = ReadRows((JsonArray)observed, pawn, other, def);
        PlanRowSet.AssertEqual("直接关系集合", expected, actual);
        var result = new JsonObject();
        result.Add("passed", true);
        result.Add("matchedCount", actual.Count);
        return Task.FromResult<object>(result);
    }
}
