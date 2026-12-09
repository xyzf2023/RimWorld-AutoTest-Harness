using System;
using System.Collections.Generic;
using LudeonTK;
using RimWorldAutoTestHarness.Runtime.Environment;
using RimWorldAutoTestHarness.Runtime.RuntimeAgent;
using RimWorldAutoTestHarness.Tools.DeveloperActions;
using Verse;

namespace RimWorldAutoTestHarness.Runtime.Developer
{
    /// <summary>
    /// Agent command implementations for the Generic DeveloperAction Engine.
    /// All entry points run on the RimWorld main thread through the Runtime
    /// Agent dispatcher. Search and get are pure read-only graph discovery;
    /// execute is the only mutation and is fail-closed on identity,
    /// availability, Map Context and target provenance.
    /// </summary>
    internal static class HarnessDeveloperActionCommand
    {
        public static AgentResponse SearchActions(AgentRequest request)
        {
            try
            {
                if (!Prefs.DevMode)
                {
                    return Error(request, "DeveloperModeDisabled",
                        "RimWorld developer mode is disabled; developer action discovery is refused.", "developer");
                }

                string query = request.Args == null ? null : request.Args.Query;
                int limit = request.Args == null ? 0 : request.Args.Limit;
                bool supportedOnly = request.Args != null && request.Args.SupportedOnly;
                string targetKind = request.Args == null ? null : request.Args.TargetKind;
                if (!string.IsNullOrWhiteSpace(targetKind) &&
                    !string.Equals(targetKind, "direct", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(targetKind, "pawn", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(targetKind, "map", StringComparison.OrdinalIgnoreCase))
                {
                    return Error(request, "DeveloperActionInvalidTargetKind",
                        "targetKind must be direct, pawn or map.", "developer");
                }

                HarnessDeveloperSearchResult search = HarnessDeveloperActionService.Search(query, limit, supportedOnly, targetKind);
                if (!string.IsNullOrWhiteSpace(search.ErrorCode))
                {
                    return Error(request, search.ErrorCode, search.Message, "developer");
                }

                List<DeveloperActionDescriptor> descriptors = new List<DeveloperActionDescriptor>();
                foreach (HarnessDeveloperSearchEntry entry in search.Matches)
                {
                    descriptors.Add(BuildDescriptor(entry.Node, entry.Kind));
                }

                AgentResult result = new AgentResult
                {
                    DevModeEnabled = HarnessDeveloperActionService.DevModeEnabled,
                    DeveloperActions = descriptors.ToArray(),
                    MatchCount = search.MatchCount,
                    Truncated = search.Truncated
                };
                return Ok(request, result);
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] developer.search_actions failed:\n" + ex);
                return Error(request, "DeveloperSearchFailed", ex.ToString(), "developer");
            }
        }

        public static AgentResponse GetAction(AgentRequest request)
        {
            try
            {
                if (!Prefs.DevMode)
                {
                    return Error(request, "DeveloperModeDisabled",
                        "RimWorld developer mode is disabled; developer action discovery is refused.", "developer");
                }

                if (request.Args == null || string.IsNullOrWhiteSpace(request.Args.ActionId))
                {
                    return Error(request, "DeveloperActionInvalidId", "developer.get_action requires an actionId.", "developer");
                }

                HarnessDeveloperResolveResult resolved = HarnessDeveloperActionService.ResolveByActionId(request.Args.ActionId);
                if (!resolved.Success)
                {
                    return Error(request, resolved.ErrorCode, resolved.Message, "developer");
                }

                string diagnosticPath = request.Args.Path;
                if (!string.IsNullOrWhiteSpace(diagnosticPath) &&
                    !string.Equals(diagnosticPath, resolved.Path, StringComparison.Ordinal))
                {
                    return Error(request, "DeveloperActionIdentityMismatch",
                        "The optional diagnostic path '" + diagnosticPath + "' disagrees with the actionId's resolved path '" +
                        resolved.Path + "'; fail closed on diagnosis.", "developer");
                }

                List<DeveloperActionDescriptor> children = new List<DeveloperActionDescriptor>();
                if (resolved.Node.children != null)
                {
                    int preview = Math.Min(resolved.Node.children.Count, HarnessDeveloperActionService.MaxChildrenPreview);
                    for (int i = 0; i < preview; i++)
                    {
                        DebugActionNode child = resolved.Node.children[i];
                        if (child == null)
                        {
                            continue;
                        }

                        child.TrySetupChildren();
                        child.TrySort();
                        bool childHasChildren = child.children != null && child.children.Count > 0;
                        HarnessDeveloperExecutionKind childKind = HarnessDeveloperActionPolicy.Classify(child, childHasChildren);
                        children.Add(BuildDescriptor(child, childKind));
                    }
                }

                AgentResult result = new AgentResult
                {
                    DevModeEnabled = HarnessDeveloperActionService.DevModeEnabled,
                    DeveloperAction = BuildDescriptor(resolved.Node, resolved.Kind),
                    DeveloperActions = children.ToArray(),
                    MatchCount = children.Count
                };
                return Ok(request, result);
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] developer.get_action failed:\n" + ex);
                return Error(request, "DeveloperGetFailed", ex.ToString(), "developer");
            }
        }        public static AgentResponse ExecuteAction(AgentRequest request)
        {
            try
            {
                if (!Prefs.DevMode)
                {
                    return Error(request, "DeveloperModeDisabled",
                        "RimWorld developer mode is disabled; developer action execution is refused.", "developer");
                }

                if (request.Args == null || string.IsNullOrWhiteSpace(request.Args.ActionId))
                {
                    return Error(request, "DeveloperActionInvalidId", "developer.execute_action requires an actionId.", "developer");
                }

                if (!HarnessDeveloperActionIdentity.TryParse(request.Args.ActionId, out _, out _, out string path))
                    return Error(request, "DeveloperActionInvalidId", "The actionId is not a valid da1 identity.", "developer");

                DeveloperActionPolicy policy;
                try
                {
                    policy = DeveloperActionPolicyLoader.Load("Core");
                }
                catch (Exception ex)
                {
                    return Error(request, "PolicyInvalid", ex.GetType().Name + ": " + ex.Message, "developer");
                }

                if (!policy.Allows(path))
                    return Error(request, "PolicyDenied", "Developer action path is not allowlisted by policy 'Core'.", "developer");

                HarnessDeveloperExecuteOutcome outcome = HarnessDeveloperActionService.Execute(
                    request.SessionId,
                    request.Args.ActionId,
                    request.Args.EnvironmentId,
                    request.Args.MapId,
                    request.Args.ContextLeaseId,
                    request.Args.PawnId,
                    request.Args.X,
                    request.Args.Z,
                    request.Args.ThingId,
                    request.Args.RunId,
                    request.Args.CaseId,
                    request.Args.AttemptId,
                    request.Args.InjectDeveloperTargetOverrideRestoreFailure);

                if (!outcome.Success)
                {
                    AgentResponse failure = Error(request, outcome.ErrorCode, outcome.Message, "developer");
                    failure.Result = new AgentResult
                    {
                        DevModeEnabled = HarnessDeveloperActionService.DevModeEnabled,
                        DeveloperExecute = BuildExecuteResult(outcome),
                        RuntimeTainted = outcome.Tainted || HarnessGameEpochService.IsTainted,
                        RequiresFreshProcess = HarnessGameEpochService.IsTainted
                    };
                    return failure;
                }

                AgentResult result = new AgentResult
                {
                    DevModeEnabled = HarnessDeveloperActionService.DevModeEnabled,
                    DeveloperExecute = BuildExecuteResult(outcome),
                    RuntimeTainted = HarnessGameEpochService.IsTainted,
                    GameEpochId = outcome.GameEpochId,
                    EnvironmentId = outcome.EnvironmentId,
                    MapId = outcome.MapId,
                    ContextLeaseId = outcome.ContextLeaseId,
                    RunId = outcome.RunId,
                    CaseId = outcome.CaseId,
                    AttemptId = outcome.AttemptId,
                    ThingId = outcome.PawnId ?? outcome.ThingId,
                    Position = outcome.Cell.HasValue ? new AgentCell { X = outcome.Cell.Value.x, Z = outcome.Cell.Value.z } : null
                };
                return Ok(request, result);
            }
            catch (Exception ex)
            {
                Log.Error("[RimWorldAutoTestHarness] developer.execute_action failed:\n" + ex);
                return Error(request, "DeveloperExecuteFailed", ex.ToString(), "developer");
            }
        }

        private static DeveloperActionDescriptor BuildDescriptor(DebugActionNode node, HarnessDeveloperExecutionKind kind)
        {
            bool hasChildren = node.children != null && node.children.Count > 0;
            bool supported = kind == HarnessDeveloperExecutionKind.Direct ||
                             kind == HarnessDeveloperExecutionKind.PawnTarget ||
                             kind == HarnessDeveloperExecutionKind.MapTarget;
            bool availableNow = HarnessDeveloperActionService.CheckAvailability(node, kind, out string reason);
            return new DeveloperActionDescriptor
            {
                ActionId = HarnessDeveloperActionIdentity.Compute(node.Path, node.actionType.ToString(), kind),
                Path = node.Path,
                Label = node.LabelNow,
                Category = node.category,
                ActionType = node.actionType.ToString(),
                ExecutionKind = kind.ToString(),
                TargetKind = HarnessDeveloperActionPolicy.TargetKindOf(kind),
                Supported = supported,
                SupportedReason = supported ? null : HarnessDeveloperActionPolicy.SupportedReason(kind),
                AvailableNow = availableNow,
                UnavailableReason = availableNow ? null : reason,
                VisibleNow = node.VisibleNow,
                HasChildren = hasChildren
            };
        }

        private static DeveloperExecuteResult BuildExecuteResult(HarnessDeveloperExecuteOutcome outcome)
        {
            return new DeveloperExecuteResult
            {
                ActionId = outcome.ActionId,
                Path = outcome.Path,
                ExecutionKind = outcome.Kind.ToString(),
                DelegateInvoked = outcome.DelegateInvoked,
                DelegateReturned = outcome.DelegateReturned,
                MutationScope = outcome.MutationScope,
                ContextValidated = outcome.ContextValidated,
                OverrideRestored = outcome.OverrideRestored,
                OverrideRestoreVerified = outcome.OverrideRestoreVerified,
                TargetKind = outcome.TargetKind,
                PawnId = outcome.PawnId,
                ThingId = outcome.ThingId,
                Cell = outcome.Cell.HasValue ? new AgentCell { X = outcome.Cell.Value.x, Z = outcome.Cell.Value.z } : null,
                MapId = outcome.MapId,
                GameEpochId = outcome.GameEpochId,
                EnvironmentId = outcome.EnvironmentId,
                ContextLeaseId = outcome.ContextLeaseId,
                RunId = outcome.RunId,
                CaseId = outcome.CaseId,
                AttemptId = outcome.AttemptId
            };
        }

        private static AgentResponse Ok(AgentRequest request, AgentResult result)
        {
            return new AgentResponse
            {
                ProtocolVersion = AgentProtocol.CurrentProtocolVersion,
                RequestId = request.RequestId,
                Success = true,
                Result = result
            };
        }

        private static AgentResponse Error(AgentRequest request, string code, string message, string stage)
        {
            return new AgentResponse
            {
                ProtocolVersion = AgentProtocol.CurrentProtocolVersion,
                RequestId = request == null ? null : request.RequestId,
                Success = false,
                Error = new AgentError
                {
                    ErrorCode = code,
                    Message = message,
                    Stage = stage
                }
            };
        }
    }
}