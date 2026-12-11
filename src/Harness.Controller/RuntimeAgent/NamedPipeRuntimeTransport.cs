using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RimWorldAutoTestHarness.Controller.RuntimeAgent
{
    /// <summary>
    /// 复用本地命名管道，使用长度前缀 UTF-8 帧；调用方负责串行发送请求。
    /// </summary>
    internal sealed class NamedPipeRuntimeTransport : IHarnessRuntimeTransport
    {
        internal const int MaxRequestPayloadBytes = 1 << 20;
        private NamedPipeClientStream pipe;
        private readonly int connectTimeoutMs;

        public NamedPipeRuntimeTransport(int connectTimeoutMs = 15000)
        {
            this.connectTimeoutMs = connectTimeoutMs;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool PeekNamedPipe(SafePipeHandle handle, IntPtr buffer, uint size,
            IntPtr bytesRead, out uint available, IntPtr bytesLeft);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern uint GetSecurityInfo(SafePipeHandle handle, int objectType, uint securityInformation,
            out IntPtr ownerSid, out IntPtr groupSid, out IntPtr dacl, out IntPtr sacl, out IntPtr securityDescriptor);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out IntPtr token);

        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, int informationClass, IntPtr information,
            int informationLength, out int returnLength);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern bool EqualSid(IntPtr firstSid, IntPtr secondSid);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern IntPtr LocalFree(IntPtr memory);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool CloseHandle(IntPtr handle);

        public bool IsConnected
        {
            get
            {
                NamedPipeClientStream stream = Volatile.Read(ref pipe);
                if (stream == null) return false;
                try
                {
                    return stream.IsConnected &&
                        PeekNamedPipe(stream.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, out _, IntPtr.Zero);
                }
                catch (ObjectDisposedException) { return false; }
                catch (InvalidOperationException) { return false; }
            }
        }

        public async Task ConnectAsync(string pipeName, CancellationToken cancellationToken)
        {
            Disconnect();
            NamedPipeClientStream client = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);
            try
            {
                await client.ConnectAsync(connectTimeoutMs, cancellationToken).ConfigureAwait(false);
                VerifyPipeOwner(client.SafePipeHandle);
                pipe = client;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        private static void VerifyPipeOwner(SafePipeHandle handle)
        {
            const int KernelObject = 6;
            const uint OwnerSecurityInformation = 1;
            const uint TokenQuery = 0x0008;
            const int TokenUser = 1;
            const int ErrorInsufficientBuffer = 122;

            IntPtr securityDescriptor = IntPtr.Zero;
            IntPtr token = IntPtr.Zero;
            IntPtr tokenUserBuffer = IntPtr.Zero;
            try
            {
                uint error = GetSecurityInfo(handle, KernelObject, OwnerSecurityInformation,
                    out IntPtr pipeOwnerSid, out _, out _, out _, out securityDescriptor);
                if (error != 0 || pipeOwnerSid == IntPtr.Zero)
                    throw new UnauthorizedAccessException("Could not read the named pipe owner SID.");

                if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out token))
                    throw new UnauthorizedAccessException("Could not open the current process token.");

                // 第一次调用用于查询缓冲区大小，预期返回缓冲区不足。
                if (GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out int bufferSize) ||
                    Marshal.GetLastWin32Error() != ErrorInsufficientBuffer)
                    throw new UnauthorizedAccessException("Could not determine the process token user buffer size.");

                tokenUserBuffer = Marshal.AllocHGlobal(bufferSize);
                if (!GetTokenInformation(token, TokenUser, tokenUserBuffer, bufferSize, out _))
                    throw new UnauthorizedAccessException("Could not read the current process user SID.");

                // TOKEN_USER 的首字段为用户 SID 指针。
                IntPtr currentUserSid = Marshal.ReadIntPtr(tokenUserBuffer);
                if (!EqualSid(pipeOwnerSid, currentUserSid))
                    throw new UnauthorizedAccessException("Named pipe owner does not match the current process user.");
            }
            finally
            {
                if (tokenUserBuffer != IntPtr.Zero) Marshal.FreeHGlobal(tokenUserBuffer);
                if (token != IntPtr.Zero) CloseHandle(token);
                if (securityDescriptor != IntPtr.Zero) LocalFree(securityDescriptor);
            }
        }

        public async Task<string> RequestAsync(
            string requestJson,
            int timeoutSeconds,
            CancellationToken cancellationToken)
        {
            // 将字段捕获到局部变量，避免超时回调并发 Disconnect() 置空字段引发 NullReferenceException。
            NamedPipeClientStream stream = Volatile.Read(ref pipe);
            if (stream == null)
            {
                throw new InvalidOperationException("Runtime Agent transport is not connected.");
            }

            byte[] payload = Encoding.UTF8.GetBytes(requestJson);
            if (payload.Length > MaxRequestPayloadBytes)
                throw new ArgumentException("Runtime Agent request exceeds 1 MiB.");
            using (CancellationTokenSource deadline =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                try
                {
                    byte[] length = BitConverter.GetBytes(payload.Length);
                    await stream.WriteAsync(length, 0, 4, deadline.Token).ConfigureAwait(false);
                    await stream.WriteAsync(payload, 0, payload.Length, deadline.Token).ConfigureAwait(false);
                    await stream.FlushAsync(deadline.Token).ConfigureAwait(false);
                    byte[] lengthBuffer = new byte[4];
                    await ReadExactAsync(stream, lengthBuffer, 0, 4, deadline.Token).ConfigureAwait(false);
                    int responseLength = BitConverter.ToInt32(lengthBuffer, 0);
                    if (responseLength <= 0 || responseLength > (16 << 20))
                    {
                        throw new InvalidDataException("Runtime Agent returned an invalid payload length.");
                    }

                    byte[] response = new byte[responseLength];
                    await ReadExactAsync(stream, response, 0, responseLength, deadline.Token).ConfigureAwait(false);
                    return Encoding.UTF8.GetString(response);
                }
                catch
                {
                    // 失败后的帧边界未知，关闭连接；已经尝试发送的请求绝不自动重放。
                    Disconnect();
                    throw;
                }
            }
        }

        public void Disconnect()
        {
            NamedPipeClientStream stream = Interlocked.Exchange(ref pipe, null);
            if (stream != null)
            {
                try
                {
                    stream.Dispose();
                }
                catch (Exception)
                {
                }
            }
        }

        private static async Task ReadExactAsync(
            NamedPipeClientStream stream,
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            int total = 0;
            while (total < count)
            {
                int read = await stream.ReadAsync(buffer, offset + total, count - total, cancellationToken)
                    .ConfigureAwait(false);
                if (read <= 0)
                {
                    throw new EndOfStreamException("Runtime Agent closed the pipe early.");
                }

                total += read;
            }
        }
    }
}
