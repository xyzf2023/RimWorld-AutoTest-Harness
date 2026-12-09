using System.Collections.Generic;

namespace RimWorldAutoTestHarness.Cases
{
    /// <summary>提供默认空阶段的测试用例基类，第三方只需重写需要的阶段。</summary>
    public abstract class AutoTestCaseBase : IAutoTestCase
    {
        /// <inheritdoc/>
        public abstract string Id { get; }

        /// <inheritdoc/>
        public abstract string DisplayName { get; }

        /// <inheritdoc/>
        public abstract string Category { get; }

        /// <summary>用例的真实时间上限，默认 60 秒。</summary>
        public virtual int TimeoutSeconds
        {
            get { return 60; }
        }

        IEnumerable<TestYield> IAutoTestCase.Arrange(AutoTestCaseContext context)
        {
            return Arrange(context);
        }

        IEnumerable<TestYield> IAutoTestCase.Act(AutoTestCaseContext context)
        {
            return Act(context);
        }

        IEnumerable<TestYield> IAutoTestCase.Assert(AutoTestCaseContext context)
        {
            return Assert(context);
        }

        IEnumerable<TestYield> IAutoTestCase.Cleanup(AutoTestCaseContext context)
        {
            return Cleanup(context);
        }

        /// <summary>准备测试环境，默认不执行操作。</summary>
        protected virtual IEnumerable<TestYield> Arrange(AutoTestCaseContext context)
        {
            yield break;
        }

        /// <summary>执行受测行为，默认不执行操作。</summary>
        protected virtual IEnumerable<TestYield> Act(AutoTestCaseContext context)
        {
            yield break;
        }

        /// <summary>检查受测结果，默认不执行断言。</summary>
        protected virtual IEnumerable<TestYield> Assert(AutoTestCaseContext context)
        {
            yield break;
        }

        /// <summary>释放用例资源，默认不执行操作。</summary>
        protected virtual IEnumerable<TestYield> Cleanup(AutoTestCaseContext context)
        {
            yield break;
        }
    }
}
