using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    /// <summary>
    /// Optional Agent interaction surface used by player-like semantic wrappers.
    /// It is intentionally separate from IGameRuntime so non-interaction fakes
    /// remain source-compatible. Production adapts these calls through the live
    /// Agent tools/list contract.
    /// </summary>
    internal interface IInteractionRuntime
    {
        Task<JsonValue> GetThingMapTargetInfoAsync(
            string thingId,
            CancellationToken cancellationToken);

        Task<JsonValue> JumpCameraToCellAsync(
            int x,
            int z,
            CancellationToken cancellationToken);

        Task<JsonValue> ClickCellAsync(
            int x,
            int z,
            string button,
            CancellationToken cancellationToken);

        Task<JsonValue> ListSelectedGizmosAsync(CancellationToken cancellationToken);

        Task<JsonValue> ExecuteGizmoAsync(
            string gizmoId,
            CancellationToken cancellationToken);

        Task<JsonValue> GetContextMenuOptionsAsync(CancellationToken cancellationToken);

        Task<JsonValue> ExecuteContextMenuOptionAsync(
            int optionIndex,
            CancellationToken cancellationToken);

        Task<JsonValue> CloseContextMenuAsync(CancellationToken cancellationToken);
    }
}
