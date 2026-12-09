using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal sealed record TargetDamageCursor(
    [property: JsonRequired, JsonPropertyName("epoch")] string Epoch,
    [property: JsonRequired, JsonPropertyName("sequence")] long Sequence,
    [property: JsonRequired, JsonPropertyName("ticksGame")] int TicksGame);

internal sealed record TargetDamageBoundary(
    [property: JsonPropertyName("gameId")] string GameId,
    [property: JsonPropertyName("gameTick")] int GameTick,
    [property: JsonPropertyName("mapId")] string MapId,
    [property: JsonPropertyName("targetIds")] IReadOnlyList<string> TargetIds);

internal sealed record TargetDamageEvent(
    [property: JsonPropertyName("sequence")] long Sequence,
    [property: JsonPropertyName("gameTick")] int GameTick,
    [property: JsonPropertyName("targetId")] string TargetId,
    [property: JsonPropertyName("damageDef")] string DamageDef,
    [property: JsonPropertyName("instigatorId")] string InstigatorId,
    [property: JsonPropertyName("requestedAmount")] float? RequestedAmount,
    [property: JsonPropertyName("returnedAmount")] float? ReturnedAmount,
    [property: JsonPropertyName("branch")] string Branch,
    [property: JsonPropertyName("outcome")] string Outcome);

internal sealed record TargetDamageInterval(
    [property: JsonPropertyName("after")] TargetDamageCursor After,
    [property: JsonPropertyName("cursor")] TargetDamageCursor Cursor,
    [property: JsonPropertyName("baseline")] TargetDamageBoundary Baseline,
    [property: JsonPropertyName("events")] TargetDamageEvent[] Events,
    [property: JsonPropertyName("truncated")] bool Truncated,
    [property: JsonPropertyName("samplingGap")] bool SamplingGap,
    [property: JsonPropertyName("issue")] string Issue)
{
    [JsonPropertyName("success")] public bool Success => true;
    [JsonPropertyName("complete")] public bool Complete => !Truncated && !SamplingGap;
    [JsonPropertyName("count")] public int? Count => Complete ? Events.Length : null;
    [JsonPropertyName("beforeBaselineKnown")] public bool BeforeBaselineKnown => false;
}
