using System;
using System.IO;
using RimWorldAutoTestHarness.IO;

namespace RimWorldAutoTestHarness.Runtime
{
    internal static class HarnessRequestLoader
    {
        public static HarnessRequest Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Request path is empty.", "path");
            }

            string fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException("AutoTest request file was not found.", fullPath);
            }

            HarnessRequest request = JsonFile.Read<HarnessRequest>(fullPath);
            if (request == null)
            {
                throw new InvalidOperationException("AutoTest request deserialized to null.");
            }

            request.Validate();
            request.OutputDirectory = Path.GetFullPath(request.OutputDirectory);
            return request;
        }
    }
}
