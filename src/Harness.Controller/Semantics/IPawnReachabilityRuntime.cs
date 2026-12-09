using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal interface IPawnReachabilityRuntime
    {
        Task<JsonValue> CheckPawnReachabilityAsync(
            string pawnId,
            int x,
            int z,
            string pathEndMode,
            string danger,
            CancellationToken cancellationToken);
    }
}
