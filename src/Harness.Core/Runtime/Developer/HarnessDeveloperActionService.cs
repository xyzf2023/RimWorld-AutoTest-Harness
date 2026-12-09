using System;
using System.Collections.Generic;
using LudeonTK;
using RimWorldAutoTestHarness.Runtime.Environment;
using Verse;

namespace RimWorldAutoTestHarness.Runtime.Developer
{
    /// <summary>开发者动作路径或标识的重新解析结果。</summary>
    public sealed class HarnessDeveloperResolveResult
    {
        /// <summary>本次解析或执行是否成功。</summary>
        public bool Success;
        /// <summary>机器可读的拒绝或错误代码。</summary>
        public string ErrorCode;
        /// <summary>失败原因或结果的说明文本。</summary>
        public string Message;
        /// <summary>本次查找得到的原版动作节点；不可缓存为后续执行授权。</summary>
        public DebugActionNode Node;
        /// <summary>原版动作节点的完整路径。</summary>
        public string Path;
        /// <summary>从实际节点计算的执行类别。</summary>
        public HarnessDeveloperExecutionKind Kind;
    }

    /// <summary>开发者动作搜索中的一个候选节点及匹配分数。</summary>
    public sealed class HarnessDeveloperSearchEntry
    {
        /// <summary>本次查找得到的原版动作节点；不可缓存为后续执行授权。</summary>
        public DebugActionNode Node;
        /// <summary>原版动作节点的完整路径。</summary>
        public string Path;
        /// <summary>原版动作节点的显示标签。</summary>
        public string Label;
        /// <summary>动作所属的原版分类。</summary>
        public string Category;
        /// <summary>原版动作类型名称。</summary>
        public string ActionType;
        /// <summary>从实际节点计算的执行类别。</summary>
        public HarnessDeveloperExecutionKind Kind;
        /// <summary>候选动作与查询的匹配分数。</summary>
        public int Score;
    }

    /// <summary>有数量上限的开发者动作搜索结果。</summary>
    public sealed class HarnessDeveloperSearchResult
    {
        /// <summary>按匹配分数和路径排序的候选动作。</summary>
        public List<HarnessDeveloperSearchEntry> Matches = new List<HarnessDeveloperSearchEntry>();
        /// <summary>搜索过程中符合条件的候选总数。</summary>
        public int MatchCount;
        /// <summary>候选列表是否因数量或遍历上限而截断。</summary>
        public bool Truncated;
        /// <summary>机器可读的拒绝或错误代码。</summary>
        public string ErrorCode;
        /// <summary>失败原因或结果的说明文本。</summary>
        public string Message;
    }

    /// <summary>开发者动作执行结果，记录目标身份、委托调用和临时目标恢复证据。</summary>
    public sealed class HarnessDeveloperExecuteOutcome
    {
        /// <summary>本次解析或执行是否成功。</summary>
        public bool Success;
        /// <summary>机器可读的拒绝或错误代码。</summary>
        public string ErrorCode;
        /// <summary>失败原因或结果的说明文本。</summary>
        public string Message;
        /// <summary>执行是否使测试环境进入必须恢复的污染状态。</summary>
        public bool Tainted;
        /// <summary>本次请求的稳定动作标识。</summary>
        public string ActionId;
        /// <summary>原版动作节点的完整路径。</summary>
        public string Path;
        /// <summary>从实际节点计算的执行类别。</summary>
        public HarnessDeveloperExecutionKind Kind;
        /// <summary>是否已开始调用原版动作委托。</summary>
        public bool DelegateInvoked;
        /// <summary>原版动作委托是否正常返回。</summary>
        public bool DelegateReturned;
        /// <summary>本次动作允许修改的状态范围。</summary>
        public string MutationScope;
        /// <summary>执行前是否已验证地图上下文。</summary>
        public bool ContextValidated;
        /// <summary>临时鼠标目标覆盖是否已执行恢复。</summary>
        public bool OverrideRestored;
        /// <summary>是否已核实临时鼠标目标覆盖恢复正确。</summary>
        public bool OverrideRestoreVerified;
        /// <summary>本次动作使用的目标类别。</summary>
        public string TargetKind;
        /// <summary>角色目标的稳定标识。</summary>
        public string PawnId;
        /// <summary>物体目标的稳定标识。</summary>
        public string ThingId;
        /// <summary>地图格子目标；无格子目标时为空。</summary>
        public IntVec3? Cell;
        /// <summary>动作所属地图的稳定标识。</summary>
        public string MapId;
        /// <summary>动作所属游戏世代的标识。</summary>
        public string GameEpochId;
        /// <summary>一次性测试环境的标识。</summary>
        public string EnvironmentId;
        /// <summary>地图上下文租约的标识。</summary>
        public string ContextLeaseId;
        /// <summary>调用方提供的测试轮次标识。</summary>
        public string RunId;
        /// <summary>调用方提供的用例标识。</summary>
        public string CaseId;
        /// <summary>调用方提供的尝试标识。</summary>
        public string AttemptId;
    }

    /// <summary>在游戏主线程搜索、重新解析并执行原版开发者动作；调用方须保证主线程上下文。</summary>
    public static class HarnessDeveloperActionService
    {
        /// <summary>默认最多返回的搜索候选数。</summary>
        public const int DefaultSearchLimit = 25;
        /// <summary>允许返回的搜索候选数上限。</summary>
        public const int MaxSearchLimit = 100;
        /// <summary>搜索关键字的最大字符数。</summary>
        public const int MaxQueryLength = 128;
        /// <summary>单次搜索最多访问的节点数。</summary>
        public const int MaxTraversalNodes = 65536;
        /// <summary>动作图搜索的最大深度。</summary>
        public const int MaxDepth = 24;
        /// <summary>动作子节点预览的最大数量。</summary>
        public const int MaxChildrenPreview = 64;

        /// <summary>当前是否已启用 RimWorld 开发者模式。</summary>
        public static bool DevModeEnabled => Prefs.DevMode;

        /// <summary>通过原版入口确保开发者动作节点图已经初始化。</summary>
        public static void EnsureGraph()
        {
            Dialog_Debug.TrySetupNodeGraph();
        }

        /// <summary>按完整路径重新查找节点；任何路径片段不存在或存在歧义时拒绝。</summary>
        public static HarnessDeveloperResolveResult ResolveByPath(string path)
        {
            EnsureGraph();
            if (string.IsNullOrWhiteSpace(path) || path.Length > HarnessDeveloperActionIdentity.MaxPathLength)
            {
                return Fail("DeveloperActionNotFound", "A valid debug action path is required.");
            }

            string[] segments = path.Split('\\');
            DebugActionNode current = Dialog_Debug.rootNode;
            for (int i = 0; i < segments.Length; i++)
            {
                current.TrySetupChildren();
                current.TrySort();
                string segment = segments[i];
                DebugActionNode match = null;
                foreach (DebugActionNode child in current.children)
                {
                    if (child == null)
                    {
                        continue;
                    }

                    if (string.Equals(child.label, segment, StringComparison.Ordinal))
                    {
                        if (match != null)
                        {
                            return Fail("DeveloperActionAmbiguous",
                                "Debug action path segment '" + segment + "' matched more than one node at depth " + i +
                                "; refusing to guess. Path: " + path);
                        }

                        match = child;
                    }
                }

                if (match == null)
                {
                    return Fail("DeveloperActionNotFound",
                        "Debug action path segment '" + segment + "' was not found at depth " + i + ". Path: " + path);
                }

                current = match;
            }

            current.TrySetupChildren();
            current.TrySort();
            bool hasChildren = current.children != null && current.children.Count > 0;
            HarnessDeveloperExecutionKind kind = HarnessDeveloperActionPolicy.Classify(current, hasChildren);
            return new HarnessDeveloperResolveResult
            {
                Success = true,
                Node = current,
                Path = current.Path,
                Kind = kind
            };
        }

        /// <summary>解析标识、重新查找节点并重新计算标识，拒绝过期或不匹配的动作。</summary>
        public static HarnessDeveloperResolveResult ResolveByActionId(string actionId)
        {
            if (string.IsNullOrWhiteSpace(actionId) ||
                !HarnessDeveloperActionIdentity.TryParse(actionId, out string kindName, out string actionType, out string path))
            {
                return Fail("DeveloperActionInvalidId", "The actionId is not a valid da1 identity.");
            }

            HarnessDeveloperResolveResult resolved = ResolveByPath(path);
            if (!resolved.Success)
            {
                return resolved;
            }

            string computed = HarnessDeveloperActionIdentity.Compute(
                resolved.Path, resolved.Node.actionType.ToString(), resolved.Kind);
            if (!string.Equals(computed, actionId, StringComparison.Ordinal))
            {
                return Fail("DeveloperActionIdentityMismatch",
                    "Fresh graph resolve recomputed actionId '" + computed + "' which does not match the requested actionId '" +
                    actionId + "'; the graph drifted or the identity was fabricated. Fail closed.");
            }

            return resolved;
        }

        /// <summary>在有界节点图中搜索动作，按匹配分数和路径确定顺序。</summary>
        public static HarnessDeveloperSearchResult Search(string query, int limit, bool supportedOnly, string targetKind)
        {
            HarnessDeveloperSearchResult result = new HarnessDeveloperSearchResult();
            string normalizedQuery = (query ?? string.Empty).Trim();
            if (normalizedQuery.Length > MaxQueryLength)
            {
                result.ErrorCode = "DeveloperActionInvalidQuery";
                result.Message = "Query exceeds the " + MaxQueryLength + " character bound.";
                return result;
            }

            int effectiveLimit = limit <= 0 ? DefaultSearchLimit : Math.Min(limit, MaxSearchLimit);
            EnsureGraph();
            DebugActionNode root = Dialog_Debug.rootNode;
            if (root == null || root.children == null)
            {
                return result;
            }

            int visited = 0;
            bool truncated = false;
            foreach (DebugActionNode tabRoot in root.children)
            {
                if (tabRoot == null)
                {
                    continue;
                }

                EnumerateForSearch(tabRoot, 0, normalizedQuery, supportedOnly, targetKind, result.Matches, ref visited, ref truncated);
            }

            result.Truncated = truncated;
            result.MatchCount = result.Matches.Count;
            result.Matches.Sort(delegate (HarnessDeveloperSearchEntry a, HarnessDeveloperSearchEntry b)
            {
                int byScore = b.Score.CompareTo(a.Score);
                return byScore != 0 ? byScore : string.CompareOrdinal(a.Path, b.Path);
            });
            if (result.Matches.Count > effectiveLimit)
            {
                result.Matches.RemoveRange(effectiveLimit, result.Matches.Count - effectiveLimit);
            }

            return result;
        }

        /// <summary>检查动作当前是否可用；返回失败时同时给出拒绝原因。</summary>
        public static bool CheckAvailability(DebugActionNode node, HarnessDeveloperExecutionKind kind, out string reason)
        {
            if (!Prefs.DevMode)
            {
                reason = "RimWorld developer mode is disabled.";
                return false;
            }

            if (kind == HarnessDeveloperExecutionKind.BrowseOnly ||
                kind == HarnessDeveloperExecutionKind.WorldTarget ||
                kind == HarnessDeveloperExecutionKind.Unsupported)
            {
                reason = HarnessDeveloperActionPolicy.SupportedReason(kind);
                return false;
            }

            if (!node.VisibleNow)
            {
                reason = "The debug action is not visible in the current game state.";
                return false;
            }

            if (!node.ActiveNow)
            {
                reason = "The debug action is not active in the current rendering state.";
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>重新核验动作、目标与地图上下文后调用原版委托，并验证临时目标覆盖已恢复。</summary>
        public static HarnessDeveloperExecuteOutcome Execute(
            string sessionId,
            string actionId,
            string environmentId,
            string mapId,
            string contextLeaseId,
            string pawnId,
            int? x,
            int? z,
            string thingId,
            string runId,
            string caseId,
            string attemptId,
            bool injectOverrideRestoreFailure)
        {
            if (!Prefs.DevMode)
            {
                return FailOutcome("DeveloperModeDisabled", "RimWorld developer mode is disabled.");
            }

            HarnessDeveloperResolveResult resolved = ResolveByActionId(actionId);
            if (!resolved.Success)
            {
                return FailOutcome(resolved.ErrorCode, resolved.Message);
            }

            HarnessDeveloperExecutionKind kind = resolved.Kind;
            if (kind == HarnessDeveloperExecutionKind.BrowseOnly ||
                kind == HarnessDeveloperExecutionKind.WorldTarget ||
                kind == HarnessDeveloperExecutionKind.Unsupported)
            {
                return FailOutcome("DeveloperActionUnsupported", HarnessDeveloperActionPolicy.SupportedReason(kind));
            }

            if (!CheckAvailability(resolved.Node, kind, out string unavailableReason))
            {
                return FailOutcome("DeveloperActionUnavailable", unavailableReason);
            }

            bool requiresContext = kind == HarnessDeveloperExecutionKind.MapTarget ||
                                   kind == HarnessDeveloperExecutionKind.PawnTarget ||
                                   !string.IsNullOrWhiteSpace(environmentId) ||
                                   !string.IsNullOrWhiteSpace(mapId) ||
                                   !string.IsNullOrWhiteSpace(contextLeaseId);

            // mutationScope is a property of the action KIND, not of whether a
            // context lease was provided and validated: MapTarget/PawnTarget
            // delegates are bound to the activated map (mapDependent); a Direct
            // delegate may touch Game/World/global state regardless of any
            // context that was supplied, so it is always reported as
            // globalOrUnknown. Whether the B7A lease actually was validated is
            // reported separately through ContextValidated.
            string mutationScope;
            switch (kind)
            {
                case HarnessDeveloperExecutionKind.MapTarget:
                case HarnessDeveloperExecutionKind.PawnTarget:
                    mutationScope = "mapDependent";
                    break;
                default:
                    mutationScope = "globalOrUnknown";
                    break;
            }

            bool contextValidated = false;
            HarnessOwnedPocketMap record = null;
            Map activatedMap = null;
            HarnessMapContextLease lease = null;
            if (requiresContext)
            {
                if (string.IsNullOrWhiteSpace(environmentId) ||
                    string.IsNullOrWhiteSpace(mapId) ||
                    string.IsNullOrWhiteSpace(contextLeaseId))
                {
                    return FailOutcome("DeveloperActionContextRequired",
                        "Map/pawn-targeted execution requires environmentId, mapId and contextLeaseId of an active B7A Map Context lease.");
                }

                MapContextValidation validation = ValidateMapContext(
                    sessionId, environmentId, mapId, contextLeaseId, out record, out activatedMap, out lease);
                if (validation != MapContextValidation.Ok)
                {
                    switch (validation)
                    {
                        case MapContextValidation.NoActiveLease:
                            return FailOutcome("DeveloperActionContextRequired", "No active Map Context lease; map/pawn-targeted execution is refused.");
                        case MapContextValidation.OldEpoch:
                            return FailOutcome("DeveloperActionOldEpoch", "The Map Context lease belongs to an older Game epoch; fail closed.");
                        default:
                            return FailOutcome("DeveloperActionContextMismatch",
                                "The requested environment/map/lease does not match the active Map Context lease.");
                    }
                }

                contextValidated = true;
            }

            Pawn targetPawn = null;
            IntVec3? targetCell = null;
            string targetThingId = null;
            if (kind == HarnessDeveloperExecutionKind.PawnTarget)
            {
                if (string.IsNullOrWhiteSpace(pawnId))
                {
                    return FailOutcome("DeveloperActionTargetRequired", "Pawn-targeted execution requires pawnId.");
                }

                PawnTargetResolution pawnResolution = ResolvePawnOnMap(activatedMap, pawnId, out targetPawn);
                if (pawnResolution == PawnTargetResolution.NotFound)
                {
                    return FailOutcome("DeveloperActionTargetNotFound", "Pawn '" + pawnId + "' could not be fresh-resolved on the activated map.");
                }

                if (pawnResolution == PawnTargetResolution.WrongMap)
                {
                    return FailOutcome("DeveloperActionTargetWrongMap", "Pawn '" + pawnId + "' is not spawned on the activated map.");
                }
            }
            else if (kind == HarnessDeveloperExecutionKind.MapTarget)
            {
                if (!string.IsNullOrWhiteSpace(thingId) && (x.HasValue || z.HasValue))
                {
                    return FailOutcome("DeveloperActionTargetInvalid",
                        "Provide either thingId or both x and z, not both target forms.");
                }

                if (!string.IsNullOrWhiteSpace(thingId))
                {
                    ThingTargetResolution thingResolution = ResolveThingOnMap(activatedMap, thingId, out targetCell);
                    if (thingResolution == ThingTargetResolution.NotFound)
                    {
                        return FailOutcome("DeveloperActionTargetNotFound", "Thing '" + thingId + "' could not be fresh-resolved on the activated map.");
                    }

                    if (thingResolution == ThingTargetResolution.WrongMap)
                    {
                        return FailOutcome("DeveloperActionTargetWrongMap", "Thing '" + thingId + "' is not spawned on the activated map.");
                    }

                    targetThingId = thingId;
                }
                else
                {
                    if (!x.HasValue || !z.HasValue)
                    {
                        return FailOutcome("DeveloperActionTargetRequired", "Map-targeted execution requires thingId or both x and z.");
                    }

                    IntVec3 cell = new IntVec3(x.Value, 0, z.Value);
                    if (!cell.InBounds(activatedMap))
                    {
                        return FailOutcome("DeveloperActionTargetInvalid", "Cell (" + cell.x + ", " + cell.z + ") is out of bounds for the activated map.");
                    }

                    targetCell = cell;
                }
            }            HarnessDeveloperExecuteOutcome outcome = new HarnessDeveloperExecuteOutcome
            {
                ActionId = actionId,
                Path = resolved.Path,
                Kind = kind,
                MutationScope = mutationScope,
                ContextValidated = contextValidated,
                TargetKind = HarnessDeveloperActionPolicy.TargetKindOf(kind),
                PawnId = kind == HarnessDeveloperExecutionKind.PawnTarget ? pawnId : null,
                ThingId = targetThingId,
                Cell = targetCell,
                MapId = activatedMap == null ? null : "Map_" + activatedMap.uniqueID,
                GameEpochId = HarnessPocketMapService.CurrentGameEpochId(),
                EnvironmentId = record == null ? null : record.EnvironmentId,
                ContextLeaseId = lease == null ? null : lease.ContextLeaseId,
                RunId = runId,
                CaseId = caseId,
                AttemptId = attemptId
            };

            bool delegateInvoked = false;
            bool delegateReturned = false;
            bool overrideRestored = true;
            int overrideToken = 0;
            try
            {
                if (kind == HarnessDeveloperExecutionKind.MapTarget)
                {
                    overrideToken = HarnessDeveloperTargetOverride.Push(targetCell.Value, injectOverrideRestoreFailure);
                }

                delegateInvoked = true;
                if (kind == HarnessDeveloperExecutionKind.PawnTarget)
                {
                    resolved.Node.pawnAction.Invoke(targetPawn);
                }
                else
                {
                    resolved.Node.action.Invoke();
                }

                delegateReturned = true;
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] developer.execute_action delegate threw after invocation began:\n" + ex);
            }
            finally
            {
                if (kind == HarnessDeveloperExecutionKind.MapTarget)
                {
                    overrideRestored = HarnessDeveloperTargetOverride.PopAndVerify(overrideToken);
                }
            }

            outcome.DelegateInvoked = delegateInvoked;
            outcome.DelegateReturned = delegateReturned;

            if (!overrideRestored)
            {
                HarnessGameEpochService.MarkTainted(
                    "developer.execute_action target override could not be proven restored; the exact mouse-cell state is unknown. " +
                    "RequiresFreshProcess=true.");
                outcome.Success = false;
                outcome.ErrorCode = "DeveloperActionTargetOverrideFailed";
                outcome.Message = "The transient MapTarget cell override could not be proven restored; runtime tainted. RequiresFreshProcess=true.";
                outcome.Tainted = true;
                outcome.OverrideRestored = false;
                outcome.OverrideRestoreVerified = false;
                return outcome;
            }

            outcome.OverrideRestored = true;
            outcome.OverrideRestoreVerified = true;

            if (!delegateReturned)
            {
                HarnessGameEpochService.MarkTainted(
                    "developer.execute_action delegate invoked and threw; its global side effects cannot be proven bounded. RequiresFreshProcess=true.");
                outcome.Success = false;
                outcome.ErrorCode = "DeveloperActionInvocationFailed";
                outcome.Message = "The real DebugAction delegate was invoked but threw; runtime tainted. RequiresFreshProcess=true.";
                outcome.Tainted = true;
                return outcome;
            }

            string currentEpoch = HarnessPocketMapService.CurrentGameEpochId();
            if (requiresContext)
            {
                bool mapIntact = Current.Game != null &&
                    Current.Game.CurrentMap != null &&
                    ReferenceEquals(Current.Game.CurrentMap, activatedMap) &&
                    string.Equals("Map_" + Current.Game.CurrentMap.uniqueID, mapId, StringComparison.Ordinal);
                bool epochIntact = string.Equals(currentEpoch, outcome.GameEpochId, StringComparison.Ordinal) &&
                    string.Equals(currentEpoch, lease.GameEpochId, StringComparison.Ordinal);
                if (!mapIntact || !epochIntact)
                {
                    HarnessGameEpochService.MarkTainted(
                        "developer.execute_action post-execution invariants failed (CurrentMap/epoch drift); result uncertain. RequiresFreshProcess=true.");
                    outcome.Success = false;
                    outcome.ErrorCode = "DeveloperActionResultUncertain";
                    outcome.Message = "Post-execution invariants could not be proven; runtime tainted. RequiresFreshProcess=true.";
                    outcome.Tainted = true;
                    return outcome;
                }
            }
            else
            {
                if (!string.Equals(currentEpoch, outcome.GameEpochId, StringComparison.Ordinal))
                {
                    HarnessGameEpochService.MarkTainted(
                        "developer.execute_action direct execution changed the Game epoch; result uncertain. RequiresFreshProcess=true.");
                    outcome.Success = false;
                    outcome.ErrorCode = "DeveloperActionResultUncertain";
                    outcome.Message = "Post-execution epoch invariant failed; runtime tainted. RequiresFreshProcess=true.";
                    outcome.Tainted = true;
                    return outcome;
                }
            }

            outcome.Success = true;
            return outcome;
        }        private enum MapContextValidation
        {
            Ok,
            NoActiveLease,
            OldEpoch,
            Mismatch
        }

        private static MapContextValidation ValidateMapContext(
            string sessionId,
            string environmentId,
            string mapId,
            string contextLeaseId,
            out HarnessOwnedPocketMap record,
            out Map activatedMap,
            out HarnessMapContextLease lease)
        {
            record = null;
            activatedMap = null;
            lease = null;

            HarnessMapContextLease active = HarnessMapContextService.CurrentActiveLease();
            if (active == null || active.State != HarnessMapContextState.Active)
            {
                return MapContextValidation.NoActiveLease;
            }

            if (!string.Equals(active.GameEpochId, HarnessPocketMapService.CurrentGameEpochId(), StringComparison.Ordinal))
            {
                return MapContextValidation.OldEpoch;
            }

            if (!string.Equals(active.ContextLeaseId, contextLeaseId, StringComparison.Ordinal) ||
                !string.Equals(active.EnvironmentId, environmentId, StringComparison.Ordinal) ||
                !string.Equals(active.ActivatedMapId, mapId, StringComparison.Ordinal))
            {
                return MapContextValidation.Mismatch;
            }

            if (!string.Equals(active.SessionId, sessionId, StringComparison.Ordinal))
            {
                return MapContextValidation.Mismatch;
            }

            try
            {
                record = HarnessPocketMapService.Resolve(environmentId);
                activatedMap = HarnessPocketMapService.ResolveMapOrFail(environmentId, mapId);
            }
            catch (Exception ex)
            {
                if (ex.Message.IndexOf("Game epoch", StringComparison.Ordinal) >= 0)
                {
                    return MapContextValidation.OldEpoch;
                }

                return MapContextValidation.Mismatch;
            }

            if (record == null || record.State != HarnessPocketMapState.Active)
            {
                return MapContextValidation.Mismatch;
            }

            Map current = Current.Game == null ? null : Current.Game.CurrentMap;
            if (current == null ||
                !ReferenceEquals(current, activatedMap) ||
                !string.Equals("Map_" + current.uniqueID, mapId, StringComparison.Ordinal))
            {
                return MapContextValidation.Mismatch;
            }

            lease = active;
            return MapContextValidation.Ok;
        }

        private enum PawnTargetResolution
        {
            Ok,
            NotFound,
            WrongMap
        }

        private static PawnTargetResolution ResolvePawnOnMap(Map map, string pawnId, out Pawn match)
        {
            match = null;
            int matches = 0;
            if (map != null && map.mapPawns != null)
            {
                foreach (Pawn candidate in map.mapPawns.AllPawnsSpawned)
                {
                    if (candidate != null && string.Equals(candidate.GetUniqueLoadID(), pawnId, StringComparison.Ordinal))
                    {
                        matches++;
                        match = candidate;
                    }
                }
            }

            if (matches == 0)
            {
                return PawnTargetResolution.NotFound;
            }

            if (matches > 1 || match == null || !match.Spawned || match.Map != map)
            {
                return PawnTargetResolution.WrongMap;
            }

            return PawnTargetResolution.Ok;
        }

        private enum ThingTargetResolution
        {
            Ok,
            NotFound,
            WrongMap
        }

        private static ThingTargetResolution ResolveThingOnMap(Map map, string thingId, out IntVec3? cell)
        {
            cell = null;
            Thing match = null;
            int matches = 0;
            if (map != null && map.listerThings != null)
            {
                foreach (Thing candidate in map.listerThings.AllThings)
                {
                    if (candidate != null && string.Equals(candidate.GetUniqueLoadID(), thingId, StringComparison.Ordinal))
                    {
                        matches++;
                        match = candidate;
                    }
                }
            }

            if (matches == 0)
            {
                return ThingTargetResolution.NotFound;
            }

            if (matches > 1 || match == null || !match.Spawned || match.Map != map || !match.Position.InBounds(map))
            {
                return ThingTargetResolution.WrongMap;
            }

            cell = match.Position;
            return ThingTargetResolution.Ok;
        }        private static void EnumerateForSearch(
            DebugActionNode node,
            int depth,
            string query,
            bool supportedOnly,
            string targetKind,
            List<HarnessDeveloperSearchEntry> matches,
            ref int visited,
            ref bool truncated)
        {
            if (visited >= MaxTraversalNodes)
            {
                truncated = true;
                return;
            }

            if (depth > MaxDepth)
            {
                truncated = true;
                return;
            }

            visited++;
            node.TrySetupChildren();
            node.TrySort();
            bool hasChildren = node.children != null && node.children.Count > 0;
            HarnessDeveloperExecutionKind kind = HarnessDeveloperActionPolicy.Classify(node, hasChildren);

            // Filters decide whether THIS node enters the result set; they
            // never decide whether children are traversed. A browse/category
            // parent that fails the filter must still expose its descendants,
            // otherwise supportedOnly/targetKind would silently cut off whole
            // subtrees (e.g. every leaf under the "Actions" tab root).
            bool filterPasses = true;
            if (supportedOnly)
            {
                bool supported = kind == HarnessDeveloperExecutionKind.Direct ||
                                 kind == HarnessDeveloperExecutionKind.PawnTarget ||
                                 kind == HarnessDeveloperExecutionKind.MapTarget;
                filterPasses = filterPasses && supported;
            }

            if (!string.IsNullOrWhiteSpace(targetKind))
            {
                filterPasses = filterPasses &&
                    string.Equals(
                        HarnessDeveloperActionPolicy.TargetKindOf(kind),
                        targetKind,
                        StringComparison.OrdinalIgnoreCase);
            }

            bool hasFilter = supportedOnly || !string.IsNullOrWhiteSpace(targetKind);
            bool queryEmpty = string.IsNullOrWhiteSpace(query);
            string path = node.Path;
            string label = node.LabelNow;
            string category = node.category;
            string actionType = node.actionType.ToString();
            int score = Score(path, label, category, actionType, kind.ToString(), query);

            if (queryEmpty)
            {
                // Empty query:
                //  - no filters: bounded browse of the tab roots only;
                //  - filters present: bounded filtered results from any depth,
                //    proving that filters traverse into descendants instead of
                //    returning empty because the tab root fails the filter.
                if (depth == 0 || hasFilter)
                {
                    if (filterPasses)
                    {
                        matches.Add(new HarnessDeveloperSearchEntry
                        {
                            Node = node,
                            Path = path,
                            Label = label,
                            Category = category,
                            ActionType = actionType,
                            Kind = kind,
                            Score = 0
                        });
                    }
                }
            }
            else if (score > 0 && filterPasses)
            {
                matches.Add(new HarnessDeveloperSearchEntry
                {
                    Node = node,
                    Path = path,
                    Label = label,
                    Category = category,
                    ActionType = actionType,
                    Kind = kind,
                    Score = score
                });
            }

            if (hasChildren && !(queryEmpty && !hasFilter))
            {
                foreach (DebugActionNode child in node.children)
                {
                    if (child == null)
                    {
                        continue;
                    }

                    EnumerateForSearch(child, depth + 1, query, supportedOnly, targetKind, matches, ref visited, ref truncated);
                }
            }
        }

        private static int Score(string path, string label, string category, string actionType, string kindName, string query)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return 0;
            }

            int score = 0;
            if (!string.IsNullOrEmpty(path))
            {
                if (string.Equals(path, query, StringComparison.OrdinalIgnoreCase))
                {
                    score += 1000;
                }
                else if (path.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    score += 400;
                }
            }

            if (!string.IsNullOrEmpty(label))
            {
                if (string.Equals(label, query, StringComparison.OrdinalIgnoreCase))
                {
                    score += 900;
                }
                else if (label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    score += 350;
                }
            }

            if (!string.IsNullOrEmpty(category) && category.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                score += 200;
            }

            if (!string.IsNullOrEmpty(actionType) && string.Equals(actionType, query, StringComparison.OrdinalIgnoreCase))
            {
                score += 150;
            }

            if (!string.IsNullOrEmpty(kindName) && string.Equals(kindName, query, StringComparison.OrdinalIgnoreCase))
            {
                score += 120;
            }

            return score;
        }

        private static HarnessDeveloperResolveResult Fail(string code, string message)
        {
            return new HarnessDeveloperResolveResult
            {
                Success = false,
                ErrorCode = code,
                Message = message
            };
        }

        private static HarnessDeveloperExecuteOutcome FailOutcome(string code, string message)
        {
            return new HarnessDeveloperExecuteOutcome
            {
                Success = false,
                ErrorCode = code,
                Message = message
            };
        }
    }
}