using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using RimWorld;
using RimWorld.Planet;
using RimWorldAutoTestHarness.Tools;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;
using Verse.AI.Group;

namespace RimWorldAutoTestHarness.Runtime.Environment;

/// <summary>准备角色时应用的健康状态定义；拒绝 JSON 中未知的字段。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class PawnFixtureHediff
{
    /// <summary>要应用的 Hediff Def 名称。</summary>
    [JsonPropertyName("defName")] public string DefName { get; init; }
    /// <summary>身体部位在 BodyDef 中的索引；空值表示全身。</summary>
    [JsonPropertyName("bodyPartIndex")] public int? BodyPartIndex { get; init; }
    /// <summary>指定的严重度；空值沿用 Hediff 的初始值。</summary>
    [JsonPropertyName("severity")] public float? Severity { get; init; }
}

/// <summary>角色测试资源的操作结果，携带身份、生命周期位置与健康证据。</summary>
public sealed class PawnFixtureResult
{
    /// <summary>操作是否成功。</summary>
    [JsonPropertyName("success")] public bool Success => Error == null;
    /// <summary>结构化错误；成功时为空。</summary>
    [JsonPropertyName("error")] public PawnFixtureError Error { get; internal init; }
    /// <summary>角色实例的稳定标识。</summary>
    [JsonPropertyName("pawnId")] public string PawnId { get; internal init; }
    /// <summary>角色种类的 Def 名称。</summary>
    [JsonPropertyName("pawnKindDefName")] public string PawnKindDefName { get; internal init; }
    /// <summary>测试资源所属地图的标识。</summary>
    [JsonPropertyName("mapId")] public string MapId { get; internal init; }
    /// <summary>角色预定进入的地图标识。</summary>
    [JsonPropertyName("targetMapId")] public string TargetMapId { get; internal init; }
    /// <summary>派系实例的稳定标识。</summary>
    [JsonPropertyName("factionId")] public string FactionId { get; internal init; }
    /// <summary>派系类型的 Def 名称。</summary>
    [JsonPropertyName("factionDefName")] public string FactionDefName { get; internal init; }
    /// <summary>派系是否敌对玩家；无法确定时为空。</summary>
    [JsonPropertyName("hostileToPlayer")] public bool? HostileToPlayer { get; internal init; }
    /// <summary>角色所属领主组标识；无领主组时为空。</summary>
    [JsonPropertyName("lordId")] public string LordId { get; internal init; }
    /// <summary>领主组任务的类型名称。</summary>
    [JsonPropertyName("lordJobType")] public string LordJobType { get; internal init; }
    /// <summary>测试角色资源的生命周期阶段。</summary>
    [JsonPropertyName("phase")] public string Phase { get; internal init; }
    /// <summary>本次描述的游戏 tick。</summary>
    [JsonPropertyName("tick")] public int? Tick { get; internal init; }
    /// <summary>角色准备完成时的游戏 tick。</summary>
    [JsonPropertyName("preparedTick")] public int? PreparedTick { get; internal init; }
    /// <summary>角色进入地图时的游戏 tick。</summary>
    [JsonPropertyName("arrivalTick")] public int? ArrivalTick { get; internal init; }
    /// <summary>最后一次确认角色位于地图中的游戏 tick。</summary>
    [JsonPropertyName("lastMapTick")] public int? LastMapTick { get; internal init; }
    /// <summary>角色当前或最后确认的格子坐标。</summary>
    [JsonPropertyName("position")] public PawnFixturePosition Position { get; internal init; }
    /// <summary>角色的健康快照；无法读取时为空。</summary>
    [JsonPropertyName("health")] public PawnHealthSnapshot Health { get; internal init; }
}

/// <summary>角色准备、入图或移除操作的结构化错误。</summary>
/// <param name="Code">机器可读的错误代码。</param>
/// <param name="Message">错误原因的说明文本。</param>
public sealed record PawnFixtureError(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message);

/// <summary>角色在地图中的格子坐标。</summary>
/// <param name="X">地图格子的横坐标。</param>
/// <param name="Z">地图格子的纵坐标。</param>
public sealed record PawnFixturePosition(
    [property: JsonPropertyName("x")] int X,
    [property: JsonPropertyName("z")] int Z);

// C# 用例和原生工具均在游戏主线程调用。准备和入图之间无需推进游戏。
/// <summary>在游戏主线程管理测试拥有的角色；准备、入图和移除操作要求游戏暂停。</summary>
public static class PawnFixture
{
    /// <summary>创建暂停状态下待入图的角色，并验证指定派系、角色种类和健康状态。</summary>
    [NativeTool("rimautotest/prepare_pawn")]
    public static PawnFixtureResult Prepare(string mapId, string pawnKindDefName,
        string factionDefName = null, string factionId = null, bool factionless = false,
        PawnFixtureHediff[] hediffs = null, int? x = null, int? z = null)
        => Run(mapId, null, () =>
        {
            Map map = ResolveMap(mapId);
            int preparedTick = RequirePaused();
            var kind = ResolveKind(pawnKindDefName);
            var faction = ResolveFaction(factionDefName, factionId, factionless);
            IntVec3 position = ReadPosition(x, z);
            if (x.HasValue) ResolvePosition(map, kind.race, position);
            var state = map.GetComponent<PawnFixtureMapState>();
            var requested = ResolveHediffs(kind, hediffs);
            Pawn pawn = null;
            PawnFixtureRecord record = null;
            try
            {
                pawn = Generate(kind, faction, canGenerateRelations: false);
                VerifyPreparedPawn(pawn, kind, faction);
                ApplyHediffs(pawn, requested);
                VerifyPreparedPawn(pawn, kind, faction);
                VerifyNoTicks(preparedTick);
                record = new PawnFixtureRecord
                {
                    PawnId = pawn.GetUniqueLoadID(),
                    PawnKindDefName = pawn.kindDef.defName,
                    FactionId = pawn.Faction?.GetUniqueLoadID(),
                    PreparedPawn = pawn,
                    PreparedTick = preparedTick,
                    RequestedPosition = position
                };
                state.Pawns.Add(record);
                return Describe(state, record, pawn);
            }
            catch (Exception failure)
            {
                if (record != null) state.Pawns.Remove(record);
                RollBackPawn(pawn, failure);
                throw;
            }
        });

    /// <summary>将已准备的角色放入指定地图，可加入指定的领主组。</summary>
    [NativeTool("rimautotest/spawn_prepared_pawn")]
    public static PawnFixtureResult Spawn(string mapId, string pawnId, string lordMode = "none",
        string lordId = null, int? x = null, int? z = null)
        => Run(mapId, pawnId, () =>
        {
            Map map = ResolveMap(mapId);
            int arrivalTick = RequirePaused();
            var state = map.GetComponent<PawnFixtureMapState>();
            PawnFixtureRecord record = FindRecord(state, pawnId);
            Pawn pawn = record.PreparedPawn;
            if (!IsPrepared(pawn))
                throw new PawnFixtureException("PawnNotPrepared", $"Pawn '{pawnId}' is no longer staged for entry.");
            if (pawn.Faction?.GetUniqueLoadID() != record.FactionId ||
                (pawn.Faction != null && !Find.FactionManager.AllFactionsListForReading.Contains(pawn.Faction)))
                throw new PawnFixtureException("PreparedFactionUnavailable", $"The prepared faction '{record.FactionId}' of '{pawnId}' is no longer available.");
            if (pawn.kindDef?.defName != record.PawnKindDefName)
                throw new PawnFixtureException("PreparedPawnKindChanged", $"Pawn '{pawnId}' no longer has PawnKindDef '{record.PawnKindDefName}'.");
            IntVec3 requested = ReadPosition(x, z);
            IntVec3 cell = ResolvePosition(map, pawn.def, x.HasValue ? requested : record.RequestedPosition);
            Lord lord = ResolveLord(map, state, pawn, lordMode, lordId);
            Lord created = null;
            Faction faction = pawn.Faction;
            PawnKindDef kind = pawn.kindDef;
            try
            {
                // 地图会深度保存已生成角色，因此入图后只保存标识和时点。
                record.PreparedPawn = null;
                SpawnIntoMap(pawn, kind, faction, cell, map);
                if (pawn.GetLord() != null)
                    throw new PawnFixtureException("UnexpectedLord", $"Pawn '{pawnId}' was assigned a Lord during spawn setup.");
                if (lordMode == "new")
                {
                    created = LordMaker.MakeNewLord(faction, new LordJob_DefendPoint(cell, addFleeToil: false), map);
                    lord = created ?? throw new PawnFixtureException("LordCreationFailed", $"Could not create a Lord for '{pawnId}'.");
                }
                if (lord != null)
                {
                    if (!map.lordManager.lords.Contains(lord) || lord.faction != pawn.Faction || !lord.CanAddPawn(pawn))
                        throw new PawnFixtureException("LordMembershipRejected", $"Lord '{lord.GetUniqueLoadID()}' cannot accept '{pawnId}'.");
                    lord.AddPawn(pawn);
                }
                if (pawn.GetLord() != lord || (lord != null && !lord.ownedPawns.Contains(pawn)))
                    throw new PawnFixtureException("LordMembershipMismatch", $"Pawn '{pawnId}' did not acquire the requested Lord membership.");
                VerifyArrival(pawn, kind, faction, cell, map);
                VerifyNoTicks(arrivalTick);
                record.ArrivalTick = arrivalTick;
                PawnFixtureResult result = Describe(state, record, pawn);
                if (created != null) state.OwnedLords.Add(created.GetUniqueLoadID());
                return result;
            }
            catch (Exception failure)
            {
                RollBackPawn(pawn, failure);
                state.Pawns.Remove(record);
                if (created != null && map.lordManager.lords.Contains(created) && created.ownedPawns.Count == 0)
                    map.lordManager.RemoveLord(created);
                throw;
            }
        });

    /// <summary>读取测试拥有角色的当前生命周期和健康状态。</summary>
    [NativeTool("rimautotest/read_pawn_fixture")]
    public static PawnFixtureResult Read(string mapId, string pawnId)
        => Run(mapId, pawnId, () =>
        {
            Map map = ResolveMap(mapId);
            var state = map.GetComponent<PawnFixtureMapState>();
            PawnFixtureRecord record = FindRecord(state, pawnId);
            Pawn pawn = CurrentPawn(map, record);
            return Describe(state, record, pawn);
        });

    /// <summary>移除测试拥有的角色，并返回移除阶段及角色身份。</summary>
    [NativeTool("rimautotest/remove_pawn_fixture")]
    public static PawnFixtureResult Remove(string mapId, string pawnId)
        => Run(mapId, pawnId, () =>
        {
            Map map = ResolveMap(mapId);
            RequirePaused();
            var state = map.GetComponent<PawnFixtureMapState>();
            PawnFixtureRecord record = FindRecord(state, pawnId);
            Pawn pawn = CurrentPawn(map, record);
            if (pawn == null)
                throw new PawnFixtureException("PawnDeparted", $"Owned pawn '{pawnId}' has left '{mapId}' and cannot be removed there.");
            Lord oldLord = pawn.GetLord();
            DestroyPawn(pawn);
            if (oldLord != null && state.OwnedLords.Contains(oldLord.GetUniqueLoadID()) && oldLord.ownedPawns.Count == 0)
            {
                if (map.lordManager.lords.Contains(oldLord)) map.lordManager.RemoveLord(oldLord);
                state.OwnedLords.Remove(oldLord.GetUniqueLoadID());
            }
            state.Pawns.Remove(record);
            return new PawnFixtureResult
            {
                PawnId = pawnId, TargetMapId = mapId, PawnKindDefName = record.PawnKindDefName,
                Phase = "removed", Tick = Find.TickManager.TicksGame
            };
        });

    internal static Pawn ResolvePreparedPawn(string pawnId)
    {
        if (Current.Game == null) return null;
        foreach (Map map in Find.Maps)
        {
            Pawn pawn = map.GetComponent<PawnFixtureMapState>()?.Pawns.Find(r => r.PawnId == pawnId)?.PreparedPawn;
            if (IsPrepared(pawn)) return pawn;
        }
        return null;
    }

    internal static PawnKindDef ResolveKind(string pawnKindDefName)
    {
        var kind = string.IsNullOrWhiteSpace(pawnKindDefName) ? null : DefDatabase<PawnKindDef>.GetNamedSilentFail(pawnKindDefName);
        if (kind?.race?.race == null)
            throw new PawnFixtureException("UnknownPawnKind", $"PawnKindDef '{pawnKindDefName}' was not found or has no pawn race.");
        return kind;
    }

    internal static Faction ResolveFaction(string factionDefName, string factionId, bool factionless)
    {
        if (factionless)
        {
            if (factionDefName != null || factionId != null)
                throw new PawnFixtureException("InvalidFactionSelector", "factionless cannot be combined with factionDefName or factionId.");
            return null;
        }
        if (factionDefName == null && factionId == null)
            throw new PawnFixtureException("MissingFactionSelector", "Specify factionDefName, factionId or factionless=true.");
        var matches = Find.FactionManager.AllFactionsListForReading.Where(faction => faction != null &&
            (factionDefName == null || faction.def?.defName == factionDefName) &&
            (factionId == null || faction.GetUniqueLoadID() == factionId)).ToArray();
        if (matches.Length == 0)
            throw new PawnFixtureException("UnknownFaction", $"No current faction matches factionDefName='{factionDefName}', factionId='{factionId}'.");
        if (matches.Length > 1)
            throw new PawnFixtureException("AmbiguousFaction", $"FactionDef '{factionDefName}' matches {matches.Length} factions. Choose factionId: {string.Join(", ", matches.Select(f => f.GetUniqueLoadID()))}.");
        return matches[0];
    }

    internal static Pawn SpawnImmediate(Map map, PawnKindDef kind, Faction faction, int? x, int? z)
    {
        IntVec3 cell = ResolvePosition(map, kind.race, ReadPosition(x, z));
        Pawn pawn = Generate(kind, faction, canGenerateRelations: true);
        try
        {
            SpawnIntoMap(pawn, kind, faction, cell, map);
            return pawn;
        }
        catch (Exception failure)
        {
            RollBackPawn(pawn, failure);
            throw;
        }
    }

    private static Map ResolveMap(string mapId)
    {
        Map map = Current.ProgramState == ProgramState.Playing && Current.Game != null && !string.IsNullOrWhiteSpace(mapId)
            ? Find.Maps.Find(candidate => candidate.GetUniqueLoadID() == mapId)
            : null;
        if (map?.GetComponent<PawnFixtureMapState>() == null || map.mapPawns == null || map.lordManager == null)
            throw new PawnFixtureException("TargetMapUnavailable", $"Target map '{mapId}' is not loaded or has no pawn fixture, pawn registry or Lord manager.");
        return map;
    }

    private static int RequirePaused()
    {
        if (Find.TickManager?.Paused != true)
            throw new PawnFixtureException("GameNotPaused", "Pause the game before mutating a pawn fixture.");
        return Find.TickManager.TicksGame;
    }

    private static void VerifyNoTicks(int expectedTick)
    {
        int actualTick = RequirePaused();
        if (actualTick != expectedTick)
            throw new PawnFixtureException("PawnFixtureTickAdvanced", $"Game tick changed from {expectedTick} to {actualTick} while arranging the pawn fixture.");
    }

    private static PawnFixtureRecord FindRecord(PawnFixtureMapState state, string pawnId)
        => state.Pawns.Find(record => record.PawnId == pawnId)
           ?? throw new PawnFixtureException("PawnFixtureNotFound", $"No fixture owns '{pawnId}' on '{state.map.GetUniqueLoadID()}'.");

    private static bool IsPrepared(Pawn pawn)
        => pawn != null && !pawn.Destroyed && !pawn.Dead && !pawn.Spawned && pawn.holdingOwner == null && !pawn.IsWorldPawn();

    private static void VerifyPreparedPawn(Pawn pawn, PawnKindDef kind, Faction faction)
    {
        if (!IsPrepared(pawn) || pawn.kindDef != kind || pawn.Faction != faction)
            throw new PawnFixtureException("InvalidPreparedPawn", $"Generated PawnKindDef '{kind.defName}' must remain alive, unheld and off-map in faction '{faction?.GetUniqueLoadID()}'.");
    }

    private static Pawn CurrentPawn(Map map, PawnFixtureRecord record)
        => IsPrepared(record.PreparedPawn)
            ? record.PreparedPawn
            : map.mapPawns.AllPawnsSpawned.FirstOrDefault(pawn => pawn.GetUniqueLoadID() == record.PawnId);

    private static PawnFixtureResult Describe(PawnFixtureMapState state, PawnFixtureRecord record, Pawn pawn)
    {
        Lord lord = pawn?.GetLord();
        Map actualMap = pawn?.Map;
        int arrivalTick = pawn?.Spawned == true ? pawn.TickSpawned : record.ArrivalTick;
        string phase;
        if (pawn == null) phase = "departed";
        else if (!pawn.Spawned) phase = "prepared";
        else phase = state.LastMapTick > arrivalTick ? "advanced" : "arrived";
        return new PawnFixtureResult
        {
            PawnId = record.PawnId,
            PawnKindDefName = pawn?.kindDef?.defName ?? record.PawnKindDefName,
            MapId = actualMap?.GetUniqueLoadID(),
            TargetMapId = state.map.GetUniqueLoadID(),
            FactionId = pawn?.Faction?.GetUniqueLoadID(),
            FactionDefName = pawn?.Faction?.def?.defName,
            HostileToPlayer = pawn == null ? null : pawn.HostileTo(Faction.OfPlayer),
            LordId = lord?.GetUniqueLoadID(),
            LordJobType = lord?.LordJob?.GetType().FullName,
            Position = actualMap == null ? null : new PawnFixturePosition(pawn.Position.x, pawn.Position.z),
            Phase = phase,
            Tick = Find.TickManager.TicksGame,
            PreparedTick = record.PreparedTick,
            ArrivalTick = arrivalTick < 0 ? null : arrivalTick,
            LastMapTick = state.LastMapTick < 0 ? null : state.LastMapTick,
            Health = pawn == null ? null : PawnHealthSnapshot.Capture(pawn, PawnHealthSnapshot.MaximumEntries)
        };
    }

    private static IntVec3 ReadPosition(int? x, int? z)
    {
        if (x.HasValue != z.HasValue)
            throw new PawnFixtureException("IncompleteSpawnPosition", "Specify both x and z for an exact spawn position.");
        if (!x.HasValue) return IntVec3.Invalid;
        if (x.Value < 0 || z.Value < 0)
            throw new PawnFixtureException("SpawnPositionUnavailable", $"Spawn position ({x}, {z}) is outside the map.");
        return new IntVec3(x.Value, 0, z.Value);
    }

    private static IntVec3 ResolvePosition(Map map, ThingDef race, IntVec3 requested)
    {
        if (requested.IsValid)
        {
            if (CanPlace(requested)) return requested;
            throw new PawnFixtureException("SpawnPositionUnavailable", $"Spawn position ({requested.x}, {requested.z}) in '{map.GetUniqueLoadID()}' is out of bounds, fogged, obstructed or occupied.");
        }
        // 原版找格在初始点和最后的备用路径会跳过自定义校验，使用结果前再验证占格。
        if ((CellFinder.TryFindRandomSpawnCellForPawnNear(map.Center, map, out IntVec3 cell, 40, CanPlace) && CanPlace(cell)) ||
            CellFinder.TryFindRandomCell(map, CanPlace, out cell))
            return cell;
        throw new PawnFixtureException("NoSpawnCell", $"No unobstructed spawn position for '{race.defName}' in '{map.GetUniqueLoadID()}'.");

        bool CanPlace(IntVec3 center)
            => center.InBounds(map) && Fits(center, Rot4.North) &&
               (!race.randomizeRotationOnSpawn || Fits(center, Rot4.East) && Fits(center, Rot4.South) && Fits(center, Rot4.West));

        bool Fits(IntVec3 center, Rot4 rotation)
            => GenAdj.CellsOccupiedBy(center, rotation, race.Size).All(cell => cell.InBounds(map) &&
                cell.Standable(map) && !cell.Fogged(map) && !map.thingGrid.ThingsListAt(cell).Any(thing =>
                    thing is Pawn || thing.def.passability == Traversability.Impassable || GenSpawn.SpawningWipes(race, thing.def)));
    }

    private static Lord ResolveLord(Map map, PawnFixtureMapState state, Pawn pawn, string mode, string lordId)
    {
        if (mode != "none" && mode != "new" && mode != "join" || (mode == "join") != !string.IsNullOrWhiteSpace(lordId))
            throw new PawnFixtureException("InvalidLordSelector", "Choose lordMode none, new, or join. Only join requires lordId.");
        if (mode == "none") return null;
        if (pawn.Faction == null)
            throw new PawnFixtureException("LordFactionRequired", "A pawn needs a faction to be assigned to a fixture Lord.");
        if (mode == "new") return null;
        Lord lord = state.OwnedLords.Contains(lordId) ? map.lordManager.lords.Find(candidate => candidate.GetUniqueLoadID() == lordId) : null;
        if (lord == null)
            throw new PawnFixtureException("LordUnavailable", $"Fixture Lord '{lordId}' is not available on '{map.GetUniqueLoadID()}'.");
        if (lord.faction != pawn.Faction)
            throw new PawnFixtureException("LordFactionMismatch", $"Fixture Lord '{lordId}' is not in pawn faction '{pawn.Faction.GetUniqueLoadID()}'.");
        return lord;
    }

    private static Pawn Generate(PawnKindDef kind, Faction faction, bool canGenerateRelations)
    {
        var context = faction?.IsPlayer == true ? PawnGenerationContext.PlayerStarter : PawnGenerationContext.NonPlayer;
        Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction, context,
            forceGenerateNewPawn: true, canGeneratePawnRelations: canGenerateRelations));
        return pawn ?? throw new PawnFixtureException("PawnGenerationFailed", $"PawnGenerator returned no pawn for '{kind.defName}'.");
    }

    private static void SpawnIntoMap(Pawn pawn, PawnKindDef kind, Faction faction, IntVec3 cell, Map map)
    {
        if (pawn.Faction != faction && pawn.def.CanHaveFaction) pawn.SetFactionDirect(faction);
        if (pawn.Faction != faction)
            throw new PawnFixtureException("PawnFactionMismatch", $"PawnKindDef '{kind.defName}' did not acquire faction '{faction?.GetUniqueLoadID()}'.");
        GenSpawn.Spawn(pawn, cell, map);
        VerifyArrival(pawn, kind, faction, cell, map);
        if (faction?.IsPlayer == true) PawnComponentsUtility.AddAndRemoveDynamicComponents(pawn, true);
    }

    private static void VerifyArrival(Pawn pawn, PawnKindDef kind, Faction faction, IntVec3 cell, Map map)
    {
        if (pawn.Destroyed || pawn.Dead || !pawn.Spawned || pawn.Map != map || pawn.Position != cell || pawn.kindDef != kind || pawn.Faction != faction)
            throw new PawnFixtureException("PawnArrivalMismatch", $"Pawn '{pawn.GetUniqueLoadID()}' did not remain alive at the requested map, cell, kind and faction.");
    }

    private static (HediffDef Def, BodyPartRecord Part, float? Severity)[] ResolveHediffs(PawnKindDef kind, PawnFixtureHediff[] requests)
    {
        var resolved = new List<(HediffDef Def, BodyPartRecord Part, float? Severity)>();
        if (requests == null) return resolved.ToArray();
        var identities = new HashSet<(HediffDef, BodyPartRecord)>();
        if (requests.Length > PawnHealthSnapshot.MaximumEntries)
            throw new PawnFixtureException("HediffLimitExceeded", $"Provide at most {PawnHealthSnapshot.MaximumEntries} initial Hediffs.");
        foreach (PawnFixtureHediff request in requests)
        {
            var def = string.IsNullOrWhiteSpace(request?.DefName) ? null : DefDatabase<HediffDef>.GetNamedSilentFail(request.DefName);
            if (def == null)
                throw new PawnFixtureException("UnknownHediff", $"HediffDef '{request?.DefName}' was not found.");
            BodyPartRecord part = null;
            if (request.BodyPartIndex is int index)
            {
                part = kind.race.race.body?.GetPartAtIndex(index);
                if (part == null)
                    throw new PawnFixtureException("BodyPartUnavailable", $"Body part index {index} does not exist for '{kind.defName}'.");
            }
            else if (def.defaultInstallPart != null)
                throw new PawnFixtureException("BodyPartRequired", $"HediffDef '{def.defName}' has a default install part. Specify bodyPartIndex to avoid random part selection.");
            if (request.Severity is float severity && (!float.IsFinite(severity) || severity < 0f))
                throw new PawnFixtureException("InvalidHediffSeverity", $"Severity for '{def.defName}' must be finite and nonnegative.");
            if (!identities.Add((def, part)))
                throw new PawnFixtureException("DuplicateHediff", $"HediffDef '{def.defName}' and its selected part were specified more than once.");
            resolved.Add((def, part, request.Severity));
        }
        return resolved.ToArray();
    }

    private static void ApplyHediffs(Pawn pawn, (HediffDef Def, BodyPartRecord Part, float? Severity)[] requested)
    {
        foreach (var entry in requested)
        {
            if (entry.Part != null && !pawn.health.hediffSet.GetNotMissingParts().Contains(entry.Part))
                throw new PawnFixtureException("BodyPartUnavailable", $"Selected part for HediffDef '{entry.Def.defName}' is missing on the generated pawn.");
            Hediff existing = pawn.health.hediffSet.hediffs.FirstOrDefault(h => h.def == entry.Def && h.Part == entry.Part);
            if (existing == null)
            {
                var added = HediffMaker.MakeHediff(entry.Def, pawn, entry.Part);
                if (entry.Severity.HasValue) added.Severity = entry.Severity.Value;
                pawn.health.AddHediff(added, entry.Part);
            }
            else if (entry.Severity.HasValue)
            {
                existing.Severity = entry.Severity.Value;
                pawn.health.hediffSet.DirtyCache();
                pawn.health.CheckForStateChange(null, existing);
            }
            if (pawn.Dead || pawn.Destroyed)
                throw new PawnFixtureException("HediffMadePawnUnavailable", $"Applying HediffDef '{entry.Def.defName}' made the pawn unavailable for entry.");
        }
        foreach (var entry in requested)
        {
            if (!pawn.health.hediffSet.hediffs.Any(h => h.def == entry.Def && h.Part == entry.Part &&
                (!entry.Severity.HasValue || Math.Abs(h.Severity - entry.Severity.Value) < 0.0001f)))
                throw new PawnFixtureException("HediffBaselineMismatch", $"HediffDef '{entry.Def.defName}' with the requested part and severity was not retained.");
        }
    }

    private static void DestroyPawn(Pawn pawn)
    {
        if (!pawn.Destroyed) pawn.Destroy();
        if (!pawn.Destroyed)
            throw new PawnFixtureException("PawnCleanupFailed", $"Pawn '{pawn.GetUniqueLoadID()}' could not be destroyed.");
    }

    private static void RollBackPawn(Pawn pawn, Exception failure)
    {
        if (pawn == null) return;
        try
        {
            DestroyPawn(pawn);
        }
        catch (Exception cleanupFailure)
        {
            throw new AggregateException("Pawn fixture failed and could not clean up its pawn.", failure, cleanupFailure);
        }
    }

    private static PawnFixtureResult Run(string mapId, string pawnId, Func<PawnFixtureResult> operation)
    {
        try { return operation(); }
        catch (PawnFixtureException ex)
        {
            return new PawnFixtureResult { PawnId = pawnId, TargetMapId = mapId, Error = new PawnFixtureError(ex.Code, ex.Message) };
        }
    }
}

internal sealed class PawnFixtureException(string code, string message) : InvalidOperationException(message)
{
    internal string Code { get; } = code;
}
