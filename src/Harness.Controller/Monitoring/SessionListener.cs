using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.RuntimeAgent;

namespace RimWorldAutoTestHarness.Controller.Monitoring
{
    // This process owns the public session endpoint. A stalled game operation can
    // occupy one forwarding slot, while local status requests continue to complete.
    internal sealed class SessionListener
    {
        private readonly AgentEndpoint endpoint;
        private readonly int listenerPid;
        private readonly string gamePipe;
        private readonly SemaphoreSlim forwarding = new SemaphoreSlim(1);
        private readonly object sync = new object();
        private string activeCommand, lastHeartbeat, lastTimeout;
        private string gameState = "Unknown";

        private SessionListener(AgentEndpoint endpoint)
        {
            this.endpoint = endpoint;
            using (var self = Process.GetCurrentProcess()) listenerPid = self.Id;
            gamePipe = RuntimeAgentClient.BuildPipeName(endpoint.ProcessId, endpoint.Token);
        }

        public static async Task<int> RunAsync(string runDirectory, CancellationToken ct)
        {
            var endpoint = await AgentEndpoint.DiscoverAsync(runDirectory, TimeSpan.FromSeconds(2), ct);
            var listener = new SessionListener(endpoint);
            using (var owner = endpoint.OpenOwnedProcess())
            using (var lease = new FileStream(Path.Combine(runDirectory, "SessionListener.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                EventHandler onExited = (sender, args) =>
                {
                    try { stop.Cancel(); }
                    catch (ObjectDisposedException) { }
                };
                owner.EnableRaisingEvents = true;
                owner.Exited += onExited;
                try
                {
                    if (owner.HasExited) return 0;
                    try { await listener.ServeAsync(stop.Token); }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                    return 0;
                }
                finally
                {
                    owner.Exited -= onExited;
                }
            }
        }

        public static async Task<string> StatusAsync(string runDirectory, CancellationToken ct)
        {
            var endpoint = await AgentEndpoint.DiscoverAsync(runDirectory, TimeSpan.FromSeconds(2), ct);
            var listener = new SessionListener(endpoint);
            var request = listener.Request("listener.status");
            return await SendAsync(listener.gamePipe + ".listener.status", request.ToJsonString(), 4, ct);
        }

        private JsonObject Request(string command)
        {
            var request = new JsonObject();
            request.Add("requestId", Guid.NewGuid().ToString("N"));
            request.Add("protocolVersion", 1);
            request.Add("sessionId", endpoint.Token);
            request.Add("command", command);
            return request;
        }

        private async Task ServeAsync(CancellationToken ct)
        {
            var acl = new PipeSecurity();
            using (var identity = WindowsIdentity.GetCurrent())
                acl.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var heartbeat = Task.Run(() => PollHeartbeatAsync(stop.Token));
                var diagnostics = AcceptClientsAsync(gamePipe + ".listener.status", acl, true, stop.Token);
                var business = AcceptClientsAsync(gamePipe + ".listener", acl, false, stop.Token);
                try
                {
                    var ended = await Task.WhenAny(diagnostics, business, heartbeat);
                    await ended;
                }
                finally
                {
                    stop.Cancel();
                    try { await Task.WhenAll(diagnostics, business, heartbeat); }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                }
            }
        }

        private async Task AcceptClientsAsync(string name, PipeSecurity acl, bool statusOnly, CancellationToken ct)
        {
            // The status endpoint has its own connection slots, even when every
            // forwarding connection is waiting for a busy or stalled game.
            int limit = statusOnly ? 2 : 8;
            var sessions = new List<Task>();
            using (var close = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        sessions.RemoveAll(task => task.IsCompleted);
                        if (sessions.Count >= limit)
                        {
                            await Task.WhenAny(sessions);
                            continue;
                        }
                        var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, limit,
                            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, acl);
                        try
                        {
                            using (ct.Register(pipe.Dispose)) await pipe.WaitForConnectionAsync(ct);
                        }
                        catch (Exception) when (ct.IsCancellationRequested) { pipe.Dispose(); break; }
                        catch { pipe.Dispose(); throw; }
                        sessions.Add(ServeClientAsync(pipe, statusOnly, close.Token));
                    }
                }
                finally
                {
                    close.Cancel();
                    await Task.WhenAll(sessions);
                }
            }
        }

        private async Task PollHeartbeatAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                if (await forwarding.WaitAsync(0, ct))
                {
                    try
                    {
                        var request = Request("runtime.ping");
                        await ForwardAsync(request, "runtime.ping", 2, ct);
                    }
                    catch (Exception) when (!ct.IsCancellationRequested) { }
                    finally { forwarding.Release(); }
                }
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }

        private async Task ServeClientAsync(NamedPipeServerStream pipe, bool statusOnly, CancellationToken ct)
        {
            using (pipe)
            using (var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (lifetime.Token.Register(pipe.Dispose))
            {
                try
                {
                    lifetime.CancelAfter(TimeSpan.FromSeconds(5));
                    var header = new byte[4];
                    await ReadExactAsync(pipe, header, lifetime.Token);
                    int length = BitConverter.ToInt32(header, 0);
                    if (length <= 0 || length > NamedPipeRuntimeTransport.MaxRequestPayloadBytes) return;
                    var bytes = new byte[length];
                    await ReadExactAsync(pipe, bytes, lifetime.Token);
                    var request = JsonValue.Parse(Encoding.UTF8.GetString(bytes)).AsObject();
                    if (!request.TryGetString("sessionId", out string token) || !FixedTimeEquals(token, endpoint.Token) ||
                        !request.TryGetString("requestId", out string id) || string.IsNullOrWhiteSpace(id) ||
                        !request.TryGetInt64("protocolVersion", out long version) || version != 1 ||
                        !request.TryGetString("command", out string command)) return;

                    lifetime.CancelAfter(TimeSpan.FromSeconds(125));
                    string reply;
                    if (command == "listener.status") reply = Snapshot(id);
                    else if (statusOnly) reply = Failure(id, "StatusOnly", "Use the forwarding endpoint for game requests.");
                    else
                    {
                        // A caller that disconnects before its turn must never leave a queued mutation.
                        var disconnected = pipe.ReadAsync(new byte[1], 0, 1, lifetime.Token);
                        _ = disconnected.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                        var operation = RelayAsync(request, command, id, lifetime.Token);
                        if (await Task.WhenAny(disconnected, operation) == disconnected)
                        {
                            lifetime.Cancel();
                            await operation;
                            return;
                        }
                        reply = await operation;
                    }
                    var payload = Encoding.UTF8.GetBytes(reply);
                    var size = BitConverter.GetBytes(payload.Length);
                    await pipe.WriteAsync(size, 0, size.Length, lifetime.Token);
                    await pipe.WriteAsync(payload, 0, payload.Length, lifetime.Token);
                }
                catch (Exception ex) when (ex is IOException || ex is OperationCanceledException ||
                    ex is ObjectDisposedException || ex is FormatException || ex is InvalidOperationException) { }
            }
        }

        private async Task<string> RelayAsync(JsonObject request, string command, string id, CancellationToken ct)
        {
            if (!await forwarding.WaitAsync(TimeSpan.FromSeconds(3), ct))
                return Failure(id, "ListenerBusy", "Another game request is in progress. This request was not forwarded.");
            try
            {
                if (command == "tools.call" && request.TryGet("args", out var args) && args.IsObject &&
                    args.AsObject().TryGetString("toolName", out string name)) command = name;
                return await ForwardAsync(request, command, 120, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                return Failure(id, "GameUnavailable", "No valid game response was received. The outcome of an in-flight action is unknown.");
            }
            finally { forwarding.Release(); }
        }

        private async Task<string> ForwardAsync(JsonObject request, string name, int seconds, CancellationToken ct)
        {
            lock (sync) activeCommand = name;
            try
            {
                using (endpoint.OpenOwnedProcess())
                {
                    var raw = await SendAsync(gamePipe, request.ToJsonString(), seconds, ct);
                    var response = JsonValue.Parse(raw).AsObject();
                    request.TryGetString("requestId", out string id);
                    if (!response.TryGetString("requestId", out string actual) || actual != id ||
                        !response.TryGetInt64("protocolVersion", out long version) || version != 1 ||
                        !response.TryGetBool("success", out bool success) || (name == "runtime.ping" && !success))
                        throw new InvalidDataException("Invalid game response.");
                    lock (sync) { lastHeartbeat = DateTime.UtcNow.ToString("o"); gameState = "Responsive"; }
                    return raw;
                }
            }
            catch
            {
                lock (sync)
                {
                    gameState = "NoResponse";
                    if (name != "runtime.ping" || lastTimeout == null) lastTimeout = name;
                }
                throw;
            }
            finally { lock (sync) activeCommand = null; }
        }

        private string Snapshot(string id)
        {
            var status = new JsonObject();
            lock (sync)
            {
                status.Add("gameState", activeCommand == null ? gameState : "AwaitingGameResponse");
                status.Add("gameProcessId", endpoint.ProcessId);
                status.Add("listenerProcessId", listenerPid);
                status.Add("lastGameResponseUtc", lastHeartbeat);
                status.Add("activeRequest", activeCommand);
                status.Add("lastUnansweredRequest", lastTimeout);
            }
            var result = new JsonObject();
            result.Add("protocolVersion", 1);
            result.Add("requestId", id);
            result.Add("success", true);
            result.Add("result", status);
            return result.ToJsonString();
        }

        private static string Failure(string id, string code, string message)
        {
            var error = new JsonObject();
            error.Add("errorCode", code);
            error.Add("message", message);
            var result = new JsonObject();
            result.Add("protocolVersion", 1);
            result.Add("requestId", id);
            result.Add("success", false);
            result.Add("error", error);
            return result.ToJsonString();
        }

        private static async Task<string> SendAsync(string name, string raw, int seconds, CancellationToken ct)
        {
            var transport = new NamedPipeRuntimeTransport(1500);
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (deadline.Token.Register(transport.Disconnect))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
                try
                {
                    await transport.ConnectAsync(name, deadline.Token);
                    return await transport.RequestAsync(raw, seconds, deadline.Token);
                }
                finally { transport.Disconnect(); }
            }
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            byte[] left = Encoding.UTF8.GetBytes(a);
            byte[] right = Encoding.UTF8.GetBytes(b);
            if (left.Length != right.Length) return false;
            int diff = 0;
            for (int i = 0; i < left.Length; i++) diff |= left[i] ^ right[i];
            return diff == 0;
        }

        private static async Task ReadExactAsync(Stream stream, byte[] bytes, CancellationToken ct)
        {
            for (int position = 0; position < bytes.Length;)
            {
                int count = await stream.ReadAsync(bytes, position, bytes.Length - position, ct);
                if (count == 0) throw new EndOfStreamException();
                position += count;
            }
        }
    }
}
