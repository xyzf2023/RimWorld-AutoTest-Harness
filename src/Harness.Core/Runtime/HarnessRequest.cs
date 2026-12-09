using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace RimWorldAutoTestHarness.Runtime
{
    /// <summary>用例上下文公开的运行请求模型；字段名同时构成 TestRequest.json 协议。</summary>
    [DataContract]
    public sealed class HarnessRequest
    {
        /// <summary>当前支持的请求协议版本号。</summary>
        public const int CurrentProtocolVersion = 1;
        /// <summary>完整原版开局环境的配置名称。</summary>
        public const string EnvironmentFullVanilla = "FullVanilla";
        /// <summary>精简本地开局环境的配置名称。</summary>
        public const string EnvironmentLeanLocal = "LeanLocal";
        /// <summary>显式预设开局环境的配置名称。</summary>
        public const string EnvironmentPreset = "Preset";
        /// <summary>请求目录内预设快照的固定文件名。</summary>
        public const string PresetSnapshotName = "StartPreset.json";

        /// <summary>请求协议版本，须与 CurrentProtocolVersion 相同。</summary>
        [DataMember(Name = "protocolVersion", Order = 0)]
        public int ProtocolVersion { get; set; }

        /// <summary>本轮测试的唯一标识。</summary>
        [DataMember(Name = "runId", Order = 1)]
        public string RunId { get; set; }

        /// <summary>选择模式：targeted 按标识执行，all 执行非显式专用用例。</summary>
        [DataMember(Name = "mode", Order = 2)]
        public string Mode { get; set; }

        /// <summary>targeted 模式下按顺序执行的用例标识列表。</summary>
        [DataMember(Name = "caseIds", Order = 3)]
        public List<string> CaseIds { get; set; }

        /// <summary>本轮结果和证据文件的输出目录。</summary>
        [DataMember(Name = "outputDirectory", Order = 4)]
        public string OutputDirectory { get; set; }

        /// <summary>用例执行结束后是否请求退出游戏。</summary>
        [DataMember(Name = "autoExit", Order = 5)]
        public bool AutoExit { get; set; }

        /// <summary>开局环境配置名称。</summary>
        [DataMember(Name = "environmentProfile", Order = 7, EmitDefaultValue = false)]
        public string EnvironmentProfile { get; set; }

        /// <summary>Preset 环境使用的预设快照文件名。</summary>
        [DataMember(Name = "presetFile", Order = 8, EmitDefaultValue = false)]
        public string PresetFile { get; set; }

        /// <summary>预设快照的 SHA-256 十六进制指纹。</summary>
        [DataMember(Name = "presetSha256", Order = 9, EmitDefaultValue = false)]
        public string PresetSha256 { get; set; }

        internal bool UsesPreset => string.Equals(EnvironmentProfile, EnvironmentPreset, StringComparison.OrdinalIgnoreCase);

        /// <summary>验证请求契约并补齐默认模式、用例列表与环境配置；无效请求抛出异常。</summary>
        public void Validate()
        {
            if (ProtocolVersion != CurrentProtocolVersion)
            {
                throw new InvalidOperationException(
                    "Unsupported protocolVersion " + ProtocolVersion + ". Expected " + CurrentProtocolVersion + ".");
            }

            if (string.IsNullOrWhiteSpace(RunId))
            {
                throw new InvalidOperationException("runId is required.");
            }

            if (string.IsNullOrWhiteSpace(OutputDirectory))
            {
                throw new InvalidOperationException("outputDirectory is required.");
            }

            if (string.IsNullOrWhiteSpace(Mode))
            {
                Mode = "targeted";
            }

            if (!string.Equals(Mode, "targeted", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(Mode, "all", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("mode must be either 'targeted' or 'all'.");
            }

            if (CaseIds == null)
            {
                CaseIds = new List<string>();
            }

            if (string.Equals(Mode, "targeted", StringComparison.OrdinalIgnoreCase) && CaseIds.Count == 0)
            {
                throw new InvalidOperationException("targeted mode requires at least one caseId.");
            }

            if (string.IsNullOrWhiteSpace(EnvironmentProfile))
            {
                EnvironmentProfile = EnvironmentFullVanilla;
            }

            if (!string.Equals(EnvironmentProfile, EnvironmentFullVanilla, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(EnvironmentProfile, EnvironmentLeanLocal, StringComparison.OrdinalIgnoreCase) &&
                !UsesPreset)
            {
                throw new InvalidOperationException(
                    "environmentProfile must be '" + EnvironmentFullVanilla + "', '" + EnvironmentLeanLocal +
                    "', or '" + EnvironmentPreset + "'.");
            }

            if (UsesPreset)
            {
                if (!string.Equals(PresetFile, PresetSnapshotName, StringComparison.Ordinal))
                    throw new InvalidOperationException("presetFile must be '" + PresetSnapshotName + "'.");
                if (PresetSha256 == null || PresetSha256.Length != 64 || !PresetSha256.All(Uri.IsHexDigit))
                    throw new InvalidOperationException("presetSha256 must be a 64-character hexadecimal SHA-256 digest.");
                PresetSha256 = PresetSha256.ToUpperInvariant();
            }
            else if (PresetFile != null || PresetSha256 != null)
            {
                throw new InvalidOperationException("presetFile and presetSha256 require environmentProfile 'Preset'.");
            }
        }
    }
}
