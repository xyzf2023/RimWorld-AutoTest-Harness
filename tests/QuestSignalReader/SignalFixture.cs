using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using static Program;

internal sealed class ProbePart : QuestPart
{
    public int Calls;
    public Action DuringCall;
    public override void Notify_QuestSignalReceived(Signal signal)
    {
        Calls++;
        DuringCall?.Invoke();
    }
}

internal static class SignalFixture
{
    private const string LocalTag = "Quest12.Route";
    private const string GlobalTag = "Global.Route";
    private static MethodInfo invoke;
    private static readonly List<string> errors = new();

    private static JsonElement Tool(string name, object args)
    {
        var pending = (Task<object>)invoke.Invoke(null, ["rimautotest/" + name + "_quest_signals", JsonSerializer.SerializeToElement(args)]);
        return JsonSerializer.SerializeToElement(pending.GetAwaiter().GetResult());
    }

    private static JsonElement Begin(int id, string tag) => Tool("begin", new { questId = id, tag });
    private static JsonElement Read(JsonElement receipt) => Tool("read", new { cursor = receipt.GetProperty("cursor") });
    private static JsonElement End(JsonElement receipt) => Tool("end", new { cursor = receipt.GetProperty("cursor") });
    private static JsonElement[] Rows(JsonElement receipt) => receipt.GetProperty("events").EnumerateArray().ToArray();
    private static bool Complete(JsonElement receipt) => receipt.GetProperty("complete").GetBoolean();
    private static int Count(JsonElement receipt) => receipt.GetProperty("count").GetInt32();
    private static string Text(JsonElement row, string key) => row.GetProperty(key).GetString();
    private static JsonElement[] Parts(JsonElement row) => row.GetProperty("parts").EnumerateArray().ToArray();
    private static string[] Statuses(JsonElement row) => Parts(row).Select(p => Text(p, "status")).ToArray();
    private static JsonElement Sample(string label, JsonElement begin)
    {
        var read = Read(begin);
        Intervals.Add(label, new { begin, read, end = End(read) });
        return read;
    }

    private static T Blank<T>() where T : class
    {
        var value = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(value);
        return value;
    }

    private static void NewGame()
    {
        var game = Blank<Game>();
        Current.Game = game;
        var world = Blank<World>();
        world.info = Blank<WorldInfo>();
        AccessTools.Field(typeof(Game), "worldInt").SetValue(game, world);
        game.tickManager = Blank<TickManager>();
        AccessTools.Field(typeof(TickManager), "ticksGameInt").SetValue(game.tickManager, 100);
        game.signalManager = new SignalManager();
        game.questManager = new QuestManager();
        Current.ProgramState = ProgramState.Playing;
    }

    private static Quest AddQuest(int id)
    {
        var quest = new Quest { id = id, acceptanceTick = -1, acceptanceExpireTick = -1 };
        var rootField = AccessTools.Field(typeof(Quest), "root");
        var rootDef = (Def)RuntimeHelpers.GetUninitializedObject(rootField.FieldType);
        rootDef.defName = "SignalReaderFixture";
        rootField.SetValue(quest, rootDef);
        // 夹具提供最小登记状态，保留实际信号管理器的接收器遍历和任务方法。
        Find.QuestManager.QuestsListForReading.Add(quest);
        Find.SignalManager.RegisterReceiver(quest);
        return quest;
    }

    private static ProbePart AddPart(Quest quest, QuestPart.SignalListenMode mode, Action call = null)
    {
        var part = new ProbePart { signalListenMode = mode, DuringCall = call };
        quest.AddPart(part);
        return part;
    }

    private static void Send(string tag, bool global = false) => Find.SignalManager.SendSignal(new Signal(tag, global: global));

    private static bool CaptureError(string __0)
    {
        errors.Add(__0);
        return false;
    }

    internal static void Run(Assembly core)
    {
        var catalog = core.GetType("RimWorldAutoTestHarness.Tools.NativeToolCatalog", true);
        var names = (string[])catalog.GetProperty("Names").GetValue(null);
        Check("登记的三个原生入口", new[] { "begin", "read", "end" }
            .All(verb => names.Count(name => name == "rimautotest/" + verb + "_quest_signals") == 1));
        invoke = catalog.GetMethod("InvokeAsync", [typeof(string), typeof(JsonElement)]);
        var patch = core.GetType("RimWorldAutoTestHarness.Tools.Observation.QuestSignalPatches", true);
        var installed = AccessTools.Property(patch, "Installed");
        var harmony = new Harmony("harness.fixture.questSignal");
        NewGame();
        var quest = AddQuest(12);
        var other = AddQuest(120);
        var snapshot = (Task<object>)invoke.Invoke(null, ["rimautotest/snapshot_quests",
            JsonSerializer.SerializeToElement(new { questId = quest.id, limit = 128 })]);
        QuestSnapshot = JsonSerializer.SerializeToElement(snapshot.GetAwaiter().GetResult());
        Reject("缺少生产补丁拒绝开始订阅", () => Begin(12, LocalTag));
        Check("安装前覆盖自检为假", !(bool)installed.GetValue(null));
        harmony.Patch(AccessTools.Method(typeof(Log), "Error", [typeof(string)]),
            prefix: new HarmonyMethod(typeof(SignalFixture), nameof(CaptureError)));
        harmony.CreateClassProcessor(patch).Patch();
        Check("同版原始方法安装生产补丁并通过覆盖自检", (bool)installed.GetValue(null));
        Reject("未登记任务拒绝订阅", () => Begin(999, LocalTag));
        Reject("空白标签拒绝订阅", () => Begin(12, "  "));
        Reject("超过上限的标签拒绝订阅", () => Begin(12, new string('x', 257)));
        Reject("预期 Game 与当前 Game 不符", () => Tool("begin", new { questId = 12, tag = LocalTag, expectedGameId = "other" }));

        var before = AddPart(quest, QuestPart.SignalListenMode.NotYetAcceptedOnly);
        var after = AddPart(quest, QuestPart.SignalListenMode.OngoingOnly);
        var always = AddPart(quest, QuestPart.SignalListenMode.Always);
        var bystander = AddPart(other, QuestPart.SignalListenMode.Always);
        Send(LocalTag);
        var ordered = Begin(12, LocalTag);
        Check("订阅前已经发生过一次，起始回执仍为历史未知",
            before.Calls == 1 && always.Calls == 1 && Count(ordered) == 0 && Rows(ordered).Length == 0 &&
            !ordered.GetProperty("beforeBaselineKnown").GetBoolean());
        Check("任务端点与观察起点共享 Game 和实际登记的 ID", QuestSnapshot.Value.GetProperty("totalCount").GetInt32() == 1 &&
            Text(QuestSnapshot.Value, "gameId") == Text(ordered.GetProperty("baseline"), "gameId") &&
            QuestSnapshot.Value.GetProperty("entries")[0].GetProperty("questId").GetInt32() == 12);
        Send("Quest12.route");
        Send("Quest120.Route");
        Send(LocalTag);
        Send(LocalTag);
        var observed = Sample("ordered", ordered);
        var rows = Rows(observed);
        Check("同 tick 两次精确 tag 按入口顺序分别计数，排除同前缀近似及错大小写", Complete(observed) &&
            Count(observed) == 2 && rows.Length == 2 && rows.Select(row => row.GetProperty("sequence").GetInt64()).SequenceEqual([1L, 2L]) &&
            rows.All(row => row.GetProperty("gameTick").GetInt32() == 100 && row.GetProperty("questId").GetInt32() == 12 &&
                Text(row, "tag") == LocalTag && !row.GetProperty("global").GetBoolean() &&
                Text(row, "route") == "qualified" && Text(row, "receiverStatus") == "returned"));
        Check("保存 part 实际零基序位、类型、调用结果和被过滤行", rows.All(row =>
            Parts(row).Select(p => p.GetProperty("ordinal").GetInt32()).SequenceEqual([0, 1, 2]) &&
            Parts(row).All(p => Text(p, "partType") == typeof(ProbePart).FullName) &&
            Statuses(row).SequenceEqual(["returned", "filtered", "returned"])));
        Check("真实探针调用数与订阅窗口相符", before.Calls == 4 && after.Calls == 0 && always.Calls == 4 && bystander.Calls == 1);
        Reject("关闭后的旧游标拒绝再次读取", () => Read(ordered));
        string otherTag = "Quest120.Route";
        var wrong = Begin(12, otherTag);
        var matching = Begin(120, otherTag);
        Send(otherTag);
        var wrongRead = Sample("wrongPrefix", wrong);
        Check("同 tick 近似 ID 的错前缀只留下实际拒收行", Complete(wrongRead) && Count(wrongRead) == 0 &&
            Text(Rows(wrongRead).Single(), "route") == "wrongPrefix" && Parts(Rows(wrongRead).Single()).Length == 0);
        Check("另一个真实接收任务得到自己的同 tag 分派", Count(Sample("otherQuest", matching)) == 1 && bystander.Calls == 2);

        var initial = Begin(12, LocalTag);
        Send(LocalTag);
        Check("接受前调用未接受与始终监听 part", Statuses(Rows(Sample("beforeAccept", initial)).Single())
            .SequenceEqual(["returned", "filtered", "returned"]));
        quest.acceptanceTick = Find.TickManager.TicksGame;
        var accepted = Begin(12, LocalTag);
        Send(LocalTag);
        Check("接受后同一 tag 调用进行中与始终监听 part", Statuses(Rows(Sample("afterAccept", accepted)).Single())
            .SequenceEqual(["filtered", "returned", "returned"]) && after.Calls == 1);

        var a = Begin(12, GlobalTag);
        var b = Begin(120, GlobalTag);
        Send(GlobalTag, true);
        var aRow = Rows(Sample("global", a)).Single();
        var bRow = Rows(Sample("globalOther", b)).Single();
        Check("全局属性及两个真正进入的接收方可分辨", aRow.GetProperty("global").GetBoolean() &&
            bRow.GetProperty("global").GetBoolean() && aRow.GetProperty("questId").GetInt32() == 12 &&
            bRow.GetProperty("questId").GetInt32() == 120 && after.Calls == 2 && bystander.Calls == 3);
        DeliveryLimits(quest, other);
        ExceptionsAndBounds(quest, other, patch, harmony);
    }

    private static void DeliveryLimits(Quest quest, Quest other)
    {
        var start = Begin(quest.id, LocalTag);
        Find.SignalManager.DeregisterReceiver(quest);
        try { Send(LocalTag); }
        finally
        {
            Find.SignalManager.DeregisterReceiver(other);
            Find.SignalManager.RegisterReceiver(quest);
            Find.SignalManager.RegisterReceiver(other);
        }
        var absent = Sample("notDelivered", start);
        Check("任务仍在表中，离开接收器列表期间实际未分派", Complete(absent) && Count(absent) == 0 && Rows(absent).Length == 0);
        Find.SignalManager.SignalManagerUpdate();
        start = Begin(quest.id, LocalTag);
        int errorsBefore = errors.Count;
        for (int i = 0; i < 3000; ++i) Send("Unobserved");
        Send(LocalTag);
        var capped = Sample("frameLimit", start);
        Check("每帧超过 3000 次时原版拒绝新信号，订阅没有任何接收事件",
            errors.Count == errorsBefore + 1 && errors[^1].Contains("Reached max signals per frame", StringComparison.Ordinal) &&
            Complete(capped) && Count(capped) == 0 && Rows(capped).Length == 0);
        Find.SignalManager.SignalManagerUpdate();
    }

    private static void ExceptionsAndBounds(Quest quest, Quest other, Type patch, Harmony harmony)
    {
        int calls = 0;
        var nested = AddPart(quest, QuestPart.SignalListenMode.Always);
        nested.DuringCall = () =>
        {
            if (++calls == 1) Send(LocalTag);
        };
        var start = Begin(12, LocalTag);
        Send(LocalTag);
        var rows = Rows(Sample("nested", start));
        Check("同一接收器内重入，两次调用各自保留返回状态", calls == 2 && rows.Length == 2 &&
            rows[0].GetProperty("sequence").GetInt64() < rows[1].GetProperty("sequence").GetInt64() &&
            rows.All(row => Statuses(row).SequenceEqual(["filtered", "returned", "returned", "returned"])));
        nested.DuringCall = () => throw new ArithmeticException("fixture-part-failure");
        var following = AddPart(quest, QuestPart.SignalListenMode.Always);
        start = Begin(12, LocalTag);
        int errorsBefore = errors.Count;
        Send(LocalTag);
        var partError = Rows(Sample("partException", start)).Single();
        Check("单 part 抛错后原版记录异常、继续后续 part 并正常返回", errors.Count == errorsBefore + 1 &&
            errors[^1].Contains("fixture-part-failure", StringComparison.Ordinal) && following.Calls == 1 &&
            Text(partError, "receiverStatus") == "returned" &&
            Statuses(partError).SequenceEqual(["filtered", "returned", "returned", "threw", "returned"]));
        nested.DuringCall = null;
        var partsField = AccessTools.Field(typeof(Quest), "parts");
        var savedParts = partsField.GetValue(quest);
        var broken = Begin(12, GlobalTag);
        var intact = Begin(other.id, GlobalTag);
        bool followingSawReceiverError = false;
        AddPart(other, QuestPart.SignalListenMode.Always,
            () => followingSawReceiverError = errors[^1].StartsWith("Error while sending signal to ", StringComparison.Ordinal));
        partsField.SetValue(quest, null);
        try { Send(GlobalTag, true); }
        finally { partsField.SetValue(quest, savedParts); }
        var exception = Rows(Sample("exception", broken)).Single();
        var continuing = Rows(Sample("afterReceiverException", intact)).Single();
        Check("接收器整体抛错由原版 SendSignal 捕获，标明异常类型和后续实际接收者", followingSawReceiverError && errors.Count == errorsBefore + 2 &&
            Text(exception, "receiverStatus") == "threw" && Text(exception, "exceptionType") == typeof(NullReferenceException).FullName &&
            Text(continuing, "receiverStatus") == "returned" && Text(continuing, "route") == "qualified");

        start = Begin(12, LocalTag);
        for (int i = 0; i < 256; ++i) Send(LocalTag);
        var full = Read(start);
        Check("窗口刚好 256 条时仍完整", Complete(full) && Count(full) == 256);
        Send(LocalTag);
        var overflow = Read(start);
        Intervals.Add("overflow", new { begin = start, read = overflow, end = End(overflow) });
        rows = Rows(overflow);
        Check("第 257 次覆盖首行，旧窗口不可用于计数", !Complete(overflow) &&
            overflow.GetProperty("truncated").GetBoolean() && overflow.GetProperty("count").ValueKind == JsonValueKind.Null &&
            rows.Length == 256 && rows[0].GetProperty("sequence").GetInt64() == 2 && rows[^1].GetProperty("sequence").GetInt64() == 257);

        start = Begin(12, LocalTag);
        var cursor = start.GetProperty("cursor");
        Reject("从未签发的同世代游标拒绝读取", () => Tool("read", new { cursor = new {
            epoch = Text(cursor, "epoch"), sequence = 987, ticksGame = cursor.GetProperty("ticksGame").GetInt32() } }));
        End(start);

        start = Begin(12, LocalTag);
        Send(LocalTag);
        var firstIssued = Read(start);
        var latest = firstIssued;
        for (int i = 0; i < 256; ++i)
        {
            Send(LocalTag);
            latest = Read(latest);
        }
        Reject("同一活动订阅曾签发但已淘汰的中间游标被拒", () => Read(firstIssued));
        Check("过期游标失败不影响最后签发的游标", Count(End(latest)) == 0);

        var tooManyParts = AddQuest(77);
        for (int i = 0; i <= 256; ++i) AddPart(tooManyParts, QuestPart.SignalListenMode.Always);
        start = Begin(77, GlobalTag);
        Send(GlobalTag, true);
        var partOverflow = Sample("partOverflow", start);
        Check("第 257 个 part 被实际调用，明细有界且区间声明缺口",
            ((ProbePart)tooManyParts.PartsListForReading[256]).Calls == 1 && !Complete(partOverflow) &&
            partOverflow.GetProperty("samplingGap").GetBoolean() && Parts(Rows(partOverflow).Single()).Length == 256);

        var brokenFilter = AddQuest(78);
        brokenFilter.PartsListForReading.Add(null);
        var afterFilter = AddPart(brokenFilter, QuestPart.SignalListenMode.Always);
        start = Begin(brokenFilter.id, "Quest78.Filter");
        Send("Quest78.Filter");
        var filter = Rows(Sample("filterException", start)).Single();
        Check("原版查询空 part 监听模式时抛错，后续 part 继续，空类型保留为 null",
            Text(filter, "receiverStatus") == "returned" && afterFilter.Calls == 1 &&
            Statuses(filter).SequenceEqual(["filterException", "returned"]) &&
            Parts(filter)[0].GetProperty("partType").ValueKind == JsonValueKind.Null);

        var subscriptions = Enumerable.Range(0, 16).Select(_ => Begin(12, LocalTag)).ToArray();
        Reject("第 17 个同时订阅被拒", () => Begin(12, LocalTag));
        foreach (var subscription in subscriptions) End(subscription);
        Check("释放后可重新订阅并得到空的独立世代", Count(Sample("released", Begin(12, LocalTag))) == 0);

        start = Begin(12, LocalTag);
        var registered = Find.QuestManager.QuestsListForReading;
        registered.Remove(quest);
        var substitute = AddQuest(quest.id);
        var replacement = Sample("replacedQuest", start);
        Check("同 Game 同 ID 的替身不能继承原任务接收证据", !Complete(replacement) &&
            replacement.GetProperty("samplingGap").GetBoolean() && Text(replacement, "issue") == "QuestSignalTargetReplaced");
        registered.Add(quest);
        Reject("登记重复 ID 时拒绝开始", () => Begin(12, LocalTag));
        registered.Remove(substitute);
        Find.SignalManager.DeregisterReceiver(substitute);

        start = Begin(12, LocalTag);
        var method = AccessTools.Method(typeof(Quest), nameof(Quest.Notify_SignalReceived));
        harmony.Unpatch(method, HarmonyPatchType.All, harmony.Id);
        var gap = Sample("hookGap", start);
        Check("补丁移除导致自检失效且区间带缺口", !(bool)AccessTools.Property(patch, "Installed").GetValue(null) &&
            !Complete(gap) && gap.GetProperty("samplingGap").GetBoolean());
        harmony.CreateClassProcessor(patch).Patch();
        Check("重新安装后新的观察可用", (bool)AccessTools.Property(patch, "Installed").GetValue(null));
        var extension = new Harmony("harness.fixture.extraQuestSignalHook");
        extension.Patch(method, postfix: new HarmonyMethod(typeof(SignalFixture), nameof(ThrowAfterReceiver)));
        start = Begin(12, GlobalTag);
        var continued = Begin(other.id, GlobalTag);
        Send(GlobalTag, true);
        var postfixError = Rows(Sample("postfixException", start)).Single();
        Check("真实调用原版后其他 postfix 抛错使接收器整体失败，后续接收方独立返回",
            Text(postfixError, "receiverStatus") == "threw" && Text(postfixError, "exceptionType") == typeof(FormatException).FullName &&
            Statuses(postfixError).Contains("returned") && Text(Rows(Sample("postfixOther", continued)).Single(), "receiverStatus") == "returned");
        extension.Unpatch(method, HarmonyPatchType.Postfix, extension.Id);
        start = Begin(12, LocalTag);
        extension.Patch(method, prefix: new HarmonyMethod(typeof(SignalFixture), nameof(ExtraPrefix)));
        bool foreignPrefixIsUnsupported = !(bool)AccessTools.Property(patch, "Installed").GetValue(null);
        extension.Unpatch(method, HarmonyPatchType.Prefix, extension.Id);
        var generationChanged = Sample("hookGeneration", start);
        Check("两次读取间曾有不受支持的前置钩子，其安装及移除使整个区间失去覆盖",
            foreignPrefixIsUnsupported && (bool)AccessTools.Property(patch, "Installed").GetValue(null) &&
            !Complete(generationChanged) && generationChanged.GetProperty("samplingGap").GetBoolean());
        var previousGame = Begin(12, LocalTag);
        NewGame();
        AddQuest(12);
        Reject("换 Game 后同 ID 仍拒绝旧游标", () => Read(previousGame));
        var clean = Begin(12, LocalTag);
        Check("新 Game 无前局事件", Count(Sample("newGame", clean)) == 0 &&
            Text(clean.GetProperty("baseline"), "gameId") != Text(previousGame.GetProperty("baseline"), "gameId"));

        var exampleQuest = AddQuest(17);
        var examplePart = AddPart(exampleQuest, QuestPart.SignalListenMode.Always);
        var begin = Begin(17, "Quest17.N14");
        AccessTools.Field(typeof(TickManager), "ticksGameInt").SetValue(Find.TickManager, 101);
        Send("Quest17.N14");
        Send("Quest17.N14");
        var read = Read(begin);
        var end = End(begin);
        Intervals.Add("example", new { begin, read, end });
        Check("发布 XML 的前提和清理游标均由同版原生读口出具", examplePart.Calls == 2 &&
            Count(read) == 2 && Count(end) == 2 && Rows(read).All(row => row.GetProperty("gameTick").GetInt32() == 101));
    }

    private static void ThrowAfterReceiver(Quest __instance)
    {
        if (__instance.id == 12) throw new FormatException("fixture-postfix-failure");
    }

    private static void ExtraPrefix() { }
}
