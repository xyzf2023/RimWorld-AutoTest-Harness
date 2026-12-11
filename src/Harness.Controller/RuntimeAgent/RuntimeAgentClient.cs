using System;
using System.IO;
using System.Runtime.Serialization;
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

        [DataContract]
        internal sealed class AgentRequestDto
        {
            [DataMember(Name = "protocolVersion")] public int ProtocolVersion { get; set; }
            [DataMember(Name = "requestId")] public string RequestId { get; set; }
            [DataMember(Name = "sessionId")] public string SessionId { get; set; }
            [DataMember(Name = "command")] public string Command { get; set; }
            [DataMember(Name = "args")] public AgentArgsDto Args { get; set; }
        }

        [DataContract]
        internal sealed class AgentArgsDto
        {
            [DataMember(Name = "defName")] public string DefName { get; set; }
            [DataMember(Name = "nearPawnId")] public string NearPawnId { get; set; }
            [DataMember(Name = "maxRadius")] public int MaxRadius { get; set; }
            [DataMember(Name = "usePlayerFaction")] public bool UsePlayerFaction { get; set; }
            [DataMember(Name = "rotation")] public int Rotation { get; set; }
            [DataMember(Name = "requireReachableInteractionCell")] public bool RequireReachableInteractionCell { get; set; }
            [DataMember(Name = "pathEndMode")] public string PathEndMode { get; set; }
            [DataMember(Name = "danger")] public string Danger { get; set; }
            [DataMember(Name = "reuseExisting")] public bool ReuseExisting { get; set; }
            [DataMember(Name = "cleanupRejectedCandidates")] public bool CleanupRejectedCandidates { get; set; }
            [DataMember(Name = "thingId")] public string ThingId { get; set; }
        }

        [DataContract]
        internal sealed class AgentResponseDto
        {
            [DataMember(Name = "protocolVersion")] public int ProtocolVersion { get; set; }
            [DataMember(Name = "requestId")] public string RequestId { get; set; }
            [DataMember(Name = "success")] public bool Success { get; set; }
            [DataMember(Name = "result")] public AgentResultDto Result { get; set; }
            [DataMember(Name = "error")] public AgentErrorDto Error { get; set; }
            [DataMember(Name = "timing")] public AgentTimingDto Timing { get; set; }
        }

        [DataContract]
        internal sealed class AgentResultDto
        {
            [DataMember(Name = "runtimeReady")] public bool RuntimeReady { get; set; }
            [DataMember(Name = "runtimeVersion")] public string RuntimeVersion { get; set; }
            [DataMember(Name = "protocolVersion")] public int ProtocolVersion { get; set; }
            [DataMember(Name = "rimWorldPid")] public int RimWorldPid { get; set; }
            [DataMember(Name = "sessionId")] public string SessionId { get; set; }
            [DataMember(Name = "mainThreadResponsive")] public bool MainThreadResponsive { get; set; }
            [DataMember(Name = "gameTick")] public long GameTick { get; set; }
            [DataMember(Name = "gameReady")] public bool GameReady { get; set; }
            [DataMember(Name = "lastHeartbeatAtUtc")] public string LastHeartbeatAtUtc { get; set; }
            [DataMember(Name = "currentCommand")] public string CurrentCommand { get; set; }
            [DataMember(Name = "created")] public bool Created { get; set; }
            [DataMember(Name = "reused")] public bool Reused { get; set; }
            [DataMember(Name = "thingId")] public string ThingId { get; set; }
            [DataMember(Name = "defName")] public string DefName { get; set; }
            [DataMember(Name = "position")] public AgentCellDto Position { get; set; }
            [DataMember(Name = "distanceSquared")] public int DistanceSquared { get; set; }
            [DataMember(Name = "attemptCount")] public int AttemptCount { get; set; }
            [DataMember(Name = "rejectedCount")] public int RejectedCount { get; set; }
            [DataMember(Name = "interactionCell")] public AgentCellDto InteractionCell { get; set; }
            [DataMember(Name = "reachable")] public bool Reachable { get; set; }
            [DataMember(Name = "pathEndMode")] public string PathEndMode { get; set; }
            [DataMember(Name = "danger")] public string Danger { get; set; }
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "searchMs")] public long SearchMs { get; set; }
            [DataMember(Name = "spawnMs")] public long SpawnMs { get; set; }
            [DataMember(Name = "reachabilityMs")] public long ReachabilityMs { get; set; }
            [DataMember(Name = "fixtureMs")] public long FixtureMs { get; set; }
        }

        [DataContract]
        internal sealed class AgentCellDto
        {
            [DataMember(Name = "x")] public int X { get; set; }
            [DataMember(Name = "z")] public int Z { get; set; }
        }

        [DataContract]
        internal sealed class AgentErrorDto
        {
            [DataMember(Name = "errorCode")] public string ErrorCode { get; set; }
            [DataMember(Name = "message")] public string Message { get; set; }
            [DataMember(Name = "stage")] public string Stage { get; set; }
        }

        [DataContract]
        internal sealed class AgentTimingDto
        {
            [DataMember(Name = "queueMs")] public long QueueMs { get; set; }
            [DataMember(Name = "executeMs")] public long ExecuteMs { get; set; }
            [DataMember(Name = "totalMs")] public long TotalMs { get; set; }
        }
    }
}
