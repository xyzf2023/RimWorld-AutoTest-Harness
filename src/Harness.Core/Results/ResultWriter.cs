using System;
using System.IO;
using System.Runtime.Serialization;
using RimWorldAutoTestHarness.IO;
using RimWorldAutoTestHarness.Runtime;

namespace RimWorldAutoTestHarness.Results
{
    internal sealed class ResultWriter
    {
        private readonly string outputDirectory;
        private readonly string runId;

        public ResultWriter(string outputDirectory, string runId)
        {
            this.outputDirectory = Path.GetFullPath(outputDirectory);
            this.runId = runId;
            Directory.CreateDirectory(this.outputDirectory);
        }

        public void WriteResult(RunResult result)
        {
            JsonFile.WriteAtomic(Path.Combine(outputDirectory, "Result.json"), result);
        }

        public void WriteRunComplete()
        {
            RunCompleteRecord record = new RunCompleteRecord
            {
                ProtocolVersion = HarnessRequest.CurrentProtocolVersion,
                RunId = runId,
                Completed = true,
                ResultFile = "Result.json",
                CompletedAtUtc = DateTime.UtcNow.ToString("o")
            };

            // RunComplete.json is intentionally the last completion artifact.
            JsonFile.WriteAtomic(Path.Combine(outputDirectory, "RunComplete.json"), record);
        }
    }

    [DataContract]
    internal sealed class RunCompleteRecord
    {
        [DataMember(Name = "protocolVersion", Order = 0)]
        public int ProtocolVersion { get; set; }

        [DataMember(Name = "runId", Order = 1)]
        public string RunId { get; set; }

        [DataMember(Name = "completed", Order = 2)]
        public bool Completed { get; set; }

        [DataMember(Name = "resultFile", Order = 3)]
        public string ResultFile { get; set; }

        [DataMember(Name = "completedAtUtc", Order = 4)]
        public string CompletedAtUtc { get; set; }
    }
}
