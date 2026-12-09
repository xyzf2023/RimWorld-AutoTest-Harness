using System;
using System.Collections.Generic;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    internal static class ProbeTool
    {
        public static object Execute(ProbeRequest request)
        {
            try
            {
                ValidateRequest(request);
                ProbePolicy policy = ProbePolicyLoader.Load(request.Policy);

                List<ProbePolicyRule> candidates = FindCandidateRules(policy, request);
                if (candidates.Count == 0)
                    throw new ProbeException(ProbeErrorCode.AccessDenied,
                        "No policy rule allows root '" + request.Root + "' path '" + request.Path +
                        "' under policy '" + request.Policy + "'.");

                Type authorizedRequestType = null;
                if (request.HasComponentType)
                    authorizedRequestType = ResolveAuthorizedRequestType(candidates, request);

                object target;
                Type resolvedType;
                ResolveRoot(request, authorizedRequestType, out target, out resolvedType);

                ProbePolicyRule rule = FinalizeAuthorization(candidates, resolvedType);
                ProbeReadResult read = ProbePathReader.Read(target, resolvedType, request.Path, rule);

                Dictionary<string, object> envelope = ProbeResult.Success(
                    request, resolvedType.FullName, policy.Version, policy.Sha256,
                    read.ValueKind, read.ValueType, read.Value, read.Truncated,
                    read.ReturnedCount, read.TotalCount);

                if (ProbePayload.EstimateBytes(envelope) > ProbeLimits.MaxPayloadBytes)
                    return ProbeError.Envelope(ProbeErrorCode.UnsupportedProbeValue,
                        "Probe payload exceeded the maximum allowed size.", request);
                return envelope;
            }
            catch (ProbeException ex)
            {
                return ProbeError.Envelope(ex.Code, ex.Message, request);
            }
        }

        private static void ValidateRequest(ProbeRequest request)
        {
            if (request == null)
                throw new ProbeException(ProbeErrorCode.ProbeReadFailed, "ReadProbe request is required.");
            if (!ProbeRequest.IsKnownRoot(request.Root))
                throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                    "ReadProbe requires a valid root (pawn/thing/comp/game_component/world_component).");
            if (string.IsNullOrEmpty(request.Policy))
                throw new ProbeException(ProbeErrorCode.ProbeReadFailed, "ReadProbe requires a policy id.");
            if (!ProbePathGrammar.IsValidPath(request.Path))
                throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                    "ReadProbe requires a valid dot path (1..8 identifier segments).");
            if (request.ObjectId != null && request.ObjectId.Length > ProbeLimits.MaxStringLength)
                throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                    "ReadProbe objectId exceeds the maximum allowed length.");
            if (request.Type != null && !ProbeTypeGrammar.IsValidTypeFullName(request.Type))
                throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                    "ReadProbe type must be a v1 CLR full name using dot-separated identifiers only.");

            if (request.Root == "pawn" || request.Root == "thing")
            {
                if (string.IsNullOrEmpty(request.ObjectId))
                    throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                        "ReadProbe root '" + request.Root + "' requires objectId.");
                if (!string.IsNullOrEmpty(request.Type))
                    throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                        "ReadProbe root '" + request.Root + "' must not specify a type.");
            }
            else if (request.Root == "comp")
            {
                if (string.IsNullOrEmpty(request.ObjectId) || string.IsNullOrEmpty(request.Type))
                    throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                        "ReadProbe root 'comp' requires objectId and type.");
            }
            else
            {
                if (string.IsNullOrEmpty(request.Type))
                    throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                        "ReadProbe root '" + request.Root + "' requires a type.");
                if (!string.IsNullOrEmpty(request.ObjectId))
                    throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                        "ReadProbe root '" + request.Root + "' must not specify objectId.");
            }
        }

        private static List<ProbePolicyRule> FindCandidateRules(ProbePolicy policy, ProbeRequest request)
        {
            List<ProbePolicyRule> candidates = new List<ProbePolicyRule>();
            foreach (ProbePolicyRule rule in policy.Rules)
            {
                if (rule.Root != request.Root || rule.Path != request.Path) continue;
                if (request.HasComponentType)
                {
                    bool exactName = string.Equals(rule.Type, request.Type, StringComparison.Ordinal);
                    if (!exactName && !rule.IsAssignableMatch) continue;
                }
                candidates.Add(rule);
            }
            return candidates;
        }

        private static Type ResolveAuthorizedRequestType(List<ProbePolicyRule> candidates, ProbeRequest request)
        {
            Type exactResolved = null;
            foreach (ProbePolicyRule rule in candidates)
            {
                if (rule.IsAssignableMatch || !string.Equals(rule.Type, request.Type, StringComparison.Ordinal)) continue;
                Type resolved = rule.ResolveType();
                if (exactResolved != null && exactResolved != resolved)
                    throw new ProbeException(ProbeErrorCode.AmbiguousMatch,
                        "Multiple policy rules authorize different assembly identities for request type '" + request.Type + "'.");
                exactResolved = resolved;
            }
            if (exactResolved != null) return exactResolved;

            Type requestType = ProbeTypeResolver.Resolve(request.Type, null);
            foreach (ProbePolicyRule rule in candidates)
            {
                if (!rule.IsAssignableMatch) continue;
                Type ruleType = rule.ResolveType();
                if (ruleType.IsAssignableFrom(requestType)) return requestType;
            }
            throw new ProbeException(ProbeErrorCode.AccessDenied,
                "No policy rule authorizes request type '" + request.Type + "'.");
        }

        private static void ResolveRoot(ProbeRequest request, Type authorizedRequestType, out object target, out Type resolvedType)
        {
            switch (request.Root)
            {
                case "pawn": target = ProbeRootResolver.ResolvePawn(request.ObjectId); break;
                case "thing": target = ProbeRootResolver.ResolveThing(request.ObjectId); break;
                case "comp": target = ProbeRootResolver.ResolveComp(request.ObjectId, authorizedRequestType); break;
                case "game_component": target = ProbeRootResolver.ResolveGameComponent(authorizedRequestType); break;
                case "world_component": target = ProbeRootResolver.ResolveWorldComponent(authorizedRequestType); break;
                default:
                    throw new ProbeException(ProbeErrorCode.ProbeReadFailed,
                        "Unsupported root '" + request.Root + "'.");
            }
            resolvedType = target.GetType();
        }

        private static ProbePolicyRule FinalizeAuthorization(List<ProbePolicyRule> candidates, Type runtimeType)
        {
            ProbePolicyRule match = null;
            foreach (ProbePolicyRule rule in candidates)
            {
                Type ruleType = rule.ResolveType();
                bool authorized = rule.IsAssignableMatch
                    ? ruleType.IsAssignableFrom(runtimeType)
                    : ruleType == runtimeType;
                if (!authorized) continue;
                if (match != null)
                    throw new ProbeException(ProbeErrorCode.AmbiguousMatch,
                        "Multiple policy rules authorize the same runtime type for this path; policy is ambiguous.");
                match = rule;
            }

            if (match == null)
                throw new ProbeException(ProbeErrorCode.AccessDenied,
                    "No policy rule authorizes the resolved runtime type.");
            return match;
        }
    }
}
