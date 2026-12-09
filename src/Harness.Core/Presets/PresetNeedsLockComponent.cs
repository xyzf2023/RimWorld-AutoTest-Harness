using RimWorld;
using RimWorldAutoTestHarness.Presets.Data;
using Verse;

namespace RimWorldAutoTestHarness.Presets
{
    // 选项仅属于此测试局；读档保留开关，普通开局保持关闭。
    internal sealed class PresetNeedsLockComponent : GameComponent
    {
        private static Game cachedGame;
        private static PresetNeedsLockComponent cachedComponent;

        private bool lockColonistNeeds;
        private bool lockMechEnergy;
        private bool preventPlayerPawnDamage;

        public PresetNeedsLockComponent(Game game)
        {
            cachedGame = game;
            cachedComponent = this;
        }

        private static PresetNeedsLockComponent CurrentComponent()
        {
            Game game = Current.Game;
            if (game == null) return null;
            if (ReferenceEquals(cachedGame, game)) return cachedComponent;
            cachedComponent = game.GetComponent<PresetNeedsLockComponent>();
            cachedGame = game;
            return cachedComponent;
        }

        internal void Configure(StartPreset start, PresetStartReport report)
        {
            lockColonistNeeds = start.lockColonistNeeds;
            lockMechEnergy = start.lockMechEnergy && ModsConfig.BiotechActive;
            preventPlayerPawnDamage = start.preventPlayerPawnDamage;
            if (start.lockMechEnergy && !lockMechEnergy) report.Fail("mech_energy_lock_requires_biotech");
        }

        internal object Observe() => new { lockColonistNeeds, lockMechEnergy, preventPlayerPawnDamage };

        public override void ExposeData()
        {
            Scribe_Values.Look(ref lockColonistNeeds, "rathPresetLockColonistNeeds", false);
            Scribe_Values.Look(ref lockMechEnergy, "rathPresetLockMechEnergy", false);
            Scribe_Values.Look(ref preventPlayerPawnDamage, "rathPresetPreventPlayerPawnDamage", false);
        }

        internal static bool ShouldPreventDamage(Pawn pawn)
        {
            var component = CurrentComponent();
            if (component == null || !component.preventPlayerPawnDamage) return false;
            return pawn.Faction != null && pawn.Faction == Faction.OfPlayer;
        }

        internal static bool ShouldLock(Need need, Pawn pawn)
        {
            var component = CurrentComponent();
            if (component == null || (!component.lockColonistNeeds && !component.lockMechEnergy) || pawn == null || pawn.Dead) return false;
            if (component.lockColonistNeeds && pawn.IsColonist) return true;
            return component.lockMechEnergy && ModsConfig.BiotechActive && pawn.RaceProps.IsMechanoid && need is Need_MechEnergy;
        }
    }
}
