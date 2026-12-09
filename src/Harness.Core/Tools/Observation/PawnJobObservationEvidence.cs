using System;
using System.Text.Json.Serialization;
using Verse;
using Verse.AI;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal sealed record PawnJobCursor(
    [property: JsonRequired, JsonPropertyName("epoch")] string Epoch,
    [property: JsonRequired, JsonPropertyName("sequence")] long Sequence,
    [property: JsonRequired, JsonPropertyName("ticksGame")] int TicksGame);

internal sealed record PawnJobTarget(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("thingId")] string ThingId = null,
    [property: JsonPropertyName("mapId")] string MapId = null,
    [property: JsonPropertyName("x")] int? X = null,
    [property: JsonPropertyName("z")] int? Z = null)
{
    internal static PawnJobTarget Capture(LocalTargetInfo target, string pawnMapId)
    {
        if (target.HasThing)
        {
            Thing thing = target.Thing;
            string id = thing?.thingIDNumber >= 0 ? thing.GetUniqueLoadID() : null;
            return string.IsNullOrWhiteSpace(id) ? new("unknown") : new("thing", id, thing.MapHeld?.GetUniqueLoadID());
        }
        if (!target.IsValid) return new("none");
        return string.IsNullOrWhiteSpace(pawnMapId) ? new("unknown") :
            new("cell", MapId: pawnMapId, X: target.Cell.x, Z: target.Cell.z);
    }
}

internal sealed record PawnJobInstance(
    [property: JsonPropertyName("jobId")] int JobId,
    [property: JsonPropertyName("jobDef")] string JobDef,
    [property: JsonPropertyName("targetA")] PawnJobTarget TargetA,
    [property: JsonPropertyName("targetB")] PawnJobTarget TargetB,
    [property: JsonPropertyName("targetC")] PawnJobTarget TargetC)
{
    [JsonPropertyName("billId")] public string BillId { get; init; }

    internal bool TargetsKnown => TargetA.Kind != "unknown" && TargetB.Kind != "unknown" && TargetC.Kind != "unknown";

    internal static (int JobId, string JobDef) Identity(Job job)
    {
        if (job == null || job.loadID < 0 || string.IsNullOrWhiteSpace(job.def?.defName))
            throw new InvalidOperationException("Job has no stable instance ID or Def.");
        return (job.loadID, job.def.defName);
    }

    internal static PawnJobInstance Capture(Job job, string pawnMapId)
    {
        if (job == null) return null;
        var identity = Identity(job);
        return new(identity.JobId, identity.JobDef, PawnJobTarget.Capture(job.targetA, pawnMapId),
            PawnJobTarget.Capture(job.targetB, pawnMapId), PawnJobTarget.Capture(job.targetC, pawnMapId))
            { BillId = BillIdentity.Read(job.bill) };
    }
}

internal sealed record PawnJobBoundary(
    [property: JsonPropertyName("gameId")] string GameId,
    [property: JsonPropertyName("gameTick")] int GameTick,
    [property: JsonPropertyName("pawnId")] string PawnId,
    [property: JsonPropertyName("mapId")] string MapId,
    [property: JsonPropertyName("job")] PawnJobInstance Job);

internal sealed record PawnJobEvent(
    [property: JsonPropertyName("sequence")] long Sequence,
    [property: JsonPropertyName("gameTick")] int GameTick,
    [property: JsonPropertyName("pawnId")] string PawnId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("job")] PawnJobInstance Job,
    [property: JsonPropertyName("condition")] string Condition,
    [property: JsonPropertyName("outcome")] string Outcome);

internal sealed record PawnJobInterval(
    [property: JsonPropertyName("after")] PawnJobCursor After,
    [property: JsonPropertyName("cursor")] PawnJobCursor Cursor,
    [property: JsonPropertyName("baseline")] PawnJobBoundary Baseline,
    [property: JsonPropertyName("endpoint")] PawnJobBoundary Endpoint,
    [property: JsonPropertyName("events")] PawnJobEvent[] Events,
    [property: JsonPropertyName("truncated")] bool Truncated,
    [property: JsonPropertyName("samplingGap")] bool SamplingGap,
    [property: JsonPropertyName("issue")] string Issue)
{
    [JsonPropertyName("success")] public bool Success => true;
    [JsonPropertyName("complete")] public bool Complete => !SamplingGap && !Truncated;
    [JsonPropertyName("count")] public int? Count => Complete ? Events.Length : null;
    [JsonPropertyName("beforeBaselineKnown")] public bool BeforeBaselineKnown => false;
}
