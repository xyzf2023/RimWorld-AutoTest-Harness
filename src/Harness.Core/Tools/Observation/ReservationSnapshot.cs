using System;
using System.Collections.Generic;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class ReservationSnapshot
{
    private const string DefaultLayer = "@default";

    [NativeTool("rimautotest/read_reservations", ReadOnly = true)]
    public static object ReadReservations(string mapId, string thingId = null, int? x = null, int? z = null,
        string layer = null, int limit = 128)
    {
        if (limit < 1 || limit > 1024) throw new ArgumentOutOfRangeException(nameof(limit), "limit must be 1..1024.");
        if (Current.ProgramState != ProgramState.Playing)
            throw new InvalidOperationException("A loaded game is required to read reservations.");
        var moment = new SnapshotMoment(Current.Game);
        var map = SceneIdentity.FindLoadedMap(mapId, out _);
        if (map == null || map.GetUniqueLoadID() != mapId)
            throw new ArgumentException("An exact, uniquely loaded map ID is required.");
        var target = ResolveTarget(map, thingId, x, z);
        var identity = PawnJobTarget.Capture(target, mapId);
        if (identity.MapId != mapId || identity.ThingId != thingId)
            throw new InvalidOperationException("Reservation target has no stable identity on this map.");

        Def namedLayer = null;
        if (layer != null && layer != DefaultLayer)
        {
            if (string.IsNullOrWhiteSpace(layer)) throw new ArgumentException("Reservation layer must not be blank.");
            var lookup = LoadedDefSnapshot.Lookup<ReservationLayerDef>(layer);
            if (lookup.status != "found") throw new ArgumentException("Reservation layer is missing or ambiguous: " + layer);
            namedLayer = lookup.def;
        }

        var records = map.reservationManager?.ReservationsReadOnly ??
            throw new InvalidOperationException("Map reservation records are unavailable.");
        int totalCount = 0;
        var entries = new List<object>();
        foreach (var record in records)
        {
            if (record == null || !record.Target.IsValid)
                throw new InvalidOperationException("Reservation has an unreadable target.");
            if (record.Target != target) continue;
            string actualLayer = record.Layer?.defName;
            if (record.Layer != null && string.IsNullOrWhiteSpace(actualLayer))
                throw new InvalidOperationException("Reservation has an unidentified layer.");
            if (layer != null && actualLayer != (layer == DefaultLayer ? null : layer)) continue;
            if (namedLayer != null && !ReferenceEquals(record.Layer, namedLayer))
                throw new InvalidOperationException("Reservation layer disagrees with the loaded Def.");

            // 登记行指向具体作业，不能用 Pawn 当前作业代替；超出返回上限的行同样核对身份。
            var pawn = record.Claimant;
            string claimantId = pawn?.thingIDNumber >= 0 && !pawn.Destroyed ? pawn.GetUniqueLoadID() : null;
            if (string.IsNullOrWhiteSpace(claimantId)) throw new InvalidOperationException("Reservation has no stable claimant ID.");
            var job = PawnJobInstance.Identity(record.Job);
            ++totalCount;
            if (entries.Count < limit)
                entries.Add(new { claimantId, jobId = job.JobId, jobDef = job.JobDef, layer = actualLayer,
                    stackCount = record.StackCount, maxPawns = record.MaxPawns });
        }

        return new { success = true, readOnly = true, gameId = moment.VerifiedGameId(), gameTick = moment.Tick,
            mapId, target = identity, layer, limit, totalCount, complete = totalCount == entries.Count,
            truncated = totalCount != entries.Count, entries };
    }

    private static LocalTargetInfo ResolveTarget(Map map, string thingId, int? x, int? z)
    {
        if (thingId == null)
        {
            if (!x.HasValue || !z.HasValue) throw new ArgumentException("Provide thingId or both x and z.");
            var cell = new IntVec3(x.Value, 0, z.Value);
            if (!cell.InBounds(map)) throw new ArgumentException("Reservation target cell is outside the requested map.");
            return cell;
        }
        if (x.HasValue || z.HasValue || string.IsNullOrWhiteSpace(thingId))
            throw new ArgumentException("A Thing target requires an exact thingId without coordinates.");
        Thing match = null;
        foreach (var thing in SceneIdentity.LiveMapThings(map))
        {
            if (thing.thingIDNumber < 0 || thing.Map != map || thing.GetUniqueLoadID() != thingId) continue;
            if (match != null) throw new InvalidOperationException("Ambiguous reservation target ID: " + thingId);
            match = thing;
        }
        return match ?? throw new InvalidOperationException("Reservation target is missing on the requested map: " + thingId);
    }
}
