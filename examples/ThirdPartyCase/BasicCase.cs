using System.Collections.Generic;
using RimWorldAutoTestHarness.Cases;

namespace ThirdPartyCase;

public sealed class BasicCase : AutoTestCaseBase
{
    public override string Id => "ThirdParty.Example.Basic";
    public override string DisplayName => "Third-party example";
    public override string Category => "Example";

    protected override IEnumerable<TestYield> Assert(AutoTestCaseContext context)
    {
        TestAssert.NotNull(context.Game, "当前游戏应已加载。");
        TestAssert.NotNull(context.CurrentMap, "当前地图应已加载。");
        yield break;
    }
}
