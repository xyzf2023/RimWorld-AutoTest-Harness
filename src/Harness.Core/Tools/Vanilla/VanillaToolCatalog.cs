using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using RimWorldAutoTestHarness.Bootstrap;
using UnityEngine;
using Verse;

namespace RimWorldAutoTestHarness.Tools;

internal static class VanillaToolCatalog
{
    private static readonly string[] LifecycleNames =
    {
        "harness/get_status", "harness/list_logs", "harness/list_operations",
        "rimworld/get_game_info", "rimworld/pause_game", "rimworld/step_game_ticks",
        "rimworld/start_debug_game_ready", "rimworld/wait_for_game_loaded",
        "rimworld/list_saves", "rimworld/save_game", "rimworld/load_game_ready",
        PresetBootstrap.ResultToolName, FrameProfilerTool.Name
    };

    internal static string[] Names => LifecycleNames.Concat(MapTools.Names).Concat(WindowUi.Names).ToArray();
    internal static object Describe(string name)
    {
        if (name == "rimworld/get_cells_info") return GasDensitySnapshot.DescribeCellsTool(name);
        if (name == MainButtonInput.Name) return MainButtonInput.Describe();
        if (name == FrameProfilerTool.Name) return FrameProfilerTool.Describe();
        if (name == PresetBootstrap.ResultToolName)
            return new { name, inputSchema = new { type = "object", additionalProperties = false } };
        if (name is "rimworld/save_game" or "rimworld/load_game_ready")
        {
            var properties = new Dictionary<string, object> {
                ["saveName"] = new { type = "string" },
                ["receiptOperationId"] = new { type = "string", pattern = "^[0-9a-fA-F]{32}$" }
            };
            if (name == "rimworld/load_game_ready")
            {
                properties["readiness"] = new { type = "string", @enum = new[] { "gameData", "mapData", "currentMap", "playable", "visual" } };
                properties["timeoutMs"] = new { type = "integer", minimum = 1, maximum = 180000 };
                properties["pauseIfNeeded"] = new { type = "boolean" };
            }
            return new { name, inputSchema = new { type = "object", properties, required = new[] { "saveName" } } };
        }
        if (name != "rimworld/open_window_by_type") return new { name };
        return new { name, inputSchema = new { type = "object",
            properties = new { windowType = new { type = "string" }, replaceExisting = new { type = "boolean" } },
            required = new[] { "windowType" }, additionalProperties = false } };
    }
    internal static void BeginOperation(string requestId, string name) => AgentJournal.Begin(requestId, name);
    internal static void EndOperation(string requestId, bool success, string error) => AgentJournal.End(requestId, success, error);

    internal static string Text(JsonElement a, string key, string fallback = null) =>
        a.TryGetProperty(key, out var value) ? value.GetString() : fallback;
    internal static bool Flag(JsonElement a, string key, bool fallback = false) =>
        a.TryGetProperty(key, out var value) ? value.GetBoolean() : fallback;
    internal static int Number(JsonElement a, string key, int fallback = 0) =>
        a.TryGetProperty(key, out var value) ? value.GetInt32() : fallback;

    private sealed record Wait(Func<object> Poll, long Started, int TimeoutMs, CancellationToken Token, TaskCompletionSource<object> Reply);
    private static readonly List<Wait> Waits = new();
    private static Task<object> step;
    private static Task<object> transition;
    private static readonly Func<Color> FadeColor = AccessTools.Method(typeof(ScreenFader), "CurrentInstantColor").CreateDelegate<Func<Color>>();

    // Both registration and polling run on the game's update thread. A null poll
    // means that this frame has not yet observed the requested postcondition.
    internal static Task<object> Pending(Func<object> poll, int timeoutMs, CancellationToken token)
    {
        var reply = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        Waits.Add(new Wait(poll, Stopwatch.GetTimestamp(), timeoutMs, token, reply));
        return reply.Task;
    }

    internal static void Update()
    {
        FrameProfilerTool.Update();
        WindowUi.Update();
        MapPointer.Update();
        UiInput.MapTargeterInput.Update();
        for (int i = Waits.Count - 1; i >= 0; i--)
        {
            var wait = Waits[i];
            try
            {
                wait.Token.ThrowIfCancellationRequested();
                if (Stopwatch.GetElapsedTime(wait.Started).TotalMilliseconds >= wait.TimeoutMs)
                    throw new TimeoutException("The game did not reach the requested state before the deadline.");
                var result = wait.Poll();
                if (result == null) continue;
                wait.Reply.TrySetResult(result);
            }
            catch (OperationCanceledException) { wait.Reply.TrySetCanceled(wait.Token); }
            catch (Exception error) { wait.Reply.TrySetException(error); }
            Waits.RemoveAt(i);
        }
    }

    internal static Task<object> InvokeAsync(string name, JsonElement args, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (args.ValueKind != JsonValueKind.Object) throw new ArgumentException("Expected a JSON object for arguments.");
        switch (name)
        {
            case "harness/get_status": return Reply(new { state = State() });
            case "harness/list_logs": return Reply(AgentJournal.Logs(args));
            case "harness/list_operations": return Reply(AgentJournal.Operations(args));
            case FrameProfilerTool.Name: return FrameProfilerTool.InvokeAsync(args, cancellationToken);
            case PresetBootstrap.ResultToolName:
                if (args.EnumerateObject().Any())
                    throw new ArgumentException("This tool does not accept arguments.");
                return Reply(PresetBootstrap.GetCurrentResult());
            case "rimworld/get_game_info":
                return Reply(new { ticksGame = Current.Game?.tickManager?.TicksGame ?? 0, version = VersionControl.CurrentVersionString, state = State() });
            case "rimworld/pause_game":
                RequirePlayable();
                var ticks = Find.TickManager;
                if (Flag(args, "pause", true)) ticks.CurTimeSpeed = TimeSpeed.Paused;
                else if (ticks.CurTimeSpeed == TimeSpeed.Paused) ticks.CurTimeSpeed = TimeSpeed.Normal;
                return Reply(new { success = true, paused = ticks.Paused, timeSpeed = ticks.CurTimeSpeed.ToString() });
            case "rimworld/step_game_ticks": return Step(args, cancellationToken);
            case "rimworld/list_saves":
                return Reply(new { saves = GenFilePaths.AllSavedGameFiles.Select(f => new { fileName = f.Name, saveName = Path.GetFileNameWithoutExtension(f.Name) }).ToArray() });
            case "rimworld/save_game":
                RequirePlayable();
                var saveName = SaveName(args);
                if (GameDataSaveLoader.SavingIsTemporarilyDisabled) throw new InvalidOperationException("Saving is temporarily disabled.");
                var file = new FileInfo(GenFilePaths.FilePathForSavedGame(saveName));
                DateTime? previousWrite = file.Exists ? file.LastWriteTimeUtc : null;
                long beforeSave = AgentJournal.Cursor;
                string saveOperationId = ScenarioIdentity.OperationId(args);
                Game savingGame = Current.Game;
                var writer = saveOperationId == null ? null : ScenarioIdentity.Component(savingGame);
                if (writer != null) writer.PendingSaveOperationId = saveOperationId;
                try { GameDataSaveLoader.SaveGame(saveName); }
                finally { if (writer != null) writer.PendingSaveOperationId = null; }
                file.Refresh();
                if (!file.Exists || file.Length == 0 || file.LastWriteTimeUtc == previousWrite || AgentJournal.HadSaveError(beforeSave))
                    throw new IOException("The game did not confirm writing a fresh save.");
                if (writer == null) return Reply(new { success = true, saveName });
                return Reply(new { success = true, saveName,
                    receipt = ScenarioIdentity.VerifyWritten(file, saveName, saveOperationId, savingGame, writer) });
            case "rimworld/wait_for_game_loaded":
            case "rimworld/start_debug_game_ready":
            case "rimworld/load_game_ready": return WaitForGame(name, args, cancellationToken);
            case "rimworld/click_cell":
            case "rimworld/open_context_menu": return MapPointer.Request(name, args, cancellationToken);
            case "rimworld/open_window_by_type":
                if (string.IsNullOrWhiteSpace(Text(args, "windowType"))) throw new ArgumentException("windowType is required.");
                if (args.EnumerateObject().Any(p => p.Name != "windowType" && p.Name != "replaceExisting"))
                    throw new ArgumentException("Unknown open_window_by_type argument.");
                _ = Flag(args, "replaceExisting");
                return WindowUi.InvokeAsync(name, args, cancellationToken);
            default:
                if (WindowUi.Names.Contains(name)) return WindowUi.InvokeAsync(name, args, cancellationToken);
                return Reply(MapTools.Invoke(name, args));
        }
    }

    private static Task<object> Reply(object value) => Task.FromResult(value);
    internal static bool Playable => Current.ProgramState == ProgramState.Playing && Current.Game?.CurrentMap != null &&
        !LongEventHandler.AnyEventNowOrWaiting;
    internal static void RequirePlayable()
    {
        if (!Playable) throw new InvalidOperationException("A playable current map is required.");
    }

    private static object State()
    {
        var game = Current.Game;
        var map = game?.CurrentMap;
        bool headless = Waylith.EngineApplication.Instance.Headless;
        var screenFading = !headless && ScreenFader.IsFading();
        var screenFadeClear = !headless && FadeColor().a < 0.01f;
        return new { programState = Current.ProgramState.ToString(), playable = Playable, headless, mapCount = game?.Maps?.Count ?? 0,
            currentMapId = map?.GetUniqueLoadID(), gameId = ScenarioIdentity.GameId(game), paused = game?.tickManager?.Paused,
            timeSpeed = game?.tickManager?.CurTimeSpeed.ToString(), screenFading, screenFadeClear,
            visualReady = Playable && !screenFading && screenFadeClear,
            loadedMaps = game?.Maps?.Select(m => new { mapId = m.GetUniqueLoadID(), worldObjectId = m.Parent?.GetUniqueLoadID(), tile = m.Tile.ToString() }).ToArray() };
    }

    private static Task<object> Step(JsonElement args, CancellationToken token)
    {
        RequirePlayable();
        if (step is { IsCompleted: false }) throw new InvalidOperationException("A tick step is already running.");
        int count = Number(args, "ticks", 1);
        if (count < 1 || count > 60000) throw new ArgumentOutOfRangeException("ticks", "Expected 1 to 60000 ticks.");
        var manager = Find.TickManager;
        if (!manager.Paused) throw new InvalidOperationException("Pause the game before stepping.");
        int start = manager.TicksGame;
        int advanced = 0;
        step = Pending(() => {
            if (!Playable || Find.TickManager != manager || !manager.Paused || manager.TicksGame - start != advanced)
                throw new InvalidOperationException("The map clock changed during the step.");
            long frameStart = Stopwatch.GetTimestamp();
            do
            {
                token.ThrowIfCancellationRequested();
                manager.DoSingleTick();
                advanced++;
                if (manager.TicksGame - start != advanced || !manager.Paused)
                    throw new InvalidOperationException("Single-tick advancement changed the clock unexpectedly.");
            } while (advanced < count && Stopwatch.GetElapsedTime(frameStart).TotalMilliseconds < 4);
            return advanced == count ? new { success = true, advancedTicks = advanced, startTicksGame = start, endTicksGame = manager.TicksGame, paused = manager.Paused } : null;
        }, Timeout(args), token);
        return step;
    }

    private static int Timeout(JsonElement args)
    {
        int ms = Number(args, "timeoutMs", 120000);
        return ms is > 0 and <= 180000 ? ms : throw new ArgumentOutOfRangeException("timeoutMs");
    }

    private static Task<object> WaitForGame(string command, JsonElement args, CancellationToken token)
    {
        string readiness = Text(args, "readiness", "playable");
        if (readiness is not ("gameData" or "mapData" or "currentMap" or "playable" or "visual"))
            throw new ArgumentException("Unknown readiness level '" + readiness + "'.");
        if (readiness == "visual" && Waylith.EngineApplication.Instance.Headless)
            throw new InvalidOperationException("Visual readiness requires a rendered RimWorld process.");
        int timeout = Timeout(args);
        var previous = Current.Game;
        bool replace = command != "rimworld/wait_for_game_loaded";
        if (replace && (transition is { IsCompleted: false } || LongEventHandler.AnyEventNowOrWaiting))
            throw new InvalidOperationException("A game transition is already in progress.");
        string saveName = null;
        ScenarioLoadWitness witness = null;
        if (command == "rimworld/load_game_ready")
        {
            saveName = SaveName(args);
            var file = new FileInfo(GenFilePaths.FilePathForSavedGame(saveName));
            if (!file.Exists) throw new FileNotFoundException("Save does not exist.", file.Name);
            string operationId = ScenarioIdentity.OperationId(args);
            if (operationId != null) witness = ScenarioLoadWitness.Begin(file, previous, operationId);
            try { GameDataSaveLoader.LoadGame(file); }
            catch { witness?.Dispose(); throw; }
        }
        else if (command == "rimworld/start_debug_game_ready")
        {
            if (Current.ProgramState != ProgramState.Entry || previous != null)
                throw new InvalidOperationException("A debug game can only be started from the main menu.");
            LongEventHandler.QueueLongEvent(() => { Root_Play.SetupForQuickTestPlay(); PageUtility.InitGameStart(); },
                "GeneratingMap", true, GameAndMapInitExceptionHandlers.ErrorWhileGeneratingMap);
        }
        var task = Pending(() => {
            var game = Current.Game;
            if (game == null || (replace && ReferenceEquals(game, previous)) || LongEventHandler.AnyEventNowOrWaiting) return null;
            bool ready = readiness switch
            {
                "gameData" => game.tickManager != null,
                "mapData" => game.Maps.Count > 0,
                "currentMap" => game.CurrentMap != null,
                "visual" => Playable && !ScreenFader.IsFading() && FadeColor().a < 0.01f,
                _ => Playable
            };
            if (!ready || (witness != null && !Playable)) return null;
            if (Flag(args, "pauseIfNeeded") && game.tickManager.CurTimeSpeed != TimeSpeed.Paused)
            {
                // 读档淡入期间地图可能已经可玩，但游戏尚未允许设置时间速度。
                if (!game.PlayerHasControl) return null;
                game.tickManager.CurTimeSpeed = TimeSpeed.Paused;
                if (game.tickManager.CurTimeSpeed != TimeSpeed.Paused) return null;
            }
            if (witness == null) return new { success = true, saveName, readiness, state = State() };
            return new { success = true, saveName, readiness, state = State(), receipt = witness.Complete(game, saveName) };
        }, timeout, token);
        if (witness != null) task = witness.UntilComplete(task);
        if (replace) transition = task;
        return task;
    }

    private static string SaveName(JsonElement args)
    {
        string name = Text(args, "saveName");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name != Path.GetFileName(name) || name.TrimEnd(' ', '.') != name || Path.HasExtension(name))
            throw new ArgumentException("Expected a save file stem without a directory or extension.");
        return name;
    }
}
