using System;
using System.Collections.Generic;
using Verse;

namespace RimWorldAutoTestHarness.Tools.Runtime
{
    internal static class DebugRuntimeState
    {
        private sealed class Snapshot
        {
            public bool DevMode;
            public bool GodMode;
            public bool ShowDevGizmos;
            public bool UnlimitedPower;
        }

        public static object Observe()
        {
            try
            {
                Snapshot state = Read();
                Dictionary<string, object> result = ToPayload(state);
                result.Add("success", true);
                return result;
            }
            catch (Exception ex)
            {
                return Failure("ObservationFailed", ex.GetType().Name + ": " + ex.Message);
            }
        }

        public static object Ensure(bool? devMode, bool? godMode, bool? unlimitedPower)
        {
            if (!devMode.HasValue && !godMode.HasValue && !unlimitedPower.HasValue)
                return Failure("InvalidRequest", "At least one of devMode, godMode or unlimitedPower must be specified.");
            if (devMode.HasValue && !devMode.Value && godMode.HasValue && godMode.Value)
                return Failure("InvalidCombination", "godMode=true cannot be combined with devMode=false.");

            Snapshot before;
            try
            {
                before = Read();
            }
            catch (Exception ex)
            {
                return Failure("ObservationFailed", ex.GetType().Name + ": " + ex.Message);
            }

            bool expectedDev = before.DevMode;
            bool expectedGod = before.GodMode;
            bool expectedUnlimited = before.UnlimitedPower;

            if (devMode.HasValue)
            {
                expectedDev = devMode.Value;
                if (!devMode.Value) expectedGod = false;
            }
            if (godMode.HasValue)
            {
                expectedGod = godMode.Value;
                if (godMode.Value) expectedDev = true;
            }
            if (unlimitedPower.HasValue)
                expectedUnlimited = unlimitedPower.Value;

            try
            {
                // Safe ordering matters: God mode is meaningful only while DevMode
                // is enabled, and the vanilla Prefs.DevMode=false setter clears
                // DebugSettings.godMode itself. UnlimitedPower is an independent
                // vanilla DebugSettings switch with no implied GodMode binding.
                if (expectedDev && !Prefs.DevMode)
                    Prefs.DevMode = true;

                if (DebugSettings.godMode != expectedGod)
                    DebugSettings.godMode = expectedGod;

                if (DebugSettings.unlimitedPower != expectedUnlimited)
                    DebugSettings.unlimitedPower = expectedUnlimited;

                if (!expectedDev && Prefs.DevMode)
                    Prefs.DevMode = false;
            }
            catch (Exception ex)
            {
                Dictionary<string, object> failed = Failure(
                    "MutationFailed",
                    ex.GetType().Name + ": " + ex.Message);
                failed.Add("before", ToPayload(before));
                return failed;
            }

            Snapshot after;
            try
            {
                after = Read();
            }
            catch (Exception ex)
            {
                Dictionary<string, object> failed = Failure(
                    "VerificationReadFailed",
                    ex.GetType().Name + ": " + ex.Message);
                failed.Add("before", ToPayload(before));
                return failed;
            }

            bool verified = after.DevMode == expectedDev &&
                            after.GodMode == expectedGod &&
                            after.UnlimitedPower == expectedUnlimited;
            if (!verified)
            {
                Dictionary<string, object> failed = Failure(
                    "VerificationFailed",
                    "Vanilla debug runtime state did not match the requested effective target after mutation.");
                failed.Add("before", ToPayload(before));
                failed.Add("after", ToPayload(after));
                failed.Add("effectiveTarget", TargetPayload(expectedDev, expectedGod, expectedUnlimited));
                return failed;
            }

            Dictionary<string, object> requested = new Dictionary<string, object>();
            if (devMode.HasValue) requested.Add("devMode", devMode.Value);
            if (godMode.HasValue) requested.Add("godMode", godMode.Value);
            if (unlimitedPower.HasValue) requested.Add("unlimitedPower", unlimitedPower.Value);

            return new Dictionary<string, object>
            {
                { "success", true },
                { "changed", before.DevMode != after.DevMode ||
                             before.GodMode != after.GodMode ||
                             before.UnlimitedPower != after.UnlimitedPower },
                { "verified", true },
                { "requested", requested },
                { "effectiveTarget", TargetPayload(expectedDev, expectedGod, expectedUnlimited) },
                { "before", ToPayload(before) },
                { "after", ToPayload(after) }
            };
        }

        private static Snapshot Read()
        {
            return new Snapshot
            {
                DevMode = Prefs.DevMode,
                GodMode = DebugSettings.godMode,
                ShowDevGizmos = DebugSettings.ShowDevGizmos,
                UnlimitedPower = DebugSettings.unlimitedPower
            };
        }

        private static Dictionary<string, object> ToPayload(Snapshot state)
        {
            return new Dictionary<string, object>
            {
                { "devMode", state.DevMode },
                { "godMode", state.GodMode },
                { "showDevGizmos", state.ShowDevGizmos },
                { "unlimitedPower", state.UnlimitedPower }
            };
        }

        private static Dictionary<string, object> TargetPayload(bool devMode, bool godMode, bool unlimitedPower)
        {
            return new Dictionary<string, object>
            {
                { "devMode", devMode },
                { "godMode", godMode },
                { "unlimitedPower", unlimitedPower }
            };
        }

        private static Dictionary<string, object> Failure(string code, string message)
        {
            return new Dictionary<string, object>
            {
                { "success", false },
                { "error", new Dictionary<string, object>
                    {
                        { "code", code },
                        { "message", message }
                    }
                }
            };
        }
    }
}
