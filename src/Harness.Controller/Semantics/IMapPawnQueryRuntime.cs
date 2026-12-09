using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal interface IMapPawnQueryRuntime
    {
        Task<JsonValue> FindMapPawnsAsync(
            string pawnKindDefName,
            CancellationToken cancellationToken);
    }
}
