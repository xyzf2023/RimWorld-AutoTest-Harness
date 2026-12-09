using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using static Program;

internal static class Acceptance
{
    internal static void Run(Assembly candidate)
    {
        const string name = "rimworld/activate_main_button";
        Type Production(string type) => candidate.GetType("RimWorldAutoTestHarness.Tools." + type, true);
        var catalog = Production("VanillaToolCatalog");
        var input = Production("MainButtonInput");
        var hooks = Production("MainButtonHooks");
        var call = AccessTools.Method(catalog, "InvokeAsync");
        var update = AccessTools.Method(input, "Update");
        var match = AccessTools.Method(input, "MatchDraw");
        var clicked = AccessTools.Method(hooks, "Clicked");
        var activate = AccessTools.Method(hooks, "TryActivate");
        var drawing = AccessTools.Field(hooks, "drawing");
        var timeout = 15000;
        Check("native catalog registration", ((string[])AccessTools.Property(catalog, "Names").GetValue(null)).Contains(name));
        Task<object> Request(string defName, string view = "map", string outcome = "workerReturned", string id = null) =>
            (Task<object>)call.Invoke(null, [name, JsonSerializer.SerializeToElement(new {
                defName, expectedView = view, outcome, operationId = id ?? Guid.NewGuid().ToString("N"), timeoutMs = timeout
            }), CancellationToken.None]);
        JsonElement Record(string label, Task<object> task, string errorCode = null)
        {
            Check(label + " completed", task.IsCompletedSuccessfully);
            var row = JsonSerializer.SerializeToElement(task.Result);
            Receipts.Add(label, row);
            Check(label + " receipt", errorCode == null ? row.GetProperty("success").GetBoolean() :
                !row.GetProperty("success").GetBoolean() && row.GetProperty("error").GetProperty("code").GetString() == errorCode);
            return row;
        }
        Record("noGame", Request("World", "map", "world"), "MainButtonNotApplicable");
        Record("badOperation", Request("World", "map", "world", "same label"), "InvalidMainButtonRequest");
        var ui = new UiFixture();
        Check("playing fixture", Current.Game == ui.Game && Find.MainButtonsRoot == ui.Buttons);
        Check("production hooks verified on real IL", (bool)AccessTools.Method(hooks, "Install").Invoke(null, null));
        // 逐一核对真实 1.7 虚调用被替换的位置；下面测试将同一组生产方法接在内存 GUI 事件上。
        foreach (var (type, method, site) in new[] {
            (typeof(MainButtonsRoot), "DoButtons", "Draw"), (typeof(MainButtonWorker), "DoButton", "Clicked"),
            (typeof(MainButtonWorker), "DoButton", "TryActivate"), (typeof(MainButtonWorker), "InterfaceTryActivate", "InvokeWorker") })
        {
            var code = PatchProcessor.GetCurrentInstructions(AccessTools.Method(type, method));
            Check(type.Name + "." + method + " -> " + site, code.Count(i => i.Calls(AccessTools.Method(hooks, site))) == 1);
        }
        bool Draw(MainButtonWorker worker, bool pressed = false)
        {
            var attempt = match.Invoke(null, [ui.Buttons, worker]);
            if (attempt == null) return false;
            drawing.SetValue(null, attempt);
            try
            {
                if (!(bool)clicked.Invoke(null, [pressed, worker, new Rect(5, 5, 100, 30)])) return false;
                // 真实按钮还允许自然点击继续传播；测试只送入合成请求产生的单次调用。
                if (!pressed) activate.Invoke(null, [worker]);
                return true;
            }
            finally { drawing.SetValue(null, null); }
        }
        void Next() { ui.Advance(); update.Invoke(null, null); }
        var counter = (CounterWorker)ui.CountDef.Worker;
        var neighbor = (CounterWorker)ui.Neighbor.Worker;
        Record("unknownDef", Request("Same label"), "MainButtonUnavailable");
        Record("wrongContext", Request("FixtureCounter", "world"), "MainButtonWrongContext");
        counter.Hidden = true;
        Record("hidden", Request("FixtureCounter"), "MainButtonUnavailable");
        counter.Hidden = false;
        counter.Blocked = true;
        Record("disabled", Request("FixtureCounter"), "MainButtonUnavailable");
        counter.Blocked = false;
        var operation = Guid.NewGuid().ToString("N");
        var count = Request("FixtureCounter", id: operation);
        Check("render match required", !count.IsCompleted && !Draw(neighbor) && counter.Count == 0 && neighbor.Count == 0);
        Check("single native delivery", Draw(counter) && counter.Count == 1 && !Draw(counter));
        update.Invoke(null, null);
        Check("native return awaits successor frame", !count.IsCompleted);
        Next();
        var dispatched = Record("customWorker", count);
        Check("unique business counter and no asserted UI effect", counter.Count == 1 && neighbor.Count == 0 &&
            dispatched.GetProperty("activationCount").GetInt32() == 1 && dispatched.GetProperty("workerReturned").GetBoolean() &&
            !dispatched.GetProperty("postconditionVerified").GetBoolean() && !dispatched.GetProperty("actionEffectVerified").GetBoolean());
        Record("duplicateOperation", Request("FixtureCounter", id: operation), "DuplicateMainButtonInput");
        counter.Decline = true;
        var declined = Request("FixtureCounter");
        Draw(counter);
        var refused = Record("declinedWorker", declined, "MainButtonActivationUnconfirmed");
        Check("interface return without worker", counter.Count == 1 && refused.GetProperty("activationCount").GetInt32() == 0);
        counter.Decline = false;
        Next();
        var hiddenAtDraw = Request("FixtureCounter");
        counter.Hidden = true;
        Draw(counter);
        Record("hiddenAtDraw", hiddenAtDraw, "MainButtonInputBlocked");
        counter.Hidden = false;
        Next();
        var covered = Request("FixtureCounter");
        var cover = UiFixture.Empty<MainTabWindow_Architect>();
        cover.windowRect = new Rect(0, 0, 500, 500);
        ui.Windows.Add(cover);
        Draw(counter);
        Record("obscured", covered, "MainButtonInputBlocked");
        ui.Windows.Clear();
        Next();
        var concurrentPress = Request("FixtureCounter");
        Draw(counter, true);
        Record("existingNaturalPress", concurrentPress, "MainButtonInputBlocked");
        Check("all rejected actions preserve counter", counter.Count == 1);
        Next();
        var toWorld = Request("World", "map", "world");
        Draw(ui.WorldDef.Worker);
        Next();
        Record("mapToWorld", toWorld);
        var other = ui.AddTab("FixtureOpenTab");
        Record("worldMapRequestWithOpenTab", Request("World", "world", "map"), "MainButtonWrongContext");
        var close = Request("World", "world", "worldTabClosed");
        Draw(ui.WorldDef.Worker);
        Next();
        var closed = Record("worldTabClosed", close);
        Check("native World closes the actual open non-Inspect tab", ui.Windows.Count == 0 &&
            closed.GetProperty("before").GetProperty("openTabDefName").GetString() == other.defName &&
            closed.GetProperty("after").GetProperty("view").GetString() == "world");
        var toMap = Request("World", "world", "map");
        Draw(ui.WorldDef.Worker);
        Next();
        Record("worldToMap", toMap);
        var enterAgain = Request("World", "map", "world");
        Draw(ui.WorldDef.Worker);
        Next();
        Record("worldAgain", enterAgain);
        MainButtonDefOf.Inspect = ui.AddTab("Inspect");
        Record("inspectCannotBeClosedByWorld", Request("World", "world", "worldTabClosed"), "MainButtonWrongContext");
        var leaveInspect = Request("World", "world", "map");
        Draw(ui.WorldDef.Worker);
        Next();
        var inspected = Record("worldToMapWithInspect", leaveInspect);
        Check("native World leaves Inspect in place while returning to map", ui.Windows.Single() == MainButtonDefOf.Inspect.TabWindow &&
            inspected.GetProperty("after").GetProperty("openTabDefName").GetString() == "Inspect");
        ui.Windows.Clear();
        neighbor.Repeat = true;
        var repeatedWorker = Request(ui.Neighbor.defName);
        Draw(neighbor);
        Record("repeatedNativeDispatch", repeatedWorker, "MainButtonWorkerError");
        Check("duplicate native branch cannot execute a second action", neighbor.Count == 1);
        neighbor.Repeat = false;
        Next();
        ui.Neighbor.tabWindowClass = typeof(MainTabWindow_Architect);
        var wrongTab = UiFixture.Empty<MainTabWindow_Architect>();
        wrongTab.def = ui.CountDef;
        neighbor.OnActivation = () => ui.Windows.Add(wrongTab);
        var tabRequest = Request(ui.Neighbor.defName, outcome: "tabOpened");
        Draw(neighbor);
        Next();
        var wrong = Record("neighborTab", tabRequest, "MainButtonEvidenceIncomplete");
        Check("distinct tab cannot satisfy intended action", wrong.GetProperty("workerReturned").GetBoolean() &&
            wrong.GetProperty("after").GetProperty("openTabDefName").GetString() == ui.CountDef.defName &&
            !wrong.GetProperty("postconditionVerified").GetBoolean());
    }
}
