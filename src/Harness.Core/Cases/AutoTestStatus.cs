namespace RimWorldAutoTestHarness.Cases
{
    /// <summary>写入用例结果的终态；枚举名称与结果协议中的状态字符串一致。</summary>
    public enum AutoTestStatus
    {
        /// <summary>所有阶段及清理均已通过。</summary>
        PASS,
        /// <summary>用例断言未满足。</summary>
        FAIL,
        /// <summary>执行、等待或清理发生错误。</summary>
        ERROR,
        /// <summary>用例主动声明跳过。</summary>
        SKIP,
        /// <summary>当前环境不支持执行该用例。</summary>
        UNSUPPORTED
    }
}
