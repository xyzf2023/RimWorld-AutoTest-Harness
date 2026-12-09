using System;
using System.IO;
using System.Runtime.Serialization;
using RimWorldAutoTestHarness.IO;
using RimWorldAutoTestHarness.Runtime;

namespace RimWorldAutoTestHarness.Results
{
    internal sealed class RunStateWriter
    {
        private readonly string outputDirectory;
        private readonly string runId;

        public RunStateWriter(string outputDirectory, string runId)
        {
            this.outputDirectory = Path.GetFullPath(outputDirectory);
            this.runId = string.IsNullOrWhiteSpace(runId) ? "unknown" : runId;
            Directory.CreateDirectory(this.outputDirectory);
        }

        public void Write(
            HarnessRunState state,
            string currentCaseId = null,
            string message = null)
        {
            RunStateRecord record = new RunStateRecord
            {
                ProtocolVersion = HarnessRequest.CurrentProtocolVersion,
                RunId = runId,
                State = state.ToString(),
                CurrentCaseId = currentCaseId,
                UpdatedAtUtc = DateTime.UtcNow.ToString("o"),
                Message = message
            };

            JsonFile.WriteAtomic(Path.Combine(outputDirectory, "RunState.json"), record);
        }
    }

    [DataContract]
    internal sealed class RunStateRecord
    {
        [DataMember(Name = "protocolVersion", Order = 0)]
        public int ProtocolVersion { get; set; }

        [DataMember(Name = "runId", Order = 1)]
        public string RunId { get; set; }

        [DataMember(Name = "state", Order = 2)]
        public string State { get; set; }

        [DataMember(Name = "currentCaseId", Order = 3)]
        public string CurrentCaseId { get; set; }

        [DataMember(Name = "updatedAtUtc", Order = 4)]
        public string UpdatedAtUtc { get; set; }

        [DataMember(Name = "message", Order = 5)]
        public string Message { get; set; }
    }
}
