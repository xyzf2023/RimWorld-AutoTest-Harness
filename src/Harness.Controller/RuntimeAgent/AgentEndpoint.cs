using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.RuntimeAgent
{
    internal sealed class AgentEndpoint
    {
        public int ProcessId { get; private set; }
        public DateTime ProcessStartUtc { get; private set; }
        public string OwnershipPath { get; private set; }
        public JsonObject OwnershipRecord { get; private set; }
        public string Token { get; private set; }

        public Process OpenOwnedProcess()
        {
            Process process;
            try { process = Process.GetProcessById(ProcessId); }
            catch (ArgumentException ex) { throw new BridgeConnectionFailedException("The recorded game process has exited.", ex); }
            try
            {
                if (process.HasExited || process.StartTime.ToUniversalTime() != ProcessStartUtc)
                    throw new BridgeConnectionFailedException("The recorded game process is no longer the owner of this run.");
                return process;
            }
            catch
            {
                process.Dispose();
                throw;
            }
        }

        public static async Task<AgentEndpoint> DiscoverAsync(string runDirectory, TimeSpan timeout, CancellationToken ct)
        {
            string owner = Path.Combine(runDirectory, "ProcessOwnership.json");
            string tokenPath = Path.Combine(runDirectory, "RuntimeAgentToken.txt");
            var watch = Stopwatch.StartNew();
            while (!File.Exists(owner) || !File.Exists(tokenPath))
            {
                if (watch.Elapsed >= timeout)
                    throw new BridgeEndpointTimeoutException("Missing ProcessOwnership.json or RuntimeAgentToken.txt in the selected run.");
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            JsonValue record;
            try { record = JsonValue.Parse(File.ReadAllText(owner)); }
            catch (FormatException ex) { throw new BridgeConnectionFailedException("Malformed ownership record in " + owner, ex); }
            if (!record.IsObject) throw new BridgeConnectionFailedException("Malformed ownership record in " + owner);
            JsonObject identity = record.AsObject();
            string runId, ownerName, started;
            long pid;
            DateTime utc;
            if (!identity.TryGetString("runId", out runId) ||
                !string.Equals(runId, new DirectoryInfo(runDirectory).Name, StringComparison.Ordinal) ||
                !identity.TryGetString("owner", out ownerName) || ownerName != "Harness.Launcher" ||
                !identity.TryGetInt64("processId", out pid) || pid <= 0 || pid > int.MaxValue ||
                !identity.TryGetString("processStartTimeUtc", out started) ||
                !DateTime.TryParseExact(started, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out utc) ||
                utc.Kind != DateTimeKind.Utc)
                throw new BridgeConnectionFailedException("Invalid or mismatched ownership record in " + owner);
            var endpoint = new AgentEndpoint { ProcessId = (int)pid, ProcessStartUtc = utc,
                OwnershipPath = owner, OwnershipRecord = identity, Token = File.ReadAllText(tokenPath).Trim() };
            if (string.IsNullOrWhiteSpace(endpoint.Token))
                throw new BridgeAuthenticationFailedException("Runtime Agent token file is empty.");
            using (endpoint.OpenOwnedProcess()) { }
            return endpoint;
        }
    }
}
