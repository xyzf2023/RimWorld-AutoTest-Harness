namespace Verse
{
    public enum ProgramState { Entry, Playing }
    public sealed class World { public object info = new(); }
    public sealed class TickManager { public int TicksGame; }
    public sealed class Game
    {
        public readonly string FixtureId = Guid.NewGuid().ToString("N");
        public World World = new();
        public TickManager tickManager = new();
        public RimWorld.QuestManager questManager = new();
    }
    public static class Current
    {
        public static Game Game;
        public static ProgramState ProgramState = ProgramState.Playing;
    }
    public static class LongEventHandler { public static bool AnyEventNowOrWaiting; }
    public static class Find
    {
        public static RimWorld.QuestManager QuestManager => Current.Game?.questManager;
    }
}

namespace RimWorld
{
    public enum QuestState { Ongoing, EndedSuccess, EndedFailed }
    public sealed class QuestDef(string name) { public string defName = name; }
    public sealed class Quest(int id, string root, QuestState state)
    {
        public int id = id;
        public QuestDef root = new(root);
        public QuestState State = state;
    }
    public sealed class QuestManager
    {
        public List<Quest> QuestsListForReading = new();
    }
}

namespace RimWorldAutoTestHarness.Tools
{
    internal sealed class NativeToolAttribute(string name) : Attribute { public string Name => name; }
    internal static class ScenarioIdentity { internal static string GameId(Verse.Game game) => game?.FixtureId; }
}
