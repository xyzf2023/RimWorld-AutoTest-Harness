using System;
using System.Collections.Generic;
using System.Linq;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans;

internal static class PlanRowSet
{
    internal static JsonArray ExpectedRows(TestPlanContext context, string raw)
    {
        if (raw.StartsWith("$", StringComparison.Ordinal)) return context.ResolveValue(raw) as JsonArray;
        JsonArray array;
        try { array = JsonValue.Parse(raw, 4) as JsonArray; }
        catch (FormatException ex) { throw new TestPlanException(TestPlanErrorKind.StepError, ex.Message); }
        if (array == null || array.Count > 1024)
            throw new TestPlanException(TestPlanErrorKind.StepError, "期望值必须是最多 1024 行的数组。");
        // 只解析计划字面量中的字段引用，游戏返回的快照按原值比较。
        for (int i = 0; i < array.Count; ++i)
        {
            if (!(array[i] is JsonObject row)) continue;
            if (row.FirstDuplicateName() != null)
                throw new TestPlanException(TestPlanErrorKind.StepError, "期望行中不能包含重复字段。");
            foreach (var field in row.Members.ToArray())
            {
                if (!field.Value.IsString || !field.Value.AsString().StartsWith("$", StringComparison.Ordinal)) continue;
                row.Remove(field.Key);
                row.Add(field.Key, JsonValue.FromObject(context.ResolveValue(field.Value.AsString())));
            }
        }
        return array;
    }

    internal static void AssertEqual<T>(string field, HashSet<T> expected, IEnumerable<T> observed)
    {
        var actual = new HashSet<T>(observed);
        if (expected.SetEquals(actual)) return;
        throw new TestPlanException(TestPlanErrorKind.AssertionFailed, field + " mismatch. Missing: " +
            string.Join(", ", expected.Except(actual).Take(5)) + ". Unexpected: " +
            string.Join(", ", actual.Except(expected).Take(5)) + ".");
    }
}
