using System;
using RimWorldAutoTestHarness.Runtime;
using Verse;

namespace RimWorldAutoTestHarness.Bootstrap
{
    /// <summary>
    /// LeanLocal is a Harness-owned test environment. Normalize the vanilla
    /// developer switches as soon as the GameComponent is constructed and verify
    /// them again when a game is started or loaded. FullVanilla is untouched.
    /// </summary>
    internal sealed class LeanLocalDebugRuntimeBaselineComponent : GameComponent
    {
        public LeanLocalDebugRuntimeBaselineComponent(Game game)
        {
            // Game.FillComponents constructs this component during new Game(),
            // before HarnessGameComponent can publish GAME_READY. This removes a
            // race where external tools could observe DevMode=false briefly.
            NormalizeIfLeanLocal();
        }

        public override void StartedNewGame()
        {
            NormalizeIfLeanLocal();
        }

        public override void LoadedGame()
        {
            NormalizeIfLeanLocal();
        }

        private static void NormalizeIfLeanLocal()
        {
            string requestPath;
            if (!HarnessPaths.TryGetRequestPath(out requestPath))
                return;

            HarnessRequest request;
            try
            {
                request = HarnessRequestLoader.Load(requestPath);
            }
            catch (Exception ex)
            {
                // HarnessGameComponent owns request-validation failure reporting.
                // Do not create a second competing failure artifact here.
                Log.Warning(
                    "[RimWorldAutoTestHarness] Debug baseline skipped because the Harness request could not be read: " +
                    ex.Message);
                return;
            }

            if (!string.Equals(
                request.EnvironmentProfile,
                HarnessRequest.EnvironmentLeanLocal,
                StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!Prefs.DevMode)
                Prefs.DevMode = true;
            if (DebugSettings.godMode)
                DebugSettings.godMode = false;
            if (DebugSettings.unlimitedPower)
                DebugSettings.unlimitedPower = false;

            if (!Prefs.DevMode || DebugSettings.godMode || DebugSettings.unlimitedPower)
            {
                throw new InvalidOperationException(
                    "LeanLocal debug baseline verification failed. Expected DevMode=true, GodMode=false and UnlimitedPower=false.");
            }

            Log.Message(
                "[RimWorldAutoTestHarness] LeanLocal debug baseline verified: DevMode=true GodMode=false UnlimitedPower=false.");
        }
    }
}
