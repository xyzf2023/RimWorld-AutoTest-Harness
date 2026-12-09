using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    /// <summary>
    /// Minimal runtime seam used by the semantic services. AgentClient is
    /// the real implementation; tests can substitute a fake without touching
    /// the transport layer.
    /// </summary>
    internal interface IGameRuntime
    {
        Task<JsonValue> GetAgentStatusAsync(CancellationToken cancellationToken);

        Task<JsonValue> GetGameInfoAsync(CancellationToken cancellationToken);

        Task<JsonValue> PauseGameAsync(bool pause, CancellationToken cancellationToken);

        Task<JsonValue> StepGameTicksAsync(int ticks, CancellationToken cancellationToken);

        Task<JsonValue> StartDebugGameReadyAsync(
            string readiness,
            bool pauseIfNeeded,
            CancellationToken cancellationToken);

        Task<JsonValue> ListColonistsAsync(bool currentMapOnly, CancellationToken cancellationToken);

        Task<JsonValue> GetMapTargetInfoAsync(string pawnId, CancellationToken cancellationToken);

        Task<JsonValue> GetCellInfoAsync(int x, int z, CancellationToken cancellationToken);

        Task<JsonValue> SelectPawnAsync(string pawnId, CancellationToken cancellationToken);

        Task<JsonValue> SetDraftAsync(string pawnId, bool drafted, CancellationToken cancellationToken);

        Task<JsonValue> OpenContextMenuAtCellAsync(int x, int z, CancellationToken cancellationToken);

        Task<JsonValue> SpawnThingAsync(
            string defName,
            int x,
            int z,
            int? stackCount,
            CancellationToken cancellationToken);

        /// <summary>
        /// 用于移除台账登记的测试物体。游戏端固定使用 Vanish 并校验移除后的状态。
        /// </summary>
        Task<JsonValue> DestroyOwnedThingAsync(
            string thingId,
            string expectedDefName,
            CancellationToken cancellationToken);

        Task<JsonValue> ApplyArchitectDesignatorAsync(
            string designatorId,
            int x,
            int z,
            int width,
            int height,
            bool dryRun,
            bool keepSelected,
            CancellationToken cancellationToken);

        Task<JsonValue> ListArchitectDesignatorsAsync(
            string categoryId,
            CancellationToken cancellationToken);

        Task<JsonValue> GetModSettingsAsync(
            string modId,
            CancellationToken cancellationToken);

        Task<JsonValue> UpdateModSettingsAsync(
            string modId,
            JsonObject values,
            CancellationToken cancellationToken);

        Task<JsonValue> SaveGameAsync(
            string saveName,
            CancellationToken cancellationToken,
            string receiptOperationId = null);

        Task<JsonValue> ListSavesAsync(CancellationToken cancellationToken);

        Task<JsonValue> LoadGameReadyAsync(
            string saveName,
            CancellationToken cancellationToken,
            string receiptOperationId = null);

        Task<JsonValue> ListLogsAsync(
            int? limit,
            string afterSequence,
            CancellationToken cancellationToken);

        Task<JsonValue> ListOperationsAsync(
            int? limit,
            bool? expandResults,
            CancellationToken cancellationToken);

        /// <summary>
        /// Read-only Probe seam. Calls the Agent companion tool
        /// `rimautotest/read_probe` over the existing Runtime Agent transport. The
        /// request surface is limited to the high-level concepts (root,
        /// objectId, type, path, policy); no reflection controls leak through
        /// this interface. The companion enforces deny-by-default policy
        /// authorization and bounded read-only serialization.
        /// </summary>
        Task<JsonValue> ReadProbeAsync(
            string root,
            string objectId,
            string type,
            string path,
            string policy,
            CancellationToken cancellationToken);
    }
}
