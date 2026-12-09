using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using HarmonyLib;
using RimWorldAutoTestHarness.Bootstrap;
using Verse;

namespace RimWorldAutoTestHarness.Tools;

internal static partial class ScenarioIdentity
{
    internal const string StampElement = "harnessScenarioSaveOperationId";

    internal static string OperationId(JsonElement args)
    {
        if (!args.TryGetProperty("receiptOperationId", out var value)) return null;
        string id = value.GetString();
        if (!Guid.TryParseExact(id, "N", out var parsed) || parsed == Guid.Empty)
            throw new ArgumentException("receiptOperationId must be a nonempty GUID in N format.");
        return id;
    }

    internal static string ProcessStartUtc()
    {
        using var process = Process.GetCurrentProcess();
        return process.StartTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    }

    internal static HarnessGameComponent Component(Game game)
    {
        var component = game?.GetComponent<HarnessGameComponent>();
        if (string.IsNullOrWhiteSpace(component?.ReceiptRunId))
            throw new InvalidOperationException("receipt.runId insufficient: an initialized Harness game is required.");
        return component;
    }

    internal static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream));

    internal static object VerifyWritten(FileInfo file, string saveName, string operationId,
        Game game, HarnessGameComponent component)
    {
        if (!ReferenceEquals(game, Current.Game) || !ReferenceEquals(component, game.GetComponent<HarnessGameComponent>()))
            throw new InvalidOperationException("receipt.gameId mismatch: active Game changed during save.");
        using var input = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        // 复用同一句柄核对写入戳和整档摘要，覆盖同名旧档或写入失败时拒绝回执。
        using (var xml = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
        {
            if (!xml.ReadToFollowing(StampElement) || xml.ReadElementContentAsString() != operationId)
                throw new InvalidDataException("receipt.saveOperationId mismatch: written file does not contain this save's stamp.");
        }
        input.Position = 0;
        return new { operationId, saveOperationId = operationId, saveName, sha256 = Hash(input),
            byteEvidence = "writtenSave", runId = component.ReceiptRunId, processId = Environment.ProcessId,
            processStartUtc = ProcessStartUtc(), gameId = GameId(game), mapId = game.CurrentMap.GetUniqueLoadID(),
            ticksGame = game.tickManager.TicksGame };
    }
}

// 仅在带回执的单次加载期间保留观察器。长事件和主线程共享状态时使用同一把锁。
internal sealed class ScenarioLoadWitness : IDisposable
{
    internal const string PatchCategory = "scenario-receipt";
    private static ScenarioLoadWitness active;
    private static bool patched;
    internal static ScenarioLoadWitness Active => Volatile.Read(ref active);

    private readonly object gate = new();
    private readonly FileStream input;
    private readonly Game previous;
    private readonly string operationId;
    private XmlDocument document;
    private bool inputMatches;
    private HarnessGameComponent component;
    private string saveOperationId;
    private Game callbackGame;
    private string callbackMapId;
    private int? callbackTicksGame;
    private string error;

    private ScenarioLoadWitness(FileInfo file, Game previous, string operationId)
    {
        this.previous = previous;
        this.operationId = operationId;
        input = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    internal static ScenarioLoadWitness Begin(FileInfo file, Game previous, string operationId)
    {
        ScenarioIdentity.Component(previous);
        if (!patched)
        {
            new Harmony("xyzf.rimworldautotestharness.scenario-receipt")
                .PatchCategory(typeof(ScenarioLoadWitness).Assembly, PatchCategory);
            patched = true;
        }
        var witness = new ScenarioLoadWitness(file, previous, operationId);
        if (Interlocked.CompareExchange(ref active, witness, null) != null)
        {
            witness.Dispose();
            throw new InvalidOperationException("A receipt-bearing load is already in progress.");
        }
        return witness;
    }

    internal void ObserveInput(string path, XmlDocument parsed)
    {
        lock (gate)
        {
            if (parsed == null || parsed.DocumentElement?.Name != "savegame") return;
            if (document != null || component != null) error = "receipt.byteEvidence insufficient: ambiguous Scribe load.";
            document = parsed;
            inputMatches = string.Equals(Path.GetFullPath(path), input.Name, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal void ObserveComponent(HarnessGameComponent loaded, XmlDocument parsed, string stamp)
    {
        lock (gate)
        {
            if (document == null || !ReferenceEquals(document, parsed)) return;
            if (!inputMatches) error = "receipt.saveName mismatch: Scribe deserialized a different save path.";
            component = loaded;
            saveOperationId = stamp;
            document = null;
        }
    }

    internal void ObserveLoaded(Game game, HarnessGameComponent loaded)
    {
        lock (gate)
        {
            if (!ReferenceEquals(component, loaded)) return;
            if (callbackGame != null) error = "receipt.callbackGameId insufficient: duplicate LoadedGame callback.";
            if (!ReferenceEquals(game, Current.Game) || ReferenceEquals(game, previous))
                error = "receipt.callbackGameId mismatch: LoadedGame did not run on a new current Game.";
            callbackGame = game;
            callbackMapId = game?.CurrentMap?.GetUniqueLoadID();
            callbackTicksGame = game?.tickManager?.TicksGame;
        }
    }

    internal object Complete(Game game, string saveName)
    {
        lock (gate)
        {
            if (error != null) throw new InvalidDataException(error);
            if (component == null) throw new InvalidDataException("receipt.byteEvidence insufficient: loaded component did not come from the locked Scribe input.");
            if (!Guid.TryParseExact(saveOperationId, "N", out _))
                throw new InvalidDataException("receipt.saveOperationId insufficient: loaded save has no valid save operation stamp.");
            if (callbackGame == null)
                throw new InvalidDataException("receipt.callbackGameId insufficient: missing LoadedGame callback.");
            if (!ReferenceEquals(game, callbackGame) || !ReferenceEquals(component, ScenarioIdentity.Component(game)))
                throw new InvalidDataException("receipt.callbackGameId mismatch: current Game differs from the LoadedGame sample.");
            if (callbackMapId == null || callbackTicksGame == null)
                throw new InvalidDataException("receipt.callbackMapId/callbackTicksGame insufficient: missing callback sample.");
            return new { operationId, saveOperationId, saveName, sha256 = ScenarioIdentity.Hash(input),
                byteEvidence = "lockedScribeInput", runId = component.ReceiptRunId, processId = Environment.ProcessId,
                processStartUtc = ScenarioIdentity.ProcessStartUtc(), previousGameId = ScenarioIdentity.GameId(previous),
                callbackGameId = ScenarioIdentity.GameId(callbackGame), callbackMapId, callbackTicksGame,
                gameId = ScenarioIdentity.GameId(game), mapId = game.CurrentMap.GetUniqueLoadID(), ticksGame = game.tickManager.TicksGame };
        }
    }

    internal async Task<object> UntilComplete(Task<object> task)
    {
        try { return await task.ConfigureAwait(false); }
        catch (TimeoutException timeout)
        {
            lock (gate)
            {
                string reason = error ?? (callbackGame == null
                    ? "receipt.callbackGameId insufficient: no verified new Game callback before the load deadline."
                    : "receipt.gameId insufficient: callback Game did not become playable before the load deadline.");
                throw new InvalidDataException(reason, timeout);
            }
        }
        finally { Dispose(); }
    }

    public void Dispose()
    {
        Interlocked.CompareExchange(ref active, null, this);
        lock (gate) input.Dispose();
    }
}

[HarmonyPatchCategory(ScenarioLoadWitness.PatchCategory)]
[HarmonyPatch(typeof(ScribeLoader), nameof(ScribeLoader.InitLoading), new[] { typeof(string) })]
internal static class ScenarioScribeInputPatch
{
    // 仅认实际执行的整档读取，随后组件反序列化时还要核对同一个 XML 文档。
    private static void Postfix(ScribeLoader __instance, string __0, bool __runOriginal)
    {
        if (__runOriginal) ScenarioLoadWitness.Active?.ObserveInput(__0, __instance.curXmlParent?.OwnerDocument);
    }
}
