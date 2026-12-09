using System;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Observation;

internal static class PawnCapacityObservation
{
    [NativeTool("rimautotest/read_pawn_capacity")]
    public static object ReadPawnCapacity(string pawnId, string capacityDef, string mapId = null)
    {
        object Failure(string state, string error) => new { success = false, readOnly = true, state, pawnId, capacityDef, error };
        try
        {
            var moment = new SnapshotMoment(Current.Game);
            Pawn pawn = PawnObservationTarget.Resolve(pawnId, mapId);
            if (string.IsNullOrWhiteSpace(capacityDef) || capacityDef != capacityDef.Trim())
                return Failure("insufficient", "An exact PawnCapacityDef name is required.");
            if (!PlayDataLoader.Loaded)
                return Failure("insufficient", "The runtime Def database is not loaded.");
            var (status, registered) = LoadedDefSnapshot.Lookup<PawnCapacityDef>(capacityDef);
            if (status == "missing")
                return Failure("missingDef", "PawnCapacityDef '" + capacityDef + "' is not registered.");
            if (status != "found" || registered is not PawnCapacityDef def)
                return Failure("insufficient", "PawnCapacityDef registration is ambiguous.");

            var health = pawn.health;
            var handler = health?.capacities;
            var body = pawn.RaceProps?.body;
            if (handler == null || body == null || pawn.Destroyed)
                return Failure("insufficient", "Pawn body or capacity tracker is unavailable.");
            var map = pawn.MapHeld;
            bool dead = health.Dead;
            if (!PawnCapacityPatches.Installed)
                return Failure("insufficient", "Capacity evaluation fault monitoring is unavailable.");
            long initialFaults = PawnCapacityCacheGuard.CurrentThreadFaults;
            // worker 来自运行时 Def，可改变观察域；适用性与数值结果在返回前都要核实。
            string VerifyDomain()
            {
                if (pawn.Destroyed || pawn.health != health || health.capacities != handler || health.Dead != dead ||
                    pawn.MapHeld != map || pawn.RaceProps?.body != body ||
                    !ReferenceEquals(PawnObservationTarget.Resolve(pawnId, mapId), pawn) || !PlayDataLoader.Loaded ||
                    !ReferenceEquals(LoadedDefSnapshot.Lookup<PawnCapacityDef>(capacityDef).def, def))
                    throw new InvalidOperationException("Pawn, capacity registration or sampling domain changed during evaluation.");
                // 死亡短路不读取历史缓存，但本次求值中发生的错误仍会使零值失去证明力。
                if (PawnCapacityCacheGuard.CurrentThreadFaults != initialFaults)
                    throw new InvalidOperationException("A capacity evaluation fault occurred during this sample.");
                return moment.VerifiedGameId();
            }
            if (!PawnCapacityUtility.BodyCanEverDoCapacity(body, def))
            {
                VerifyDomain();
                return Failure("notApplicable", "This body cannot have capacity '" + capacityDef + "'.");
            }
            // 读取原版正常求值入口；允许填充原版缓存，不自行刷新或从 Hediff 推算。
            float level = handler.GetLevel(def);
            if (!float.IsFinite(level) || (dead ? level != 0f : PawnCapacityCacheGuard.IsSuspect(handler, def)))
                return Failure("insufficient", "Capacity evaluation returned an invalid or faulted result.");
            return new { success = true, readOnly = true, state = "observed", pawnId, mapId = map?.GetUniqueLoadID(),
                capacityDef, dead, level, source = "PawnCapacitiesHandler.GetLevel",
                gameTick = moment.Tick, gameId = VerifyDomain() };
        }
        catch (Exception ex)
        {
            // 自定义 worker 可能抛出任意异常；错误证据中不放可供数值断言取用的默认值。
            return Failure("insufficient", ex.GetType().Name + ": " + ex.Message);
        }
    }
}
