using System;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    internal enum BridgeErrorKind
    {
        BridgeNotInstalled,
        BridgeEndpointTimeout,
        BridgeConnectionFailed,
        BridgeAuthenticationFailed,
        BridgeProtocolError,
        BridgeDisconnected,
        BridgeRequestTimeout,
        CapabilityMissing,
        ToolCallFailed,
        Usage
    }

    /// <summary>
    /// Base exception for all Direct Agent controller failures.
    /// Messages must never contain the bridge token.
    /// </summary>
    internal class BridgeException : Exception
    {
        public BridgeException(BridgeErrorKind kind, string message, Exception innerException = null)
            : base(message, innerException)
        {
            Kind = kind;
        }

        public BridgeErrorKind Kind { get; private set; }

        public int? ServerCode { get; set; }

        public string ToolName { get; set; }
    }

    internal sealed class BridgeNotInstalledException : BridgeException
    {
        public BridgeNotInstalledException(string message, Exception innerException = null)
            : base(BridgeErrorKind.BridgeNotInstalled, message, innerException)
        {
        }
    }

    internal sealed class BridgeEndpointTimeoutException : BridgeException
    {
        public BridgeEndpointTimeoutException(string message, Exception innerException = null)
            : base(BridgeErrorKind.BridgeEndpointTimeout, message, innerException)
        {
        }
    }

    internal sealed class BridgeConnectionFailedException : BridgeException
    {
        public BridgeConnectionFailedException(string message, Exception innerException = null)
            : base(BridgeErrorKind.BridgeConnectionFailed, message, innerException)
        {
        }
    }

    internal sealed class BridgeAuthenticationFailedException : BridgeException
    {
        public BridgeAuthenticationFailedException(string message, Exception innerException = null)
            : base(BridgeErrorKind.BridgeAuthenticationFailed, message, innerException)
        {
        }
    }

    internal sealed class BridgeProtocolErrorException : BridgeException
    {
        public BridgeProtocolErrorException(string message, Exception innerException = null)
            : base(BridgeErrorKind.BridgeProtocolError, message, innerException)
        {
        }
    }

    internal sealed class BridgeDisconnectedException : BridgeException
    {
        public BridgeDisconnectedException(string message, Exception innerException = null)
            : base(BridgeErrorKind.BridgeDisconnected, message, innerException)
        {
        }
    }

    internal sealed class BridgeRequestTimeoutException : BridgeException
    {
        public BridgeRequestTimeoutException(string message, Exception innerException = null)
            : base(BridgeErrorKind.BridgeRequestTimeout, message, innerException)
        {
        }
    }

    internal sealed class CapabilityMissingException : BridgeException
    {
        public CapabilityMissingException(string message, Exception innerException = null)
            : base(BridgeErrorKind.CapabilityMissing, message, innerException)
        {
        }
    }

    internal sealed class ToolCallFailedException : BridgeException
    {
        public ToolCallFailedException(string message, Exception innerException = null)
            : base(BridgeErrorKind.ToolCallFailed, message, innerException)
        {
        }
    }
}
