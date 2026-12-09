
namespace RimWorldAutoTestHarness.Tools
{
    /// <summary>
    /// Generic control of RimWorld's own developer runtime switches. This surface
    /// is intentionally target-MOD agnostic and exposes only vanilla DevMode,
    /// GodMode and UnlimitedPower state with post-mutation verification.
    /// UnlimitedPower is an independent vanilla DebugSettings switch with no
    /// implied GodMode binding.
    /// </summary>
    internal static class DebugRuntimeTools
    {
        [NativeTool("rimautotest/get_debug_state", ReadOnly = true)]
        public static object GetDebugState()
        {
            return Runtime.DebugRuntimeState.Observe();
        }

        [NativeTool("rimautotest/ensure_debug_state")]
        public static object EnsureDebugState(
            bool setDevMode = false,
            bool devMode = false,
            bool setGodMode = false,
            bool godMode = false,
            bool setUnlimitedPower = false,
            bool unlimitedPower = false)
        {
            bool? requestedDevMode = setDevMode ? (bool?)devMode : null;
            bool? requestedGodMode = setGodMode ? (bool?)godMode : null;
            bool? requestedUnlimitedPower = setUnlimitedPower ? (bool?)unlimitedPower : null;
            return Runtime.DebugRuntimeState.Ensure(requestedDevMode, requestedGodMode, requestedUnlimitedPower);
        }
    }
}
