using System;
using System.Collections.Generic;
using System.Linq;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal sealed class AdaptiveStateSurfaceChange
    {
        internal AdaptiveStateSurfaceChange(JsonObject json, int score, string type, string path)
        {
            Json = json;
            Score = score;
            Type = type ?? string.Empty;
            Path = path ?? string.Empty;
        }
        internal JsonObject Json { get; private set; }
        internal int Score { get; private set; }
        internal string Type { get; private set; }
        internal string Path { get; private set; }
    }

    internal static class AdaptiveStateSurfaceDiffRows
    {
        internal static void RequireSnapshot(JsonObject value, string name)
        {
            if (value == null || Flag(value, "success") != true || Flag(value, "readOnly") != true ||
                Flag(value, "truncated") == true || Text(value, "mode") != "safe_scalar_snapshot")
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "<DiffStateSurface " + name + "> must be a successful complete safe_scalar_snapshot.");
        }

        internal static List<AdaptiveStateSurfaceChange> Compare(JsonObject before, JsonObject after, string query, out int compared)
        {
            Dictionary<string, JsonObject> left = Readable(before);
            Dictionary<string, JsonObject> right = Readable(after);
            List<AdaptiveStateSurfaceChange> changed = new List<AdaptiveStateSurfaceChange>();
            compared = 0;
            foreach (KeyValuePair<string, JsonObject> pair in left)
            {
                JsonObject r;
                if (!right.TryGetValue(pair.Key, out r)) continue;
                JsonObject l = pair.Value;
                if (!string.Equals(Text(l, "valueKind"), Text(r, "valueKind"), StringComparison.Ordinal)) continue;
                compared++;
                JsonValue a = Value(l, "value");
                JsonValue b = Value(r, "value");
                if (Same(a, b)) continue;

                string type = Text(l, "type");
                string path = Text(l, "path");
                int score = AdaptiveStateSurfaceDiffRanking.Score(query, type, path);
                JsonObject row = new JsonObject();
                row.Add("scope", Text(l, "scope"));
                row.Add("type", type);
                row.Add("path", path);
                row.Add("valueKind", Text(l, "valueKind"));
                row.Add("beforeValue", a);
                row.Add("afterValue", b);
                row.Add("matchScore", score);
                changed.Add(new AdaptiveStateSurfaceChange(row, score, type, path));
            }
            return changed.OrderByDescending(x => x.Score)
                .ThenBy(x => x.Type, StringComparer.Ordinal)
                .ThenBy(x => x.Path, StringComparer.Ordinal).ToList();
        }

        internal static string Text(JsonObject o, string n)
        {
            JsonValue v = Value(o, n);
            return v != null && v.IsString ? v.AsString() : null;
        }

        private static Dictionary<string, JsonObject> Readable(JsonObject snapshot)
        {
            JsonValue raw = Value(snapshot, "entries");
            if (raw == null || !raw.IsArray)
                throw new TestPlanException(TestPlanErrorKind.StepError, "<DiffStateSurface> snapshot omitted entries[].");
            Dictionary<string, JsonObject> result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            JsonArray array = raw.AsArray();
            for (int i = 0; i < array.Count; i++)
            {
                if (!array[i].IsObject) continue;
                JsonObject row = array[i].AsObject();
                if (Text(row, "state") != "Readable") continue;
                string key = Text(row, "scope") + "\n" + Text(row, "type") + "\n" + Text(row, "path");
                if (result.ContainsKey(key))
                    throw new TestPlanException(TestPlanErrorKind.StepError,
                        "<DiffStateSurface> observed duplicate readable member identity.");
                result.Add(key, row);
            }
            return result;
        }

        private static bool Same(JsonValue a, JsonValue b)
        {
            return string.Equals((a ?? JsonValue.Null).ToJsonString(), (b ?? JsonValue.Null).ToJsonString(), StringComparison.Ordinal);
        }

        private static JsonValue Value(JsonObject o, string n)
        {
            JsonValue v;
            return o != null && o.TryGet(n, out v) ? v : null;
        }

        private static bool? Flag(JsonObject o, string n)
        {
            JsonValue v = Value(o, n);
            return v != null && v.IsBool ? (bool?)v.AsBool() : null;
        }
    }
}
