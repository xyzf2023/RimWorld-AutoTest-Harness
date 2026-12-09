using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal interface ISceneObservationRuntime
    {
        Task<JsonValue> ReadHeldThingsAsync(string anchorId, string mapId, string holderSlot,
            int maxDepth, int maxMembers, CancellationToken cancellationToken);

        Task<JsonValue> SnapshotSceneAsync(
            string scope,
            string category,
            string factionDefName,
            int? centerX,
            int? centerZ,
            int? radius,
            int maxEntries,
            string mapId,
            string entityId,
            CancellationToken cancellationToken);
    }
}
