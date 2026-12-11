using System;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    internal static class TestPlanValue
    {
        internal static object FromJson(JsonValue value)
        {
            if (value == null || value.IsNull) return null;
            if (value.IsBool) return value.AsBool();
            if (value.IsString) return value.AsString();
            if (value.IsNumber)
            {
                JsonNumber number = (JsonNumber)value;
                long integer;
                if (number.TryGetInt64(out integer)) return integer;
                double floating;
                if (double.TryParse(number.Raw,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out floating)) return floating;
            }
            return value;
        }

        internal static bool Equal(object left, object right)
        {
            if (left == null || right == null) return left == right;
            if (left is JsonValue) left = FromJson((JsonValue)left);
            if (right is JsonValue) right = FromJson((JsonValue)right);
            if (left == null || right == null) return left == right;

            if (left is JsonObject leftObj && right is JsonObject rightObj)
                return JsonObjectEqual(leftObj, rightObj);
            if (left is JsonArray leftArr && right is JsonArray rightArr)
                return JsonArrayEqual(leftArr, rightArr);
            if (left is long && right is long) return (long)left == (long)right;
            if (left is double && right is double) return (double)left == (double)right;
            if (left is long && right is double) return LongDoubleEqual((long)left, (double)right);
            if (left is double && right is long) return LongDoubleEqual((long)right, (double)left);
            if (left is bool && right is bool) return (bool)left == (bool)right;
            if (left is string && right is string) return string.Equals((string)left, (string)right, StringComparison.Ordinal);
            if (left.GetType() != right.GetType()) return false;
            return left.Equals(right);
        }

        private static bool JsonArrayEqual(JsonArray left, JsonArray right)
        {
            if (left.Count != right.Count) return false;
            for (int i = 0; i < left.Count; i++)
            {
                if (!Equal(left[i], right[i])) return false;
            }
            return true;
        }

        private static bool JsonObjectEqual(JsonObject left, JsonObject right)
        {
            if (left.Count != right.Count) return false;
            foreach (var entry in left.Members)
            {
                if (!right.TryGet(entry.Key, out JsonValue other) || !Equal(entry.Value, other))
                    return false;
            }
            return true;
        }

        internal static string Describe(object value)
        {
            if (value == null) return "null";
            if (value is JsonValue) return ((JsonValue)value).ToJsonString();
            if (value is bool || value is long || value is double)
                return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
            return value.ToString();
        }

        private static bool LongDoubleEqual(long integer, double floating)
        {
            if (double.IsNaN(floating) || double.IsInfinity(floating)) return false;
            const double LongMinInclusive = -9223372036854775808.0;
            const double LongMaxExclusive = 9223372036854775808.0;
            if (floating < LongMinInclusive || floating >= LongMaxExclusive) return false;
            if (Math.Truncate(floating) != floating) return false;
            return (long)floating == integer;
        }
    }
}
