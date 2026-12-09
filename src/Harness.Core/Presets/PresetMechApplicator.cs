using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorldAutoTestHarness.Presets.Data;
using Verse;

namespace RimWorldAutoTestHarness.Presets
{
    internal sealed class PresetMechApplicator
    {
        internal const string BandwidthDefName = "RimAutoTest_DevBandwidth";
        private readonly StartPreset start;
        private readonly IReadOnlyList<Pawn> startingPawns;
        private readonly Dictionary<string, Pawn> presetPawns = new Dictionary<string, Pawn>(StringComparer.Ordinal);
        private readonly List<Pawn> bandwidthPawns = new List<Pawn>();
        private readonly List<MechEntry> entries;
        private HediffDef bandwidthDef;

        internal PresetMechApplicator(PresetRoot preset, IReadOnlyList<Pawn> startingPawns)
        {
            start = preset.start;
            this.startingPawns = startingPawns;
            var enabledPawns = preset.pawns.Where(x => x.enabled).ToList();
            for (int i = 0; i < enabledPawns.Count && i < startingPawns.Count; i++)
                if (!string.IsNullOrWhiteSpace(enabledPawns[i].id)) presetPawns.Add(enabledPawns[i].id, startingPawns[i]);
            entries = start.mechs.Select(request => new MechEntry(request)).ToList();
        }

        internal void Apply(Map map, IntVec3 spot, PresetStartReport report)
        {
            if (!start.testBandwidth && entries.Count == 0) return;
            if (!ModsConfig.BiotechActive)
            {
                report.Fail("mechs_require_biotech");
                return;
            }
            if (start.testBandwidth) AddBandwidth(map, report);
            foreach (var entry in entries) Spawn(entry, map, spot, report);
        }

        private void AddBandwidth(Map map, PresetStartReport report)
        {
            bandwidthDef = StartPresetResolver.FindDef<HediffDef>(BandwidthDefName);
            if (bandwidthDef == null)
            {
                report.Fail("bandwidth_def_missing", BandwidthDefName);
                return;
            }
            // 起始人物可能仍在空投舱中；同时覆盖剧本额外放置的开局自由殖民者。
            foreach (var pawn in startingPawns.Concat(map.mapPawns.FreeColonists).Distinct())
            {
                if (pawn == null || pawn.Destroyed || pawn.Dead || !pawn.IsColonist || pawn.health?.hediffSet == null) continue;
                bandwidthPawns.Add(pawn);
                try
                {
                    if (!pawn.health.hediffSet.HasHediff(bandwidthDef)) pawn.health.AddHediff(bandwidthDef);
                }
                catch (Exception ex) { report.Fail("bandwidth_application_failed", pawn.GetUniqueLoadID(), ex.Message); }
            }
        }

        private void Spawn(MechEntry entry, Map map, IntVec3 spot, PresetStartReport report)
        {
            var request = entry.Request;
            var kind = StartPresetResolver.FindDef<PawnKindDef>(request.pawnKindDefName);
            if (kind?.race?.race?.IsMechanoid != true || kind.race.GetCompProperties<CompProperties_OverseerSubject>() == null || request.count <= 0)
            {
                report.Fail("invalid_mech_kind", request.pawnKindDefName, request.count);
                return;
            }
            bool wantsOverseer = !string.IsNullOrWhiteSpace(request.overseerPresetId) || request.overseerStartingIndex >= 0;
            if (!string.IsNullOrWhiteSpace(request.overseerPresetId))
                presetPawns.TryGetValue(request.overseerPresetId, out entry.Overseer);
            else if (request.overseerStartingIndex >= 0 && request.overseerStartingIndex < startingPawns.Count)
                entry.Overseer = startingPawns[request.overseerStartingIndex];
            Pawn target = entry.Overseer;
            if (wantsOverseer && (target == null || target.Destroyed || target.Dead || target.Faction != Faction.OfPlayer ||
                target.mechanitor == null || target.relations == null))
            {
                report.Fail("mech_overseer_unavailable", kind.defName, request.overseerPresetId, request.overseerStartingIndex, target?.GetUniqueLoadID());
                target = null;
            }

            for (int i = 0; i < request.count; i++)
            {
                Pawn mech = null;
                try
                {
                    mech = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, Faction.OfPlayer,
                        PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, allowDead: false, allowDowned: false));
                    if (!GenPlace.TryPlaceThing(mech, spot, map, ThingPlaceMode.Near))
                    {
                        report.Fail("mech_placement_failed", kind.defName, i);
                        break;
                    }
                    entry.Spawned.Add(mech);
                    if (target == null || mech.relations == null || mech.GetOverseer() == target) continue;
                    // 按原版的监管者关系回调加入控制组，由机械师组件计算当前可用带宽。
                    mech.GetOverseer()?.relations.RemoveDirectRelation(PawnRelationDefOf.Overseer, mech);
                    target.relations.AddDirectRelation(PawnRelationDefOf.Overseer, mech);
                }
                catch (Exception ex)
                {
                    report.Fail("mech_spawn_failed", kind.defName, i, ex.Message);
                    break;
                }
                finally
                {
                    if (mech is { Destroyed: false, Spawned: false }) mech.Destroy(DestroyMode.Vanish);
                }
            }
        }

        internal void Observe(Map map, PresetStartReport report)
        {
            report.Evidence["bandwidth"] = bandwidthPawns.Select(pawn =>
            {
                var hediffs = pawn.health.hediffSet.hediffs.Where(x => x.def == bandwidthDef).ToArray();
                var offsets = hediffs.SelectMany(x => x.CurStage?.statOffsets ?? new List<StatModifier>()).ToArray();
                float bandwidthOffset = offsets.Where(x => x.stat == StatDefOf.MechBandwidth).Sum(x => x.value);
                float controlGroupOffset = offsets.Where(x => x.stat == StatDefOf.MechControlGroups).Sum(x => x.value);
                if (hediffs.Length != 1 || bandwidthOffset != 200 || controlGroupOffset != 5)
                    report.Fail("bandwidth_effect_mismatch", pawn.GetUniqueLoadID(), hediffs.Length, bandwidthOffset, controlGroupOffset);
                return new { pawnId = pawn.GetUniqueLoadID(), hediffDefName = BandwidthDefName, hediffCount = hediffs.Length,
                    bandwidthOffset, controlGroupOffset, totalBandwidth = pawn.mechanitor?.TotalBandwidth,
                    totalControlGroups = pawn.mechanitor?.TotalAvailableControlGroups };
            }).ToArray();

            report.Evidence["mechs"] = entries.Select(entry =>
            {
                int spawnedCount = 0;
                bool wantsOverseer = !string.IsNullOrWhiteSpace(entry.Request.overseerPresetId) || entry.Request.overseerStartingIndex >= 0;
                var pawns = entry.Spawned.Select(mech =>
                {
                    var overseer = mech.GetOverseer();
                    bool spawned = mech.Spawned && mech.Map == map && !mech.Dead && mech.Faction == Faction.OfPlayer &&
                        mech.kindDef.defName == entry.Request.pawnKindDefName;
                    if (spawned) spawnedCount++;
                    bool controlled = overseer?.mechanitor?.ControlledPawns.Contains(mech) == true;
                    if (wantsOverseer && (overseer == null || overseer != entry.Overseer || !controlled))
                        report.Fail("mech_control_mismatch", mech.GetUniqueLoadID(), entry.Overseer?.GetUniqueLoadID(), overseer?.GetUniqueLoadID(),
                            controlled, overseer?.mechanitor?.UsedBandwidth, overseer?.mechanitor?.TotalBandwidth);
                    return new { pawnId = mech.GetUniqueLoadID(), spawned, overseerPawnId = overseer?.GetUniqueLoadID(), controlled,
                        overseerUsedBandwidth = overseer?.mechanitor?.UsedBandwidth, overseerTotalBandwidth = overseer?.mechanitor?.TotalBandwidth };
                }).ToArray();
                if (spawnedCount != entry.Request.count) report.Fail("mech_count_mismatch", entry.Request.pawnKindDefName, entry.Request.count, spawnedCount);
                return new { pawnKindDefName = entry.Request.pawnKindDefName, requestedCount = entry.Request.count, spawnedCount,
                    overseerPresetId = entry.Request.overseerPresetId, overseerStartingIndex = entry.Request.overseerStartingIndex,
                    requestedOverseerPawnId = entry.Overseer?.GetUniqueLoadID(), pawns };
            }).ToArray();
        }

        private sealed class MechEntry(MechPreset request)
        {
            public readonly MechPreset Request = request;
            public readonly List<Pawn> Spawned = new List<Pawn>();
            public Pawn Overseer;
        }
    }
}
