using System;
using System.IO;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorldAutoTestHarness.Runtime;
using Verse;

namespace RimWorldAutoTestHarness.Bootstrap
{
    [StaticConstructorOnStartup]
    internal static class HarnessHarmonyBootstrap
    {
        private const string HarmonyId = "xyzf.rimworldautotestharness";

        static HarnessHarmonyBootstrap()
        {
            Harmony harmony = new Harmony(HarmonyId);
            harmony.PatchAllUncategorized(typeof(HarnessHarmonyBootstrap).Assembly);
            Log.Message("[RimWorldAutoTestHarness] Harmony patches installed: " + HarmonyId);
        }
    }

    [HarmonyPatch(typeof(Root_Play), nameof(Root_Play.SetupForQuickTestPlay))]
    internal static class LeanQuickTestPatch
    {
        [HarmonyPrefix]
        private static bool Prefix()
        {
            string requestPath;
            if (!HarnessPaths.TryGetRequestPath(out requestPath))
            {
                return true;
            }

            HarnessRequest request;
            try
            {
                request = HarnessRequestLoader.Load(requestPath);
            }
            catch (Exception ex)
            {
                string outputDirectory = HarnessPaths.GetFallbackOutputDirectory(requestPath);
                HarnessPaths.WriteFatalText(outputDirectory, "LeanBootstrapError.txt", ex);
                HarnessPaths.WriteBootError(outputDirectory, null, ex);
                Log.Error("[RimWorldAutoTestHarness] Request validation failed before quick-test bootstrap:\n" + ex);
                throw;
            }

            if (request.UsesPreset)
            {
                PresetBootstrap.Prepare(requestPath, request);
                return false;
            }

            if (!string.Equals(
                request.EnvironmentProfile,
                HarnessRequest.EnvironmentLeanLocal,
                StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            try
            {
                LeanQuickTestBootstrap.Setup(request);
                return false;
            }
            catch (Exception ex)
            {
                HarnessPaths.WriteFatalText(request.OutputDirectory, "LeanBootstrapError.txt", ex);
                Log.Error("[RimWorldAutoTestHarness] LeanLocal bootstrap failed:\n" + ex);
                throw;
            }
        }
    }

    internal static class LeanQuickTestBootstrap
    {
        internal const float PlanetCoverage = 0.05f;
        internal const int MapSize = 200;
        internal const int StartingPawnCount = 1;
        internal const string ScenarioDefName = "RimAutoTest_Minimal";
        internal const string Seed = "RimAutoTestLean";

        public static void Setup(HarnessRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            Current.ProgramState = ProgramState.Entry;
            Game.ClearCaches();
            Current.Game = new Game();
            Current.Game.InitData = new GameInitData();

            ScenarioDef scenarioDef = DefDatabase<ScenarioDef>.GetNamed(ScenarioDefName, false);
            if (scenarioDef == null || scenarioDef.scenario == null)
            {
                throw new InvalidOperationException(
                    "LeanLocal scenario Def was not available: " + ScenarioDefName + ".");
            }

            Current.Game.Scenario = scenarioDef.scenario;
            Find.Scenario.PreConfigure();
            Current.Game.storyteller = new Storyteller(StorytellerDefOf.Cassandra, DifficultyDefOf.Rough);
            Find.GameInitData.permadeathChosen = false;

            Current.Game.World = WorldGenerator.GenerateWorld(
                PlanetCoverage,
                Seed,
                OverallRainfall.Normal,
                OverallTemperature.Normal,
                OverallPopulation.Normal,
                LandmarkDensity.Normal);

            if (Current.Game.World == null || Current.Game.World.info == null)
            {
                throw new InvalidOperationException("LeanLocal world generation returned no world/info.");
            }

            if (Math.Abs(Current.Game.World.info.planetCoverage - PlanetCoverage) > 0.0001f)
            {
                throw new InvalidOperationException(
                    "LeanLocal world coverage verification failed. Expected " + PlanetCoverage +
                    ", actual " + Current.Game.World.info.planetCoverage + ".");
            }

            Find.GameInitData.ChooseRandomStartingTile();
            Find.GameInitData.mapSize = MapSize;
            Find.GameInitData.startingSeason = Season.Summer;

            Find.Scenario.PostIdeoChosen();

            if (Find.GameInitData.startingPawnCount != StartingPawnCount)
            {
                throw new InvalidOperationException(
                    "LeanLocal scenario produced unexpected startingPawnCount. Expected " + StartingPawnCount +
                    ", actual " + Find.GameInitData.startingPawnCount + ".");
            }

            int candidateCount = Find.GameInitData.startingAndOptionalPawns == null
                ? 0
                : Find.GameInitData.startingAndOptionalPawns.Count;
            if (candidateCount != StartingPawnCount)
            {
                throw new InvalidOperationException(
                    "LeanLocal scenario produced unexpected starting pawn candidate count. Expected " +
                    StartingPawnCount + ", actual " + candidateCount + ".");
            }

            WriteBootstrapEvidence(request, candidateCount);
            Log.Message(
                "[RimWorldAutoTestHarness] LeanLocal bootstrap prepared: coverage=" + PlanetCoverage +
                " mapSize=" + MapSize +
                " startingPawns=" + StartingPawnCount +
                " seed=" + Seed + ".");
        }

        private static void WriteBootstrapEvidence(HarnessRequest request, int candidateCount)
        {
            try
            {
                Directory.CreateDirectory(request.OutputDirectory);
                string json =
                    "{\n" +
                    "  \"environmentProfile\": \"LeanLocal\",\n" +
                    "  \"scenarioDefName\": \"" + ScenarioDefName + "\",\n" +
                    "  \"planetCoverage\": " + PlanetCoverage.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\n" +
                    "  \"mapSize\": " + MapSize + ",\n" +
                    "  \"startingPawnCount\": " + StartingPawnCount + ",\n" +
                    "  \"startingPawnCandidateCount\": " + candidateCount + ",\n" +
                    "  \"seed\": \"" + Seed + "\",\n" +
                    "  \"preparedAtUtc\": \"" + DateTime.UtcNow.ToString("o") + "\"\n" +
                    "}";
                File.WriteAllText(Path.Combine(request.OutputDirectory, "LeanBootstrap.json"), json);
            }
            catch (Exception ex)
            {
                Log.Warning("[RimWorldAutoTestHarness] Could not write LeanBootstrap.json: " + ex.Message);
            }
        }
    }
}
