using System.Text.Json;
using RimWorld;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;

if (args.Length > 1) throw new ArgumentException("可选参数为新建 JSON 报告路径。");
var checks = new List<string>();
var cases = new Dictionary<string, JsonElement>();
var game = Current.Game = new Game();
var manager = game.researchManager;
var projects = DefDatabase<ResearchProjectDef>.AllDefsListForReading;
var a = new ResearchProjectDef { defName = "Stonecutting" };
var b = new ResearchProjectDef { defName = "Smithing" };
projects.AddRange([a, b]);

void Check(string label, bool ok)
{
    if (!ok) throw new InvalidOperationException("校验失败：" + label);
    checks.Add(label);
}

JsonElement Sample(string label, string project, string expectedGameId = null)
{
    var sample = JsonSerializer.SerializeToElement(ResearchSnapshot.ReadResearch(project, expectedGameId));
    cases.Add(label, sample);
    return sample;
}

void Observed(JsonElement sample, ResearchProjectDef project, bool current, bool recorded, float progress, bool finished)
{
    Check($"{project.defName}，tick {Current.Game.tickManager.TicksGame}，当前 {current}，记录 {recorded}，进度 {progress}，完成 {finished}",
        sample.GetProperty("readOnly").GetBoolean() && sample.GetProperty("success").GetBoolean() &&
        sample.GetProperty("state").GetString() == "observed" && sample.GetProperty("projectDef").GetString() == project.defName &&
        sample.GetProperty("gameTick").GetInt32() == Current.Game.tickManager.TicksGame &&
        sample.GetProperty("isCurrent").GetBoolean() == current && sample.GetProperty("recorded").GetBoolean() == recorded &&
        sample.GetProperty("progress").GetSingle() == progress && sample.GetProperty("baseCost").GetSingle() == 600 &&
        sample.GetProperty("finished").GetBoolean() == finished && sample.GetProperty("unit").GetString() == "researchPoints" &&
        sample.GetProperty("source").GetString() == "ResearchManager.progress");
}

void Reject(string label, string project, string state, string gameId = null)
{
    var sample = Sample(label, project, gameId);
    Check(label, sample.GetProperty("readOnly").GetBoolean() && !sample.GetProperty("success").GetBoolean() &&
        sample.GetProperty("projectDef").GetString() == project && sample.GetProperty("state").GetString() == state &&
        !string.IsNullOrWhiteSpace(sample.GetProperty("error").GetString()) &&
        new[] { "finished", "progress", "recorded", "isCurrent", "unit", "baseCost" }.All(key => !sample.TryGetProperty(key, out _)));
}

var unstarted = Sample("unstarted", a.defName);
Observed(unstarted, a, false, false, 0, false);
string gameId = unstarted.GetProperty("gameId").GetString();
Check("采样标识绑定活动 Game", Guid.TryParseExact(gameId, "N", out _));
var secondRead = Sample("unstartedAgain", a.defName, gameId);
Check("静止状态重读结果一致且未产生零键", JsonElement.DeepEquals(unstarted, secondRead) && manager.Input.Count == 0);
manager.Selected = a;
game.tickManager.TicksGame++;
Observed(Sample("selected", a.defName), a, true, false, 0, false);
game.tickManager.TicksGame += 1200;
Observed(Sample("timeOnly", a.defName), a, true, false, 0, false);
Check("选中和时间流逝均未登记或推进项目", manager.Input.Count == 0);
manager.Input.Add(a, 0f);
Observed(Sample("recordedZero", a.defName), a, true, true, 0, false);
manager.Input[a] = 150;
game.tickManager.TicksGame++;
Observed(Sample("partial", a.defName, gameId), a, true, true, 150, false);
manager.Selected = b;
game.tickManager.TicksGame++;
Observed(Sample("switched", a.defName), a, false, true, 150, false);
Observed(Sample("selectedB", b.defName), b, true, false, 0, false);
Check("同标题的项目互不借用选择与进度", a.label == b.label && manager.Input.Count == 1);
manager.Input[a] = MathF.BitDecrement(a.baseCost);
Observed(Sample("almostFinished", a.defName), a, false, true, MathF.BitDecrement(a.baseCost), false);
manager.Input[a] = a.baseCost;
game.tickManager.TicksGame++;
Observed(Sample("completed", a.defName), a, false, true, 600, true);

// 用同一项目、较早点数的新 Game 构造回档后的输入，真实 Scribe 加载不在离线范围内。
var reloadedGame = Current.Game = new Game();
var restored = reloadedGame.researchManager;
restored.Selected = a;
restored.Input.Add(a, 60f);
var reloaded = Sample("reloaded", a.defName);
Observed(reloaded, a, true, true, 60, false);
string reloadedId = reloaded.GetProperty("gameId").GetString();
Check("新 Game 返回新身份和自身较早端点", Guid.TryParseExact(reloadedId, "N", out _) &&
    reloadedId != gameId && reloadedGame.tickManager.TicksGame < game.tickManager.TicksGame && manager.Input[a] == 600);
Reject("wrongGame", a.defName, "insufficient", gameId);
DefDatabase<ThingDef>.AllDefsListForReading.Add(new ThingDef { defName = "OnlyThing" });
Reject("missing", "NotRegistered", "missingDef");
Reject("wrongDefType", "OnlyThing", "missingDef");
Reject("wrongCase", a.defName.ToLowerInvariant(), "missingDef");
Reject("blankName", " ", "insufficient");
projects.Add(new ResearchProjectDef { defName = a.defName });
Reject("ambiguous", a.defName, "insufficient");
projects.RemoveAt(projects.Count - 1);

foreach (var (name, value) in new[] { ("invalidProgress", float.NaN), ("infiniteProgress", float.PositiveInfinity),
    ("negativeProgress", -1f), ("overBudget", MathF.BitIncrement(a.baseCost)) })
{
    restored.Input[a] = value;
    Reject(name, a.defName, "insufficient");
    Check("异常记录未被修正 " + name, restored.Input[a].Equals(value));
}
restored.Input[a] = 60;
foreach (var (name, cost, status) in new[] { ("nanCost", float.NaN, "insufficient"), ("infiniteCost", float.PositiveInfinity, "insufficient"),
    ("negativeCost", -1f, "insufficient"), ("zeroCost", 0f, "unsupportedProject") })
{
    a.baseCost = cost;
    Reject(name, a.defName, status);
}
a.baseCost = 600;
a.knowledgeCost = 12;
Reject("knowledge", a.defName, "unsupportedProject");
a.knowledgeCost = float.NaN;
Reject("invalidKnowledgeCost", a.defName, "insufficient");
a.knowledgeCost = 0;
a.knowledgeCategory = new KnowledgeCategoryDef();
Reject("knowledgeCategory", a.defName, "unsupportedProject");
a.knowledgeCategory = null;
a.techprintCount = 1;
Reject("techprint", a.defName, "unsupportedProject");
a.techprintCount = 0;

PlayDataLoader.Loaded = false;
Reject("defsLoading", a.defName, "insufficient");
PlayDataLoader.Loaded = true;
LongEventHandler.AnyEventNowOrWaiting = true;
Reject("loading", a.defName, "insufficient");
LongEventHandler.AnyEventNowOrWaiting = false;
Current.ProgramState = ProgramState.Entry;
Reject("entry", a.defName, "insufficient");
Current.ProgramState = ProgramState.Playing;
restored.OnReadProject = () => reloadedGame.tickManager.TicksGame++;
Reject("tickChanged", a.defName, "insufficient");
restored.OnReadProject = () => Current.Game = game;
Reject("gameChanged", a.defName, "insufficient");
Current.Game = reloadedGame;
restored.OnReadProject = () => reloadedGame.researchManager = new ResearchManager();
Reject("managerChanged", a.defName, "insufficient");
restored.OnReadProject = null;
reloadedGame.researchManager = restored;
Check("所有样本均未调用会补键的 getter", manager.GetProgressCalls == 0 && restored.GetProgressCalls == 0);
restored.Input = null;
Reject("missingDictionary", a.defName, "insufficient");
reloadedGame.researchManager = null;
Reject("missingManager", a.defName, "insufficient");
Current.Game = null;
Reject("missingGame", a.defName, "insufficient");

if (args.Length == 1)
{
    using var file = new FileStream(args[0], FileMode.CreateNew, FileAccess.Write);
    JsonSerializer.Serialize(file, new { source = "production-source-with-game-fixture", gameStarted = false, checks, cases },
        new JsonSerializerOptions { WriteIndented = true });
}
Console.WriteLine($"ResearchReader: {checks.Count} checks, {cases.Count} samples passed.");
