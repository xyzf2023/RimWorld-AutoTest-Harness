using System;
using System.Collections.Generic;

namespace RimWorldAutoTestHarness.Cases
{
    /// <summary>测试断言工具；未满足条件时抛出 TestAssertionException，由 Harness 记为断言失败。</summary>
    public static class TestAssert
    {
        /// <summary>断言条件为真。</summary>
        public static void True(bool condition, string message = null)
        {
            if (!condition)
            {
                throw new TestAssertionException(FormatMessage(message, "Expected: true\nActual: false"));
            }
        }

        /// <summary>断言条件为假。</summary>
        public static void False(bool condition, string message = null)
        {
            if (condition)
            {
                throw new TestAssertionException(FormatMessage(message, "Expected: false\nActual: true"));
            }
        }

        /// <summary>使用类型的默认相等比较器断言实际值等于期望值。</summary>
        public static void Equal<T>(T expected, T actual, string message = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new TestAssertionException(
                    FormatMessage(message, "Expected: " + FormatValue(expected) + "\nActual: " + FormatValue(actual)));
            }
        }

        /// <summary>使用类型的默认相等比较器断言实际值不等于指定值。</summary>
        public static void NotEqual<T>(T notExpected, T actual, string message = null)
        {
            if (EqualityComparer<T>.Default.Equals(notExpected, actual))
            {
                throw new TestAssertionException(
                    FormatMessage(message, "Did not expect: " + FormatValue(notExpected) + "\nActual: " + FormatValue(actual)));
            }
        }

        /// <summary>断言实际对象为空。</summary>
        public static void Null(object actual, string message = null)
        {
            if (actual != null)
            {
                throw new TestAssertionException(
                    FormatMessage(message, "Expected: null\nActual: " + FormatValue(actual)));
            }
        }

        /// <summary>断言实际对象不为空。</summary>
        public static void NotNull(object actual, string message = null)
        {
            if (actual == null)
            {
                throw new TestAssertionException(FormatMessage(message, "Expected: non-null\nActual: null"));
            }
        }

        /// <summary>断言两个对象引用相同。</summary>
        public static void Same(object expected, object actual, string message = null)
        {
            if (!ReferenceEquals(expected, actual))
            {
                throw new TestAssertionException(
                    FormatMessage(message, "Expected same reference: " + FormatValue(expected) + "\nActual: " + FormatValue(actual)));
            }
        }

        /// <summary>断言两个对象引用不同。</summary>
        public static void NotSame(object notExpected, object actual, string message = null)
        {
            if (ReferenceEquals(notExpected, actual))
            {
                throw new TestAssertionException(
                    FormatMessage(message, "Expected different references.\nActual: " + FormatValue(actual)));
            }
        }

        /// <summary>无条件报告断言失败。</summary>
        public static void Fail(string message = null)
        {
            throw new TestAssertionException(string.IsNullOrWhiteSpace(message) ? "Assertion failed." : message);
        }

        private static string FormatMessage(string message, string details)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return "Assertion failed.\n" + details;
            }

            return "Assertion failed: " + message + "\n" + details;
        }

        private static string FormatValue(object value)
        {
            return value == null ? "null" : value.ToString();
        }
    }

    /// <summary>表示用例断言未满足；与普通执行异常分别记录。</summary>
    public sealed class TestAssertionException : Exception
    {
        /// <summary>使用指定的失败说明创建断言异常。</summary>
        public TestAssertionException(string message)
            : base(message)
        {
        }
    }

    internal sealed class TestSkipException : Exception
    {
        public TestSkipException(string message)
            : base(message)
        {
        }
    }

    internal sealed class TestUnsupportedException : Exception
    {
        public TestUnsupportedException(string message)
            : base(message)
        {
        }
    }
}
