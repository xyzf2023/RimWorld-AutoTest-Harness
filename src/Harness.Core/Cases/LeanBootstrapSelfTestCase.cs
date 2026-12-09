using System;
using System.Collections.Generic;
using RimWorld.Planet;
using Verse;

namespace RimWorldAutoTestHarness.Cases
{
    internal sealed class LeanBootstrapSelfTestCase : AutoTestCaseBase, IExplicitOnlyAutoTestCase
    {
        // 用例发现通过反射调用公开的无参构造函数。
        public LeanBootstrapSelfTestCase() { }

        public override string Id
        {
            get { return "Harness.SelfTest.LeanBootstrap"; }
        }

        public override string DisplayName
        {
            get { return "Harness Lean Bootstrap Self Test"; }
        }

        public override string Category
        {
            get { return "Harness"; }
        }

        protected override IEnumerable<TestYield> Assert(AutoTestCaseContext context)
        {
            TestAssert.NotNull(Current.Game, "Current.Game should exist in LeanLocal bootstrap.");
            TestAssert.NotNull(Current.Game.World, "Current.Game.World should exist in LeanLocal bootstrap.");
            TestAssert.NotNull(Current.Game.World.info, "WorldInfo should exist in LeanLocal bootstrap.");
            TestAssert.NotNull(Find.CurrentMap, "Find.CurrentMap should exist in LeanLocal bootstrap.");

            TestAssert.Equal(200, Find.CurrentMap.Size.x, "LeanLocal map width should be 200.");
            TestAssert.Equal(200, Find.CurrentMap.Size.z, "LeanLocal map height should be 200.");
            TestAssert.True(
                Math.Abs(Current.Game.World.info.planetCoverage - 0.05f) <= 0.0001f,
                "LeanLocal planet coverage should be 5%. Actual: " + Current.Game.World.info.planetCoverage + ".");
            TestAssert.Equal(
                1,
                Find.CurrentMap.mapPawns.FreeColonistsSpawned.Count,
                "LeanLocal should start with exactly one spawned free colonist.");

            yield break;
        }
    }
}
