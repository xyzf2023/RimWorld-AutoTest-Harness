[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputPath,
    [ValidateRange(1, 86400)][int]$DurationSeconds = 600,
    [ValidateRange(50, 10000)][int]$IntervalMilliseconds = 200
)

# Start before the game launch. Writing <OutputPath>.stop ends sampling early.
# The JSONL stream contains only process identities and visible window handles.
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

public static class NoWindowDesktopProbe {
    private delegate bool VisitWindow(IntPtr window, IntPtr state);
    [DllImport("user32.dll", SetLastError=true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool EnumDesktopWindows(IntPtr desktop, VisitWindow visit, IntPtr state);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern bool GetUserObjectInformationW(IntPtr handle, int index, StringBuilder text, int length, out int needed);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    public sealed class Game {
        public int pid;
        public string startUtc;
        public List<long> visibleTopLevelWindows = new List<long>();
    }
    public sealed class Reading {
        public string atUtc, inputDesktop, observerDesktop;
        public uint foregroundPid;
        public long foregroundWindow;
        public List<Game> games = new List<Game>();
    }
    private static string DesktopName(IntPtr desktop) {
        var text = new StringBuilder(512);
        int needed;
        if (!GetUserObjectInformationW(desktop, 2, text, text.Capacity * sizeof(char), out needed))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return text.ToString();
    }
    public static Reading Read() {
        var sample = new Reading();
        sample.atUtc = DateTime.UtcNow.ToString("o");
        var games = new Dictionary<int, Game>();
        foreach (var process in Process.GetProcessesByName("RimWorld")) {
            using (process) {
                try {
                    var game = new Game { pid = process.Id, startUtc = process.StartTime.ToUniversalTime().ToString("o") };
                    games.Add(game.pid, game);
                } catch (InvalidOperationException) { /* Process ended during enumeration. */ }
            }
        }
        sample.games.AddRange(games.Values);
        IntPtr desktop = OpenInputDesktop(0, false, 0x0001);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try {
            sample.inputDesktop = DesktopName(desktop);
            sample.observerDesktop = DesktopName(GetThreadDesktop(GetCurrentThreadId()));
            var foreground = GetForegroundWindow();
            sample.foregroundWindow = foreground.ToInt64();
            if (foreground != IntPtr.Zero) GetWindowThreadProcessId(foreground, out sample.foregroundPid);
            if (!EnumDesktopWindows(desktop, delegate(IntPtr window, IntPtr unused) {
                if (IsWindowVisible(window)) {
                    uint pid;
                    GetWindowThreadProcessId(window, out pid);
                    Game game;
                    if (games.TryGetValue((int)pid, out game)) game.visibleTopLevelWindows.Add(window.ToInt64());
                }
                return true;
            }, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
        } finally { CloseDesktop(desktop); }
        return sample;
    }
}
'@

$fullPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$stream = [IO.File]::Open($fullPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)
$writer = [IO.StreamWriter]::new($stream, [Text.UTF8Encoding]::new($false))
try {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $sample = [NoWindowDesktopProbe]::Read()
        $writer.WriteLine(($sample | ConvertTo-Json -Depth 5 -Compress))
        $writer.Flush()
        Start-Sleep -Milliseconds $IntervalMilliseconds
    } while ($watch.Elapsed.TotalSeconds -lt $DurationSeconds -and -not [IO.File]::Exists("$fullPath.stop"))
} finally {
    $writer.Dispose()
}
