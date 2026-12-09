using System.Collections.Generic;
using System.Runtime.Serialization;
using RimWorldAutoTestHarness.Cases;

namespace RimWorldAutoTestHarness.Results
{
    /// <summary>整轮测试的结果协议模型，包含中止状态、汇总和逐用例结果。</summary>
    [DataContract]
    public sealed class RunResult
    {
        /// <summary>结果协议版本号。</summary>
        [DataMember(Name = "protocolVersion", Order = 0)]
        public int ProtocolVersion { get; set; }

        /// <summary>本轮测试的唯一标识。</summary>
        [DataMember(Name = "runId", Order = 1)]
        public string RunId { get; set; }

        /// <summary>本轮开始时间的 UTC 字符串。</summary>
        [DataMember(Name = "startedAtUtc", Order = 2)]
        public string StartedAtUtc { get; set; }

        /// <summary>本轮结束时间的 UTC 字符串。</summary>
        [DataMember(Name = "finishedAtUtc", Order = 3)]
        public string FinishedAtUtc { get; set; }

        /// <summary>是否因请求或运行错误而中止整轮执行。</summary>
        [DataMember(Name = "aborted", Order = 4)]
        public bool Aborted { get; set; }

        /// <summary>整轮中止原因；未中止时可为空。</summary>
        [DataMember(Name = "abortReason", Order = 5, EmitDefaultValue = false)]
        public string AbortReason { get; set; }

        /// <summary>各用例终态的数量汇总。</summary>
        [DataMember(Name = "summary", Order = 6)]
        public RunSummary Summary { get; set; }

        /// <summary>按执行顺序保存的逐用例结果。</summary>
        [DataMember(Name = "cases", Order = 7)]
        public List<AutoTestCaseResult> Cases { get; set; }
    }

    /// <summary>本轮用例数量及各终态的数量汇总。</summary>
    [DataContract]
    public sealed class RunSummary
    {
        /// <summary>已记入本轮结果的用例总数。</summary>
        [DataMember(Name = "total", Order = 0)]
        public int Total { get; set; }

        /// <summary>通过的用例数。</summary>
        [DataMember(Name = "pass", Order = 1)]
        public int Pass { get; set; }

        /// <summary>断言失败的用例数。</summary>
        [DataMember(Name = "fail", Order = 2)]
        public int Fail { get; set; }

        /// <summary>执行或清理错误的用例数。</summary>
        [DataMember(Name = "error", Order = 3)]
        public int Error { get; set; }

        /// <summary>跳过的用例数。</summary>
        [DataMember(Name = "skip", Order = 4)]
        public int Skip { get; set; }

        /// <summary>当前环境不支持的用例数。</summary>
        [DataMember(Name = "unsupported", Order = 5)]
        public int Unsupported { get; set; }
    }
}
