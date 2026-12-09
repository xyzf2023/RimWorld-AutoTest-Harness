using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RimWorld;
using RimWorld.Planet;
using RimWorldAutoTestHarness.Tools.Observation;
using UnityEngine;
using Verse;

namespace RimWorldAutoTestHarness.Tools;

internal static class MainButtonInput
{
    internal const string Name = "rimworld/activate_main_button";
    private static readonly string[] Outcomes = { "world", "map", "worldTabClosed", "tabOpened", "tabClosed", "workerReturned" };
    private static readonly ConditionalWeakTable<Game, HashSet<string>> Operations = new();
    private static Attempt pending;

    internal static object Describe() => new { name = Name, inputSchema = new { type = "object",
        properties = new {
            defName = new { type = "string", minLength = 1 }, operationId = new { type = "string", pattern = "^[0-9a-f]{32}$" },
            expectedView = new { type = "string", @enum = new[] { "map", "world" } },
            outcome = new { type = "string", @enum = Outcomes }, timeoutMs = new { type = "integer", minimum = 250, maximum = 60000 }
        }, required = new[] { "defName", "operationId", "expectedView", "outcome" }, additionalProperties = false } };

    internal sealed record State(string gameId, int tick, int frame, string view, string openTabDefName, string requestedView = null);

    internal sealed class Attempt
    {
        internal Game Game;
        internal MainButtonDef Def;
        internal MainButtonWorker Worker;
        internal string DefName, ActualDefName, OperationId, ExpectedView, Outcome, ReturnedViewRequest, ReturnedOpenTabDefName;
        internal bool? Visible, Disabled;
        internal bool DrawMatched, Claimed, InterfaceReturned, WorkerReturned;
        internal int ActivationCount;
        internal State Before, After;
        internal long Deadline;
        internal CancellationToken Token;
        internal readonly TaskCompletionSource<object> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool DispatchOnlyApplicable => Def != null && Def.tabWindowClass == null &&
            Def != MainButtonDefOf.World && Worker != null && Worker is not (MainButtonWorker_ToggleWorld or MainButtonWorker_ToggleTab);

        internal object Receipt(string code = null, string message = null) => new {
            success = code == null, command = "activate_main_button", defName = DefName, actualDefName = ActualDefName,
            operationId = OperationId, expectedView = ExpectedView, outcome = Outcome, gameId = ScenarioIdentity.GameId(Game),
            workerType = Worker?.GetType().FullName, visible = Visible, disabled = Disabled, drawMatched = DrawMatched,
            activationCount = ActivationCount, workerReturned = WorkerReturned, interfaceReturned = InterfaceReturned,
            postconditionVerified = code == null && Outcome != "workerReturned", actionEffectVerified = false,
            dispatchOnlyApplicable = DispatchOnlyApplicable, returnedViewRequest = ReturnedViewRequest, returnedOpenTabDefName = ReturnedOpenTabDefName,
            before = Before, after = After, error = code == null ? null : new { code, message } };

        internal void Fail(string code, string message) => Completion.TrySetResult(Receipt(code, message));

        internal bool Matches(MainButtonWorker worker) => ReferenceEquals(worker, Worker) && worker != null &&
            ReferenceEquals(worker.def, Def) && Def?.defName == DefName && ReferenceEquals(Def.Worker, Worker);

        // 只有命中同一按钮的原生虚调用才能写入这份回执。异常返回保留已经调用的次数。
        internal void Dispatch(MainButtonWorker worker)
        {
            if (!Claimed || !Matches(worker) || ActivationCount != 0)
                throw new InvalidOperationException("Mismatched or duplicate main-button worker dispatch.");
            ActivationCount++;
            worker.Activate();
            WorkerReturned = true;
        }

        internal bool ExpectedBefore(State state)
        {
            if (state.view != ExpectedView) return false;
            if (Outcome is "map" or "world" or "worldTabClosed" &&
                (state.requestedView != state.view || !ReferenceEquals(Def, MainButtonDefOf.World) ||
                    Worker is not MainButtonWorker_ToggleWorld)) return false;
            return Outcome switch {
                "map" => state.view == "world" && state.openTabDefName is (null or "Inspect"),
                "world" => state.view == "map",
                "worldTabClosed" => state.view == "world" && state.openTabDefName is not (null or "Inspect"),
                "tabOpened" => Def.tabWindowClass != null && state.openTabDefName != DefName,
                "tabClosed" => Def.tabWindowClass != null && state.openTabDefName == DefName,
                "workerReturned" => DispatchOnlyApplicable,
                _ => false
            };
        }

        internal bool Observed()
        {
            if (Before == null || After == null || After.frame <= Before.frame || After.tick < Before.tick ||
                After.gameId != Before.gameId || !DrawMatched || !Claimed || ActualDefName != DefName ||
                Visible != true || Disabled != false || ActivationCount != 1 || !WorkerReturned || !InterfaceReturned ||
                !ExpectedBefore(Before)) return false;
            if (Outcome is "map" or "world" or "worldTabClosed" &&
                (After.requestedView != After.view || ReturnedViewRequest != After.view)) return false;
            return Outcome switch {
                "map" => After.view == "map" && MapTabAllowed(ReturnedOpenTabDefName) && MapTabAllowed(After.openTabDefName),
                "world" => After.view == "world" && ReturnedOpenTabDefName == null && After.openTabDefName == null,
                "worldTabClosed" or "tabClosed" => After.view == Before.view && ReturnedOpenTabDefName == null && After.openTabDefName == null,
                "tabOpened" => After.view == Before.view && ReturnedOpenTabDefName == DefName && After.openTabDefName == DefName,
                "workerReturned" => true,
                _ => false
            };
        }

        internal bool MapTabAllowed(string tab) => tab == null || Before.openTabDefName == "Inspect" && tab == "Inspect";
    }

    internal static State Observe(Game game)
    {
        var moment = new SnapshotMoment(game);
        var name = Find.MainTabsRoot.OpenTab?.defName;
        string view = WorldRendererUtility.WorldSelected ? "world" : "map";
        string request = RequestedView(game);
        return new State(moment.VerifiedGameId(), moment.Tick, Time.frameCount, view, name, request);
    }

    internal static string RequestedView(Game game) => game?.World?.renderer?.wantedMode switch {
        WorldRenderMode.Planet => "world", WorldRenderMode.None or WorldRenderMode.Background => "map", _ => null
    };

    private static bool InContext(Attempt a) => a.Game != null && ReferenceEquals(Current.Game, a.Game) &&
        Current.ProgramState == ProgramState.Playing && a.Game.tickManager != null && a.Game.World?.renderer != null &&
        !LongEventHandler.AnyEventNowOrWaiting && Waylith.EngineApplication.Instance?.Headless == false &&
        Find.MainTabsRoot != null && Find.WindowStack != null && Find.MainButtonsRoot != null;

    internal static Task<object> Request(JsonElement args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var a = new Attempt { Game = Current.Game, Token = token };
        try
        {
            if (args.ValueKind != JsonValueKind.Object || args.EnumerateObject().Any(p =>
                p.Name is not ("defName" or "operationId" or "expectedView" or "outcome" or "timeoutMs")) ||
                args.EnumerateObject().GroupBy(p => p.Name).Any(g => g.Count() != 1))
                throw new ArgumentException("Unexpected or repeated main-button argument.");
            a.DefName = VanillaToolCatalog.Text(args, "defName");
            a.OperationId = VanillaToolCatalog.Text(args, "operationId");
            a.ExpectedView = VanillaToolCatalog.Text(args, "expectedView");
            a.Outcome = VanillaToolCatalog.Text(args, "outcome");
            int timeout = VanillaToolCatalog.Number(args, "timeoutMs", 3000);
            if (string.IsNullOrWhiteSpace(a.DefName) || !Guid.TryParseExact(a.OperationId, "N", out var id) ||
                id == Guid.Empty || id.ToString("N") != a.OperationId || a.ExpectedView is not ("map" or "world") ||
                !Outcomes.Contains(a.Outcome) || timeout is < 250 or > 60000)
                throw new ArgumentException("Invalid main-button selector, operation ID, view, outcome or timeout.");
            a.Deadline = Environment.TickCount64 + timeout;
        }
        catch (Exception ex) { return Task.FromResult(a.Receipt("InvalidMainButtonRequest", ex.Message)); }
        try
        {
            if (!InContext(a)) return Task.FromResult(a.Receipt("MainButtonNotApplicable", "A rendered playing game with a button bar is required."));
            if (!Operations.GetOrCreateValue(a.Game).Add(a.OperationId))
                return Task.FromResult(a.Receipt("DuplicateMainButtonInput", "This game already received the operation ID."));
            if (pending != null) return Task.FromResult(a.Receipt("MainButtonBusy", "Another main-button operation is pending."));
            a.Def = DefDatabase<MainButtonDef>.GetNamedSilentFail(a.DefName);
            a.Worker = a.Def?.Worker;
            if (!a.Matches(a.Worker)) return Task.FromResult(a.Receipt("MainButtonUnavailable", "No worker for the exact loaded MainButtonDef."));
            a.Before = Observe(a.Game);
            if (!a.ExpectedBefore(a.Before)) return Task.FromResult(a.Receipt("MainButtonWrongContext", "Unexpected initial view, tab or button kind."));
            a.Visible = a.Worker.Visible;
            a.Disabled = a.Worker.Disabled;
            if (a.Visible != true || a.Disabled != false)
                return Task.FromResult(a.Receipt("MainButtonUnavailable", "The target worker is hidden or disabled."));
            if (!MainButtonHooks.Install())
                return Task.FromResult(a.Receipt("MainButtonEvidenceUnavailable", "The native button dispatch sites could not be confirmed."));
            pending = a;
        }
        catch (Exception ex) { a.Fail("MainButtonEvidenceUnavailable", ex.Message); }
        return a.Completion.Task;
    }

    internal static Attempt MatchDraw(MainButtonsRoot root, MainButtonWorker worker)
    {
        var a = pending;
        if (a == null || a.Claimed || a.Completion.Task.IsCompleted || !a.Matches(worker) ||
            Event.current?.type != EventType.Repaint || !ReferenceEquals(Find.MainButtonsRoot, root)) return null;
        return a;
    }

    internal static bool Claim(Attempt a, MainButtonWorker worker, Rect rect, bool pressed)
    {
        if (a.Claimed || a.Completion.Task.IsCompleted || !a.Matches(worker)) return false;
        a.DrawMatched = true;
        a.ActualDefName = worker.def.defName;
        if (a.Token.IsCancellationRequested || Environment.TickCount64 >= a.Deadline || !InContext(a))
        {
            a.Fail("MainButtonWrongContext", "The operation expired or lost its rendered game before dispatch.");
            return false;
        }
        a.Before = Observe(a.Game);
        a.Visible = worker.Visible;
        a.Disabled = worker.Disabled;
        if (!a.ExpectedBefore(a.Before) || pressed || a.Visible != true || a.Disabled != false || !GUI.enabled ||
            rect.width <= 0 || rect.height <= 0 || !new Rect(0, 0, UI.screenWidth, UI.screenHeight).Contains(rect.center) ||
            Find.WindowStack.GetWindowAt(rect.center) != null || Find.WindowStack.Windows.Any(w => w.absorbInputAroundWindow))
        {
            a.Fail("MainButtonInputBlocked", "The current draw does not own an operable target in the requested context.");
            return false;
        }
        a.Claimed = true;
        return true;
    }

    internal static void Update()
    {
        var a = pending;
        if (a == null) return;
        try
        {
            if (a.Completion.Task.IsCompleted) return;
            if (a.Token.IsCancellationRequested) a.Completion.TrySetCanceled(a.Token);
            else if (!InContext(a)) a.Fail("MainButtonWrongContext", "The rendered game or its UI changed.");
            else if (Environment.TickCount64 >= a.Deadline)
                a.Fail("MainButtonEvidenceIncomplete", "Missing a matching draw or the requested successor state before timeout.");
            else if (a.InterfaceReturned && Time.frameCount > a.Before.frame)
            {
                a.After = Observe(a.Game);
                if (a.Observed()) a.Completion.TrySetResult(a.Receipt());
                else if (a.Outcome is not ("map" or "world") || a.ReturnedViewRequest != a.Outcome ||
                    a.After.requestedView != a.Outcome || a.After.openTabDefName != null &&
                    !(a.Outcome == "map" && a.Before.openTabDefName == "Inspect" && a.After.openTabDefName == "Inspect"))
                    a.Fail("MainButtonEvidenceIncomplete", "The observed successor does not match the requested transition.");
            }
        }
        catch (Exception ex) { a.Fail("MainButtonEvidenceUnavailable", ex.Message); }
        finally { if (a.Completion.Task.IsCompleted) pending = null; }
    }
}
