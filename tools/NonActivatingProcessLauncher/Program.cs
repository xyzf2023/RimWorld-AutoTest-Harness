using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using static RimWorldAutoTestHarness.NonActivatingProcessLauncher.WindowsProcessLaunch;

namespace RimWorldAutoTestHarness.NonActivatingProcessLauncher
{
    internal static class Program
    {
        private const uint STARTF_USESHOWWINDOW = 0x00000001;
        private const short SW_SHOWNORMAL = 1;
        private const short SW_SHOWNOACTIVATE = 4;
        private const uint DESKTOP_ALL_ACCESS = 0x01FF;
        private const int UOI_NAME = 2;
        private const uint WAIT_OBJECT_0 = 0x00000000;
        private const uint WAIT_FAILED = 0xFFFFFFFF;
        private const uint INFINITE = 0xFFFFFFFF;
        private const uint PRE_HANDOFF_FAILURE_EXIT_CODE = 0xE0B5B001;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", EntryPoint = "CreateDesktopW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateDesktopW(
            string lpszDesktop,
            IntPtr lpszDevice,
            IntPtr pDevmode,
            uint dwFlags,
            uint dwDesiredAccess,
            IntPtr lpsa);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseDesktop(IntPtr hDesktop);

        [DllImport("user32.dll")]
        private static extern IntPtr GetThreadDesktop(uint dwThreadId);

        [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetUserObjectInformationW(
            IntPtr hObj,
            int nIndex,
            StringBuilder pvInfo,
            int nLength,
            out int lpnLengthNeeded);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        private static int Main(string[] args)
        {
            IntPtr createdDesktop = IntPtr.Zero;
            IntPtr childProcessHandle = IntPtr.Zero;
            uint childPid = 0;
            bool isolatedDesktop = false;
            bool launchEvidenceCommitted = false;

            try
            {
                string exe = DecodeRequired(GetArg(args, "--exe-base64"), "--exe-base64");
                string childArgs = DecodeOptional(GetArg(args, "--args-base64"));
                string outputPath = DecodeRequired(GetArg(args, "--out-base64"), "--out-base64");
                string finalOutputPath = DecodeOptional(GetArg(args, "--final-out-base64"));
                string workingDirectory = DecodeOptional(GetArg(args, "--working-dir-base64"));
                string desktopName = DecodeOptional(GetArg(args, "--desktop-name-base64"));
                string stdoutPath = DecodeOptional(GetArg(args, "--stdout-base64"));
                string stderrPath = DecodeOptional(GetArg(args, "--stderr-base64"));
                bool activateWindow = HasFlag(args, "--activate");
                bool redirect = !string.IsNullOrEmpty(stdoutPath);
                if (redirect != !string.IsNullOrEmpty(stderrPath))
                    throw new ArgumentException("Provide both stdout and stderr paths.");
                isolatedDesktop = !string.IsNullOrWhiteSpace(desktopName);

                if (!File.Exists(exe))
                {
                    Console.Error.WriteLine("NonActivatingProcessLauncher: executable not found: " + exe);
                    return 2;
                }
                if (string.IsNullOrWhiteSpace(workingDirectory))
                {
                    workingDirectory = Path.GetDirectoryName(exe);
                }

                string outputDirectory = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(outputDirectory))
                {
                    Directory.CreateDirectory(outputDirectory);
                }
                if (!string.IsNullOrWhiteSpace(finalOutputPath))
                {
                    string finalOutputDirectory = Path.GetDirectoryName(finalOutputPath);
                    if (!string.IsNullOrEmpty(finalOutputDirectory))
                    {
                        Directory.CreateDirectory(finalOutputDirectory);
                    }
                }

                string helperDesktopName = GetCurrentDesktopName();
                int foregroundPidBefore = GetForegroundPid();
                int desktopCreateWin32Error = 0;
                bool desktopHandleHeldByHelper = false;
                bool desktopClosedAtExit = false;
                int desktopCloseWin32Error = 0;

                if (isolatedDesktop)
                {
                    createdDesktop = CreateDesktopW(
                        desktopName,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        0,
                        DESKTOP_ALL_ACCESS,
                        IntPtr.Zero);
                    if (createdDesktop == IntPtr.Zero)
                    {
                        desktopCreateWin32Error = Marshal.GetLastWin32Error();
                        Console.Error.WriteLine(
                            "NonActivatingProcessLauncher: CreateDesktopW failed. desktop=" + desktopName +
                            " win32Error=" + desktopCreateWin32Error);
                        return 5;
                    }
                }

                short showWindow = (activateWindow && !isolatedDesktop) ? SW_SHOWNORMAL : SW_SHOWNOACTIVATE;
                string showWindowName = showWindow == SW_SHOWNORMAL ? "SW_SHOWNORMAL" : "SW_SHOWNOACTIVATE";
                var startup = new STARTUPINFOEX
                {
                    StartupInfo = new STARTUPINFO
                    {
                        cb = Marshal.SizeOf(typeof(STARTUPINFO)),
                        dwFlags = STARTF_USESHOWWINDOW,
                        wShowWindow = showWindow,
                        lpDesktop = isolatedDesktop ? desktopName : null
                    }
                };

                // Keep argv[0] present even though lpApplicationName is supplied.
                // The remaining argument string is already quoted by the Harness
                // launcher for the target application and is appended verbatim.
                string commandLineText = QuoteExecutable(exe);
                if (!string.IsNullOrWhiteSpace(childArgs))
                {
                    commandLineText += " " + childArgs;
                }
                var commandLine = new StringBuilder(commandLineText);

                PROCESS_INFORMATION processInfo;
                if (redirect)
                {
                    processInfo = StartWithLogs(exe, commandLine, workingDirectory, startup, stdoutPath, stderrPath);
                }
                else if (!CreateProcessW(exe, commandLine, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero,
                    workingDirectory, ref startup, out processInfo))
                {
                    Console.Error.WriteLine("NonActivatingProcessLauncher: CreateProcessW failed. win32Error=" + Marshal.GetLastWin32Error());
                    return 3;
                }

                childPid = processInfo.dwProcessId;
                childProcessHandle = processInfo.hProcess;
                // The child process handle is retained through launch-evidence handoff.
                // Before the immutable launch evidence is committed, the helper is the
                // sole owner and MUST clean up the exact child handle on any failure.
                CloseHandle(processInfo.hThread);

                if (isolatedDesktop)
                {
                    // Empirical Harness constraint (Windows 10 + current RimWorld):
                    // close-early testing showed that releasing the creator desktop
                    // handle while the child was still starting terminated the child.
                    // Keep HDESK for the complete child lifetime; do not generalize this
                    // as a universal Win32 rule.
                    desktopHandleHeldByHelper = true;
                }

                string processStartTimeUtc = null;
                DateTime startDeadline = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < startDeadline && processStartTimeUtc == null)
                {
                    try
                    {
                        using (Process p = Process.GetProcessById((int)childPid))
                        {
                            processStartTimeUtc = p.StartTime.ToUniversalTime().ToString("o");
                        }
                    }
                    catch (ArgumentException)
                    {
                        Thread.Sleep(25);
                    }
                    catch (InvalidOperationException)
                    {
                        Thread.Sleep(25);
                    }
                }
                if (processStartTimeUtc == null)
                {
                    throw new InvalidOperationException(
                        "child process identity could not be read after CreateProcessW. pid=" + childPid);
                }

                int foregroundPidAfterCreate = GetForegroundPid();
                // M3-B5B production contract: launch evidence is immutable. The
                // successful File.WriteAllText below is the ownership handoff point:
                // before it, helper owns the child; after it, launcher may adopt the
                // child using PID + processStartTimeUtc from this evidence.
                string json = "{" +
                    "\"schemaKind\":\"HarnessNonActivatingProcessLaunch\"," +
                    "\"version\":1," +
                    "\"pid\":" + childPid + "," +
                    "\"processStartTimeUtc\":\"" + JsonEscape(processStartTimeUtc) + "\"," +
                    "\"helperPid\":" + Process.GetCurrentProcess().Id + "," +
                    "\"startupInfoFlags\":\"STARTF_USESHOWWINDOW" + (redirect ? "|STARTF_USESTDHANDLES" : "") + "\"," +
                    "\"startupShowCommand\":\"" + showWindowName + "\"," +
                    "\"isolatedDesktop\":" + (isolatedDesktop ? "true" : "false") + "," +
                    "\"desktopName\":\"" + JsonEscape(desktopName) + "\"," +
                    "\"helperDesktopName\":\"" + JsonEscape(helperDesktopName) + "\"," +
                    "\"desktopCreateWin32Error\":" + desktopCreateWin32Error + "," +
                    "\"desktopHandleHeldByHelper\":" + (desktopHandleHeldByHelper ? "true" : "false") + "," +
                    "\"foregroundPidBefore\":" + foregroundPidBefore + "," +
                    "\"foregroundPidAfterCreate\":" + foregroundPidAfterCreate + "," +
                    "\"createdAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\"" +
                    "}";
                File.WriteAllText(outputPath, json, new UTF8Encoding(false));
                launchEvidenceCommitted = true;
                Console.WriteLine(
                    "NonActivatingProcessLauncher: created pid=" + childPid +
                    (isolatedDesktop ? " desktop=" + desktopName : "") +
                    " with " + showWindowName);

                if (isolatedDesktop)
                {
                    // Supervisor: preserve the desktop while the child runs. Do not
                    // claim childExited merely because a wait API was called: require
                    // WAIT_OBJECT_0. A WAIT failure is an infrastructure failure; the
                    // helper still owns an exact process handle and terminates that
                    // child fail-closed before releasing the desktop.
                    uint waitResult = WaitForSingleObject(childProcessHandle, INFINITE);
                    int childWaitWin32Error = 0;
                    bool childWaitFallbackTerminateUsed = false;
                    bool childExited = waitResult == WAIT_OBJECT_0;
                    if (!childExited)
                    {
                        if (waitResult == WAIT_FAILED)
                        {
                            childWaitWin32Error = Marshal.GetLastWin32Error();
                        }
                        Console.Error.WriteLine(
                            "NonActivatingProcessLauncher: child wait did not confirm exit. pid=" + childPid +
                            " waitResult=" + waitResult + " win32Error=" + childWaitWin32Error +
                            "; terminating exact owned child handle fail-closed.");
                        childWaitFallbackTerminateUsed = true;
                        childExited = TerminateAndConfirmExactChild(childProcessHandle, childPid, PRE_HANDOFF_FAILURE_EXIT_CODE);
                        if (!childExited)
                        {
                            // Safety > cleanup speed. Do not release the desktop or
                            // native process handle while the exact child may still be
                            // alive. Remain attached until the kernel confirms exit.
                            uint attachedWait = WaitForSingleObject(childProcessHandle, INFINITE);
                            childExited = attachedWait == WAIT_OBJECT_0;
                            if (!childExited && attachedWait == WAIT_FAILED && childWaitWin32Error == 0)
                            {
                                childWaitWin32Error = Marshal.GetLastWin32Error();
                            }
                        }
                    }

                    if (childExited && createdDesktop != IntPtr.Zero)
                    {
                        desktopClosedAtExit = CloseDesktop(createdDesktop);
                        if (!desktopClosedAtExit)
                        {
                            desktopCloseWin32Error = Marshal.GetLastWin32Error();
                        }
                        createdDesktop = IntPtr.Zero;
                    }

                    CloseHandle(childProcessHandle);
                    childProcessHandle = IntPtr.Zero;

                    if (!string.IsNullOrWhiteSpace(finalOutputPath))
                    {
                        string finalJson = "{" +
                            "\"schemaKind\":\"HarnessIsolatedDesktopSupervisorFinal\"," +
                            "\"version\":1," +
                            "\"childPid\":" + childPid + "," +
                            "\"helperPid\":" + Process.GetCurrentProcess().Id + "," +
                            "\"desktopName\":\"" + JsonEscape(desktopName) + "\"," +
                            "\"childExited\":" + (childExited ? "true" : "false") + "," +
                            "\"childWaitResult\":" + waitResult + "," +
                            "\"childWaitWin32Error\":" + childWaitWin32Error + "," +
                            "\"childWaitFallbackTerminateUsed\":" + (childWaitFallbackTerminateUsed ? "true" : "false") + "," +
                            "\"desktopClosed\":" + (desktopClosedAtExit ? "true" : "false") + "," +
                            "\"desktopCloseWin32Error\":" + desktopCloseWin32Error + "," +
                            "\"supervisorCompletedAtUtc\":\"" + DateTime.UtcNow.ToString("o") + "\"" +
                            "}";
                        File.WriteAllText(finalOutputPath, finalJson, new UTF8Encoding(false));
                    }

                    // Any abnormal wait path is an infrastructure failure even if the
                    // exact-handle fallback safely cleaned up the child and desktop.
                    if (!childExited || !desktopClosedAtExit || childWaitFallbackTerminateUsed)
                    {
                        return 6;
                    }
                }
                else
                {
                    CloseHandle(childProcessHandle);
                    childProcessHandle = IntPtr.Zero;
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("NonActivatingProcessLauncher: " + ex.GetType().Name + ": " + ex.Message);

                // Ownership handoff safety: CreateProcessW may already have succeeded
                // while startTime/evidence creation fails. Until immutable launch
                // evidence is committed, the launcher has no trusted PID+startTime to
                // clean up. The helper therefore terminates ONLY its exact native
                // process handle and confirms exit before relinquishing HDESK.
                if (childProcessHandle != IntPtr.Zero && !launchEvidenceCommitted)
                {
                    bool terminated = TerminateAndConfirmExactChild(
                        childProcessHandle,
                        childPid,
                        PRE_HANDOFF_FAILURE_EXIT_CODE);
                    if (!terminated)
                    {
                        Console.Error.WriteLine(
                            "NonActivatingProcessLauncher: pre-handoff child cleanup could not confirm exit; " +
                            "remaining attached until the exact child exits. pid=" + childPid);
                        WaitForSingleObject(childProcessHandle, INFINITE);
                    }
                }
                return 1;
            }
            finally
            {
                if (childProcessHandle != IntPtr.Zero)
                {
                    CloseHandle(childProcessHandle);
                    childProcessHandle = IntPtr.Zero;
                }
                if (createdDesktop != IntPtr.Zero)
                {
                    CloseDesktop(createdDesktop);
                    createdDesktop = IntPtr.Zero;
                }
            }
        }

        private static bool TerminateAndConfirmExactChild(IntPtr processHandle, uint childPid, uint exitCode)
        {
            if (processHandle == IntPtr.Zero)
            {
                return true;
            }

            uint alreadyExited = WaitForSingleObject(processHandle, 0);
            if (alreadyExited == WAIT_OBJECT_0)
            {
                return true;
            }

            if (!TerminateProcess(processHandle, exitCode))
            {
                int error = Marshal.GetLastWin32Error();
                // The process can race to natural exit between the zero-time wait and
                // TerminateProcess. Re-check the exact handle before reporting failure.
                if (WaitForSingleObject(processHandle, 0) == WAIT_OBJECT_0)
                {
                    return true;
                }
                Console.Error.WriteLine(
                    "NonActivatingProcessLauncher: TerminateProcess failed for exact child handle. pid=" +
                    childPid + " win32Error=" + error);
                return false;
            }

            uint wait = WaitForSingleObject(processHandle, 10000);
            if (wait == WAIT_OBJECT_0)
            {
                return true;
            }

            int waitError = wait == WAIT_FAILED ? Marshal.GetLastWin32Error() : 0;
            Console.Error.WriteLine(
                "NonActivatingProcessLauncher: exact child termination was not confirmed. pid=" + childPid +
                " waitResult=" + wait + " win32Error=" + waitError);
            return false;
        }

        private static int GetForegroundPid()
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero)
            {
                return 0;
            }
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            return (int)pid;
        }

        private static string GetCurrentDesktopName()
        {
            IntPtr desktop = GetThreadDesktop(GetCurrentThreadId());
            if (desktop == IntPtr.Zero)
            {
                return string.Empty;
            }

            int needed;
            GetUserObjectInformationW(desktop, UOI_NAME, null, 0, out needed);
            if (needed <= 2)
            {
                return string.Empty;
            }

            var buffer = new StringBuilder(needed / sizeof(char));
            return GetUserObjectInformationW(desktop, UOI_NAME, buffer, needed, out needed)
                ? buffer.ToString()
                : string.Empty;
        }

        private static string GetArg(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }
            return null;
        }

        private static bool HasFlag(string[] args, string flag)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static string DecodeRequired(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException(name + " is required.");
            }
            return Encoding.UTF8.GetString(Convert.FromBase64String(value));
        }

        private static string DecodeOptional(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }
            return Encoding.UTF8.GetString(Convert.FromBase64String(value));
        }

        private static string QuoteExecutable(string value)
        {
            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        private static string JsonEscape(string value)
        {
            if (value == null)
            {
                return string.Empty;
            }
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
        }
    }
}
