using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal interface IDebugRuntimeStateRuntime
    {
        Task<JsonValue> GetDebugStateAsync(CancellationToken cancellationToken);

        Task<JsonValue> EnsureDebugStateAsync(
            bool? devMode,
            bool? godMode,
            bool? unlimitedPower,
            CancellationToken cancellationToken);
    }
}
