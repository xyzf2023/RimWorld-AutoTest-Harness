using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    /// <summary>
    /// Narrow generic surface for observing and driving the vanilla world/map
    /// targeters. Implementations must use the live GUI/input path and must not
    /// invoke a product callback directly.
    /// </summary>
    internal interface ITargeterInteractionRuntime
    {
        Task<JsonValue> GetTargeterStateAsync(CancellationToken cancellationToken);

        Task<JsonValue> ChooseLoadedWorldMapAsync(
            string worldObjectId, string sessionId,
            int timeoutMs,
            CancellationToken cancellationToken);

        Task<JsonValue> ClickMapTargetCellAsync(
            string mapId, string sessionId, int? x, int? z, string entityId,
            int timeoutMs, CancellationToken cancellationToken);

        Task<JsonValue> ClickWorldTargetAsync(
            string sessionId, int? tileId, int? layerId, string worldObjectId,
            int timeoutMs, CancellationToken cancellationToken);

        Task<JsonValue> CancelCurrentTargeterAsync(
            string expectedOwner, string mapId, string sessionId, CancellationToken cancellationToken);
    }
}
