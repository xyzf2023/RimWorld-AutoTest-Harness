using System.Text.Json;
using System.Threading;
using RimWorldAutoTestHarness.Cases;

namespace RimWorldAutoTestHarness.Tools;

internal static class PlayerWealthTools
{
    private static readonly JsonSerializerOptions ToolJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    [NativeTool("rimautotest/read_player_wealth")]
    public static object ReadPlayerWealth(bool forceRecount = false, string mapId = null) =>
        JsonSerializer.SerializeToElement(PlayerWealthFixture.Read(forceRecount, mapId), ToolJson);

    [NativeTool("rimautotest/arrange_player_wealth")]
    public static object ArrangePlayerWealth(
        CancellationToken cancellationToken, string mapId, string defName, double minWealth, double maxWealth,
        int x, int z, int width = 1, int height = 1) =>
        JsonSerializer.SerializeToElement(PlayerWealthFixture.Arrange(
            mapId, defName, minWealth, maxWealth, x, z, width, height,
            cancellationToken: cancellationToken), ToolJson);

    [NativeTool("rimautotest/remove_player_wealth_fixture")]
    public static object RemovePlayerWealthFixture(string fixtureId) =>
        JsonSerializer.SerializeToElement(PlayerWealthFixture.Remove(fixtureId), ToolJson);
}
