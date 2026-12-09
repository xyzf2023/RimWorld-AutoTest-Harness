using System;
using System.Collections.Generic;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal static class AdaptiveStateSurfaceDiff
    {
        internal static JsonObject Build(JsonObject before, JsonObject after, string query, int maxChanges)
        {
            AdaptiveStateSurfaceDiffRows.RequireSnapshot(before, "before");
            AdaptiveStateSurfaceDiffRows.RequireSnapshot(after, "after");
            if (maxChanges < 1 || maxChanges > 2048)
                throw new TestPlanException(TestPlanErrorKind.StepError, "<DiffStateSurface maxChanges> must be 1..2048.");
            query = (query ?? string.Empty).Trim();
            if (query.Length > 256)
                throw new TestPlanException(TestPlanErrorKind.StepError, "<DiffStateSurface query> must be at most 256 characters.");

            string assembly = AdaptiveStateSurfaceDiffRows.Text(before, "assembly");
            string scope = AdaptiveStateSurfaceDiffRows.Text(before, "scope");
            if (!string.Equals(assembly, AdaptiveStateSurfaceDiffRows.Text(after, "assembly"), StringComparison.Ordinal) ||
                !string.Equals(scope, AdaptiveStateSurfaceDiffRows.Text(after, "scope"), StringComparison.Ordinal))
                throw new TestPlanException(TestPlanErrorKind.StepError, "<DiffStateSurface> requires snapshots from the same assembly and scope.");

            int compared;
            List<AdaptiveStateSurfaceChange> all = AdaptiveStateSurfaceDiffRows.Compare(before, after, query, out compared);
            bool truncated = all.Count > maxChanges;
            List<AdaptiveStateSurfaceChange> returned = truncated ? all.GetRange(0, maxChanges) : all;
            JsonArray changes = new JsonArray();
            foreach (AdaptiveStateSurfaceChange item in returned) changes.Add(item.Json);

            JsonObject result = new JsonObject();
            result.Add("success", true);
            result.Add("readOnly", true);
            result.Add("mode", "snapshot_diff");
            result.Add("assembly", assembly);
            result.Add("scope", scope);
            result.Add("query", query);
            result.Add("formalProbeRequired", true);
            result.Add("comparedCount", compared);
            result.Add("changedCount", all.Count);
            result.Add("returnedCount", returned.Count);
            result.Add("truncated", truncated);
            result.Add("changes", changes);
            AdaptiveStateSurfaceDiffRanking.Attach(result, all);
            result.Add("verification", "controller-local comparison of two safe scalar snapshots");
            return result;
        }
    }
}
