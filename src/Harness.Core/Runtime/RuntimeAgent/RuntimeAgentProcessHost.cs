using System;
using System.IO;
using Verse;

namespace RimWorldAutoTestHarness.Runtime.RuntimeAgent
{
    /// <summary>
    /// Process-scoped Runtime Agent host. The NamedPipe server and its queues
    /// live for the whole RimWorld process and survive Game replacement
    /// (Fresh Game Epoch). Command execution is still pumped exclusively from
    /// the RimWorld main thread; the host merely forwards the per-frame pump.
    /// </summary>
    internal static class RuntimeAgentProcessHost
    {
        private static readonly object Sync = new object();
        private static RuntimeAgentServer server;
        private static volatile bool gracefulShutdownRequested;

        /// <summary>
        /// Requests a graceful RimWorld shutdown on the main thread (agent
        /// game.shutdown path). The request is consumed by any live
        /// HarnessGameComponent on the next frame and triggers Root.Shutdown()
        /// after one update, so the agent response can be written back first.
        /// Process-scoped and safe across Game replacement.
        /// </summary>
        public static void RequestGracefulShutdown()
        {
            gracefulShutdownRequested = true;
            Log.Message(
                "[RimWorldAutoTestHarness] Graceful shutdown requested (agent game.shutdown).");
        }

        /// <summary>
        /// True exactly once when a graceful shutdown request is pending;
        /// called from the main thread.
        /// </summary>
        public static bool ConsumeGracefulShutdownRequest()
        {
            if (!gracefulShutdownRequested)
            {
                return false;
            }

            gracefulShutdownRequested = false;
            return true;
        }

        public static bool IsRunning
        {
            get
            {
                lock (Sync)
                {
                    return server != null && server.Started;
                }
            }
        }

        public static string SessionToken
        {
            get
            {
                lock (Sync)
                {
                    return server == null ? null : server.SessionToken;
                }
            }
        }

        /// <summary>
        /// Idempotent process-scoped startup. Reads the session token written by
        /// the launcher before game start. When a server for the same token is
        /// already running it is returned; when an active server belongs to a
        /// DIFFERENT session, the request FAILS CLOSED (returns null) instead of
        /// silently reusing a foreign authenticated session.
        /// </summary>
        public static RuntimeAgentServer EnsureStarted(string outputDirectory, string sessionToken)
        {
            if (string.IsNullOrWhiteSpace(sessionToken))
            {
                return null;
            }

            lock (Sync)
            {
                if (server != null && server.Started)
                {
                    if (string.Equals(server.SessionToken, sessionToken, StringComparison.Ordinal))
                    {
                        return server;
                    }

                    Log.Error(
                        "[RimWorldAutoTestHarness] Runtime Agent session MISMATCH: an active agent is bound to " +
                        "another session (token hash " + TokenHash(server.SessionToken) +
                        "), refusing to attach the caller's session (token hash " +
                        TokenHash(sessionToken) + "). Fail closed; restart the process for a new session.");
                    return null;
                }

                server = RuntimeAgentServer.TryStart(sessionToken);
                return server;
            }
        }

        /// <summary>
        /// Short stable hash prefix of an auth token, safe for logs and
        /// evidence. Never log the raw token.
        /// </summary>
        public static string TokenHash(string token)
        {
            if (string.IsNullOrEmpty(token))
            {
                return null;
            }

            int hash = 17;
            foreach (char ch in token)
            {
                hash = unchecked(hash * 31 + ch);
            }

            return Math.Abs(hash).ToString("x8");
        }

        /// <summary>
        /// Main-thread pump forwarded from any live Game component. Safe to call
        /// from any Game epoch: it never touches the Game object directly except
        /// inside queued command execution.
        /// </summary>
        public static void OnMainThreadUpdate()
        {
            RuntimeAgentServer active;
            lock (Sync)
            {
                active = server;
            }

            if (active != null)
            {
                try
                {
                    active.Update();
                }
                catch (Exception ex)
                {
                    Log.Error("[RimWorldAutoTestHarness] Runtime Agent process host update failure:\n" + ex);
                }
            }
        }

        /// <summary>
        /// Reads the launcher-written token file. Returns null when absent.
        /// </summary>
        public static string ReadSessionToken(string outputDirectory)
        {
            if (string.IsNullOrWhiteSpace(outputDirectory))
            {
                return null;
            }

            string path = Path.Combine(outputDirectory, "RuntimeAgentToken.txt");
            if (!File.Exists(path))
            {
                return null;
            }

            string token = File.ReadAllText(path).Trim();
            if (token.Length == 0) throw new InvalidDataException("Runtime Agent token file is empty.");
            return token;
        }
    }
}
