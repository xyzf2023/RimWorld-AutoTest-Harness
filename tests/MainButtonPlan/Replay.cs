using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace MainButtonPlan;

// 只在运行时接口注入已知回执。队列核对 XML 分派的顺序、目标、预期状态、超时和操作 ID。
internal sealed class Replay : IGameRuntime, IMainButtonInteractionRuntime
{
    private readonly Queue<Call> pending = new();
    internal int Pending => pending.Count;
    internal List<string> Operations { get; } = new();

    internal sealed class Call
    {
        internal string Def, View, Outcome, Operation;
        internal int Timeout = 3000;
        internal Func<string, JsonObject> Reply;
    }

    internal void Enqueue(Call call) => pending.Enqueue(call);

    public Task<JsonValue> ActivateMainButtonAsync(string defName, string operationId,
        string expectedView, string outcome, int timeoutMilliseconds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var wanted = pending.Dequeue();
        if (defName != wanted.Def || expectedView != wanted.View || outcome != wanted.Outcome ||
            timeoutMilliseconds != wanted.Timeout || (wanted.Operation != null && operationId != wanted.Operation) ||
            !Guid.TryParseExact(operationId, "N", out var id) || id == Guid.Empty || id.ToString("N") != operationId)
            throw new InvalidOperationException($"Unexpected dispatch {defName}/{operationId}/{expectedView}/{outcome}/{timeoutMilliseconds}.");
        Operations.Add(operationId);
        return Task.FromResult<JsonValue>(wanted.Reply(operationId));
    }

    public Task<JsonValue> GetAgentStatusAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<JsonValue> GetGameInfoAsync(CancellationToken cancellationToken) => Task.FromResult(
        JsonValue.Parse("{\"ticksGame\":999,\"state\":{\"programState\":\"Playing\",\"playable\":true,\"paused\":true,\"headless\":false}}"));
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
    public Task<JsonValue> ListLogsAsync(int? limit, string afterSequence, CancellationToken cancellationToken) =>
        Task.FromResult(JsonValue.Parse("{\"logs\":[]}"));
    public Task<JsonValue> ListOperationsAsync(int? limit, bool? expandResults, CancellationToken cancellationToken) =>
        Task.FromResult(JsonValue.Parse("{\"operations\":[]}"));
    public Task<JsonValue> ReadProbeAsync(string root, string objectId, string type, string path, string policy, CancellationToken cancellationToken) => throw new NotSupportedException();
}
