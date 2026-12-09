using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace RimWorldAutoTestHarness.Presets
{
    internal sealed record PresetFileDependency(string Path, string Sha256);
    internal sealed record PresetStartDiagnostic(string Code, object[] Details);

    internal sealed class PresetStartReport
    {
        private readonly List<PresetFileDependency> dependencies = new List<PresetFileDependency>();
        private readonly List<PresetStartDiagnostic> warnings = new List<PresetStartDiagnostic>();
        private readonly List<PresetStartDiagnostic> errors = new List<PresetStartDiagnostic>();

        public bool Completed { get; internal set; }
        public bool Succeeded => Completed && errors.Count == 0;
        public IReadOnlyList<PresetFileDependency> Dependencies => dependencies;
        public IReadOnlyList<PresetStartDiagnostic> Warnings => warnings;
        public IReadOnlyList<PresetStartDiagnostic> Errors => errors;
        public Dictionary<string, object> Evidence { get; } = new Dictionary<string, object>(StringComparer.Ordinal);

        internal void Warn(string code, params object[] details) => warnings.Add(new PresetStartDiagnostic(code, details));
        internal void Fail(string code, params object[] details) => errors.Add(new PresetStartDiagnostic(code, details));

        internal T ReadFile<T>(FileInfo file, Func<string, T> read)
        {
            // 禁止读取和散列之间写入或替换，保证指纹对应实际加载的文件。
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            string sha256 = Convert.ToHexStringLower(SHA256.HashData(stream));
            dependencies.Add(new PresetFileDependency(file.FullName, sha256));
            return read(file.FullName);
        }
    }
}
