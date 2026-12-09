using System;
using System.Runtime.Serialization;

namespace RimWorldAutoTestHarness.Cases
{
    /// <summary>单个用例的结果协议模型，保留阶段、原始失败与阶段回执。</summary>
    [DataContract]
    public sealed class AutoTestCaseResult
    {
        /// <summary>用例的唯一标识。</summary>
        [DataMember(Name = "caseId", Order = 0)]
        public string CaseId { get; set; }

        /// <summary>用例的显示名称。</summary>
        [DataMember(Name = "displayName", Order = 1)]
        public string DisplayName { get; set; }

        /// <summary>用例的分类。</summary>
        [DataMember(Name = "category", Order = 2)]
        public string Category { get; set; }

        /// <summary>用例终态，取自 AutoTestStatus 的枚举名称。</summary>
        [DataMember(Name = "status", Order = 3)]
        public string Status { get; set; }

        /// <summary>产生结果的执行阶段；没有阶段信息时为空。</summary>
        [DataMember(Name = "stage", Order = 4, EmitDefaultValue = false)]
        public string Stage { get; set; }

        /// <summary>错误分类；没有额外错误分类时为空。</summary>
        [DataMember(Name = "errorKind", Order = 5, EmitDefaultValue = false)]
        public string ErrorKind { get; set; }

        /// <summary>结果说明或失败原因。</summary>
        [DataMember(Name = "message", Order = 6, EmitDefaultValue = false)]
        public string Message { get; set; }

        /// <summary>异常的完整文本，包含调用堆栈；没有异常时为空。</summary>
        [DataMember(Name = "exception", Order = 7, EmitDefaultValue = false)]
        public string Exception { get; set; }

        /// <summary>用例执行耗时，单位为毫秒。</summary>
        [DataMember(Name = "durationMilliseconds", Order = 8)]
        public long DurationMilliseconds { get; set; }

        /// <summary>清理失败覆盖终态前保存的原始失败结果。</summary>
        [DataMember(Name = "primaryFailure", Order = 9, EmitDefaultValue = false)]
        public AutoTestCaseResult PrimaryFailure { get; set; }

        /// <summary>按实际发生顺序关联的本轮 JSON 阶段回执文件名。</summary>
        [DataMember(Name = "stageReceipts", Order = 10, EmitDefaultValue = false)]
        public string[] StageReceipts { get; set; }

        /// <summary>按用例身份、终态和错误信息创建结果，不自行计算执行耗时。</summary>
        public static AutoTestCaseResult Create(
            string caseId,
            string displayName,
            string category,
            AutoTestStatus status,
            string message = null,
            Exception exception = null,
            string stage = null,
            string errorKind = null)
        {
            return new AutoTestCaseResult
            {
                CaseId = caseId,
                DisplayName = displayName,
                Category = category,
                Status = status.ToString(),
                Stage = stage,
                ErrorKind = errorKind,
                Message = message,
                Exception = exception == null ? null : exception.ToString()
            };
        }
    }
}
