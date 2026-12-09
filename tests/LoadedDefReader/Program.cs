using System.Text.Json;
using RimWorldAutoTestHarness.Tools.Observation;
using Verse;

if (args.Length != 1) throw new ArgumentException("Expected an output JSON path.");
string output = Path.GetFullPath(args[0]);
var results = new List<object>();
int failed = 0;
var core = new ModContentPack { PackageId = "ludeon.rimworld" };
var optional = new ModContentPack { PackageId = "fixture.optional" };

void Check(string name, string defType, string defName, string[] fields, Func<JsonElement, bool> matches)
{
    var request = new { defType, defName, fields };
    JsonElement? sample = null;
    string error = null;
    bool matched = false;
    try
    {
        sample = JsonSerializer.SerializeToElement(LoadedDefSnapshot.ReadLoadedDef(defType, defName, fields));
        var row = sample.Value;
        matched = row.GetProperty("readOnly").GetBoolean() && row.GetProperty("source").GetString() == "DefDatabase" &&
            row.GetProperty("defType").GetString() == defType && row.GetProperty("defName").GetString() == defName &&
            matches(row);
    }
    catch (Exception exception)
    {
        error = exception.ToString();
    }
    if (!matched)
    {
        failed++;
        Console.Error.WriteLine($"{name}: {error ?? sample?.GetRawText()}");
    }
    results.Add(new { name, request, sample, matched, error });
}

static bool Status(JsonElement row, string status, bool? exists)
{
    var value = row.GetProperty("exists");
    return row.GetProperty("status").GetString() == status &&
        (exists == null ? value.ValueKind == JsonValueKind.Null : value.GetBoolean() == exists);
}

static bool Found(JsonElement row, Def expected) =>
    Status(row, "found", true) && row.GetProperty("actualType").GetString() == expected.GetType().FullName &&
    row.GetProperty("packageId").GetString() == expected.modContentPack.PackageId &&
    row.GetProperty("defName").GetString() == expected.defName;

static JsonElement Field(JsonElement row, string name) => row.GetProperty("fields").GetProperty(name);

static JsonElement Value(JsonElement row, string name, string kind)
{
    var field = Field(row, name);
    if (field.GetProperty("status").GetString() != "ok" || field.GetProperty("kind").GetString() != kind)
        throw new InvalidOperationException($"Unexpected field: {field}");
    return field.GetProperty("value");
}

static bool Reference(JsonElement row, string defType, Def expected) =>
    row.GetProperty("defType").GetString() == defType && row.GetProperty("defName").GetString() == expected.defName &&
    row.GetProperty("actualType").GetString() == expected.GetType().FullName &&
    row.GetProperty("packageId").GetString() == expected.modContentPack.PackageId;

PlayDataLoader.Loaded = true;
var job = new JobDef { defName = "HaulToCell", modContentPack = core, driverClass = typeof(Verse.AI.JobDriver_HaulToCell) };
var thing = new Fixture.Workbench { defName = "Shared", modContentPack = optional, thingClass = typeof(Fixture.Bench) };
var hediff = new HediffDef { defName = "Shared", modContentPack = core, hediffClass = typeof(Fixture.Injury), spawnThingOnRemoved = thing };
var optionalItem = new ThingDef { defName = "OptionalItem", modContentPack = new ModContentPack { PackageId = "fixture.feature" } };
var basic = new ResearchProjectDef { defName = "Basic", modContentPack = core, prerequisites = new() };
var advanced = new ResearchProjectDef { defName = "Advanced", modContentPack = optional, prerequisites = new() { basic } };
var recipe = new RecipeDef
{
    defName = "Work", modContentPack = core, researchPrerequisite = basic,
    researchPrerequisites = new() { advanced }, recipeUsers = new() { thing }, addsHediff = hediff
};
thing.recipes = new() { recipe };
DefDatabase<JobDef>.AllDefsListForReading.Add(job);
DefDatabase<ThingDef>.AllDefsListForReading.AddRange(new ThingDef[] { thing, optionalItem });
DefDatabase<HediffDef>.AllDefsListForReading.Add(hediff);
DefDatabase<RecipeDef>.AllDefsListForReading.Add(recipe);
DefDatabase<ResearchProjectDef>.AllDefsListForReading.AddRange(new[] { basic, advanced });

Check("known-job", "JobDef", job.defName, ["driverClass"], row =>
    Found(row, job) && Value(row, "driverClass", "type").GetString() == job.driverClass.FullName);
Check("same-name-thing", "ThingDef", "Shared", ["thingClass", "recipes"], row =>
    Found(row, thing) && Value(row, "thingClass", "type").GetString() == thing.thingClass.FullName &&
    Reference(Value(row, "recipes", "references")[0], "RecipeDef", recipe));
Check("same-name-hediff", "HediffDef", "Shared", ["hediffClass", "spawnThingOnRemoved"], row =>
    Found(row, hediff) && Value(row, "hediffClass", "type").GetString() == hediff.hediffClass.FullName &&
    Reference(Value(row, "spawnThingOnRemoved", "reference"), "ThingDef", thing));
Check("recipe-reference", "RecipeDef", "Work", ["researchPrerequisite", "researchPrerequisites", "recipeUsers", "addsHediff"], row =>
    Found(row, recipe) && Reference(Value(row, "researchPrerequisite", "reference"), "ResearchProjectDef", basic) &&
    Reference(Value(row, "researchPrerequisites", "references")[0], "ResearchProjectDef", advanced) &&
    Reference(Value(row, "recipeUsers", "references")[0], "ThingDef", thing) &&
    Reference(Value(row, "addsHediff", "reference"), "HediffDef", hediff));
Check("research-list", "ResearchProjectDef", "Advanced", ["prerequisites"], row =>
    Found(row, advanced) && Reference(Value(row, "prerequisites", "references")[0], "ResearchProjectDef", basic));
Check("empty-reference-list", "ResearchProjectDef", "Basic", ["prerequisites"], row =>
    Found(row, basic) && Value(row, "prerequisites", "references").GetArrayLength() == 0);
basic.prerequisites = null;
Check("null-reference-list", "ResearchProjectDef", "Basic", ["prerequisites"], row =>
    Found(row, basic) && Field(row, "prerequisites").GetProperty("status").GetString() == "insufficientSample");
basic.prerequisites = Enumerable.Repeat(advanced, 257).ToList();
Check("oversized-reference-list", "ResearchProjectDef", "Basic", ["prerequisites"], row =>
    Found(row, basic) && Field(row, "prerequisites").GetProperty("status").GetString() == "insufficientSample");
basic.prerequisites = new();
Check("optional-enabled", "ThingDef", "OptionalItem", [], row => Found(row, optionalItem));
DefDatabase<ThingDef>.AllDefsListForReading.Remove(optionalItem);
Check("optional-disabled", "ThingDef", "OptionalItem", [], row => Status(row, "missing", false));

Check("registered-as-another-type", "ThingDef", job.defName, [], row => Status(row, "typeMismatch", false));
Check("unsupported-type", "FactionDef", job.defName, [], row => Status(row, "unsupportedType", null));
Check("unauthorized-field", "JobDef", job.defName, ["label"], row =>
    Found(row, job) && Field(row, "label").GetProperty("status").GetString() == "unauthorizedField");
Check("absent-field", "JobDef", job.defName, ["thingClass"], row =>
    Found(row, job) && Field(row, "thingClass").GetProperty("status").GetString() == "fieldNotFound");

recipe.researchPrerequisite = new ResearchProjectDef { defName = basic.defName, modContentPack = basic.modContentPack };
Check("same-name-reference-substitute", "RecipeDef", "Work", ["researchPrerequisite"], row =>
    Found(row, recipe) && Field(row, "researchPrerequisite").GetProperty("status").GetString() == "unresolvedReference");
recipe.researchPrerequisite = null;
Check("null-reference", "RecipeDef", "Work", ["researchPrerequisite"], row =>
    Found(row, recipe) && Field(row, "researchPrerequisite").GetProperty("status").GetString() == "unresolvedReference");
advanced.prerequisites.Add(null);
Check("null-list-element", "ResearchProjectDef", "Advanced", ["prerequisites"], row =>
    Found(row, advanced) && Field(row, "prerequisites").GetProperty("status").GetString() == "unresolvedReference");
advanced.prerequisites.RemoveAt(1);
DefDatabase<ThingDef>.AllDefsListForReading.Add(new ThingDef { defName = thing.defName, modContentPack = core });
Check("duplicate-in-typed-registry", "ThingDef", "Shared", [], row => Status(row, "ambiguousIdentity", null));
Check("ambiguous-reference", "RecipeDef", "Work", ["recipeUsers"], row =>
    Found(row, recipe) && Field(row, "recipeUsers").GetProperty("status").GetString() == "ambiguousIdentity");

job.modContentPack = null;
Check("unknown-owner", "JobDef", job.defName, [], row => Status(row, "insufficientSample", null));
PlayDataLoader.Loaded = false;
Check("database-not-ready", "ThingDef", "OptionalItem", [], row => Status(row, "insufficientSample", null));

var report = new { source = "offline-production-reader-with-verse-stubs", gameStarted = false,
    transport = "none", cases = results, passed = results.Count - failed, total = results.Count, failed };
Directory.CreateDirectory(Path.GetDirectoryName(output));
File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{report.passed}/{report.total} reader checks passed. {output}");
return failed == 0 ? 0 : 1;

namespace Fixture
{
    public class Workbench : ThingDef { }
    public class Bench { }
    public class Injury { }
}
