using System;
using System.Text.Json;
using RimWorldAutoTestHarness.Tools.Observation;

namespace RimWorldAutoTestHarness.Tools
{
    internal static class PawnHealthTools
    {
        private static readonly JsonSerializerOptions HealthJson = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            AllowDuplicateProperties = false,
            RespectRequiredConstructorParameters = true
        };

        [NativeTool("rimautotest/snapshot_pawn_health", ReadOnly = true)]
        public static object SnapshotPawnHealth(string pawnId, string mapId = null,
            int maxEntries = PawnHealthSnapshot.DefaultMaxEntries, bool includeInstances = false)
        {
            return Observe(() => PawnHealthSnapshot.Capture(pawnId, mapId, maxEntries, includeInstances));
        }

        [NativeTool("rimautotest/read_hediff_instances", ReadOnly = true)]
        public static object ReadHediffInstances(JsonElement evidence, string defName = null, string part = null,
            string hediffId = null, bool requireUnique = false)
        {
            return Observe(() => ReadEvidence<PawnHealthSnapshot>(evidence, nameof(evidence))
                .ReadInstances(defName, part, hediffId, requireUnique));
        }

        [NativeTool("rimautotest/diff_pawn_health", ReadOnly = true)]
        public static object DiffPawnHealth(JsonElement before, JsonElement after, string mode = "strictSameGame")
        {
            return Observe(() =>
            {
                var first = ReadEvidence<PawnHealthSnapshot>(before, nameof(before));
                var second = ReadEvidence<PawnHealthSnapshot>(after, nameof(after));
                return mode switch
                {
                    "strictSameGame" => PawnHealthDiff.Compare(first, second),
                    "recordedValues" => PawnHealthDiff.CompareRecordedValues(first, second),
                    _ => throw new ArgumentException("Native health diff mode must be strictSameGame or recordedValues.")
                };
            });
        }

        [NativeTool("rimautotest/check_pawn_health", ReadOnly = true)]
        public static object CheckPawnHealth(
            JsonElement evidence, string scope = "current", string[] defNames = null, string part = null,
            string[] include = null, string[] exclude = null, string uniqueBy = null, int? minCount = null, int? maxCount = null)
        {
            return Observe(() => scope == "current"
                ? ReadEvidence<PawnHealthSnapshot>(evidence, nameof(evidence))
                    .Check(defNames, part, include, exclude, uniqueBy, minCount, maxCount)
                : ReadEvidence<PawnHealthDiff>(evidence, nameof(evidence))
                    .Check(scope, defNames, part, include, exclude, uniqueBy, minCount, maxCount));
        }

        [NativeTool("rimautotest/count_lord_health", ReadOnly = true)]
        public static object CountLordHealth(
            string lordId, string[] defNames, string part = null, string mapId = null,
            int maxMembers = LordHealthCount.DefaultMaxMembers)
        {
            return Observe(() => LordHealthCount.Capture(lordId, defNames, part, mapId, maxMembers));
        }

        private static T ReadEvidence<T>(JsonElement input, string name) where T : class
        {
            if (input.ValueKind != JsonValueKind.Object ||
                !HasFlag(input, "success", JsonValueKind.True) ||
                !HasFlag(input, "readOnly", JsonValueKind.True) ||
                !HasFlag(input, "truncated", JsonValueKind.False))
                throw new ArgumentException("Successful, complete pawn health evidence is required for '" + name + "'.", name);

            return input.Deserialize<T>(HealthJson);
        }

        private static bool HasFlag(JsonElement input, string name, JsonValueKind kind)
        {
            return input.TryGetProperty(name, out JsonElement value) && value.ValueKind == kind;
        }

        private static object Observe<T>(Func<T> observe)
        {
            try
            {
                return JsonSerializer.SerializeToElement(observe(), HealthJson);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or JsonException)
            {
                return new { success = false, readOnly = true, error = exception.Message };
            }
        }
    }
}
