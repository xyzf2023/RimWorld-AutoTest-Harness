using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RimWorldAutoTestHarness.NonActivatingProcessLauncher
{
    public static class WindowsProcessLaunch
    {
        private const uint StartUseStdHandles = 0x00000100;
        private const uint ExtendedStartupInfoPresent = 0x00080000;
        private const uint CreateNoWindow = 0x08000000;
        private const int HandleList = 0x00020002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public uint dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct STARTUPINFOEX
        {
            public STARTUPINFO StartupInfo;
            public IntPtr AttributeList;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES
        {
            public int Length;
            public IntPtr SecurityDescriptor;
            public int InheritHandle;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public uint dwProcessId;
            public uint dwThreadId;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CreateProcessW(
            string application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint creationFlags, IntPtr environment,
            string workingDirectory, ref STARTUPINFOEX startup, out PROCESS_INFORMATION process);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share,
            ref SECURITY_ATTRIBUTES security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute,
            IntPtr value, IntPtr size, IntPtr previous, IntPtr returnedSize);

        [DllImport("kernel32.dll")]
        private static extern void DeleteProcThreadAttributeList(IntPtr list);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CloseHandle(IntPtr handle);

        // 子进程只继承自己的三个标准句柄，调用方的输出管道不会传给常驻后代。
        internal static PROCESS_INFORMATION StartWithLogs(string exe, StringBuilder commandLine, string workingDirectory,
            STARTUPINFOEX startup, string stdoutPath, string stderrPath, uint creationFlags = 0)
        {
            var security = new SECURITY_ATTRIBUTES { Length = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)), InheritHandle = 1 };
            const uint genericRead = 0x80000000, openExisting = 3;
            const FileShare logShare = FileShare.Read | FileShare.Inheritable;
            using (var input = CreateFileW("NUL", genericRead, 3, ref security, openExisting, 0, IntPtr.Zero))
            using (var output = new FileStream(stdoutPath, FileMode.CreateNew, FileAccess.Write, logShare))
            using (var error = new FileStream(stderrPath, FileMode.CreateNew, FileAccess.Write, logShare))
            {
                if (input.IsInvalid) throw new IOException("Could not open NUL for the child's standard input.");
                startup.StartupInfo.cb = Marshal.SizeOf(typeof(STARTUPINFOEX));
                startup.StartupInfo.dwFlags |= StartUseStdHandles;
                startup.StartupInfo.hStdInput = input.DangerousGetHandle();
                startup.StartupInfo.hStdOutput = output.SafeFileHandle.DangerousGetHandle();
                startup.StartupInfo.hStdError = error.SafeFileHandle.DangerousGetHandle();
                var handles = new[] { startup.StartupInfo.hStdInput, startup.StartupInfo.hStdOutput, startup.StartupInfo.hStdError };

                IntPtr size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                if (size == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                startup.AttributeList = Marshal.AllocHGlobal(size);
                IntPtr values = IntPtr.Zero;
                bool initialized = false;
                try
                {
                    initialized = InitializeProcThreadAttributeList(startup.AttributeList, 1, 0, ref size);
                    if (!initialized) throw new Win32Exception(Marshal.GetLastWin32Error());
                    int bytes = handles.Length * IntPtr.Size;
                    values = Marshal.AllocHGlobal(bytes);
                    Marshal.Copy(handles, 0, values, handles.Length);
                    if (!UpdateProcThreadAttribute(startup.AttributeList, 0, new IntPtr(HandleList), values,
                        new IntPtr(bytes), IntPtr.Zero, IntPtr.Zero))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    PROCESS_INFORMATION child;
                    if (!CreateProcessW(exe, commandLine, IntPtr.Zero, IntPtr.Zero, true,
                        ExtendedStartupInfoPresent | creationFlags, IntPtr.Zero, workingDirectory, ref startup, out child))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    return child;
                }
                finally
                {
                    if (initialized) DeleteProcThreadAttributeList(startup.AttributeList);
                    Marshal.FreeHGlobal(values);
                    Marshal.FreeHGlobal(startup.AttributeList);
                }
            }
        }

        public static RedirectedWorker StartHiddenWorker(string exe, string arguments, string stdoutPath, string stderrPath)
        {
            var commandLine = new StringBuilder("\"" + exe + "\" " + arguments);
            PROCESS_INFORMATION child = StartWithLogs(exe, commandLine, null, new STARTUPINFOEX(), stdoutPath, stderrPath, CreateNoWindow);
            CloseHandle(child.hThread);
            return new RedirectedWorker(child);
        }

        public sealed class RedirectedWorker : IDisposable
        {
            private const uint WaitTimeout = 258;
            private readonly SafeWaitHandle handle;

            internal RedirectedWorker(PROCESS_INFORMATION child)
            {
                Id = child.dwProcessId;
                handle = new SafeWaitHandle(child.hProcess, true);
            }

            public uint Id { get; private set; }

            public bool WaitForExit(uint milliseconds)
            {
                uint result = WaitForSingleObject(handle, milliseconds);
                if (result == 0) return true;
                if (result == WaitTimeout) return false;
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            public int ExitCode
            {
                get
                {
                    uint code;
                    if (!GetExitCodeProcess(handle, out code)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    return unchecked((int)code);
                }
            }

            public void Kill()
            {
                if (TerminateProcess(handle, 1)) return;
                int error = Marshal.GetLastWin32Error();
                if (!WaitForExit(0)) throw new Win32Exception(error);
            }

            public void Dispose() { handle.Dispose(); }

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern uint WaitForSingleObject(SafeWaitHandle process, uint milliseconds);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool GetExitCodeProcess(SafeWaitHandle process, out uint exitCode);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool TerminateProcess(SafeWaitHandle process, uint exitCode);
        }
    }
}
