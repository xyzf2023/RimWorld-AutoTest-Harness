using System;
using System.Globalization;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal readonly struct TestPlanNumber : IComparable<TestPlanNumber>
    {
        private static readonly char[] FloatingMarkers = { '.', 'e', 'E' };
        private readonly long? integer;
        private readonly double floating;

        private TestPlanNumber(long value) { integer = value; floating = 0; }
        private TestPlanNumber(double value) { integer = null; floating = value; }

        internal bool IsZero => integer.HasValue ? integer.Value == 0 : floating == 0;

        internal static bool TryParse(string raw, out TestPlanNumber number)
        {
            if (TestPlanValidator.TryParseInt(raw, out long whole))
            {
                number = new TestPlanNumber(whole);
                return true;
            }

            // 纯整数超出 Int64 时拒绝，避免按浮点重试后把相邻整数当成同一个值。
            if (raw != null && raw.IndexOfAny(FloatingMarkers) >= 0 &&
                TestPlanValidator.TryParseFloating(raw, out double real) &&
                (real != 0 || HasZeroSignificand(raw)))
            {
                number = new TestPlanNumber(real);
                return true;
            }
            number = default;
            return false;
        }

        private static bool HasZeroSignificand(string raw)
        {
            // 非零有效数位被舍入为零属于下溢。指数中的非零数字不参与判断。
            foreach (char c in raw)
            {
                if (c == 'e' || c == 'E') break;
                if (c >= '1' && c <= '9') return false;
            }
            return true;
        }

        internal static TestPlanNumber Resolve(TestPlanContext context, string expression, string attribute)
        {
            string token = expression;
            if (expression.StartsWith("$", StringComparison.Ordinal))
            {
                object value = context.ResolveReference(expression);
                if (value is long whole) return new TestPlanNumber(whole);
                if (value is int small) return new TestPlanNumber((long)small);
                if (value is double real && !double.IsNaN(real) && !double.IsInfinity(real))
                    return new TestPlanNumber(real);
                // 保留 JSON 数字原文以识别整数溢出，也避免把形似数字的字符串当作证据。
                token = (value as JsonNumber)?.Raw;
            }
            if (TryParse(token, out TestPlanNumber number)) return number;
            throw new TestPlanException(TestPlanErrorKind.StepError,
                $"<AssertNumberInRange {attribute}> '{expression}' must resolve to an Int64 or a finite floating-point number.");
        }

        public int CompareTo(TestPlanNumber other)
        {
            if (integer.HasValue && other.integer.HasValue) return integer.Value.CompareTo(other.integer.Value);
            if (integer.HasValue) return CompareIntegerToDouble(integer.Value, other.floating);
            if (other.integer.HasValue) return -CompareIntegerToDouble(other.integer.Value, floating);
            return floating.CompareTo(other.floating);
        }

        private static int CompareIntegerToDouble(long whole, double real)
        {
            // 先保证截断转换在 Int64 域内。2^63 恰好可用 double 表示，long.MaxValue 则不能。
            if (real >= 9223372036854775808.0) return -1;
            if (real < long.MinValue) return 1;
            int order = whole.CompareTo((long)real);
            return order != 0 ? order : Math.Truncate(real).CompareTo(real);
        }

        internal JsonNumber ToJson()
        {
            return new JsonNumber(integer.HasValue
                ? integer.Value.ToString(CultureInfo.InvariantCulture)
                : floating.ToString("R", CultureInfo.InvariantCulture));
        }
    }
}
