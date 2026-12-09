using System.Collections.Generic;

namespace RimWorldAutoTestHarness.Cases
{
    /// <summary>第三方测试用例的发现与执行契约；实现类须提供公开的无参构造函数。</summary>
    public interface IAutoTestCase
    {
        /// <summary>用例的唯一标识；发现时按不区分大小写的方式检查重复。</summary>
        string Id { get; }
        /// <summary>写入结果文件的用例显示名称。</summary>
        string DisplayName { get; }
        /// <summary>写入结果文件的用例分类。</summary>
        string Category { get; }
        /// <summary>用例允许执行的最长真实时间，单位为秒，必须大于零。</summary>
        int TimeoutSeconds { get; }

        /// <summary>准备测试环境；枚举产生的等待对象由 Harness 调度。</summary>
        IEnumerable<TestYield> Arrange(AutoTestCaseContext context);
        /// <summary>执行受测行为；枚举产生的等待对象由 Harness 调度。</summary>
        IEnumerable<TestYield> Act(AutoTestCaseContext context);
        /// <summary>检查可观察结果；断言失败应抛出 <see cref="TestAssertionException"/>。</summary>
        IEnumerable<TestYield> Assert(AutoTestCaseContext context);
        /// <summary>释放用例资源；此前阶段失败时仍由 Harness 尝试执行。</summary>
        IEnumerable<TestYield> Cleanup(AutoTestCaseContext context);
    }

    /// <summary>标记仅能按用例标识显式执行的用例；全选模式会排除这些用例。</summary>
    public interface IExplicitOnlyAutoTestCase
    {
    }
}
