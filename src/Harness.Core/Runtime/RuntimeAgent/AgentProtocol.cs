using System.Runtime.Serialization;

namespace RimWorldAutoTestHarness.Runtime.RuntimeAgent
{
    /// <summary>
    /// Request/response protocol for the in-process Harness Runtime Agent.
    /// Versioned JSON over a local named pipe; all command execution happens on
    /// the RimWorld main thread, never on the IPC worker.
    /// </summary>
    internal static class AgentProtocol
    {
        public const int CurrentProtocolVersion = 1;
        public const int MaxPayloadBytes = 1 << 20;
        public const int MaxResponseBytes = 16 << 20;
        public const string CommandListTools = "tools.list";
        public const string CommandCallTool = "tools.call";
        public const string CommandBatchRead = "tools.batch_read";
        public const int MaxBatchReadCalls = 64;

        public const string CommandPing = "runtime.ping";
        public const string CommandStatus = "runtime.status";
        public const string CommandEnsureBuildingFixture = "fixture.ensure_building";
        public const string CommandCleanupFixture = "fixture.cleanup";

        public const string CommandCreatePocketMap = "environment.create_pocket_map";
        public const string CommandDestroyPocketMap = "environment.destroy_pocket_map";
        public const string CommandEnvironmentStatus = "environment.status";
        public const string CommandDiscardStaleEnvironments = "environment.discard_stale";
        public const string CommandFreshGameEpoch = "game.fresh_epoch";
        public const string CommandEnsurePawnFixture = "fixture.ensure_pawn";
        public const string CommandFloatMenuProbe = "player.float_menu_probe";
        public const string CommandPawnGizmos = "player.pawn_gizmos";
        public const string CommandGameShutdown = "game.shutdown";
        public const string CommandWindowProbe = "player.window_probe";
        public const string CommandActivateMapContext = "environment.activate_map_context";
        public const string CommandRestoreMapContext = "environment.restore_map_context";
        public const string CommandMapContextStatus = "environment.map_context_status";
        public const string CommandDeveloperSearchActions = "developer.search_actions";
        public const string CommandDeveloperGetAction = "developer.get_action";
        public const string CommandDeveloperExecuteAction = "developer.execute_action";
    }

    [DataContract]
    internal sealed class AgentRequest
    {
        [DataMember(Name = "protocolVersion", Order = 0)]
        public int ProtocolVersion { get; set; }

        [DataMember(Name = "requestId", Order = 1)]
        public string RequestId { get; set; }

        [DataMember(Name = "sessionId", Order = 2)]
        public string SessionId { get; set; }

        [DataMember(Name = "command", Order = 3)]
        public string Command { get; set; }

        [DataMember(Name = "args", Order = 4, EmitDefaultValue = false)]
        public AgentArgs Args { get; set; }
    }

    [DataContract]
    internal sealed class AgentArgs
    {
        [DataMember(Name = "defName", Order = 0, EmitDefaultValue = false)]
        public string DefName { get; set; }

        [DataMember(Name = "nearPawnId", Order = 1, EmitDefaultValue = false)]
        public string NearPawnId { get; set; }

        [DataMember(Name = "maxRadius", Order = 2, EmitDefaultValue = false)]
        public int MaxRadius { get; set; }

        [DataMember(Name = "usePlayerFaction", Order = 3, EmitDefaultValue = false)]
        public bool UsePlayerFaction { get; set; }

        [DataMember(Name = "rotation", Order = 4, EmitDefaultValue = false)]
        public int Rotation { get; set; }

        [DataMember(Name = "requireReachableInteractionCell", Order = 5, EmitDefaultValue = false)]
        public bool RequireReachableInteractionCell { get; set; }

        [DataMember(Name = "pathEndMode", Order = 6, EmitDefaultValue = false)]
        public string PathEndMode { get; set; }

        [DataMember(Name = "danger", Order = 7, EmitDefaultValue = false)]
        public string Danger { get; set; }

        [DataMember(Name = "reuseExisting", Order = 8, EmitDefaultValue = false)]
        public bool ReuseExisting { get; set; }

        [DataMember(Name = "cleanupRejectedCandidates", Order = 9, EmitDefaultValue = false)]
        public bool CleanupRejectedCandidates { get; set; }

        [DataMember(Name = "thingId", Order = 11, EmitDefaultValue = false)]
        public string ThingId { get; set; }

        [DataMember(Name = "environmentId", Order = 11, EmitDefaultValue = false)]
        public string EnvironmentId { get; set; }

        [DataMember(Name = "mapId", Order = 13, EmitDefaultValue = false)]
        public string MapId { get; set; }

        [DataMember(Name = "mapSizeX", Order = 13, EmitDefaultValue = false)]
        public int MapSizeX { get; set; }

        [DataMember(Name = "mapSizeZ", Order = 14, EmitDefaultValue = false)]
        public int MapSizeZ { get; set; }

        [DataMember(Name = "caseId", Order = 15, EmitDefaultValue = false)]
        public string CaseId { get; set; }

        [DataMember(Name = "runId", Order = 17, EmitDefaultValue = false)]
        public string RunId { get; set; }

        [DataMember(Name = "attemptId", Order = 17, EmitDefaultValue = false)]
        public string AttemptId { get; set; }

        [DataMember(Name = "injectDestructiveFailure", Order = 18, EmitDefaultValue = false)]
        public bool InjectDestructiveFailure { get; set; }

        [DataMember(Name = "injectCleanupFailure", Order = 19, EmitDefaultValue = false)]
        public bool InjectCleanupFailure { get; set; }

        [DataMember(Name = "windowMode", Order = 20, EmitDefaultValue = false)]
        public string WindowMode { get; set; }

        [DataMember(Name = "contextLeaseId", Order = 21, EmitDefaultValue = false)]
        public string ContextLeaseId { get; set; }

        [DataMember(Name = "injectMapContextRestoreFailure", Order = 22, EmitDefaultValue = false)]
        public bool InjectMapContextRestoreFailure { get; set; }

        [DataMember(Name = "query", Order = 23, EmitDefaultValue = false)]
        public string Query { get; set; }

        [DataMember(Name = "limit", Order = 24, EmitDefaultValue = false)]
        public int Limit { get; set; }

        [DataMember(Name = "supportedOnly", Order = 25, EmitDefaultValue = false)]
        public bool SupportedOnly { get; set; }

        [DataMember(Name = "targetKind", Order = 26, EmitDefaultValue = false)]
        public string TargetKind { get; set; }

        [DataMember(Name = "actionId", Order = 27, EmitDefaultValue = false)]
        public string ActionId { get; set; }

        [DataMember(Name = "path", Order = 28, EmitDefaultValue = false)]
        public string Path { get; set; }

        [DataMember(Name = "pawnId", Order = 29, EmitDefaultValue = false)]
        public string PawnId { get; set; }

        [DataMember(Name = "x", Order = 30, EmitDefaultValue = false)]
        public int? X { get; set; }

        [DataMember(Name = "z", Order = 31, EmitDefaultValue = false)]
        public int? Z { get; set; }

        [DataMember(Name = "injectDeveloperTargetOverrideRestoreFailure", Order = 32, EmitDefaultValue = false)]
        public bool InjectDeveloperTargetOverrideRestoreFailure { get; set; }

        [DataMember(Name = "toolName", Order = 33, EmitDefaultValue = false)]
        public string ToolName { get; set; }

        [DataMember(Name = "argumentsJson", Order = 34, EmitDefaultValue = false)]
        public string ArgumentsJson { get; set; }

        [DataMember(Name = "factionDefName", Order = 35, EmitDefaultValue = false)]
        public string FactionDefName { get; set; }

        [DataMember(Name = "factionId", Order = 36, EmitDefaultValue = false)]
        public string FactionId { get; set; }

        [DataMember(Name = "factionless", Order = 37, EmitDefaultValue = false)]
        public bool Factionless { get; set; }

        [DataMember(Name = "frameStepJson", Order = 38, EmitDefaultValue = false)]
        public string FrameStepJson { get; set; }

        [DataMember(Name = "calls", Order = 39, EmitDefaultValue = false)]
        public AgentArgs[] Calls { get; set; }
    }

    [DataContract]
    internal sealed class AgentResponse
    {
        [DataMember(Name = "protocolVersion", Order = 0)]
        public int ProtocolVersion { get; set; }

        [DataMember(Name = "requestId", Order = 1)]
        public string RequestId { get; set; }

        [DataMember(Name = "success", Order = 2)]
        public bool Success { get; set; }

        [DataMember(Name = "result", Order = 3, EmitDefaultValue = false)]
        public AgentResult Result { get; set; }

        [DataMember(Name = "error", Order = 4, EmitDefaultValue = false)]
        public AgentError Error { get; set; }

        [DataMember(Name = "timing", Order = 5, EmitDefaultValue = false)]
        public AgentTiming Timing { get; set; }

        [DataMember(Name = "persistentConnection", Order = 6, EmitDefaultValue = false)]
        public bool PersistentConnection { get; set; }

        [DataMember(Name = "batchReadSupported", Order = 7, EmitDefaultValue = false)]
        public bool BatchReadSupported { get; set; }
    }

    [DataContract]
    internal sealed class AgentError
    {
        [DataMember(Name = "errorCode", Order = 0)]
        public string ErrorCode { get; set; }

        [DataMember(Name = "message", Order = 1)]
        public string Message { get; set; }

        [DataMember(Name = "stage", Order = 2, EmitDefaultValue = false)]
        public string Stage { get; set; }
    }

    [DataContract]
    internal sealed class AgentTiming
    {
        [DataMember(Name = "queueMs", Order = 0)]
        public long QueueMs { get; set; }

        [DataMember(Name = "executeMs", Order = 1)]
        public long ExecuteMs { get; set; }

        [DataMember(Name = "totalMs", Order = 2)]
        public long TotalMs { get; set; }
    }

    [DataContract]
    internal sealed class AgentResult
    {
        [DataMember(Name = "payloadJson", Order = 100, EmitDefaultValue = false)]
        public string PayloadJson { get; set; }

        [DataMember(Name = "runtimeReady", Order = 0, EmitDefaultValue = false)]
        public bool RuntimeReady { get; set; }

        [DataMember(Name = "runtimeVersion", Order = 1, EmitDefaultValue = false)]
        public string RuntimeVersion { get; set; }

        [DataMember(Name = "protocolVersion", Order = 2, EmitDefaultValue = false)]
        public int ProtocolVersion { get; set; }

        [DataMember(Name = "rimWorldPid", Order = 3, EmitDefaultValue = false)]
        public int RimWorldPid { get; set; }

        [DataMember(Name = "sessionId", Order = 4, EmitDefaultValue = false)]
        public string SessionId { get; set; }

        [DataMember(Name = "mainThreadResponsive", Order = 5, EmitDefaultValue = false)]
        public bool MainThreadResponsive { get; set; }

        [DataMember(Name = "gameTick", Order = 6, EmitDefaultValue = false)]
        public long GameTick { get; set; }

        [DataMember(Name = "gameReady", Order = 7, EmitDefaultValue = false)]
        public bool GameReady { get; set; }

        [DataMember(Name = "lastHeartbeatAtUtc", Order = 8, EmitDefaultValue = false)]
        public string LastHeartbeatAtUtc { get; set; }

        [DataMember(Name = "currentCommand", Order = 9, EmitDefaultValue = false)]
        public string CurrentCommand { get; set; }

        [DataMember(Name = "created", Order = 10, EmitDefaultValue = false)]
        public bool Created { get; set; }

        [DataMember(Name = "reused", Order = 11, EmitDefaultValue = false)]
        public bool Reused { get; set; }

        [DataMember(Name = "thingId", Order = 12, EmitDefaultValue = false)]
        public string ThingId { get; set; }

        [DataMember(Name = "defName", Order = 13, EmitDefaultValue = false)]
        public string DefName { get; set; }

        [DataMember(Name = "position", Order = 14, EmitDefaultValue = false)]
        public AgentCell Position { get; set; }

        [DataMember(Name = "distanceSquared", Order = 15, EmitDefaultValue = false)]
        public int DistanceSquared { get; set; }

        [DataMember(Name = "attemptCount", Order = 16, EmitDefaultValue = false)]
        public int AttemptCount { get; set; }

        [DataMember(Name = "rejectedCount", Order = 17, EmitDefaultValue = false)]
        public int RejectedCount { get; set; }

        [DataMember(Name = "interactionCell", Order = 18, EmitDefaultValue = false)]
        public AgentCell InteractionCell { get; set; }

        [DataMember(Name = "reachable", Order = 19, EmitDefaultValue = false)]
        public bool Reachable { get; set; }

        [DataMember(Name = "pathEndMode", Order = 20, EmitDefaultValue = false)]
        public string PathEndMode { get; set; }

        [DataMember(Name = "danger", Order = 21, EmitDefaultValue = false)]
        public string Danger { get; set; }

        [DataMember(Name = "mapId", Order = 22, EmitDefaultValue = false)]
        public string MapId { get; set; }

        [DataMember(Name = "searchMs", Order = 23, EmitDefaultValue = false)]
        public long SearchMs { get; set; }

        [DataMember(Name = "spawnMs", Order = 24, EmitDefaultValue = false)]
        public long SpawnMs { get; set; }

        [DataMember(Name = "reachabilityMs", Order = 25, EmitDefaultValue = false)]
        public long ReachabilityMs { get; set; }

        [DataMember(Name = "fixtureMs", Order = 26, EmitDefaultValue = false)]
        public long FixtureMs { get; set; }

        [DataMember(Name = "environmentId", Order = 27, EmitDefaultValue = false)]
        public string EnvironmentId { get; set; }

        [DataMember(Name = "gameEpochId", Order = 28, EmitDefaultValue = false)]
        public string GameEpochId { get; set; }

        [DataMember(Name = "worldId", Order = 29, EmitDefaultValue = false)]
        public string WorldId { get; set; }

        [DataMember(Name = "ownershipScope", Order = 30, EmitDefaultValue = false)]
        public string OwnershipScope { get; set; }

        [DataMember(Name = "state", Order = 31, EmitDefaultValue = false)]
        public string State { get; set; }

        [DataMember(Name = "destroyed", Order = 32, EmitDefaultValue = false)]
        public bool Destroyed { get; set; }

        [DataMember(Name = "verifiedAbsent", Order = 33, EmitDefaultValue = false)]
        public bool VerifiedAbsent { get; set; }

        [DataMember(Name = "discardedStaleCount", Order = 34, EmitDefaultValue = false)]
        public int DiscardedStaleCount { get; set; }

        [DataMember(Name = "pocketMaps", Order = 35, EmitDefaultValue = false)]
        public PocketMapDescriptor[] PocketMaps { get; set; }

        [DataMember(Name = "currentEpoch", Order = 36, EmitDefaultValue = false)]
        public GameEpochDescriptor CurrentEpoch { get; set; }

        [DataMember(Name = "pocketMapCreateMs", Order = 37, EmitDefaultValue = false)]
        public long PocketMapCreateMs { get; set; }

        [DataMember(Name = "pocketMapDestroyMs", Order = 38, EmitDefaultValue = false)]
        public long PocketMapDestroyMs { get; set; }

        [DataMember(Name = "freshGameCreateMs", Order = 39, EmitDefaultValue = false)]
        public long FreshGameCreateMs { get; set; }

        [DataMember(Name = "worldGenerateMs", Order = 40, EmitDefaultValue = false)]
        public long WorldGenerateMs { get; set; }

        [DataMember(Name = "gameReadyMs", Order = 41, EmitDefaultValue = false)]
        public long GameReadyMs { get; set; }

        [DataMember(Name = "totalIsolationMs", Order = 42, EmitDefaultValue = false)]
        public long TotalIsolationMs { get; set; }

        [DataMember(Name = "sentinelValue", Order = 43, EmitDefaultValue = false)]
        public string SentinelValue { get; set; }

        [DataMember(Name = "pidUnchanged", Order = 44, EmitDefaultValue = false)]
        public bool PidUnchanged { get; set; }

        [DataMember(Name = "runtimeTainted", Order = 45, EmitDefaultValue = false)]
        public bool RuntimeTainted { get; set; }

        [DataMember(Name = "runId", Order = 46, EmitDefaultValue = false)]
        public string RunId { get; set; }

        [DataMember(Name = "caseId", Order = 47, EmitDefaultValue = false)]
        public string CaseId { get; set; }

        [DataMember(Name = "attemptId", Order = 48, EmitDefaultValue = false)]
        public string AttemptId { get; set; }

        [DataMember(Name = "cleanupAuthority", Order = 49, EmitDefaultValue = false)]
        public string CleanupAuthority { get; set; }

        [DataMember(Name = "alreadyGoneByGameDiscard", Order = 50, EmitDefaultValue = false)]
        public bool AlreadyGoneByGameDiscard { get; set; }

        [DataMember(Name = "mapExists", Order = 51, EmitDefaultValue = false)]
        public bool MapExists { get; set; }

        [DataMember(Name = "factionName", Order = 52, EmitDefaultValue = false)]
        public string FactionName { get; set; }

        [DataMember(Name = "sessionTokenHash", Order = 53, EmitDefaultValue = false)]
        public string SessionTokenHash { get; set; }

        [DataMember(Name = "requiresFreshProcess", Order = 54, EmitDefaultValue = false)]
        public bool RequiresFreshProcess { get; set; }

        [DataMember(Name = "paused", Order = 55, EmitDefaultValue = false)]
        public bool Paused { get; set; }

        [DataMember(Name = "shutdownRequested", Order = 56, EmitDefaultValue = false)]
        public bool ShutdownRequested { get; set; }

        [DataMember(Name = "applicationRunInBackground", Order = 57, EmitDefaultValue = false)]
        public bool ApplicationRunInBackground { get; set; }

        [DataMember(Name = "screenWidth", Order = 58, EmitDefaultValue = false)]
        public int ScreenWidth { get; set; }

        [DataMember(Name = "screenHeight", Order = 59, EmitDefaultValue = false)]
        public int ScreenHeight { get; set; }

        [DataMember(Name = "screenFullScreen", Order = 60, EmitDefaultValue = false)]
        public bool ScreenFullScreen { get; set; }

        [DataMember(Name = "contextLeaseId", Order = 61, EmitDefaultValue = false)]
        public string ContextLeaseId { get; set; }

        [DataMember(Name = "restoreVerified", Order = 62, EmitDefaultValue = false)]
        public bool RestoreVerified { get; set; }

        [DataMember(Name = "mapContext", Order = 63, EmitDefaultValue = false)]
        public MapContextDescriptor MapContext { get; set; }

        [DataMember(Name = "activeMapContext", Order = 64, EmitDefaultValue = false)]
        public MapContextDescriptor ActiveMapContext { get; set; }

        [DataMember(Name = "currentMapId", Order = 65, EmitDefaultValue = false)]
        public string CurrentMapId { get; set; }

        [DataMember(Name = "previousMapId", Order = 66, EmitDefaultValue = false)]
        public string PreviousMapId { get; set; }

        [DataMember(Name = "developerActions", Order = 67, EmitDefaultValue = false)]
        public DeveloperActionDescriptor[] DeveloperActions { get; set; }

        [DataMember(Name = "developerAction", Order = 68, EmitDefaultValue = false)]
        public DeveloperActionDescriptor DeveloperAction { get; set; }

        [DataMember(Name = "developerExecute", Order = 69, EmitDefaultValue = false)]
        public DeveloperExecuteResult DeveloperExecute { get; set; }

        [DataMember(Name = "devModeEnabled", Order = 70, EmitDefaultValue = false)]
        public bool DevModeEnabled { get; set; }

        [DataMember(Name = "matchCount", Order = 71, EmitDefaultValue = false)]
        public int MatchCount { get; set; }

        [DataMember(Name = "truncated", Order = 72, EmitDefaultValue = false)]
        public bool Truncated { get; set; }
    }

    [DataContract]
    internal sealed class PocketMapDescriptor
    {
        [DataMember(Name = "environmentId", Order = 0)]
        public string EnvironmentId { get; set; }

        [DataMember(Name = "mapId", Order = 1)]
        public string MapId { get; set; }

        [DataMember(Name = "sessionId", Order = 2)]
        public string SessionId { get; set; }

        [DataMember(Name = "gameEpochId", Order = 3, EmitDefaultValue = false)]
        public string GameEpochId { get; set; }

        [DataMember(Name = "caseId", Order = 4, EmitDefaultValue = false)]
        public string CaseId { get; set; }

        [DataMember(Name = "state", Order = 5)]
        public string State { get; set; }

        [DataMember(Name = "createdAt", Order = 6)]
        public string CreatedAt { get; set; }

        [DataMember(Name = "mapSize", Order = 7, EmitDefaultValue = false)]
        public string MapSize { get; set; }

        [DataMember(Name = "runId", Order = 8, EmitDefaultValue = false)]
        public string RunId { get; set; }

        [DataMember(Name = "attemptId", Order = 9, EmitDefaultValue = false)]
        public string AttemptId { get; set; }

        [DataMember(Name = "cleanupAuthority", Order = 10, EmitDefaultValue = false)]
        public string CleanupAuthority { get; set; }

        [DataMember(Name = "mapExists", Order = 11, EmitDefaultValue = false)]
        public bool MapExists { get; set; }
    }

    [DataContract]
    internal sealed class GameEpochDescriptor
    {
        [DataMember(Name = "gameEpochId", Order = 0)]
        public string GameEpochId { get; set; }

        [DataMember(Name = "createdAt", Order = 1)]
        public string CreatedAt { get; set; }

        [DataMember(Name = "sessionId", Order = 2)]
        public string SessionId { get; set; }

        [DataMember(Name = "state", Order = 3)]
        public string State { get; set; }

        [DataMember(Name = "worldId", Order = 4, EmitDefaultValue = false)]
        public string WorldId { get; set; }

        [DataMember(Name = "currentMapId", Order = 5, EmitDefaultValue = false)]
        public string CurrentMapId { get; set; }

        [DataMember(Name = "sentinelValue", Order = 6, EmitDefaultValue = false)]
        public string SentinelValue { get; set; }
    }

    [DataContract]
    internal sealed class MapContextDescriptor
    {
        [DataMember(Name = "contextLeaseId", Order = 0)]
        public string ContextLeaseId { get; set; }

        [DataMember(Name = "environmentId", Order = 1)]
        public string EnvironmentId { get; set; }

        [DataMember(Name = "activatedMapId", Order = 2)]
        public string ActivatedMapId { get; set; }

        [DataMember(Name = "previousMapId", Order = 3)]
        public string PreviousMapId { get; set; }

        [DataMember(Name = "sessionId", Order = 4)]
        public string SessionId { get; set; }

        [DataMember(Name = "gameEpochId", Order = 5, EmitDefaultValue = false)]
        public string GameEpochId { get; set; }

        [DataMember(Name = "runId", Order = 6, EmitDefaultValue = false)]
        public string RunId { get; set; }

        [DataMember(Name = "caseId", Order = 7, EmitDefaultValue = false)]
        public string CaseId { get; set; }

        [DataMember(Name = "attemptId", Order = 8, EmitDefaultValue = false)]
        public string AttemptId { get; set; }

        [DataMember(Name = "state", Order = 9)]
        public string State { get; set; }

        [DataMember(Name = "restoreVerified", Order = 10, EmitDefaultValue = false)]
        public bool RestoreVerified { get; set; }

        [DataMember(Name = "activatedAtUtc", Order = 11, EmitDefaultValue = false)]
        public string ActivatedAtUtc { get; set; }

        [DataMember(Name = "restoredAtUtc", Order = 12, EmitDefaultValue = false)]
        public string RestoredAtUtc { get; set; }

        [DataMember(Name = "failureReason", Order = 13, EmitDefaultValue = false)]
        public string FailureReason { get; set; }
    }

    [DataContract]
    internal sealed class DeveloperActionDescriptor
    {
        [DataMember(Name = "actionId", Order = 0)]
        public string ActionId { get; set; }

        [DataMember(Name = "path", Order = 1)]
        public string Path { get; set; }

        [DataMember(Name = "label", Order = 2, EmitDefaultValue = false)]
        public string Label { get; set; }

        [DataMember(Name = "category", Order = 3, EmitDefaultValue = false)]
        public string Category { get; set; }

        [DataMember(Name = "actionType", Order = 4)]
        public string ActionType { get; set; }

        [DataMember(Name = "executionKind", Order = 5)]
        public string ExecutionKind { get; set; }

        [DataMember(Name = "targetKind", Order = 6, EmitDefaultValue = false)]
        public string TargetKind { get; set; }

        [DataMember(Name = "supported", Order = 7)]
        public bool Supported { get; set; }

        [DataMember(Name = "supportedReason", Order = 8, EmitDefaultValue = false)]
        public string SupportedReason { get; set; }

        [DataMember(Name = "availableNow", Order = 9)]
        public bool AvailableNow { get; set; }

        [DataMember(Name = "unavailableReason", Order = 10, EmitDefaultValue = false)]
        public string UnavailableReason { get; set; }

        [DataMember(Name = "visibleNow", Order = 11)]
        public bool VisibleNow { get; set; }

        [DataMember(Name = "hasChildren", Order = 12)]
        public bool HasChildren { get; set; }
    }

    [DataContract]
    internal sealed class DeveloperExecuteResult
    {
        [DataMember(Name = "actionId", Order = 0)]
        public string ActionId { get; set; }

        [DataMember(Name = "path", Order = 1)]
        public string Path { get; set; }

        [DataMember(Name = "executionKind", Order = 2)]
        public string ExecutionKind { get; set; }

        [DataMember(Name = "delegateInvoked", Order = 3)]
        public bool DelegateInvoked { get; set; }

        [DataMember(Name = "delegateReturned", Order = 4)]
        public bool DelegateReturned { get; set; }

        [DataMember(Name = "mutationScope", Order = 5, EmitDefaultValue = false)]
        public string MutationScope { get; set; }

        [DataMember(Name = "contextValidated", Order = 6, EmitDefaultValue = false)]
        public bool ContextValidated { get; set; }

        [DataMember(Name = "overrideRestored", Order = 7)]
        public bool OverrideRestored { get; set; }

        [DataMember(Name = "overrideRestoreVerified", Order = 8)]
        public bool OverrideRestoreVerified { get; set; }

        [DataMember(Name = "targetKind", Order = 9, EmitDefaultValue = false)]
        public string TargetKind { get; set; }

        [DataMember(Name = "pawnId", Order = 10, EmitDefaultValue = false)]
        public string PawnId { get; set; }

        [DataMember(Name = "thingId", Order = 11, EmitDefaultValue = false)]
        public string ThingId { get; set; }

        [DataMember(Name = "cell", Order = 12, EmitDefaultValue = false)]
        public AgentCell Cell { get; set; }

        [DataMember(Name = "mapId", Order = 13, EmitDefaultValue = false)]
        public string MapId { get; set; }

        [DataMember(Name = "gameEpochId", Order = 14, EmitDefaultValue = false)]
        public string GameEpochId { get; set; }

        [DataMember(Name = "environmentId", Order = 15, EmitDefaultValue = false)]
        public string EnvironmentId { get; set; }

        [DataMember(Name = "contextLeaseId", Order = 16, EmitDefaultValue = false)]
        public string ContextLeaseId { get; set; }

        [DataMember(Name = "runId", Order = 17, EmitDefaultValue = false)]
        public string RunId { get; set; }

        [DataMember(Name = "caseId", Order = 18, EmitDefaultValue = false)]
        public string CaseId { get; set; }

        [DataMember(Name = "attemptId", Order = 19, EmitDefaultValue = false)]
        public string AttemptId { get; set; }
    }

    [DataContract]
    internal sealed class AgentCell
    {
        [DataMember(Name = "x", Order = 0)]
        public int X { get; set; }

        [DataMember(Name = "z", Order = 1)]
        public int Z { get; set; }
    }
}
