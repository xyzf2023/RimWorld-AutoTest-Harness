using System.Reflection;
using System.Runtime.CompilerServices;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using EngineApplication = Waylith.EngineApplication;
using Waylith.Graphics;

internal sealed class UiFixture
{
    internal static T Empty<T>() where T : class
    {
        var obj = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(obj);
        return obj;
    }

    private static void Put<T>(object instance, string field, object value) =>
        AccessTools.Field(typeof(T), field).SetValue(instance, value);

    internal readonly Game Game = Empty<Game>();
    internal readonly MainButtonsRoot Buttons = Empty<MainButtonsRoot>();
    internal readonly List<Window> Windows = new();
    private readonly World world = Empty<World>();
    internal readonly MainButtonDef CountDef, Neighbor, WorldDef;
    private static int frame;

    internal UiFixture()
    {
        // 只在本进程接入内存对象，不构造引擎、图形设备或玩家设置。
        GUI.enabled = true;
        var engine = Empty<EngineApplication>();
        Put<EngineApplication>(engine, "<GraphicsDevice>k__BackingField", Empty<GraphicsDevice>());
        Put<EngineApplication>(null, "<Instance>k__BackingField", engine);
        var harmony = new Harmony("offline.harness.main-button.sinks");
        harmony.Patch(AccessTools.PropertyGetter(typeof(WorldRendererUtility), nameof(WorldRendererUtility.CurrentWorldRenderMode)),
            transpiler: new HarmonyMethod(typeof(UiFixture), nameof(WithoutCutscene)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(Time), nameof(Time.frameCount)),
            prefix: new HarmonyMethod(typeof(UiFixture), nameof(Frame)));
        Advance();
        var root = Empty<Root_Play>();
        var ui = Empty<UIRoot_Play>();
        root.uiRoot = ui;
        ui.mainButtonsRoot = Buttons;
        Buttons.tabs = Empty<MainTabsRoot>();
        ui.windows = Empty<WindowStack>();
        Put<WindowStack>(ui.windows, "windows", Windows);
        AccessTools.Field(typeof(Current), "rootInt").SetValue(null, root);
        AccessTools.Field(typeof(Current), "programStateInt").SetValue(null, ProgramState.Playing);
        Current.Game = Game;
        Game.tickManager = Empty<TickManager>();
        Put<Game>(Game, "worldInt", world);
        world.renderer = Empty<WorldRenderer>();
        world.UI = Empty<WorldInterface>();
        world.UI.routePlanner = Empty<WorldRoutePlanner>();
        world.UI.tilePicker = Empty<TilePicker>();
        var map = Empty<Map>();
        map.generatorDef = Empty<MapGeneratorDef>();
        Put<Game>(Game, "maps", new List<Map> { map });
        UI.screenWidth = 800;
        UI.screenHeight = 600;
        Event.current = new Event { type = EventType.Repaint };
        CountDef = Register<CounterWorker>("FixtureCounter");
        Neighbor = Register<CounterWorker>("FixtureNeighbor");
        WorldDef = Register<WorldWorker>("World");
        MainButtonDefOf.World = WorldDef;
        // 真实 World.Activate 切换 renderer.wantedMode；禁用音频及教程写入，省去首次移动相机。
        var skip = new HarmonyMethod(typeof(UiFixture), nameof(Skip));
        foreach (var call in PatchProcessor.GetOriginalInstructions(AccessTools.Method(typeof(MainButtonWorker_ToggleWorld), "Activate"))
                     .Select(i => i.operand).OfType<MethodInfo>().Distinct()
                     .Where(m => m.DeclaringType == typeof(AmbientSoundManager) ||
                         m.DeclaringType == typeof(LessonAutoActivator) || m.DeclaringType == typeof(Verse.Sound.SoundStarter)))
            harmony.Patch(call, prefix: skip);
        Put<MainButtonWorker_ToggleWorld>(WorldDef.Worker, "resetViewNextTime", false);
    }

    internal void Advance() => frame++;
    internal MainButtonDef AddTab(string name)
    {
        var def = Register<CounterWorker>(name);
        def.tabWindowClass = typeof(FixtureTab);
        var window = Empty<FixtureTab>();
        window.def = def;
        Put<MainButtonDef>(def, "tabWindowInt", window);
        Windows.Add(window);
        return def;
    }
    internal static bool Frame(ref int __result) { __result = frame; return false; }
    internal static bool Skip() => false;

    // 过场组件静态构造依赖游戏材质。夹具固定无过场，保留原版由地图和 renderer 推导视图的其他分支。
    internal static IEnumerable<CodeInstruction> WithoutCutscene(IEnumerable<CodeInstruction> source)
    {
        var il = source.ToList();
        var read = il.Single(i => i.operand is MethodInfo m && m.DeclaringType == typeof(WorldComponent_GravshipController)
            && m.Name == "get_CutsceneInProgress");
        read.opcode = OpCodes.Ldc_I4_0;
        read.operand = null;
        return il;
    }

    private static MainButtonDef Register<T>(string name) where T : MainButtonWorker
    {
        var def = Empty<MainButtonDef>();
        def.defName = name;
        def.label = "Same label";
        def.workerClass = typeof(T);
        def.buttonVisible = true;
        var byName = (Dictionary<string, MainButtonDef>)AccessTools.Field(typeof(DefDatabase<MainButtonDef>), "defsByName").GetValue(null);
        byName.Add(name, def);
        DefDatabase<MainButtonDef>.AllDefsListForReading.Add(def);
        return def;
    }
}

public sealed class CounterWorker : MainButtonWorker
{
    public int Count;
    public bool Hidden, Blocked, Decline, Repeat;
    public Action OnActivation;
    public override bool Visible => !Hidden;
    public override bool Disabled => Blocked;
    public override void InterfaceTryActivate()
    {
        if (Decline) return;
        base.InterfaceTryActivate();
        if (Repeat) base.InterfaceTryActivate();
    }
    public override void Activate()
    {
        Count++;
        OnActivation?.Invoke();
    }
}

public sealed class WorldWorker : MainButtonWorker_ToggleWorld
{
    // 原版 Visible 首次读取 ModsConfig 可加载或保存玩家配置，离线输入由本夹具提供。
    public override bool Visible => def.buttonVisible;
}

public sealed class FixtureTab : MainTabWindow
{
    public override void DoWindowContents(Rect rect) { }
}
