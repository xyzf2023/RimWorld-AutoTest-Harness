using System.Runtime.CompilerServices;
using RimWorld;

namespace Verse
{
    public enum ProgramState { Entry, Playing }
    public static class Current
    {
        public static Game Game = new();
        public static ProgramState ProgramState = ProgramState.Playing;
    }
    public static class LongEventHandler { public static bool AnyEventNowOrWaiting; }
    public class Game
    {
        public LetterStack letterStack = new();
        public TickManager tickManager = new();
        public QuestManager questManager = new();
        public FactionManager factionManager = new();
    }
    public class TickManager { public int TicksGame = 410; }
    public static class Find
    {
        public static TickManager TickManager => Current.Game.tickManager;
        public static LetterStack LetterStack => Current.Game.letterStack;
        public static QuestManager QuestManager => Current.Game.questManager;
        public static FactionManager FactionManager => Current.Game.factionManager;
    }
    public record LetterDef(string defName);
    public record TaggedText(string Value) { public string Resolve() => Value; }
    public class Letter(int id)
    {
        public int arrivalTick;
        public LetterDef def = new("FixtureInvite");
        public Faction relatedFaction;
        public string Label = "Same title";
        public string GetUniqueLoadID() => $"Letter_{id}";
        private string PostProcessedLabel() => Label;
        public virtual void Received() {}
    }
    public class ChoiceLetter(int id) : Letter(id)
    {
        public Quest quest;
        public TaggedText Text = new("Same body");
    }
    public class LetterStack
    {
        public readonly List<Letter> Open = new();
        private readonly Queue<Letter> delayed = new();

        // 模拟两个分支供生产补丁插桩，原版队列及其 tick 调度需由实机另验。
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void ReceiveLetter(Letter letter, string debugInfo = null, int delay = 0, bool playSound = true)
        {
            if (delay > 0)
            {
                delayed.Enqueue(letter);
                return;
            }
            letter.arrivalTick = Find.TickManager.TicksGame;
            Open.Add(letter);
            letter.Received();
        }
        public void DeliverNext() => ReceiveLetter(delayed.Dequeue());
    }
}

namespace RimWorld
{
    public class Quest(int id)
    {
        public int id = id;
        public string name = "Same quest";
        public string root = "SameRoot";
    }
    public class QuestManager { public List<Quest> QuestsListForReading = new(); }
    public class Faction(int id)
    {
        public int loadID = id;
        public string Name = "Same faction";
        public string GetUniqueLoadID() => $"Faction_{loadID}";
    }
    public class FactionManager { public List<Faction> AllFactionsListForReading = new(); }
}

namespace RimWorldAutoTestHarness.Tools
{
    internal sealed class NativeToolAttribute(string name) : Attribute { public string Name => name; }
}
