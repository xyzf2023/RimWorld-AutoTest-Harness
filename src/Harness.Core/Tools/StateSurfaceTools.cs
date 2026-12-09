using System.Collections.Generic;

namespace RimWorldAutoTestHarness.Tools
{
    /// <summary>
    /// Read-only discovery and bounded snapshots of a loaded mod's game components.
    /// </summary>
    internal static class StateSurfaceTools
    {
        [NativeTool("rimautotest/discover_state_surface", ReadOnly = true)]
        public static object DiscoverStateSurface(
            string assembly,
            string scope = "all",
            string query = null,
            int maxTypes = 128,
            int maxMembers = 2048)
        {
            return Observation.AdaptiveStateSurface.Discover(
                assembly,
                scope,
                query,
                maxTypes,
                maxMembers);
        }

        [NativeTool("rimautotest/snapshot_state_surface", ReadOnly = true)]
        public static object SnapshotStateSurface(
            string assembly,
            string scope = "game_component",
            string query = null,
            int maxEntries = 512)
        {
            string controlFlowError;
            if (!Observation.AdaptiveStateSurfaceGetterGraphGuard.TryValidateSnapshotAssembly(
                assembly,
                out controlFlowError))
            {
                return new Dictionary<string, object>
                {
                    { "success", false },
                    { "assembly", assembly },
                    { "scope", scope },
                    { "readOnly", true },
                    { "formalProbeRequired", true },
                    { "error", new Dictionary<string, object>
                        {
                            { "code", "GetterControlFlowUnsafe" },
                            { "message", controlFlowError }
                        }
                    }
                };
            }

            object snapshot = Observation.AdaptiveStateSurface.Snapshot(
                assembly,
                scope,
                query,
                maxEntries);
            return Observation.AdaptiveStateBinding.Attach(snapshot, query);
        }
    }
}
