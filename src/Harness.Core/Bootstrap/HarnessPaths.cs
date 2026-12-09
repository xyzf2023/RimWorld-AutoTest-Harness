using System;
using System.IO;
using RimWorldAutoTestHarness.Results;
using RimWorldAutoTestHarness.Runtime;
using Verse;

namespace RimWorldAutoTestHarness.Bootstrap
{
    internal static class HarnessPaths
    {
        public const string RequestArgumentName = "autotestrequest";

        public static bool TryGetRequestPath(out string requestPath)
        {
            string raw;
            if (!GenCommandLine.TryGetCommandLineArg(RequestArgumentName, out raw) ||
                string.IsNullOrWhiteSpace(raw))
            {
                requestPath = null;
                return false;
            }

            requestPath = Path.GetFullPath(raw.Trim().Trim('"'));
            return true;
        }

        public static string GetFallbackOutputDirectory(string requestPath)
        {
            if (string.IsNullOrWhiteSpace(requestPath))
            {
                return null;
            }

            string fullPath = Path.GetFullPath(requestPath);
            return Path.GetDirectoryName(fullPath);
        }

        public static void WriteFatalText(string outputDirectory, string fileName, Exception exception)
        {
            if (string.IsNullOrWhiteSpace(outputDirectory) || exception == null)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(outputDirectory);
                File.WriteAllText(Path.Combine(outputDirectory, fileName), exception.ToString());
            }
            catch
            {
                // Fatal-path diagnostics must never mask the original exception.
            }
        }

        internal static void WriteBootError(string outputDirectory, string runId, Exception exception)
        {
            WriteFatalText(outputDirectory, "HarnessFatalError.txt", exception);
            try
            {
                new RunStateWriter(outputDirectory, runId).Write(HarnessRunState.BOOT_ERROR, null, exception.ToString());
            }
            catch (Exception writeError)
            {
                Log.Warning("[RimWorldAutoTestHarness] Could not write boot failure state: " + writeError.Message);
            }
        }
    }
}
