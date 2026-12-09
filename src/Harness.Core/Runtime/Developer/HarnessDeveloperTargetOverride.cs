using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimWorldAutoTestHarness.Runtime.Developer
{
    /// <summary>
    /// Minimal bounded MapTarget cell override (B7B architecture §F). A single
    /// fixed-member Harmony prefix on Verse.UI.MouseCell() makes ToolMap
    /// delegates observe the exact target cell during one synchronous main
    /// thread invocation. No input virtualization, no persistent pointer, no
    /// camera/event/selector patching. The stack must be exactly restored and
    /// verified after every invocation; a failure to prove exact restore is a
    /// fatal runtime taint condition.
    /// </summary>
    internal static class HarnessDeveloperTargetOverride
    {
        private sealed class OverrideFrame
        {
            public int Token;
            public IntVec3 Cell;
            public int Frame;
            public bool ForceFailRestore;
        }

        private static readonly object Sync = new object();
        private static readonly List<OverrideFrame> Stack = new List<OverrideFrame>();
        private static int nextToken = 1;

        public static bool IsActive
        {
            get
            {
                lock (Sync)
                {
                    return Stack.Count > 0;
                }
            }
        }

        /// <summary>
        /// Prefix entry point used by the Harmony patch. Returns true to let
        /// the original MouseCell() run (stack empty = pure passthrough),
        /// false with the pushed cell when an override is active.
        /// </summary>
        public static bool TryReadActiveCell(out IntVec3 cell)
        {
            lock (Sync)
            {
                if (Stack.Count == 0)
                {
                    cell = IntVec3.Invalid;
                    return false;
                }

                cell = Stack[Stack.Count - 1].Cell;
                return true;
            }
        }

        public static int Push(IntVec3 cell, bool forceFailRestore)
        {
            lock (Sync)
            {
                int token = nextToken++;
                Stack.Add(new OverrideFrame
                {
                    Token = token,
                    Cell = cell,
                    Frame = Time.frameCount,
                    ForceFailRestore = forceFailRestore
                });
                return token;
            }
        }

        /// <summary>
        /// Pops the exact token and PROVES the exact restore: the entry must
        /// be the current top of the stack and the same frame the push
        /// happened in. The test-only injection (ForceFailRestore) still
        /// removes the entry to avoid further contamination but reports that
        /// the exact restore could not be proven.
        /// </summary>
        public static bool PopAndVerify(int token)
        {
            lock (Sync)
            {
                if (Stack.Count == 0)
                {
                    return false;
                }

                OverrideFrame top = Stack[Stack.Count - 1];
                if (top.Token != token)
                {
                    return false;
                }

                Stack.RemoveAt(Stack.Count - 1);
                if (top.ForceFailRestore)
                {
                    return false;
                }

                return top.Frame == Time.frameCount;
            }
        }
    }

    /// <summary>
    /// Single fixed-member patch: Verse.UI.MouseCell(). When the Harness
    /// override stack is empty the prefix is a pure passthrough (never alters
    /// real mouse input); while one bounded override is active the exact
    /// IntVec3 target cell is returned. Installed by the existing
    /// HarnessHarmonyBootstrap PatchAll.
    /// </summary>
    [HarmonyPatch(typeof(UI), nameof(UI.MouseCell))]
    internal static class HarnessDeveloperTargetOverridePatch
    {
        [HarmonyPrefix]
        private static bool Prefix(ref IntVec3 __result)
        {
            if (HarnessDeveloperTargetOverride.TryReadActiveCell(out IntVec3 cell))
            {
                __result = cell;
                return false;
            }

            return true;
        }
    }
}