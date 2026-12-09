using System.Linq;
using System.Text.Json.Serialization;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal sealed record QuestSignalCursor(
    [property: JsonRequired, JsonPropertyName("epoch")] string Epoch,
    [property: JsonRequired, JsonPropertyName("sequence")] long Sequence,
    [property: JsonRequired, JsonPropertyName("ticksGame")] int TicksGame);

internal sealed record QuestSignalBoundary(
    [property: JsonPropertyName("gameId")] string GameId,
    [property: JsonPropertyName("gameTick")] int GameTick,
    [property: JsonPropertyName("questId")] int QuestId,
    [property: JsonPropertyName("tag")] string Tag);

internal sealed record QuestSignalPart(
    [property: JsonPropertyName("ordinal")] int Ordinal,
    [property: JsonPropertyName("partType")] string PartType,
    [property: JsonPropertyName("status")] string Status);

internal sealed record QuestSignalEvent(
    [property: JsonPropertyName("sequence")] long Sequence,
    [property: JsonPropertyName("gameTick")] int GameTick,
    [property: JsonPropertyName("questId")] int QuestId,
    [property: JsonPropertyName("tag")] string Tag,
    [property: JsonPropertyName("global")] bool Global,
    [property: JsonPropertyName("route")] string Route,
    [property: JsonPropertyName("receiverStatus")] string ReceiverStatus,
    [property: JsonPropertyName("exceptionType")] string ExceptionType,
    [property: JsonPropertyName("parts")] QuestSignalPart[] Parts);

internal sealed record QuestSignalInterval(
    [property: JsonPropertyName("after")] QuestSignalCursor After,
    [property: JsonPropertyName("cursor")] QuestSignalCursor Cursor,
    [property: JsonPropertyName("baseline")] QuestSignalBoundary Baseline,
    [property: JsonPropertyName("events")] QuestSignalEvent[] Events,
    [property: JsonPropertyName("truncated")] bool Truncated,
    [property: JsonPropertyName("samplingGap")] bool SamplingGap,
    [property: JsonPropertyName("issue")] string Issue)
{
    [JsonPropertyName("success")] public bool Success => true;
    [JsonPropertyName("complete")] public bool Complete => !Truncated && !SamplingGap;
    [JsonPropertyName("count")] public int? Count => Complete ? Events.Count(row => row.Route == "qualified") : null;
    [JsonPropertyName("beforeBaselineKnown")] public bool BeforeBaselineKnown => false;
}
