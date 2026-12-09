using System.Collections.Generic;
using RimWorldAutoTestHarness.Controller.Bridge;
namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal static class AdaptiveStateSurfaceDiffRanking
    {
        internal static int Score(string query, string type, string path)
        {
            return 0;
        }

        internal static void Attach(JsonObject result, List<AdaptiveStateSurfaceChange> changes)
        {
            if (changes.Count == 0)
            {
                result.Add("recommendationStatus", "NoChange");
                return;
            }
            if (changes.Count != 1)
            {
                result.Add("recommendationStatus", "AmbiguousChangedCandidate");
                return;
            }
            JsonObject recommended = new JsonObject();
            foreach (KeyValuePair<string, JsonValue> member in changes[0].Json.Members)
                recommended.Add(member.Key, member.Value);
            recommended.Add("authoritative", false);
            recommended.Add("formalProbeRequired", true);
            result.Add("recommendationStatus", "UniqueChangedCandidate");
            result.Add("recommendedChange", recommended);
        }
    }
}
