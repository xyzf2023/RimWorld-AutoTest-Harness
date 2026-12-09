using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    /// <summary>
    /// Creates only bounded, per-case Harness evidence below the active run
    /// directory. Callers provide a safe leaf name, never a relative path.
    /// </summary>
    internal static class EvidenceArtifactStore
    {
        internal static bool IsSafeEvidenceName(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 80)
                return false;
            if (!IsAsciiAlphaNumeric(value[0]) || value.EndsWith(".", StringComparison.Ordinal) ||
                value.IndexOf("..", StringComparison.Ordinal) >= 0)
                return false;

            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (!IsAsciiAlphaNumeric(c) && c != '-' && c != '_' && c != '.')
                    return false;
            }

            string stem = value;
            int dot = stem.IndexOf('.');
            if (dot >= 0) stem = stem.Substring(0, dot);
            switch (stem.ToUpperInvariant())
            {
                case "CON":
                case "PRN":
                case "AUX":
                case "NUL":
                case "COM1":
                case "COM2":
                case "COM3":
                case "COM4":
                case "COM5":
                case "COM6":
                case "COM7":
                case "COM8":
                case "COM9":
                case "LPT1":
                case "LPT2":
                case "LPT3":
                case "LPT4":
                case "LPT5":
                case "LPT6":
                case "LPT7":
                case "LPT8":
                case "LPT9":
                    return false;
            }
            return true;
        }

        internal static string NewArtifactPath(
            TestPlanContext context,
            string bucket,
            string evidenceName,
            string suffix)
        {
            if (context == null || string.IsNullOrWhiteSpace(context.RunDirectory))
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "Evidence capture requires the active TestPlan run directory.");
            if (bucket != "UiEvidence" && bucket != "CaseEvidence")
                throw new ArgumentException("Unknown evidence bucket.", "bucket");
            if (!IsSafeEvidenceName(evidenceName))
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "Evidence name must start with an ASCII letter/digit, contain only letters, digits, '.', '-' or '_', be at most 80 characters, and not contain '..' or a reserved Windows device name.");
            if (string.IsNullOrEmpty(suffix) || suffix[0] != '.' ||
                suffix.IndexOf('/') >= 0 || suffix.IndexOf('\\') >= 0)
                throw new ArgumentException("Evidence suffix must be a fixed extension.", "suffix");

            string runDirectory = Path.GetFullPath(context.RunDirectory);
            string root = CheckedChild(runDirectory, bucket);
            Directory.CreateDirectory(root);
            RejectReparsePoint(root);

            string caseDirectory = CheckedChild(root, SafeCaseSegment(context.CaseId));
            Directory.CreateDirectory(caseDirectory);
            RejectReparsePoint(caseDirectory);

            string path = CheckedChild(caseDirectory, evidenceName + suffix);
            if (File.Exists(path) || Directory.Exists(path))
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "Evidence artifact already exists and will not be overwritten: " + path);
            return path;
        }

        internal static void WriteNewJson(string path, JsonValue value)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(
                (value ?? JsonValue.Null).ToJsonString());
            using (FileStream stream = new FileStream(
                path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }

        private static string CheckedChild(string parent, string leaf)
        {
            string parentFull = Path.GetFullPath(parent).TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            string child = Path.GetFullPath(Path.Combine(parentFull, leaf));
            string prefix = parentFull + Path.DirectorySeparatorChar;
            if (!child.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "Evidence path escaped its allowed run-directory root.");
            return child;
        }

        private static void RejectReparsePoint(string directory)
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "Evidence directories may not be filesystem reparse points: " + directory);
        }

        private static string SafeCaseSegment(string caseId)
        {
            if (IsSafeEvidenceName(caseId)) return caseId;

            string source = string.IsNullOrWhiteSpace(caseId) ? "case" : caseId;
            StringBuilder readable = new StringBuilder();
            for (int i = 0; i < source.Length && readable.Length < 48; i++)
            {
                char c = source[i];
                readable.Append(IsAsciiAlphaNumeric(c) || c == '-' || c == '_'
                    ? c
                    : '_');
            }
            if (readable.Length == 0 || !IsAsciiAlphaNumeric(readable[0]))
                readable.Insert(0, "case-");

            byte[] digest;
            using (SHA256 sha = SHA256.Create())
                digest = sha.ComputeHash(Encoding.UTF8.GetBytes(source));
            StringBuilder hash = new StringBuilder(12);
            for (int i = 0; i < 6; i++) hash.Append(digest[i].ToString("x2"));
            return readable + "-" + hash;
        }

        private static bool IsAsciiAlphaNumeric(char c)
        {
            return (c >= 'a' && c <= 'z') ||
                (c >= 'A' && c <= 'Z') ||
                (c >= '0' && c <= '9');
        }
    }
}
