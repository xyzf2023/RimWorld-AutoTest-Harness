using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    /// <summary>
    /// Optional narrow setup surface for resources created by Harness itself.
    /// Kept separate from IGameRuntime so normal semantic fakes are not forced
    /// to implement fixture-only mutation capabilities.
    /// </summary>
    internal interface IOwnedThingFixtureRuntime
    {
        Task<JsonValue> SetOwnedThingPlayerFactionAsync(
            string thingId,
            string expectedDefName,
            CancellationToken cancellationToken);
    }
}
