using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Threading;
using HarmonyLib;
using Verse;

namespace RimWorldAutoTestHarness.Tools;

internal sealed record LetterCursor(
    [property: JsonRequired, JsonPropertyName("epoch")] string Epoch,
    [property: JsonRequired, JsonPropertyName("sequence")] long Sequence,
    [property: JsonRequired, JsonPropertyName("ticksGame")] int TicksGame)
{
    [JsonPropertyName("success")] public bool Success => true;
    [JsonPropertyName("gameId")] public string GameId { get; init; }
}

internal sealed record ReceivedLetter(
    [property: JsonPropertyName("sequence")] long Sequence,
    [property: JsonPropertyName("ticksGame")] int TicksGame,
    [property: JsonPropertyName("letterId")] string LetterId,
    [property: JsonPropertyName("letterDef")] string LetterDef,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("body")] string Body)
{
    [JsonPropertyName("questState")] public string QuestState { get; init; } = "unobservable";
    [JsonPropertyName("questId")] public int? QuestId { get; init; }
    [JsonPropertyName("factionState")] public string FactionState { get; init; } = "unobservable";
    [JsonPropertyName("factionId")] public string FactionId { get; init; }
}

internal sealed record LetterInterval(
    [property: JsonPropertyName("after")] LetterCursor After,
    [property: JsonPropertyName("through")] LetterCursor Through,
    [property: JsonPropertyName("matches")] ReceivedLetter[] Matches)
{
    [JsonPropertyName("success")] public bool Success => true;
    [JsonPropertyName("count")] public int Count => Matches.Length;
    [JsonPropertyName("gameId")] public string GameId { get; init; }
    [JsonPropertyName("questId")] public int? QuestId { get; init; }
    [JsonPropertyName("factionId")] public string FactionId { get; init; }
}

internal static class LetterObservation
{
    private const int MaxEntries = 256;
    private const int MaxCharacters = 131072;
    private static readonly ConditionalWeakTable<Game, ConditionalWeakTable<LetterStack, History>> Histories = new();
    private static readonly Func<Letter, string> DisplayLabel =
        AccessTools.Method(typeof(Letter), "PostProcessedLabel").CreateDelegate<Func<Letter, string>>();

    private sealed class History
    {
        internal readonly long HookGeneration = LetterDeliveryPatch.Generation;
        internal readonly string Epoch = Guid.NewGuid().ToString("N");
        internal readonly Queue<ReceivedLetter> Entries = new();
        internal long Sequence;
        internal long DiscardedThrough;
        internal int Characters;

        internal LetterCursor Cursor() => new(Epoch, Sequence, Find.TickManager.TicksGame)
        {
            GameId = ScenarioIdentity.GameId(Current.Game)
        };
    }

    [NativeTool("rimautotest/capture_letter_cursor")]
    public static LetterCursor Capture() => CurrentHistory().Cursor();

    private static History CurrentHistory()
    {
        if (Current.ProgramState != ProgramState.Playing || Current.Game?.letterStack == null ||
            Current.Game.tickManager == null || LongEventHandler.AnyEventNowOrWaiting)
            throw new InvalidOperationException("Letter observation requires a loaded game.");
        if (!LetterDeliveryPatch.Installed)
            throw new InvalidOperationException("The letter delivery observer is unavailable.");
        var stacks = Histories.GetOrCreateValue(Current.Game);
        var stack = Find.LetterStack;
        if (stacks.TryGetValue(stack, out var history) && history.HookGeneration != LetterDeliveryPatch.Generation)
            stacks.Remove(stack);
        return stacks.GetValue(stack, _ => new History());
    }

    // 保留已编译调用方使用的五参数入口。
    public static LetterInterval Read(LetterCursor after, LetterCursor through, string letterDef, string title, string body)
        => Read(after, through, letterDef, title, body, null, null);

    [NativeTool("rimautotest/read_received_letters")]
    public static LetterInterval Read(LetterCursor after, LetterCursor through = null,
        string letterDef = null, string title = null, string body = null, int? questId = null, string factionId = null)
    {
        var history = CurrentHistory();
        var now = history.Cursor();
        through ??= now;
        if (after == null || after.Epoch != now.Epoch || through.Epoch != now.Epoch ||
            (after.GameId != null && after.GameId != now.GameId) || (through.GameId != null && through.GameId != now.GameId) ||
            after.Sequence < 0 || after.Sequence > through.Sequence || through.Sequence > now.Sequence)
            throw new ArgumentException("Letter cursor is invalid or belongs to a different loaded game.");
        if (after.Sequence < history.DiscardedThrough && after.Sequence != through.Sequence)
            throw new InvalidOperationException("Insufficient letter evidence: part of the interval was discarded.");
        if (questId < 0) throw new ArgumentOutOfRangeException(nameof(questId));
        if (factionId != null && (!factionId.StartsWith("Faction_", StringComparison.Ordinal) ||
            !int.TryParse(factionId.AsSpan("Faction_".Length), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ||
            factionId != "Faction_" + number.ToString(CultureInfo.InvariantCulture)))
            throw new ArgumentException("factionId must be a canonical Faction_<nonnegative Int32> load ID.", nameof(factionId));

        var matches = new List<ReceivedLetter>();
        foreach (var entry in history.Entries)
        {
            if (entry.Sequence <= after.Sequence || entry.Sequence > through.Sequence ||
                (letterDef != null && entry.LetterDef != letterDef) || (title != null && entry.Title != title))
                continue;
            // 任一已知条件都可排除该行；剩余候选中缺失必需证据时，不能给出精确计数。
            if ((body != null && entry.Body != null && entry.Body != body) ||
                (questId.HasValue && entry.QuestState != "unobservable" && entry.QuestId != questId) ||
                (factionId != null && entry.FactionState != "unobservable" && entry.FactionId != factionId))
                continue;
            if (body != null && entry.Body == null)
                throw new InvalidOperationException("Insufficient letter evidence: " + entry.LetterId + " has no standard letter body.");
            if (questId.HasValue && entry.QuestState == "unobservable")
                throw new InvalidOperationException("Insufficient letter evidence: quest reference unavailable for " + entry.LetterId + ".");
            if (factionId != null && entry.FactionState == "unobservable")
                throw new InvalidOperationException("Insufficient letter evidence: faction reference unavailable for " + entry.LetterId + ".");
            matches.Add(entry);
        }
        if (after.GameId == null) after = after with { GameId = now.GameId };
        if (through.GameId == null) through = through with { GameId = now.GameId };
        return new LetterInterval(after, through, matches.ToArray())
        {
            GameId = now.GameId, QuestId = questId, FactionId = factionId
        };
    }

    internal static void Record(LetterStack stack, Letter letter)
    {
        var game = Current.Game;
        if (game == null || !ReferenceEquals(game.letterStack, stack) ||
            !Histories.TryGetValue(game, out var stacks) || !stacks.TryGetValue(stack, out var history)) return;
        long sequence = ++history.Sequence;
        try
        {
            var quest = ReadQuestReference(letter);
            var faction = ReadFactionReference(letter);
            var entry = new ReceivedLetter(sequence, letter.arrivalTick, letter.GetUniqueLoadID(),
                letter.def.defName, DisplayLabel(letter), (letter as ChoiceLetter)?.Text.Resolve())
            {
                QuestState = quest.State, QuestId = quest.Id,
                FactionState = faction.State, FactionId = faction.Id
            };
            history.Entries.Enqueue(entry);
            history.Characters += Size(entry);
            while (history.Entries.Count > MaxEntries || history.Characters > MaxCharacters)
            {
                var removed = history.Entries.Dequeue();
                history.Characters -= Size(removed);
                history.DiscardedThrough = removed.Sequence;
            }
        }
        catch (Exception)
        {
            // 记录失败时标记证据缺口，并让原版继续投递。
            history.DiscardedThrough = sequence;
            history.Entries.Clear();
            history.Characters = 0;
        }
    }

    private static (string State, int? Id) ReadQuestReference(Letter letter)
    {
        if (letter is not ChoiceLetter choice) return ("unobservable", null);
        var quest = choice.quest;
        if (quest == null) return ("none", null);
        try
        {
            if (quest.id >= 0 && UniqueReference(quest, Find.QuestManager?.QuestsListForReading, q => q.id == quest.id))
                return ("present", quest.id);
        }
        catch (Exception)
        {
            // 管理器不可读时仍保留送达行及另一条关联。
        }
        return ("unobservable", null);
    }

    private static (string State, string Id) ReadFactionReference(Letter letter)
    {
        var faction = letter.relatedFaction;
        if (faction == null) return ("none", null);
        try
        {
            if (faction.loadID >= 0 && UniqueReference(faction, Find.FactionManager?.AllFactionsListForReading,
                    f => f.loadID == faction.loadID))
                return ("present", faction.GetUniqueLoadID());
        }
        catch (Exception)
        {
            // 单个派系的读取失败不能被记录成已确认无派系。
        }
        return ("unobservable", null);
    }

    // 标识来自信上实际引用的对象。当前管理器只用于排除同号异物、重复或脱离本局的引用。
    private static bool UniqueReference<T>(T source, IEnumerable<T> registered, Func<T, bool> sameId) where T : class
    {
        if (registered == null) return false;
        bool found = false;
        foreach (var candidate in registered)
        {
            if (candidate == null || !sameId(candidate)) continue;
            if (found || !ReferenceEquals(source, candidate)) return false;
            found = true;
        }
        return found;
    }

    private static int Size(ReceivedLetter entry) =>
        entry.LetterId.Length + entry.LetterDef.Length + (entry.Title?.Length ?? 0) +
        (entry.Body?.Length ?? 0) + (entry.FactionId?.Length ?? 0);
}

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter),
    new[] { typeof(Letter), typeof(string), typeof(int), typeof(bool) })]
internal static class LetterDeliveryPatch
{
    private static readonly MethodInfo Target = AccessTools.Method(typeof(LetterStack), nameof(LetterStack.ReceiveLetter),
        new[] { typeof(Letter), typeof(string), typeof(int), typeof(bool) });
    private static readonly MethodInfo Observer = AccessTools.Method(typeof(LetterDeliveryPatch), nameof(Transpiler));
    private static long generation;
    private static volatile bool verified;
    internal static long Generation => Interlocked.Read(ref generation);
    internal static bool Installed
    {
        get
        {
            if (!verified || Target == null || Harmony.GetPatchInfo(Target) is not { } patches) return false;
            var ordered = PatchProcessor.GetSortedPatchMethods(Target, patches.Transpilers.ToArray());
            return ordered.LastOrDefault() == Observer && ordered.Count(method => method == Observer) == 1;
        }
    }

    [HarmonyPriority(Priority.Last)]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        Interlocked.Increment(ref generation);
        var code = instructions.ToList();
        var received = AccessTools.Method(typeof(Letter), nameof(Letter.Received));
        var record = AccessTools.Method(typeof(LetterObservation), nameof(LetterObservation.Record));
        // 原版在加入信件栈并归档后调用 Received。排队、过滤和读档恢复均不经过此处。
        int position = code.FindIndex(instruction => instruction.Calls(received));
        verified = position > 0 && code[position - 1].IsLdarg(1) && code[position].labels.Count == 0 &&
            code.Count(instruction => instruction.Calls(received)) == 1 && !code.Any(instruction => instruction.Calls(record));
        foreach (var instruction in code)
        {
            if (verified && instruction.Calls(received))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Call, record);
            }
            yield return instruction;
        }
    }
}
