using System;
using System.Collections.Generic;

namespace RimWorldAutoTestHarness.Tools.Probe
{
    internal enum ProbeErrorCode
    {
        ProbePolicyNotFound,
        ProbePolicyInvalid,
        ProbeRootNotFound,
        ObjectNotFound,
        TypeNotFound,
        ComponentNotFound,
        MemberNotFound,
        AmbiguousMatch,
        AccessDenied,
        ProbeReadFailed,
        UnsupportedProbeValue,
        ProbeSerializationFailed,
        ProbeTimeout
    }

    internal sealed class ProbeException : Exception
    {
        public ProbeErrorCode Code { get; }

        public ProbeException(ProbeErrorCode code, string message)
            : base(message)
        {
            Code = code;
        }
    }

    internal static class ProbeError
    {
        public static Dictionary<string, object> Envelope(ProbeErrorCode code, string message, ProbeRequest request)
        {
            Dictionary<string, object> error = new Dictionary<string, object>(StringComparer.Ordinal);
            error["code"] = code.ToString();
            error["message"] = Bound(message, ProbeLimits.MaxStringLength);

            Dictionary<string, object> envelope = new Dictionary<string, object>(StringComparer.Ordinal);
            envelope["success"] = false;
            envelope["root"] = Bound(request != null ? request.Root : null, ProbeLimits.MaxErrorProvenanceLength);
            envelope["objectId"] = Bound(request != null ? request.ObjectId : null, ProbeLimits.MaxErrorProvenanceLength);
            envelope["requestedType"] = Bound(request != null ? request.Type : null, ProbeLimits.MaxErrorProvenanceLength);
            envelope["path"] = Bound(request != null ? request.Path : null, ProbeLimits.MaxErrorProvenanceLength);
            envelope["policyId"] = Bound(request != null ? request.Policy : null, ProbeLimits.MaxErrorProvenanceLength);
            envelope["error"] = error;
            return envelope;
        }

        private static string Bound(string value, int maxLength)
        {
            if (value == null) return null;
            return value.Length <= maxLength ? value : value.Substring(0, maxLength);
        }
    }
}
