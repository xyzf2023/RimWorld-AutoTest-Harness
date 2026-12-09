using System;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    /// <summary>
    /// Probe-specific semantic error. Its Code preserves the companion's exact
    /// error code (e.g. AccessDenied, ObjectNotFound) so the TestPlan engine can
    /// surface a precise errorKind instead of a generic StepError. This is kept
    /// distinct from SemanticException (which covers game/pawn/scene semantics)
    /// and from BridgeException (transport/protocol).
    /// </summary>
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

        public JsonValue Details { get; }

        public ProbeException(ProbeErrorCode code, string message, JsonValue details = null)
            : base(message)
        {
            Code = code;
            Details = details;
        }

        public static ProbeErrorCode ParseCode(string code)
        {
            if (string.IsNullOrEmpty(code))
            {
                return ProbeErrorCode.ProbeReadFailed;
            }

            ProbeErrorCode parsed;
            if (Enum.TryParse<ProbeErrorCode>(code, false, out parsed))
            {
                return parsed;
            }

            return ProbeErrorCode.ProbeReadFailed;
        }
    }
}
