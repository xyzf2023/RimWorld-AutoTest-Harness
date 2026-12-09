using System;
using System.Collections;
using System.Collections.Generic;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    /// <summary>
    /// Conservative upper-bound estimate for UTF-8 JSON wire bytes of the safe
    /// CLR object graph. Strings/keys use six bytes per UTF-16 code unit, the
    /// worst-case JSON \uXXXX escape size, so escaping cannot make the real wire
    /// payload exceed the estimate. Numeric values use fixed conservative bounds
    /// rather than relying on framework-specific ToString formatting.
    /// </summary>
    internal static class ProbePayload
    {
        public static int EstimateBytes(object value)
        {
            return Estimate(value, 0);
        }

        private static int Estimate(object value, int depth)
        {
            if (depth > 32) return ProbeLimits.MaxPayloadBytes + 1;
            if (value == null) return 4;
            if (value is string) return EstimateJsonString((string)value);
            if (value is bool) return (bool)value ? 4 : 5;

            if (value is byte || value is sbyte || value is short || value is ushort ||
                value is int || value is uint || value is long || value is ulong)
            {
                return 24;
            }

            if (value is float) return 32;
            if (value is double) return 32;
            if (value is decimal) return 40;

            IDictionary<string, object> map = value as IDictionary<string, object>;
            if (map != null)
            {
                int total = 2;
                bool first = true;
                foreach (KeyValuePair<string, object> pair in map)
                {
                    if (!first) total += 1;
                    first = false;
                    total += EstimateJsonString(pair.Key) + 1;
                    total += Estimate(pair.Value, depth + 1);
                    if (total > ProbeLimits.MaxPayloadBytes) return total;
                }
                return total;
            }

            IList list = value as IList;
            if (list != null)
            {
                int total = 2;
                bool first = true;
                foreach (object item in list)
                {
                    if (!first) total += 1;
                    first = false;
                    total += Estimate(item, depth + 1);
                    if (total > ProbeLimits.MaxPayloadBytes) return total;
                }
                return total;
            }

            return ProbeLimits.MaxPayloadBytes + 1;
        }

        private static int EstimateJsonString(string value)
        {
            if (value == null) return 4;
            return checked(value.Length * 6 + 2);
        }
    }
}
