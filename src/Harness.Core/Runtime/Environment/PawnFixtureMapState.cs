using System;
using System.Collections.Generic;
using RimWorld.Planet;
using Verse;

namespace RimWorldAutoTestHarness.Runtime.Environment;

// 地图移除时释放待入图角色。已入图角色与编队由原版序列化，夹具仅保存标识。
internal sealed class PawnFixtureMapState : MapComponent
{
    private List<PawnFixtureRecord> pawns = new();
    private HashSet<string> ownedLords = new(StringComparer.Ordinal);
    private int lastMapTick = -1;

    public PawnFixtureMapState(Map map) : base(map) { }

    internal List<PawnFixtureRecord> Pawns => pawns;
    internal HashSet<string> OwnedLords => ownedLords;
    internal int LastMapTick => lastMapTick;

    public override void MapComponentTick()
    {
        if (pawns.Count != 0)
            lastMapTick = Find.TickManager.TicksGame;
    }

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref pawns, "pawns", LookMode.Deep);
        Scribe_Collections.Look(ref ownedLords, "ownedLords", LookMode.Value);
        Scribe_Values.Look(ref lastMapTick, "lastMapTick", -1);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            pawns ??= new List<PawnFixtureRecord>();
            ownedLords ??= new HashSet<string>(StringComparer.Ordinal);
        }
    }

    public override void MapRemoved()
    {
        foreach (PawnFixtureRecord record in pawns)
        {
            Pawn pawn = record.PreparedPawn;
            if (pawn == null || pawn.Destroyed || pawn.Spawned || pawn.holdingOwner != null || pawn.IsWorldPawn())
                continue;
            try
            {
                pawn.Destroy();
            }
            catch (Exception ex)
            {
                Log.Error($"[RimWorldAutoTestHarness] 目标地图移除时清理待入图角色 {record.PawnId} 失败: {ex}");
            }
        }
        pawns.Clear();
        ownedLords.Clear();
    }
}

internal sealed class PawnFixtureRecord : IExposable
{
    internal string PawnId;
    internal Pawn PreparedPawn;
    internal string PawnKindDefName;
    internal string FactionId;
    internal int PreparedTick;
    internal int ArrivalTick = -1;
    internal IntVec3 RequestedPosition = IntVec3.Invalid;

    public PawnFixtureRecord() { }

    public void ExposeData()
    {
        Scribe_Values.Look(ref PawnId, "pawnId");
        Scribe_Deep.Look(ref PreparedPawn, "preparedPawn");
        Scribe_Values.Look(ref PawnKindDefName, "pawnKindDefName");
        Scribe_Values.Look(ref FactionId, "factionId");
        Scribe_Values.Look(ref PreparedTick, "preparedTick");
        Scribe_Values.Look(ref ArrivalTick, "arrivalTick", -1);
        Scribe_Values.Look(ref RequestedPosition, "requestedPosition", IntVec3.Invalid);
    }
}
