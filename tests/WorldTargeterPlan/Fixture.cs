using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace WorldTargeterPlan;

// 在语义运行时边界提供单次回执。所有状态与生产代码在同一进程内，任何多余输入立即失败。
internal sealed class Fixture : IGameRuntime, ITargeterInteractionRuntime
{
    internal JsonObject Before, Receipt, After;
    internal int? Tile, Layer;
    internal string ObjectId;
    internal bool Cancel, LoadedMap;
    internal int Reads, Actions;
    internal const string Session = "world-stage-1";
    internal const string Game = "world-game-1";

    public Task<JsonValue> GetTargeterStateAsync(CancellationToken token)
    {
        if (++Reads > 2 || (Reads == 2 && Actions != 1))
            throw new InvalidOperationException("Unexpected state read.");
        return Task.FromResult<JsonValue>(Reads == 1 ? Before : After);
    }

    public Task<JsonValue> ClickWorldTargetAsync(string sessionId, int? tileId, int? layerId,
        string worldObjectId, int timeoutMs, CancellationToken token)
    {
        if (Cancel || LoadedMap || sessionId != Session || tileId != Tile || layerId != Layer ||
            ObjectId != worldObjectId || timeoutMs != 500)
            throw new InvalidOperationException("Dispatch used different selector, timeout or session.");
        return Dispatch();
    }

    public Task<JsonValue> CancelCurrentTargeterAsync(string expectedOwner, string mapId, string sessionId,
        CancellationToken token)
    {
        if (!Cancel || expectedOwner != "world" || mapId != null || sessionId != Session)
            throw new InvalidOperationException("Dispatch used different cancellation scope or session.");
        return Dispatch();
    }

    private Task<JsonValue> Dispatch()
    {
        if (++Actions != 1 || Reads != 1)
            throw new InvalidOperationException("Action must occur once, after a fresh read.");
        return Task.FromResult<JsonValue>(Receipt);
    }

    public Task<JsonValue> ClickMapTargetCellAsync(string mapId, string sessionId, int? x, int? z,
        string entityId, int timeoutMs, CancellationToken token) => throw new NotSupportedException();
    public Task<JsonValue> ChooseLoadedWorldMapAsync(string worldObjectId, string sessionId, int timeoutMs,
        CancellationToken token)
    {
        if (!LoadedMap || Cancel || worldObjectId != ObjectId || sessionId != Session || timeoutMs != 500)
            throw new InvalidOperationException("Loaded-map dispatch did not use the bound parent and session.");
        return Dispatch();
    }

    public Task<JsonValue> GetAgentStatusAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> GetGameInfoAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> PauseGameAsync(bool pause, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> StepGameTicksAsync(int ticks, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> StartDebugGameReadyAsync(string readiness, bool pauseIfNeeded, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> ListColonistsAsync(bool currentMapOnly, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> GetMapTargetInfoAsync(string pawnId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> GetCellInfoAsync(int x, int z, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> SelectPawnAsync(string pawnId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> SetDraftAsync(string pawnId, bool drafted, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> OpenContextMenuAtCellAsync(int x, int z, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> SpawnThingAsync(string defName, int x, int z, int? stackCount, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> DestroyOwnedThingAsync(string thingId, string expectedDefName, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> ApplyArchitectDesignatorAsync(string designatorId, int x, int z, int width, int height, bool dryRun, bool keepSelected, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> ListArchitectDesignatorsAsync(string categoryId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> GetModSettingsAsync(string modId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> UpdateModSettingsAsync(string modId, JsonObject values, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> SaveGameAsync(string saveName, CancellationToken cancellationToken, string receiptOperationId = null) => throw new NotSupportedException();
    public Task<JsonValue> ListSavesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> LoadGameReadyAsync(string saveName, CancellationToken cancellationToken, string receiptOperationId = null) => throw new NotSupportedException();
    public Task<JsonValue> ListLogsAsync(int? limit, string afterSequence, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> ListOperationsAsync(int? limit, bool? expandResults, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> ReadProbeAsync(string root, string objectId, string type, string path, string policy, CancellationToken cancellationToken) => throw new NotSupportedException();
}
