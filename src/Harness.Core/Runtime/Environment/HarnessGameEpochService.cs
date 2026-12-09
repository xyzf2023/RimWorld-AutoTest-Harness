using System;
using System.Diagnostics;
using System.Threading;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimWorldAutoTestHarness.Runtime.Environment
{
    /// <summary>
    /// Harness-owned, Game-scoped sentinel component. RimWorld instantiates one
    /// instance per Game via reflection in Game.FillComponents. Each epoch
    /// bumps the process-wide epoch number and sentinel value first, so the
    /// freshly created component captures identity that is provably different
    /// from the previous Game's component.
    /// </summary>
    internal sealed class HarnessGameEpochState : GameComponent
    {
        private static long epochNumber;
        private static string currentSentinelValue;

        public string EpochId { get; private set; }
        public long EpochNumber { get; private set; }
        public string SentinelValue { get; private set; }
        public DateTime CreatedAtUtc { get; private set; }

        public HarnessGameEpochState(Game game)
        {
            EpochNumber = Interlocked.Read(ref epochNumber);
            SentinelValue = Volatile.Read(ref currentSentinelValue);
            EpochId = SentinelValue;
            CreatedAtUtc = DateTime.UtcNow;
        }

        public static long NextEpochNumber()
        {
            return Interlocked.Increment(ref epochNumber);
        }

        public static string NextSentinelValue()
        {
            string next = Guid.NewGuid().ToString("N");
            Volatile.Write(ref currentSentinelValue, next);
            return next;
        }

        public static string CurrentSentinelValue()
        {
            return Volatile.Read(ref currentSentinelValue);
        }

        public static HarnessGameEpochState CurrentEpoch()
        {
            if (Current.Game == null)
            {
                return null;
            }

            return Current.Game.GetComponent<HarnessGameEpochState>();
        }
    }

    /// <summary>
    /// Disposable Test Game / Fresh Game Epoch. Replaces Current.Game and the
    /// World through the same vanilla API sequence the quick-test bootstrap
    /// uses, so the resulting test game is vanilla-compatible, lightweight and
    /// automation-ready. Runs synchronously on the main thread; no save files
    /// are produced.
    /// </summary>
    internal static class HarnessGameEpochService
    {
        public const string ScenarioDefName = "RimAutoTest_Minimal";
        public const float PlanetCoverage = 0.05f;
        public const int MapSize = 200;

        private static volatile bool tainted;

        /// <summary>
        /// True when a destructive Fresh Game replacement failed midway: the
        /// old Current.Game can no longer be trusted and the only recovery is a
        /// Fresh Process. Ordinary test commands must fail closed afterwards.
        /// </summary>
        public static bool IsTainted => tainted;

        public static void MarkTainted(string reason)
        {
            tainted = true;
            Log.Error(
                "[RimWorldAutoTestHarness] Runtime TAINTED (requires fresh process): " + reason);
        }

        public static void ClearTainted()
        {
            tainted = false;
        }

        internal sealed class FreshEpochResult
        {
            public string OldEpochId;
            public string OldWorldId;
            public string OldMapId;
            public string NewEpochId;
            public string NewWorldId;
            public string NewMapId;
            public long NewEpochNumber;
            public long WorldGenerateMs;
            public long GameReadyMs;
            public long TotalMs;
            public bool PidUnchanged;
        }

        public static FreshEpochResult CreateFreshGameEpoch(bool injectDestructiveFailure = false)
        {
            int pidBefore = Process.GetCurrentProcess().Id;
            Stopwatch watch = Stopwatch.StartNew();

            HarnessGameEpochState oldEpoch = HarnessGameEpochState.CurrentEpoch();
            string oldEpochId = oldEpoch == null ? null : oldEpoch.EpochId;
            string oldWorldId = Current.Game != null && Current.Game.World != null && Current.Game.World.info != null
                ? Current.Game.World.info.name
                : null;
            string oldMapId = Find.CurrentMap != null ? "Map_" + Find.CurrentMap.uniqueID : null;

            long newEpochNumber = HarnessGameEpochState.NextEpochNumber();
            string sentinel = HarnessGameEpochState.NextSentinelValue();

            // Pocket maps belong to the previous Game epoch. They are discarded
            // with the old Game; mark all registered environments terminal so
            // they are never resolved or reused inside the new epoch.
            HarnessPocketMapService.MarkAllActiveDiscardedByGameEpoch();

            // Active Map Context leases belong to the previous Game too: their
            // previous map dies with the old Game, so they are invalidated and
            // must never attempt a cross-epoch restore.
            HarnessMapContextService.MarkAllActiveInvalidatedByGameEpoch();

            // The destructive replacement begins here. Any failure from this
            // point on leaves the old Game unrecoverable: taint the runtime so
            // ordinary test commands fail closed and only a Fresh Process can
            // recover. destructiveStarted is armed BEFORE the replacement line
            // so there is no window where Current.Game was already replaced but
            // a failure would not taint the runtime.
            bool destructiveStarted = true;
            try
            {
                // Same entry-point ordering as the vanilla quick-test bootstrap:
                // leave Playing before replacing the Game so mid-initialization
                // update code never touches a half-built Game.
                Current.ProgramState = ProgramState.Entry;

                Game.ClearCaches();
                Current.Game = new Game();
                Current.Game.InitData = new GameInitData();

            ScenarioDef scenarioDef = DefDatabase<ScenarioDef>.GetNamed(ScenarioDefName, false);
            if (scenarioDef == null || scenarioDef.scenario == null)
            {
                throw new InvalidOperationException(
                    "Fresh Game Epoch scenario Def was not available: " + ScenarioDefName + ".");
            }

            Current.Game.Scenario = scenarioDef.scenario;
            Find.Scenario.PreConfigure();
            Current.Game.storyteller = new Storyteller(StorytellerDefOf.Cassandra, DifficultyDefOf.Rough);
            Find.GameInitData.permadeathChosen = false;

            Stopwatch worldWatch = Stopwatch.StartNew();
            int worldAttempts = 0;
            bool validStartingTile = false;
            while (!validStartingTile && worldAttempts < 4)
            {
                if (worldAttempts > 0)
                {
                    Log.Warning(
                        "[RimWorldAutoTestHarness] Fresh Game Epoch starting tile was not buildable; regenerating world (attempt " +
                        (worldAttempts + 1) + ").");
                }

                Current.Game.World = WorldGenerator.GenerateWorld(
                    PlanetCoverage,
                    "RimAutoTestEpoch" + newEpochNumber + Guid.NewGuid().ToString("N").Substring(0, 6),
                    OverallRainfall.Normal,
                    OverallTemperature.Normal,
                    OverallPopulation.Normal,
                    LandmarkDensity.Normal);
                worldAttempts++;

                Find.GameInitData.ChooseRandomStartingTile();
                validStartingTile = StartingTileIsBuildable();
            }

            worldWatch.Stop();

            if (!validStartingTile)
            {
                throw new InvalidOperationException(
                    "Fresh Game Epoch could not produce a world with a buildable starting tile after " +
                    worldAttempts + " attempts.");
            }

            if (Current.Game.World == null || Current.Game.World.info == null)
            {
                throw new InvalidOperationException("Fresh Game Epoch world generation returned no world/info.");
            }

            Find.GameInitData.mapSize = MapSize;
            Find.GameInitData.startingSeason = Season.Summer;
            Find.Scenario.PostIdeoChosen();

            if (Find.GameInitData.startingPawnCount < 1)
            {
                throw new InvalidOperationException(
                    "Fresh Game Epoch scenario produced no starting pawns (count=" +
                    Find.GameInitData.startingPawnCount + ").");
            }

            Find.GameInitData.PrepForMapGen();
            Find.Scenario.PreMapGenerate();
            EnsurePlayerSettlement();

            Stopwatch readyWatch = Stopwatch.StartNew();
            Current.Game.InitNewGame();
            readyWatch.Stop();

            if (Current.ProgramState != ProgramState.Playing)
            {
                throw new InvalidOperationException(
                    "Fresh Game Epoch did not return to Playing; state=" + Current.ProgramState + ".");
            }

            if (Find.CurrentMap == null)
            {
                throw new InvalidOperationException("Fresh Game Epoch produced no CurrentMap.");
            }

            HarnessGameEpochState epoch = HarnessGameEpochState.CurrentEpoch();
            if (epoch == null)
            {
                throw new InvalidOperationException("Fresh Game Epoch produced no HarnessGameEpochState component.");
            }

            if (epoch.EpochNumber != newEpochNumber ||
                !string.Equals(epoch.SentinelValue, sentinel, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Fresh Game Epoch sentinel mismatch: component epoch=" + epoch.EpochNumber +
                    " sentinel=" + epoch.SentinelValue + "; expected epoch=" + newEpochNumber +
                    " sentinel=" + sentinel + ".");
            }

            if (injectDestructiveFailure)
            {
                // Harness-owned deterministic DEV failure injection: proves
                // that any exception after the destructive replacement (the
                // new Current.Game is fully built here, so the main loop stays
                // responsive for diagnostics) taints the runtime
                // (RequiresFreshProcess). Default off; never affects normal
                // operation.
                throw new InvalidOperationException(
                    "Injected destructive Fresh Game failure after Current.Game replacement (test hook).");
            }

            watch.Stop();

            FreshEpochResult result = new FreshEpochResult
            {
                OldEpochId = oldEpochId,
                OldWorldId = oldWorldId,
                OldMapId = oldMapId,
                NewEpochId = epoch.EpochId,
                NewWorldId = Current.Game.World.info.name,
                NewMapId = "Map_" + Find.CurrentMap.uniqueID,
                NewEpochNumber = epoch.EpochNumber,
                WorldGenerateMs = worldWatch.ElapsedMilliseconds,
                GameReadyMs = readyWatch.ElapsedMilliseconds,
                TotalMs = watch.ElapsedMilliseconds,
                PidUnchanged = Process.GetCurrentProcess().Id == pidBefore
            };

            Log.Message(
                "[RimWorldAutoTestHarness] Fresh Game Epoch #" + newEpochNumber +
                " created: world=" + result.NewWorldId +
                " map=" + result.NewMapId +
                " epoch=" + result.NewEpochId +
                " worldGenMs=" + result.WorldGenerateMs +
                " readyMs=" + result.GameReadyMs +
                " totalMs=" + result.TotalMs + ".");
            ClearTainted();
            return result;
            }
            catch (Exception ex)
            {
                if (destructiveStarted)
                {
                    MarkTainted(
                        "Fresh Game Epoch failed after the destructive Game replacement began: " + ex.Message);
                }

                throw;
            }
        }

        private static bool StartingTileIsBuildable()
        {
            PlanetTile tile = Find.GameInitData.startingTile;
            if (!tile.Valid)
            {
                return false;
            }

            try
            {
                Tile worldTile = Find.WorldGrid[tile];
                return worldTile != null &&
                    worldTile.PrimaryBiome != null &&
                    worldTile.PrimaryBiome.canBuildBase &&
                    worldTile.PrimaryBiome.implemented &&
                    worldTile.hilliness != Hilliness.Impassable;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// The Harness minimal scenario has no ScenPart_PlayerFaction, so the
        /// vanilla InitNewGame would find no player settlement and generate the
        /// starting map with a null parent (invalid planet tile). Create the
        /// player settlement the same way ScenPart_PlayerFaction.PreMapGenerate
        /// does: identical vanilla API usage, no business logic.
        /// </summary>
        private static void EnsurePlayerSettlement()
        {
            if (Find.WorldObjects == null || Find.GameInitData == null)
            {
                return;
            }

            foreach (Settlement existing in Find.WorldObjects.Settlements)
            {
                if (existing != null && existing.Faction != null && existing.Faction.IsPlayer)
                {
                    return;
                }
            }

            PlanetTile startingTile = Find.GameInitData.startingTile;
            if (!startingTile.Valid)
            {
                throw new InvalidOperationException(
                    "Fresh Game Epoch has no valid starting tile for the player settlement.");
            }

            Faction playerFaction = Faction.OfPlayer;
            if (playerFaction == null)
            {
                throw new InvalidOperationException(
                    "Fresh Game Epoch has no player faction; cannot create the starting settlement.");
            }

            Settlement settlement = WorldObjectMaker.MakeWorldObject(
                startingTile.LayerDef.SettlementWorldObjectDef) as Settlement;
            if (settlement == null)
            {
                throw new InvalidOperationException(
                    "Fresh Game Epoch could not create a player Settlement world object.");
            }

            settlement.SetFaction(playerFaction);
            settlement.Tile = startingTile;
            settlement.Name = SettlementNameGenerator.GenerateSettlementName(
                settlement, playerFaction.def.playerInitialSettlementNameMaker);
            Find.WorldObjects.Add(settlement);
            Log.Message(
                "[RimWorldAutoTestHarness] Fresh Game Epoch player settlement ensured: " +
                settlement.Name + " tile=" + startingTile.tileId + ".");
        }
    }
}
