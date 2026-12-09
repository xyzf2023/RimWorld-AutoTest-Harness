using System;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans;

// 证据只在一个用例内登记。复制的 JSON、计划变量名、同名档均不能赋予采样或回执来源。
internal sealed class SnapshotComparisonDomain
{
    private const string Saved = "SaveScenario";
    private const string Loaded = "LoadScenario";
    private readonly ConditionalWeakTable<JsonObject, Origin> origins = new ConditionalWeakTable<JsonObject, Origin>();
    private long sequence;
    private long loadGeneration;
    private string knownGame;
    internal long LoadGeneration => loadGeneration;

    private sealed class Origin
    {
        internal string Kind;
        internal long Sequence;
        internal long LoadGeneration;
        internal string KnownGame;
        internal string Digest;
        internal JsonObject ExpectedSave;
        internal JsonObject SourceSample;
        internal bool Replayed;
    }

    internal void RecordSample(string producer, JsonObject sample)
    {
        if (sample == null) return;
        switch (producer)
        {
            case "PreparePawn":
            case "SpawnPreparedPawn":
            case "ReadPawnFixture":
                JsonObject health = SemanticJson.GetObject(sample, "health");
                string pawn = SemanticJson.GetString(sample, "pawnId");
                if (health != null && pawn != null && pawn == SemanticJson.GetString(health, "pawnId") &&
                    sample.FirstDuplicateName() == null)
                    Register("SnapshotPawnHealth", health);
                break;
            case "ReadDesignations":
            case "ReadCorpses":
            case "ReadQueuedIncidents":
            case "ReadPowerNetwork":
            case "ReadBills":
            case "ReadCountedResource":
            case "ReadGameConditions":
            case "ReadWorldPawnMembership":
            case "ReadDirectPawnRelations":
            case "ReadFactionRelation":
            case "ReadResearch":
            case "SnapshotScene":
            case "SnapshotQuests":
            case "SnapshotPawnHealth":
            case "ReadPawnCapacity":
            case "ReadHeldThings":
            case "SnapshotPawnAbilities":
                Register(producer, sample);
                break;
        }
    }

    // 仅由成功完成语义校验的保存与加载步骤调用。旧版非回执加载仍可使用。
    internal void RecordSave(JsonObject output) => Register(Saved, SemanticJson.GetObject(output, "receipt"));

    internal void RecordQuestDelta(JsonObject before, JsonObject after, JsonObject result)
    {
        // 仅由两份本阶段真实任务快照产生的差异，可作为信件筛选的任务身份来源。
        if (IsCurrentQuestSample(before) && IsCurrentQuestSample(after))
            Register("AssertQuestDelta", result);
    }

    private bool IsCurrentQuestSample(JsonObject value) =>
        value != null && origins.TryGetValue(value, out var origin) && origin.Kind == "SnapshotQuests" &&
        origin.LoadGeneration == loadGeneration && !origin.Replayed && origin.Digest == Digest(value);

    internal string RequireObservedFilterGame(TestPlanContext context, string raw, string field)
    {
        var path = raw.Substring(1).Split('.');
        var source = context.GetVariable(path[0]) as JsonObject;
        if (field == "factionId" && path.Length == 3 && path[1] == "health")
            source = SemanticJson.GetObject(source, "health");
        var origin = RequireOrigin(source, field);
        string sourceGame = RequiredText(source, "gameId");
        if (origin.LoadGeneration != loadGeneration ||
            (knownGame != null && knownGame != sourceGame) || (origin.KnownGame != null && origin.KnownGame != sourceGame))
            throw Mismatch("gameId", "观察筛选标识不属于当前 Game 或加载阶段");
        if (path.Length >= 2 && path[path.Length - 1] == field)
        {
            if (field == "factionId" && origin.Kind == "SnapshotPawnHealth" &&
                (path.Length == 2 || (path.Length == 3 && path[1] == "health"))) return sourceGame;
            if (field == "questId" && origin.Kind == "AssertQuestDelta" && path.Length == 3 &&
                (path[1] == "singleAdded" || path[1] == "singleRemoved" || path[1] == "singleChanged")) return sourceGame;
            if (field == "questId" && origin.Kind == "SnapshotQuests" && path.Length == 2 &&
                SemanticJson.GetInt(source, "totalCount") == 1 && source.TryGet("entries", out var entries) &&
                entries is JsonArray rows && rows.Count == 1 &&
                SemanticJson.GetInt(rows[0] as JsonObject, field) == SemanticJson.GetInt(source, field)) return sourceGame;
        }
        throw Insufficient(field, raw + " 不是已观察到的实例标识");
    }

    // 即使加载中途失败，之后的清理步骤也不能沿用尝试前的采样阶段。
    internal void BeginLoad()
    {
        loadGeneration++;
        knownGame = null;
    }

    internal void RecordLoad(JsonObject expectedSave, JsonObject output)
    {
        knownGame = SemanticJson.GetString(SemanticJson.GetObject(output, "finalSample"), "gameId");
        if (expectedSave != null && origins.TryGetValue(expectedSave, out Origin save) && save.Kind == Saved &&
            !save.Replayed && save.Digest == Digest(expectedSave))
            Register(Loaded, output, expectedSave);
    }

    private void Register(string kind, JsonObject sample, JsonObject expectedSave = null, JsonObject sourceSample = null)
    {
        if (origins.TryGetValue(sample, out Origin previous))
        {
            previous.Replayed = true;
            return;
        }
        origins.Add(sample, new Origin { Kind = kind, Sequence = ++sequence, LoadGeneration = loadGeneration,
            KnownGame = knownGame, Digest = Digest(sample), ExpectedSave = expectedSave, SourceSample = sourceSample });
    }

    private static string Digest(JsonObject value)
    {
        using (var sha = SHA256.Create())
            return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(value.ToJsonString())));
    }

    private Origin RequireOrigin(JsonObject value, string role)
    {
        if (value == null || !origins.TryGetValue(value, out Origin origin))
            throw Insufficient(role, "没有本用例采样或已核验回执的来源记录");
        if (origin.Replayed || origin.Digest != Digest(value))
            throw Mismatch(role, "登记后的证据被复用为另一次采样，或内容已改变");
        string duplicate = value.FirstDuplicateName();
        if (duplicate != null) throw Mismatch(role + "." + duplicate, "重复字段使采样含义不唯一");
        return origin;
    }

    internal JsonObject Verify(JsonObject before, JsonObject after, string mode = "strictSameGame", JsonObject load = null)
    {
        Origin first = RequireOrigin(before, "before");
        Origin last = RequireOrigin(after, "after");
        if (first.Kind != last.Kind || first.Sequence >= last.Sequence)
            throw Mismatch("sample", "需要同类型、先后独立采集的两个样本");
        string idField;
        switch (first.Kind)
        {
            case "SnapshotScene":
            case "ReadCountedResource":
            case "ReadGameConditions":
            case "ReadCorpses":
            case "ReadDesignations": idField = "mapId"; break;
            case "SnapshotPawnHealth":
            case "ReadPawnCapacity":
            case "ReadWorldPawnMembership":
            case "ReadDirectPawnRelations":
            case "SnapshotPawnAbilities": idField = "pawnId"; break;
            case "ReadHeldThings": idField = "anchorId"; break;
            case "ReadPowerNetwork": idField = "anchorThingId"; break;
            case "ReadBills": idField = "giverId"; break;
            case "ReadResearch": idField = "projectDef"; break;
            case "ReadFactionRelation": idField = "fromId"; break;
            case "ReadQueuedIncidents": idField = "target"; break;
            default: throw Insufficient("sample", "该来源不是受支持的原子采样");
        }
        string objectId = RequiredText(before, idField);
        if (objectId != RequiredText(after, idField))
            throw Mismatch(idField, "两个样本的对象 ID 不同");
        if (first.Kind == "ReadCorpses" && CorpseEvidence.ReadRect(before) != CorpseEvidence.ReadRect(after))
            throw Mismatch("rect", "两次尸体采样的范围不同。");
        if (first.Kind == "SnapshotScene") CheckSelector(before, after, "entityId");
        if (first.Kind == "ReadDirectPawnRelations")
        {
            if (mode != "strictSameGame") throw Mismatch("mode", "直接关系集合比较仅支持同一局。");
            CheckSelector(before, after, "mapId");
            CheckSelector(before, after, "otherPawnId");
            CheckSelector(before, after, "defName");
        }
        if (first.Kind == "ReadCountedResource") CheckSelector(before, after, "thingDef");
        if (first.Kind == "ReadFactionRelation")
        {
            if (mode != "strictSameGame") throw Mismatch("mode", "外交关系比较仅支持同一局。");
            CheckSelector(before, after, "toId");
        }
        if (first.Kind == "SnapshotPawnAbilities") CheckSelector(before, after, "abilityId");
        if (first.Kind == "ReadQueuedIncidents") CheckSelector(before, after, "incidentDef");
        if (first.Kind == "ReadPowerNetwork" || first.Kind == "ReadBills") CheckSelector(before, after, "mapId");
        if (first.Kind == "ReadWorldPawnMembership" && RequiredText(before, "worldId") != RequiredText(after, "worldId"))
            throw Mismatch("worldId", "两次世界 Pawn 名册采样来自不同世界");
        if (first.Kind == "ReadGameConditions")
        {
            CheckSelector(before, after, "worldId");
            CheckSelector(before, after, "defName");
        }
        if (first.Kind == "ReadPawnCapacity")
        {
            CheckSelector(before, after, "capacityDef");
            CheckSelector(before, after, "mapId");
        }
        string beforeGame = SampleGameId(before);
        string afterGame = SampleGameId(after);
        if ((first.KnownGame != null && first.KnownGame != beforeGame) ||
            (last.KnownGame != null && last.KnownGame != afterGame))
            throw Mismatch("gameId", "样本身份与其采样阶段已确认的 Game 不符");
        long beforeTick = RequiredTick(before, "gameTick");
        long afterTick = RequiredTick(after, "gameTick");

        var result = new JsonObject();
        switch (mode)
        {
            case "strictSameGame":
                if (load != null) throw Mismatch("load", "同局模式不接受加载回执");
                if (beforeGame != afterGame) throw Mismatch("gameId", "两次采样来自不同的 Game 实例");
                if (first.LoadGeneration != last.LoadGeneration) throw Mismatch("phase", "两次采样间存在加载操作");
                if (afterTick < beforeTick) throw Mismatch("gameTick", "同 Game 的第二次采样早于第一次");
                break;
            case "verifiedReload":
                VerifyReload(first, last, beforeGame, afterGame, beforeTick, afterTick, load, result);
                break;
            default: throw Mismatch("mode", "未知比较模式");
        }

        result.Add("verdict", "verified");
        result.Add("mode", mode);
        result.Add("sampleKind", first.Kind);
        result.Add("objectId", objectId);
        result.Add("beforeGameId", beforeGame);
        result.Add("afterGameId", afterGame);
        result.Add("beforeGameTick", beforeTick);
        result.Add("afterGameTick", afterTick);
        return result;
    }

    internal long HeldSampleSequence(JsonObject sample, bool requireCurrent)
    {
        Origin origin = RequireOrigin(sample, "held");
        if (origin.Kind != "ReadHeldThings")
            throw Mismatch("sample", "需要按稳定 ID 重新读取的持有槽样本");
        string game = SampleGameId(sample);
        RequiredTick(sample, "gameTick");
        if ((origin.KnownGame != null && origin.KnownGame != game) ||
            (requireCurrent && (origin.LoadGeneration != loadGeneration || (knownGame != null && knownGame != game))))
            throw Mismatch("phase", "持有槽样本不属于所需加载阶段");
        return origin.Sequence;
    }

    internal void RequirePowerNetwork(JsonObject sample)
    {
        Origin origin = RequireOrigin(sample, "powerNetwork");
        if (origin.Kind != "ReadPowerNetwork")
            throw Insufficient("sample", "需要本用例实际读取的电网样本");
        RequireCurrentGame(origin, sample);
    }

    internal void RequireCompleteBills(JsonObject sample)
    {
        if (RequireOrigin(sample, "actual").Kind != "ReadBills" || SemanticJson.GetBool(sample, "complete") != true)
            throw Insufficient("actual", "需要本用例已核验的完整工作台账单快照。");
    }

    internal void RequireCompleteDirectRelations(JsonObject sample)
    {
        Origin origin = RequireOrigin(sample, "actual");
        if (origin.Kind != "ReadDirectPawnRelations" || SemanticJson.GetBool(sample, "complete") != true)
            throw Insufficient("actual", "直接关系集合断言需要本用例的完整直接关系采样。");
        RequireCurrentGame(origin, sample);
    }

    internal void RequireGameConditions(JsonObject sample)
    {
        Origin origin = RequireOrigin(sample, "actual");
        if (origin.Kind != "ReadGameConditions")
            throw Insufficient("actual", "需要本用例实际读取的游戏条件样本");
        RequireCurrentGame(origin, sample);
    }

    internal void RecordGameConditionMatch(JsonObject result, JsonObject sample) =>
        Register("AssertGameCondition", result, sourceSample: sample);

    internal JsonObject ResolveGameConditionMatch(JsonObject result, JsonObject sample, JsonObject load)
    {
        Origin match = RequireOrigin(result, "instanceFrom");
        JsonObject previous = match.SourceSample;
        if (match.Kind != "AssertGameCondition" || previous == null)
            throw Insufficient("instanceFrom", "需要本用例唯一匹配一个游戏条件实例的完整断言结果");
        if (ReferenceEquals(previous, sample))
        {
            if (load != null)
                throw Mismatch("load", "同一采样不能证明跨越加载");
            RequireGameConditions(sample);
        }
        else
        {
            Verify(previous, sample, load == null ? "strictSameGame" : "verifiedReload", load);
        }
        return SemanticJson.GetObject(result, "entry");
    }

    private void RequireCurrentGame(Origin origin, JsonObject sample)
    {
        string game = SampleGameId(sample);
        if (origin.LoadGeneration != loadGeneration || (knownGame != null && knownGame != game) ||
            (origin.KnownGame != null && origin.KnownGame != game))
            throw Mismatch("phase", "样本不属于当前 Game 加载阶段");
    }

    internal void RequireQueuedIncidents(JsonObject sample)
    {
        if (RequireOrigin(sample, "actual").Kind != "ReadQueuedIncidents")
            throw Insufficient("actual", "需要本用例实际读取的原版事件队列快照");
    }

    internal void RecordQueuedIncidentMatch(JsonObject result, JsonObject after)
    {
        // 仅在实际区间断言恰好匹配一条事件后签发实例引用。保留终点以核对后续窗口顺序。
        RequireQueuedIncidents(after);
        Register("AssertQueuedIncidentOutcome", result, sourceSample: after);
    }

    internal long ResolveQueuedIncidentMatch(JsonObject result, JsonObject before)
    {
        Origin match = RequireOrigin(result, "instanceFrom");
        if (match.Kind != "AssertQueuedIncidentOutcome" || match.SourceSample == null)
            throw Insufficient("instanceFrom", "需要本用例恰好匹配一条执行记录的断言结果");
        JsonObject previous = match.SourceSample;
        Origin previousEnd = RequireOrigin(previous, "instanceFrom");
        Origin nextStart = RequireOrigin(before, "before");
        JsonObject previousExecution = SemanticJson.GetObject(previous, "execution");
        JsonObject nextExecution = SemanticJson.GetObject(before, "execution");
        if (nextStart.Kind != "ReadQueuedIncidents" || previousEnd.Sequence > nextStart.Sequence ||
            previousEnd.LoadGeneration != nextStart.LoadGeneration || SampleGameId(previous) != SampleGameId(before) ||
            RequiredTick(previous, "gameTick") > RequiredTick(before, "gameTick") ||
            RequiredText(previous, "target") != RequiredText(before, "target") ||
            OptionalText(previous, "incidentDef") != OptionalText(before, "incidentDef") ||
            RequiredText(previousExecution, "epoch") != RequiredText(nextExecution, "epoch") ||
            RequiredTick(previousExecution, "through") > RequiredTick(nextExecution, "through"))
            throw Mismatch("instanceFrom", "队列实例来自另一个范围或较晚的区间");
        var row = SemanticJson.GetObject(result, "event");
        long? id = SemanticJson.GetLong(row, "instanceId");
        return id > 0 ? id.Value : throw Insufficient("instanceFrom", "缺少已签发的运行时实例标识");
    }

    private void VerifyReload(Origin first, Origin last, string beforeGame, string afterGame, long beforeTick,
        long afterTick, JsonObject load, JsonObject result)
    {
        Origin transition = RequireOrigin(load, "load");
        if (transition.Kind != Loaded)
            throw Insufficient("load", "需要由本用例保存回执核验过的完整 LoadScenario 结果");
        JsonObject saved = transition.ExpectedSave;
        Origin save = RequireOrigin(saved, "save");
        if (save.Sequence >= transition.Sequence || first.Sequence >= transition.Sequence || last.Sequence <= transition.Sequence ||
            first.LoadGeneration != save.LoadGeneration || first.LoadGeneration + 1 != transition.LoadGeneration ||
            last.LoadGeneration != transition.LoadGeneration)
            throw Mismatch("phase", "两次采样必须分处该次加载前后");
        JsonObject loaded = SemanticJson.GetObject(load, "receipt");
        JsonObject final = SemanticJson.GetObject(load, "finalSample");
        if (beforeGame == afterGame || beforeGame != RequiredText(saved, "gameId") ||
            beforeGame != RequiredText(loaded, "previousGameId") || afterGame != RequiredText(final, "gameId"))
            throw Mismatch("gameId", "样本未绑定到保存、加载前和加载确认后的相应 Game 实例");
        long savedTick = RequiredTick(saved, "ticksGame");
        bool beforeSave = first.Sequence < save.Sequence;
        if ((beforeSave && beforeTick > savedTick) || (!beforeSave && beforeTick < savedTick) ||
            afterTick < RequiredTick(final, "ticksGame"))
            throw Mismatch("gameTick", "采样时钟与已见的保存或加载确认阶段矛盾");
        result.Add("saveOperationId", RequiredText(saved, "saveOperationId"));
        result.Add("loadOperationId", RequiredText(loaded, "operationId"));
        result.Add("beforePhase", beforeSave ? "beforeSave" : "afterSaveBeforeLoad");
        result.Add("afterPhase", "afterVerifiedLoad");
    }

    private static void CheckSelector(JsonObject first, JsonObject last, string field)
    {
        if (OptionalText(first, field) != OptionalText(last, field))
            throw Mismatch(field, "两次采样选择了不同的对象");
    }

    private static string OptionalText(JsonObject value, string field)
    {
        if (!value.TryGet(field, out JsonValue raw) || raw.IsNull) return null;
        return RequiredText(value, field);
    }

    private static string RequiredText(JsonObject value, string field)
    {
        string text = SemanticJson.GetString(value, field);
        return !string.IsNullOrWhiteSpace(text) ? text : throw Insufficient(field, "缺少稳定标识");
    }

    private static string SampleGameId(JsonObject sample)
    {
        string gameId = RequiredText(sample, "gameId");
        if (!Guid.TryParseExact(gameId, "N", out Guid id) || id == Guid.Empty)
            throw Insufficient("gameId", "采样需要非空的 N 格式 Game 实例 GUID");
        if (SemanticJson.GetBool(sample, "success") != true || SemanticJson.GetBool(sample, "readOnly") != true)
            throw Insufficient("sample", "缺少成功的只读采样证据");
        return gameId;
    }

    private static long RequiredTick(JsonObject value, string field)
    {
        long? tick = SemanticJson.GetLong(value, field);
        return tick.HasValue && tick.Value >= 0 ? tick.Value : throw Insufficient(field, "缺少有效的采样时钟");
    }

    internal static TestPlanException Insufficient(string field, string reason) =>
        Failure(TestPlanErrorKind.StepError, "insufficient", field, reason);

    internal static TestPlanException Mismatch(string field, string reason) =>
        Failure(TestPlanErrorKind.AssertionFailed, "mismatch", field, reason);

    private static TestPlanException Failure(TestPlanErrorKind kind, string verdict, string field, string reason)
    {
        var details = new JsonObject();
        details.Add("verdict", verdict);
        details.Add("field", field);
        details.Add("reason", reason);
        return new TestPlanException(kind, "Snapshot domain " + verdict + " (" + field + "): " + reason, details);
    }
}
