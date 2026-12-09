using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RimWorldAutoTestHarness.Controller.RuntimeAgent
{
    /// <summary>
    /// Client for the in-process Harness Runtime Agent. Builds session-bound JSON
    /// requests, sends them over an IHarnessRuntimeTransport, and returns the
    /// structured response. Never silently falls back to another transport.
    /// </summary>
    internal sealed class RuntimeAgentClient
    {
        [ThreadStatic] private static DataContractJsonSerializer requestSerializer;
        [ThreadStatic] private static DataContractJsonSerializer responseSerializer;

        private readonly IHarnessRuntimeTransport transport;
        private readonly string sessionToken;

        public RuntimeAgentClient(IHarnessRuntimeTransport transport, string sessionToken)
        {
            this.transport = transport;
            this.sessionToken = sessionToken;
        }

        public static string BuildPipeName(int pid, string sessionToken)
        {
            return "RimWorldAutoTestHarness." + pid + "." + sessionToken;
        }

        public async Task ConnectAsync(string pipeName, CancellationToken cancellationToken)
        {
            await transport.ConnectAsync(pipeName, cancellationToken).ConfigureAwait(false);
        }

        public async Task<string> TransportRequestAsync(
            string requestJson,
            int timeoutSeconds,
            CancellationToken cancellationToken)
        {
            return await transport.RequestAsync(requestJson, timeoutSeconds, cancellationToken)
                .ConfigureAwait(false);
        }

        public async Task<AgentResponseDto> RequestAsync(
            string command,
            AgentArgsDto args,
            string requestId,
            int timeoutSeconds,
            CancellationToken cancellationToken)
        {
            AgentRequestDto request = new AgentRequestDto
            {
                ProtocolVersion = 1,
                RequestId = requestId,
                SessionId = sessionToken,
                Command = command,
                Args = args
            };

            string requestJson = Serialize(request);
            string responseJson = await transport.RequestAsync(requestJson, timeoutSeconds, cancellationToken)
                .ConfigureAwait(false);
            return DeserializeResponse(responseJson);
        }

        public void Disconnect()
        {
            transport.Disconnect();
        }

        private static string Serialize(AgentRequestDto value)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                DataContractJsonSerializer serializer = requestSerializer ??= new DataContractJsonSerializer(typeof(AgentRequestDto));
                serializer.WriteObject(stream, value);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static AgentResponseDto DeserializeResponse(string raw)
        {
            using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(raw)))
            {
                DataContractJsonSerializer serializer = responseSerializer ??= new DataContractJsonSerializer(typeof(AgentResponseDto));
                return (AgentResponseDto)serializer.ReadObject(stream);
            }
        }

        internal sealed class AgentRequestDto
        {
            public int ProtocolVersion { get; set; }
            public string RequestId { get; set; }
            public string SessionId { get; set; }
            public string Command { get; set; }
            public AgentArgsDto Args { get; set; }
        }

        internal sealed class AgentArgsDto
        {
            public string DefName { get; set; }
            public string NearPawnId { get; set; }
            public int MaxRadius { get; set; }
            public bool UsePlayerFaction { get; set; }
            public int Rotation { get; set; }
            public bool RequireReachableInteractionCell { get; set; }
            public string PathEndMode { get; set; }
            public string Danger { get; set; }
            public bool ReuseExisting { get; set; }
            public bool CleanupRejectedCandidates { get; set; }
            public string ThingId { get; set; }
        }

        internal sealed class AgentResponseDto
        {
            public int ProtocolVersion { get; set; }
            public string RequestId { get; set; }
            public bool Success { get; set; }
            public AgentResultDto Result { get; set; }
            public AgentErrorDto Error { get; set; }
            public AgentTimingDto Timing { get; set; }
        }

        internal sealed class AgentResultDto
        {
            public bool RuntimeReady { get; set; }
            public string RuntimeVersion { get; set; }
            public int ProtocolVersion { get; set; }
            public int RimWorldPid { get; set; }
            public string SessionId { get; set; }
            public bool MainThreadResponsive { get; set; }
            public long GameTick { get; set; }
            public bool GameReady { get; set; }
            public string LastHeartbeatAtUtc { get; set; }
            public string CurrentCommand { get; set; }
            public bool Created { get; set; }
            public bool Reused { get; set; }
            public string ThingId { get; set; }
            public string DefName { get; set; }
            public AgentCellDto Position { get; set; }
            public int DistanceSquared { get; set; }
            public int AttemptCount { get; set; }
            public int RejectedCount { get; set; }
            public AgentCellDto InteractionCell { get; set; }
            public bool Reachable { get; set; }
            public string PathEndMode { get; set; }
            public string Danger { get; set; }
            public string MapId { get; set; }
            public long SearchMs { get; set; }
            public long SpawnMs { get; set; }
            public long ReachabilityMs { get; set; }
            public long FixtureMs { get; set; }
        }

        internal sealed class AgentCellDto
        {
            public int X { get; set; }
            public int Z { get; set; }
        }

        internal sealed class AgentErrorDto
        {
            public string ErrorCode { get; set; }
            public string Message { get; set; }
            public string Stage { get; set; }
        }

        internal sealed class AgentTimingDto
        {
            public long QueueMs { get; set; }
            public long ExecuteMs { get; set; }
            public long TotalMs { get; set; }
        }
    }
}
