using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace RimWorldAutoTestHarness.HiddenWindowHost
{
    /// <summary>
    /// Harness-owned hidden host window for the M3-B5B parentHWND spike.
    ///
    /// Responsibilities (only):
    ///  - create one hidden top-level window (never shown, never activated)
    ///  - run a message pump
    ///  - write host identity (pid + hwnd) to a JSON file
    ///  - poll for the embedded RimWorld Unity window (by PID + start-time
    ///    identity from HiddenHostWatchIdentity.json) and embed it via
    ///    SetParent(unityHwnd, hostHwnd)
    ///  - record window hierarchy diagnostics to a JSONL file
    ///  - exit when a stop file appears, the watched process dies, or stdin EOF
    ///
    /// No RimWorld business logic, no Runtime Agent.
    /// </summary>
    internal static class Program
    {
        private const string WindowClassName = "RimWorldAutoTestHarnessHiddenHost";
        private const string WindowTitle = "RimWorldAutoTestHarnessHiddenHost";

        private static readonly IntPtr HostHwndRef = IntPtr.Zero;

        // ReSharper disable InconsistentNaming
        private const uint WM_DESTROY = 0x0002;
        private const uint WM_QUIT = 0x0012;
        private const uint WS_POPUP = 0x80000000U;
        private const uint WS_VISIBLE = 0x10000000U;
        private const uint WS_CLIPCHILDREN = 0x02000000U;
        private const uint WS_OVERLAPPED = 0x00000000U;
        private const uint WS_CAPTION = 0x00C00000U;
        private const uint WS_SYSMENU = 0x00080000U;
        private const uint WS_THICKFRAME = 0x00040000U;
        private const uint WS_MINIMIZEBOX = 0x00020000U;
        private const uint WS_MAXIMIZEBOX = 0x00010000U;
        private const int GWL_STYLE = -16;
        private const int GWL_EXSTYLE = -20;
        private const int GWLP_USERDATA = -21;
        private const uint GA_ROOT = 2;
        private const uint GA_PARENT = 1;
        // ReSharper restore InconsistentNaming

        // 静态持有窗口过程委托，防止 GC 回收原生回调 thunk 引发崩溃。
        private static readonly WndProcDelegate WindowProcDelegate = WindowProc;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(
            uint dwExStyle,
            string lpClassName,
            string lpWindowName,
            uint dwStyle,
            int x, int y, int nWidth, int nHeight,
            IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClass(ref WNDCLASS lpWndClass);

        [DllImport("user32.dll")]
        private static extern IntPtr GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern IntPtr PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);

        // SetParent returns the PREVIOUS parent HWND (IntPtr), not a BOOL.
        // A NULL return is NOT a failure: a top-level window legitimately has
        // NULL as its previous parent. Success must be verified by reading the
        // real hierarchy afterwards (GetParent/GetAncestor).
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
        private static extern IntPtr GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetLastActivePopup(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASS
        {
            public uint style;
            public WndProcDelegate lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
        }

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private static readonly object DiagnosticsLock = new object();
        private static string _diagnosticsPath;
        private static string _stopFile;
        private static string _watchPidFile;
        private static string _watchIdentityFile;
        private static int _pollIntervalMs = 100;
        private static IntPtr _hostHwnd = IntPtr.Zero;
        private static int _watchedPid = -1;
        private static string _watchedStartTimeUtc = "";
        private static bool _watchedIdentityUncertain;
        private static bool _failClosedStopRefused;
        // When the launcher configured a watch identity file, the host EXPECTS
        // a watched process to appear. Until a complete identity is loaded,
        // the watched state is UNCERTAIN (fail-closed): absence must be proven,
        // never assumed, and an unloaded identity must never read as ABSENT.
        private static bool _watchIdentityExpected;
        // Identity diagnostics are emitted once per outcome per watch identity
        // so the 100ms poll loop never spams the JSONL log.
        private static int _lastIdentityOutcome; // 0=none,1=valid,2=mismatch,3=unavailable,4=absent,5=waiting
        private static readonly Dictionary<long, WindowSnapshot> _seenWindows =
            new Dictionary<long, WindowSnapshot>();

        private static int Main(string[] args)
        {
            string outFile = GetArg(args, "-Out");
            string diagnosticsFile = GetArg(args, "-Diagnostics");
            _stopFile = GetArg(args, "-StopFile");
            _watchPidFile = GetArg(args, "-WatchPidFile");
            _watchIdentityFile = GetArg(args, "-WatchIdentityFile");
            // A configured watch file means the launcher intends to hand the
            // host a watched-process identity (RimWorld). Before that identity
            // is fully loaded, the watched state must be UNCERTAIN (fail-closed);
            // the host may NOT interpret "identity not yet loaded" as "no
            // watched process" and exit while the game might still be running.
            _watchIdentityExpected = !string.IsNullOrEmpty(_watchIdentityFile) ||
                !string.IsNullOrEmpty(_watchPidFile);
            string intervalArg = GetArg(args, "-IntervalMs");
            if (!string.IsNullOrEmpty(intervalArg))
            {
                int parsed;
                if (int.TryParse(intervalArg, out parsed) && parsed >= 20)
                {
                    _pollIntervalMs = parsed;
                }
            }

            if (string.IsNullOrEmpty(outFile))
            {
                Console.Error.WriteLine("HiddenWindowHost: -Out <json file> is required.");
                return 2;
            }

            _diagnosticsPath = diagnosticsFile;

            if (!RegisterHostWindowClass())
            {
                Console.Error.WriteLine("HiddenWindowHost: RegisterClass failed.");
                return 3;
            }

            // Create the host window WITHOUT WS_VISIBLE: it never appears on the
            // desktop and cannot receive keyboard focus. WS_CLIPCHILDREN keeps
            // the embedded Unity child from painting over anything outside.
            _hostHwnd = CreateWindowEx(
                0, WindowClassName, WindowTitle,
                WS_POPUP | WS_CLIPCHILDREN,
                0, 0, 1280, 720,
                IntPtr.Zero, IntPtr.Zero,
                GetModuleHandle(null), IntPtr.Zero);
            if (_hostHwnd == IntPtr.Zero)
            {
                Console.Error.WriteLine("HiddenWindowHost: CreateWindowEx failed (win32 error " +
                    Marshal.GetLastWin32Error() + ").");
                return 4;
            }

            var identity = new
            {
                kind = "HiddenWindowHost",
                version = 1,
                pid = (int)GetCurrentProcessId(),
                hwnd = _hostHwnd.ToInt64(),
                className = WindowClassName,
                title = WindowTitle,
                visible = false,
                pollIntervalMs = _pollIntervalMs,
                createdAtUtc = DateTime.UtcNow.ToString("o")
            };
            WriteJsonFile(outFile, identity);
            Console.WriteLine("HiddenWindowHost: host created pid=" + identity.pid +
                " hwnd=0x" + _hostHwnd.ToInt64().ToString("X"));

            WriteDiagnostic("host.created", _hostHwnd, 0, null, null);

            // Pump + poll until stop condition.
            // Fail-closed lifecycle: the host never tears down its window while
            // the watched RimWorld process is still alive (DestroyWindow on the
            // host would destroy the embedded Unity child and kill the game).
            // RimWorld must end first; the host follows.
            bool stop = false;
            while (!stop)
            {
                PumpMessages();
                stop = UpdatePoll();
                Thread.Sleep(_pollIntervalMs);
            }

            // Only reached when the watched process is gone (or never set).
            // Detach any embedded children first (hierarchy-verified), then
            // destroy the host window.
            DetachChildren();
            DestroyWindow(_hostHwnd);
            WriteDiagnostic("host.destroyed", _hostHwnd, 0, null, null);
            Console.WriteLine("HiddenWindowHost: exiting cleanly.");
            return 0;
        }

        /// <summary>
        /// Watched-process liveness with full identity semantics.
        ///
        /// The launcher hands the host a PID **and** a processStartTimeUtc
        /// (HiddenHostWatchIdentity.json). A PID alone can be reused by an
        /// unrelated process; the start time proves whether the PID still
        /// refers to the ORIGINAL watched RimWorld.
        ///
        /// Outcomes:
        ///  A. PID not set + no watch identity configured -> no watched process
        ///     (host never watches anything)
        ///  A2. PID not set but a watch identity file IS configured -> the
        ///     identity has not been loaded yet (the launcher starts RimWorld
        ///     and hands over the identity AFTER the host is created). This is
        ///     UNCERTAIN and fails closed: the host must not interpret it as
        ///     "watched process absent" — absence must be proven, not assumed.
        ///  B. PID exists + startTime match -> original RimWorld still alive
        ///  C. PID exists + startTime mismatch -> original RimWorld absent
        ///     (PID reused by an unrelated process; never treat as the game)
        ///  D. startTime missing / unparseable / unreadable -> identity is
        ///     UNCERTAIN. Fail closed: the host treats the watched process as
        ///     alive, because tearing down the host window while the real
        ///     RimWorld might still be running would destroy the embedded
        ///     Unity child and kill the live game.
        /// </summary>
        private static bool IsWatchedProcessAlive()
        {
            if (_watchedPid <= 0)
            {
                if (_watchIdentityExpected)
                {
                    // Identity expected but not yet loaded: UNCERTAIN, fail
                    // closed. The launcher may have started RimWorld already
                    // and simply not finished the identity handoff yet.
                    EmitIdentityOutcome(5, "watched.identity-waiting");
                    return true;
                }
                return false;
            }

            Process p = null;
            try
            {
                try
                {
                    p = Process.GetProcessById(_watchedPid);
                }
                catch (ArgumentException)
                {
                    p = null;
                }
                catch (InvalidOperationException)
                {
                    p = null;
                }

                if (p == null || p.HasExited)
                {
                    EmitIdentityOutcome(4, "watched.original-process-absent");
                    return false;
                }

                // The PID exists. Is it the ORIGINAL watched process?
                if (string.IsNullOrEmpty(_watchedStartTimeUtc))
                {
                    // Identity unavailable (legacy PID-only watch or incomplete
                    // identity handoff): cannot prove the original is gone. Fail
                    // closed -> treat as alive.
                    EmitIdentityOutcome(3, "watched.identity-unavailable");
                    return true;
                }

                DateTime expectedStart;
                try
                {
                    expectedStart = DateTime.Parse(
                        _watchedStartTimeUtc,
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();
                }
                catch (FormatException)
                {
                    EmitIdentityOutcome(3, "watched.identity-unavailable");
                    return true;
                }

                DateTime actualStart;
                try
                {
                    actualStart = p.StartTime.ToUniversalTime();
                }
                catch (Exception)
                {
                    // The process cannot be inspected; identity is uncertain.
                    EmitIdentityOutcome(3, "watched.identity-unavailable");
                    return true;
                }

                double difference = Math.Abs((actualStart - expectedStart).TotalSeconds);
                if (difference > 1.0)
                {
                    // PID reused by an unrelated process: the ORIGINAL watched
                    // process is gone. Never treat this PID as the game.
                    EmitIdentityOutcome(2, "watched.identity-mismatch");
                    return false;
                }

                EmitIdentityOutcome(1, "watched.identity-valid");
                return true;
            }
            finally
            {
                if (p != null)
                {
                    p.Dispose();
                }
            }
        }

        private static void EmitIdentityOutcome(int outcome, string kind)
        {
            if (outcome == _lastIdentityOutcome)
            {
                return;
            }
            _lastIdentityOutcome = outcome;
            WriteDiagnostic(kind, _hostHwnd, _watchedPid, null,
                new { watchedPid = _watchedPid, watchedStartTimeUtc = _watchedStartTimeUtc });
            if (outcome == 3)
            {
                Console.WriteLine("HiddenWindowHost: watched identity unavailable for pid " + _watchedPid +
                    "; treating the watched process as alive (fail-closed).");
            }
            else if (outcome == 5)
            {
                Console.WriteLine("HiddenWindowHost: watch identity expected but not yet loaded; " +
                    "watched process state is UNCERTAIN, refusing to treat it as absent (fail-closed).");
            }
            else if (outcome == 2)
            {
                Console.WriteLine("HiddenWindowHost: watched identity mismatch for pid " + _watchedPid +
                    "; original watched process considered absent (PID reuse).");
            }
            else if (outcome == 4)
            {
                Console.WriteLine("HiddenWindowHost: watched process pid " + _watchedPid + " no longer present.");
            }
        }

        /// <summary>
        /// Detach embedded children with real hierarchy verification.
        /// SetParent(child, IntPtr.Zero) makes the child top-level again;
        /// success is proven by GetParent(child) == IntPtr.Zero afterwards.
        /// </summary>
        private static void DetachChildren()
        {
            List<IntPtr> children = new List<IntPtr>();
            EnumChildWindows(_hostHwnd, delegate(IntPtr hWnd, IntPtr lParam)
            {
                children.Add(hWnd);
                return true;
            }, IntPtr.Zero);
            foreach (IntPtr child in children)
            {
                uint childPidOut = 0;
                GetWindowThreadProcessId(child, out childPidOut);
                int childPid = (int)childPidOut;
                WriteDiagnostic("window.detach-attempt", child, childPid, Snapshot(child, childPid), null);
                SetParent(child, IntPtr.Zero);
                int setParentError = Marshal.GetLastWin32Error();
                IntPtr actualParent = GetParent(child);
                if (actualParent == IntPtr.Zero)
                {
                    WriteDiagnostic("window.detach-confirmed", child, childPid, Snapshot(child, childPid),
                        new { parentAfterDetach = actualParent.ToInt64() });
                }
                else
                {
                    WriteDiagnostic("window.detach-failed", child, childPid, Snapshot(child, childPid),
                        new { parentAfterDetach = actualParent.ToInt64(), win32Error = setParentError });
                }
            }
        }

        private static bool RegisterHostWindowClass()
        {
            WNDCLASS wc = new WNDCLASS
            {
                style = 0,
                lpfnWndProc = WindowProcDelegate,
                cbClsExtra = 0,
                cbWndExtra = 0,
                hInstance = GetModuleHandle(null),
                hIcon = IntPtr.Zero,
                hCursor = IntPtr.Zero,
                hbrBackground = IntPtr.Zero,
                lpszMenuName = null,
                lpszClassName = WindowClassName
            };
            return RegisterClass(ref wc) != 0;
        }

        private static IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_DESTROY)
            {
                PostMessage(hWnd, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                return IntPtr.Zero;
            }
            return DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private static void PumpMessages()
        {
            MSG msg;
            while (PeekMessage(out msg, IntPtr.Zero, 0, 0, 1) != IntPtr.Zero)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }

        /// <summary>One poll tick. Returns true when the host should stop.</summary>
        private static bool UpdatePoll()
        {
            // M3-B5B cooperative-stop race closure: refresh the watched
            // identity FIRST, before ANY stop-file / liveness decision.
            //
            // Old order (stop -> liveness -> refresh) had a first-refresh
            // race: the launcher starts RimWorld, writes the watch identity,
            // then an abnormal path writes the stop file. If the host polls
            // before its first RefreshWatchedPid(), _watchedPid is still -1
            // and IsWatchedProcessAlive() used to answer "no watched process",
            // letting the host exit while RimWorld was still alive.
            //
            // New order guarantees every poll evaluates the CURRENT identity
            // state (including "expected but not yet loaded" = UNCERTAIN,
            // fail-closed) before the stop file is honored.
            RefreshWatchedPid();

            if (!string.IsNullOrEmpty(_stopFile) && File.Exists(_stopFile))
            {
                // Fail-closed: never tear down the host window while the
                // watched RimWorld process is still alive or its state is
                // UNCERTAIN. The launcher must end RimWorld first; the host
                // refuses cooperative stop otherwise (window destruction
                // would kill the live game).
                if (IsWatchedProcessAlive())
                {
                    if (!_failClosedStopRefused)
                    {
                        _failClosedStopRefused = true;
                        WriteDiagnostic("host.stop-refused-rimworld-alive", _hostHwnd, _watchedPid, null, null);
                        Console.WriteLine("HiddenWindowHost: stop refused while watched RimWorld pid " +
                            _watchedPid + " is still alive (fail-closed).");
                    }
                    return false;
                }
                WriteDiagnostic("host.stop-file-observed", _hostHwnd, 0, null, null);
                return true;
            }

            if (_watchedPid > 0 && !IsWatchedProcessAlive())
            {
                WriteDiagnostic("host.watched-process-exited", _hostHwnd, _watchedPid, null, null);
                return true;
            }

            if (_watchedPid > 0)
            {
                EmbedWatchedProcessWindow();
            }

            return false;
        }

        private static void RefreshWatchedPid()
        {
            // Preferred: full identity file (pid + processStartTimeUtc + owner).
            // Legacy fallback: PID-only file -> identity unavailable (fail-closed).
            string identityRaw = null;
            if (!string.IsNullOrEmpty(_watchIdentityFile) && File.Exists(_watchIdentityFile))
            {
                try
                {
                    identityRaw = File.ReadAllText(_watchIdentityFile).Trim();
                }
                catch (IOException)
                {
                    // File may be written concurrently; retry next tick.
                }
                catch (UnauthorizedAccessException)
                {
                    // Retry next tick.
                }
            }

            if (!string.IsNullOrEmpty(identityRaw))
            {
                int pid = -1;
                string startTime = null;
                bool identityUncertain = false;
                try
                {
                    int startIdx = identityRaw.IndexOf("\"pid\"", StringComparison.Ordinal);
                    int startTimeIdx = identityRaw.IndexOf("\"processStartTimeUtc\"", StringComparison.Ordinal);
                    if (startIdx >= 0)
                    {
                        int colon = identityRaw.IndexOf(':', startIdx);
                        if (colon >= 0)
                        {
                            int end = identityRaw.IndexOfAny(new[] { ',', '}' }, colon + 1);
                            if (end > colon)
                            {
                                string token = identityRaw.Substring(colon + 1, end - colon - 1).Trim();
                                int parsed;
                                if (int.TryParse(token, out parsed) && parsed > 0)
                                {
                                    pid = parsed;
                                }
                            }
                        }
                    }
                    if (startTimeIdx >= 0)
                    {
                        int colon = identityRaw.IndexOf(':', startTimeIdx);
                        if (colon >= 0)
                        {
                            int quoteStart = identityRaw.IndexOf('"', colon + 1);
                            int quoteEnd = quoteStart >= 0 ? identityRaw.IndexOf('"', quoteStart + 1) : -1;
                            if (quoteStart >= 0 && quoteEnd > quoteStart)
                            {
                                startTime = identityRaw.Substring(quoteStart + 1, quoteEnd - quoteStart - 1);
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    pid = -1;
                    startTime = null;
                }
                if (pid <= 0)
                {
                    // Identity file is unparseable: keep any previously known
                    // watched PID but mark identity uncertain (fail-closed), so
                    // the host never tears down while the game might still run.
                    if (!_watchedIdentityUncertain || _lastIdentityOutcome != 0)
                    {
                        _watchedIdentityUncertain = true;
                        _lastIdentityOutcome = 0;
                        WriteDiagnostic("host.watch-identity-invalid", _hostHwnd, _watchedPid, null,
                            new { reason = "unparseable identity file" });
                    }
                    return;
                }
                identityUncertain = string.IsNullOrEmpty(startTime);
                if (_watchedPid != pid || !string.Equals(_watchedStartTimeUtc, startTime, StringComparison.Ordinal) ||
                    _watchedIdentityUncertain != identityUncertain)
                {
                    _watchedPid = pid;
                    _watchedStartTimeUtc = startTime ?? "";
                    _watchedIdentityUncertain = identityUncertain;
                    _lastIdentityOutcome = 0;
                    WriteDiagnostic(identityUncertain ? "host.watch-identity-set-uncertain" : "host.watch-identity-set",
                        _hostHwnd, pid, null,
                        new { watchedPid = pid, watchedStartTimeUtc = startTime, owner = ExtractOwner(identityRaw) });
                }
                return;
            }

            if (string.IsNullOrEmpty(_watchPidFile) || !File.Exists(_watchPidFile))
            {
                return;
            }

            try
            {
                string raw = File.ReadAllText(_watchPidFile).Trim();
                int pid;
                if (int.TryParse(raw, out pid) && pid > 0)
                {
                    if (_watchedPid != pid || _watchedIdentityUncertain == false)
                    {
                        _watchedPid = pid;
                        _watchedStartTimeUtc = "";
                        _watchedIdentityUncertain = true;
                        _lastIdentityOutcome = 0;
                        WriteDiagnostic("host.watch-pid-set", _hostHwnd, pid, null,
                            new { watchedPid = pid, note = "pid-only legacy watch; identity unavailable (fail-closed)" });
                    }
                }
            }
            catch (IOException)
            {
                // File may be written concurrently; retry next tick.
            }
            catch (UnauthorizedAccessException)
            {
                // Retry next tick.
            }
        }

        private static string ExtractOwner(string identityRaw)
        {
            try
            {
                int idx = identityRaw.IndexOf("\"owner\"", StringComparison.Ordinal);
                if (idx < 0)
                {
                    return null;
                }
                int colon = identityRaw.IndexOf(':', idx);
                if (colon < 0)
                {
                    return null;
                }
                int quoteStart = identityRaw.IndexOf('"', colon + 1);
                int quoteEnd = quoteStart >= 0 ? identityRaw.IndexOf('"', quoteStart + 1) : -1;
                if (quoteStart >= 0 && quoteEnd > quoteStart)
                {
                    return identityRaw.Substring(quoteStart + 1, quoteEnd - quoteStart - 1);
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>
        /// Find the Unity main window of the watched process and embed it into
        /// the host window with SetParent. Only windows whose class identifies
        /// them as the Unity player window are re-parented; any other visible
        /// top-level window of the process is recorded as unexpected and is
        /// never silently re-parented.
        /// </summary>
        private static void EmbedWatchedProcessWindow()
        {
            List<IntPtr> windows = new List<IntPtr>();
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if ((int)pid == _watchedPid)
                {
                    windows.Add(hWnd);
                }
                return true;
            }, IntPtr.Zero);

            foreach (IntPtr win in windows)
            {
                WindowSnapshot snap = Snapshot(win, _watchedPid);
                bool firstSeen;
                bool changed;
                lock (DiagnosticsLock)
                {
                    WindowSnapshot prev;
                    firstSeen = !_seenWindows.TryGetValue(snap.hwnd, out prev);
                    changed = firstSeen || prev.visible != snap.visible ||
                        prev.parentHwnd != snap.parentHwnd ||
                        prev.className != snap.className ||
                        prev.rect == null || snap.rect == null ||
                        prev.rect.Length != snap.rect.Length ||
                        (prev.rect.Length == 4 && (
                            prev.rect[0] != snap.rect[0] || prev.rect[1] != snap.rect[1] ||
                            prev.rect[2] != snap.rect[2] || prev.rect[3] != snap.rect[3]));
                    _seenWindows[snap.hwnd] = snap;
                }
                if (firstSeen)
                {
                    WriteDiagnostic("window.observed", win, _watchedPid, snap, null);
                }

                if (!IsUnityWindowClass(snap.className))
                {
                    // IME helper windows are expected auxiliary top-levels;
                    // anything else that is visible is unexpected and must not
                    // be silently re-parented.
                    if (snap.visible && !IsAuxiliaryWindowClass(snap.className))
                    {
                        WriteDiagnostic("UNEXPECTED_RIMWORLD_TOPLEVEL", win, _watchedPid, snap, null);
                    }
                    continue;
                }

                IntPtr parent = GetParent(win);
                if (parent == _hostHwnd)
                {
                    if (changed)
                    {
                        WriteDiagnostic("window.embed-confirmed", win, _watchedPid, snap, null);
                    }
                    continue;
                }
                if (parent != IntPtr.Zero)
                {
                    // Attached to some other parent; never force it.
                    WriteDiagnostic("window.embed-skipped-foreign-parent", win, _watchedPid, snap,
                        new { existingParentHwnd = parent.ToInt64() });
                    continue;
                }

                // Unity window is still top-level: attempt to embed it under
                // the host. SetParent returns the previous parent (NULL for a
                // top-level window is a legitimate result, NOT a failure);
                // success is verified by reading the real hierarchy.
                WriteDiagnostic("window.embed-attempt", win, _watchedPid, snap,
                    new { targetParentHwnd = _hostHwnd.ToInt64() });
                SetParent(win, _hostHwnd);
                int setParentError = Marshal.GetLastWin32Error();
                IntPtr actualParent = GetParent(win);
                IntPtr actualRoot = GetAncestor(win, GA_ROOT);
                if (actualParent == _hostHwnd || actualRoot == _hostHwnd)
                {
                    WriteDiagnostic("window.embed-confirmed", win, _watchedPid,
                        Snapshot(win, _watchedPid),
                        new { expectedParentHwnd = _hostHwnd.ToInt64(), actualParentHwnd = actualParent.ToInt64(), actualRootHwnd = actualRoot.ToInt64() });
                }
                else
                {
                    WriteDiagnostic("window.embed-failed", win, _watchedPid,
                        Snapshot(win, _watchedPid),
                        new { expectedParentHwnd = _hostHwnd.ToInt64(), actualParentHwnd = actualParent.ToInt64(), actualRootHwnd = actualRoot.ToInt64(), win32Error = setParentError });
                }
            }
        }

        /// <summary>
        /// The Unity standalone player main window class. RimWorld 2022.3 uses
        /// UnityWndClass; the window may exist under an equivalent class on
        /// other Unity builds, so keep the set explicit and small.
        /// </summary>
        private static bool IsUnityWindowClass(string className)
        {
            if (string.IsNullOrEmpty(className))
            {
                return false;
            }
            return className == "UnityWndClass" || className == "UnityPlayer";
        }

        /// <summary>
        /// Auxiliary windows owned by the same process that are normal OS/IME
        /// plumbing and never appear on the taskbar/desktop as game windows.
        /// </summary>
        private static bool IsAuxiliaryWindowClass(string className)
        {
            if (string.IsNullOrEmpty(className))
            {
                return false;
            }
            return className == "IME" ||
                className == "MSCTFIME UI" ||
                className == "GDI+ Hook Window Class";
        }

        private static WindowSnapshot Snapshot(IntPtr hWnd, int pid)
        {
            WindowSnapshot snap = new WindowSnapshot
            {
                hwnd = hWnd.ToInt64(),
                pid = pid,
                parentHwnd = GetParent(hWnd).ToInt64(),
                rootAncestorHwnd = GetAncestor(hWnd, GA_ROOT).ToInt64(),
                visible = IsWindowVisible(hWnd),
                className = GetText(hWnd, GetClassName, 256),
                title = GetText(hWnd, GetWindowText, 512),
                style = GetLong(hWnd, GWL_STYLE),
                exStyle = GetLong(hWnd, GWL_EXSTYLE),
                userData = GetLong(hWnd, GWLP_USERDATA),
                graphicsReadyBit = (GetLong(hWnd, GWLP_USERDATA) & 1L) == 1L,
                splashDoneBit = (GetLong(hWnd, GWLP_USERDATA) & 2L) == 2L
            };
            RECT r;
            if (GetWindowRect(hWnd, out r))
            {
                snap.rect = new int[] { r.Left, r.Top, r.Right, r.Bottom };
            }
            return snap;
        }

        private static string GetText(IntPtr hWnd, Func<IntPtr, StringBuilder, int, int> getter, int max)
        {
            StringBuilder sb = new StringBuilder(max);
            getter(hWnd, sb, max);
            return sb.ToString();
        }

        private static long GetLong(IntPtr hWnd, int index)
        {
            if (IntPtr.Size == 8)
            {
                return GetWindowLongPtr(hWnd, index).ToInt64();
            }
            return GetWindowLong(hWnd, index).ToInt64();
        }

        private static void WriteDiagnostic(string kind, IntPtr hwnd, int pid, WindowSnapshot snapshot, object extra)
        {
            if (string.IsNullOrEmpty(_diagnosticsPath))
            {
                return;
            }

            var entry = new Dictionary<string, object>
            {
                { "kind", kind },
                { "timestampUtc", DateTime.UtcNow.ToString("o") },
                { "hostPid", (int)GetCurrentProcessId() },
                { "hostHwnd", _hostHwnd.ToInt64() },
                { "hwnd", hwnd.ToInt64() },
                { "pid", pid }
            };
            if (snapshot != null)
            {
                entry["snapshot"] = snapshot;
            }
            if (extra != null)
            {
                entry["extra"] = extra;
            }

            lock (DiagnosticsLock)
            {
                try
                {
                    using (StreamWriter writer = new StreamWriter(_diagnosticsPath, true, new UTF8Encoding(false)))
                    {
                        writer.WriteLine(ToJson(entry));
                    }
                }
                catch (IOException)
                {
                    // Diagnostics must never crash the host.
                }
                catch (UnauthorizedAccessException)
                {
                    // Diagnostics must never crash the host.
                }
            }
        }

        private static string ToJson(Dictionary<string, object> entry)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('{');
            bool first = true;
            foreach (KeyValuePair<string, object> kv in entry)
            {
                if (!first)
                {
                    sb.Append(',');
                }
                first = false;
                sb.Append('"').Append(kv.Key).Append("\":");
                WriteJsonValue(sb, kv.Value);
            }
            sb.Append('}');
            return sb.ToString();
        }

        private static void WriteJsonValue(StringBuilder sb, object value)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }
            if (value is string s)
            {
                sb.Append('"').Append(s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n")).Append('"');
                return;
            }
            if (value is bool b)
            {
                sb.Append(b ? "true" : "false");
                return;
            }
            if (value is int i)
            {
                sb.Append(i);
                return;
            }
            if (value is long l)
            {
                sb.Append(l);
                return;
            }
            if (value is int[] arr)
            {
                sb.Append('[');
                for (int n = 0; n < arr.Length; n++)
                {
                    if (n > 0)
                    {
                        sb.Append(',');
                    }
                    sb.Append(arr[n]);
                }
                sb.Append(']');
                return;
            }
            if (value is WindowSnapshot snap)
            {
                sb.Append(ToJson(snap.ToDictionary()));
                return;
            }
            if (value is Dictionary<string, object> dict)
            {
                sb.Append(ToJson(dict));
                return;
            }
            var type = value.GetType();
            if (!type.IsPrimitive && !type.IsEnum && type != typeof(decimal))
            {
                var props = type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (props.Length > 0)
                {
                    var obj = new Dictionary<string, object>(props.Length);
                    foreach (var prop in props)
                    {
                        if (prop.GetIndexParameters().Length == 0)
                        {
                            obj[prop.Name] = prop.GetValue(value, null);
                        }
                    }
                    sb.Append(ToJson(obj));
                    return;
                }
            }
            string fallback = value.ToString() ?? string.Empty;
            sb.Append('"').Append(fallback.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n")).Append('"');
        }

        private static void WriteJsonFile(string path, object content)
        {
            string json;
            if (content is WindowSnapshot)
            {
                json = ToJson(((WindowSnapshot)content).ToDictionary());
            }
            else
            {
                var dict = new Dictionary<string, object>();
                foreach (var prop in content.GetType().GetProperties())
                {
                    dict[prop.Name] = prop.GetValue(content, null);
                }
                json = ToJson(dict);
            }
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }

        private static string GetArg(string[] args, string name)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length)
                    {
                        return TrimQuotes(args[i + 1]);
                    }
                    return null;
                }
                if (a.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                {
                    return TrimQuotes(a.Substring(name.Length + 1));
                }
                if (a.StartsWith("\"" + name + "=", StringComparison.OrdinalIgnoreCase) && a.EndsWith("\""))
                {
                    return TrimQuotes(a.Substring(name.Length + 2, a.Length - name.Length - 3));
                }
            }
            return null;
        }

        private static string TrimQuotes(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return value;
            }
            value = value.Trim();
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
            {
                return value.Substring(1, value.Length - 2);
            }
            return value;
        }
    }

    internal sealed class WindowSnapshot
    {
        public long hwnd;
        public int pid;
        public long parentHwnd;
        public long rootAncestorHwnd;
        public bool visible;
        public string className;
        public string title;
        public long style;
        public long exStyle;
        public long userData;
        public bool graphicsReadyBit;
        public bool splashDoneBit;
        public int[] rect;

        public Dictionary<string, object> ToDictionary()
        {
            return new Dictionary<string, object>
            {
                { "hwnd", hwnd },
                { "pid", pid },
                { "parentHwnd", parentHwnd },
                { "rootAncestorHwnd", rootAncestorHwnd },
                { "visible", visible },
                { "className", className },
                { "title", title },
                { "style", style },
                { "exStyle", exStyle },
                { "userData", userData },
                { "graphicsReadyBit", graphicsReadyBit },
                { "splashDoneBit", splashDoneBit },
                { "rect", rect }
            };
        }
    }
}
