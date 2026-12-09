using System;
using System.Collections.Generic;

namespace RimWorldAutoTestHarness.Presets.Data
{
    internal enum PresetScenarioSource { FromDef, CustomLocal, SteamWorkshop }
    internal enum PresetIdeoMode { Automatic, File, Custom }
    internal enum PresetResearchMode { Unchanged, Selected, All }

    [Flags]
    internal enum MapElement
    {
        None = 0,
        Coast = 1,
        River = 2,
        Road = 4,
        Caves = 8
    }

    internal sealed class PresetRoot
    {
        public StartPreset start = new StartPreset();
        public IdeoPreset ideo = new IdeoPreset();
        public SuppliesPreset supplies = new SuppliesPreset();
        public ResearchPreset research = new ResearchPreset();
        public WorldPreset world = new WorldPreset();
        public MapPreset map = new MapPreset();
        public List<PawnPreset> pawns = new List<PawnPreset>();
    }

    internal sealed class StartPreset
    {
        public PresetScenarioSource scenarioSource = PresetScenarioSource.FromDef;
        public string scenarioId = "Crashlanded";
        public string scenarioWorkshopId = string.Empty;
        public string storytellerDefName = "Cassandra";
        public string difficultyDefName = "Rough";
        public string season = "Summer";
        public bool permadeath = false;
        public bool testBandwidth = false;
        public bool lockColonistNeeds = false;
        public bool lockMechEnergy = false;
        public bool preventPlayerPawnDamage = false;
        public List<MechPreset> mechs = new List<MechPreset>();
    }

    internal sealed class MechPreset
    {
        public string pawnKindDefName = string.Empty;
        public int count = 1;
        public string overseerPresetId = string.Empty;
        public int overseerStartingIndex = -1;
    }

    internal sealed class IdeoPreset
    {
        public PresetIdeoMode mode = PresetIdeoMode.Automatic;
        public string fileName = string.Empty;
        public string name = string.Empty;
        public string cultureDefName = string.Empty;
        public string structureMemeDefName = string.Empty;
        public List<string> memeDefNames = new List<string>();
        public List<string> styleDefNames = new List<string>();
    }

    internal sealed class SuppliesPreset
    {
        public List<SupplyPreset> items = new List<SupplyPreset>();
    }

    internal sealed class SupplyPreset
    {
        public string thingDefName = string.Empty;
        public int count = 1;
        public string stuffDefName = string.Empty;
        public string quality = "Normal";
    }

    internal sealed class ResearchPreset
    {
        public PresetResearchMode mode = PresetResearchMode.Unchanged;
        public List<string> projectDefNames = new List<string>();
    }

    internal sealed class WorldPreset
    {
        public string seedString = string.Empty;
        public float planetCoverage = 0.3f;
        public string overallTemperature = "Normal";
        public string overallRainfall = "Normal";
        public string overallPopulation = "Normal";
        public string landmarkDensity = "Normal";
        public float pollution = 0f;
        public bool overrideFactions = false;
        public List<FactionCountPreset> factions = new List<FactionCountPreset>();
    }

    internal sealed class FactionCountPreset
    {
        public string factionDefName = string.Empty;
        public int count = 0;
    }

    internal sealed class MapPreset
    {
        public int mapSize = 250;
        public bool uniformTerrain = false;
        public string terrainDefName = "MetalTile";
        public string biomeDefName = string.Empty;
        public string hilliness = string.Empty;
        public MapElement elements = MapElement.None;
        public bool useCustomTileStrategy = false;
        public string note = string.Empty;

        internal MapElement ActiveElements => uniformTerrain ? MapElement.None : elements;
    }

    internal sealed class PawnPreset
    {
        public bool enabled = true;
        public string id = string.Empty;
        public string label = string.Empty;
        public string gender = "None";
        public bool fixedAge = false;
        public float biologicalAge = 20f;
        public bool enableTraitOverrides = false;
        public bool enableSkillOverrides = false;
        public bool allowSkillLevelOver20 = false;
        public List<PawnTraitPreset> traits = new List<PawnTraitPreset>();
        public List<PawnSkillPreset> skills = new List<PawnSkillPreset>();
        public List<PawnHediffPreset> hediffs = new List<PawnHediffPreset>();
    }

    internal sealed class PawnTraitPreset
    {
        public string traitDefName = string.Empty;
        public int degree = 0;
        public bool enabled = true;
        public string note = string.Empty;
    }

    internal sealed class PawnSkillPreset
    {
        public string skillDefName = string.Empty;
        public int level = 0;
        public string passion = "None";
        public bool enabled = true;
        public string note = string.Empty;
    }

    internal sealed class PawnHediffPreset
    {
        public string hediffDefName = string.Empty;
        public string targetBodyPartDefName = string.Empty;
        public float severity = 0.1f;
        public bool useSeverity = false;
        public bool enabled = true;
        public string note = string.Empty;
    }
}
