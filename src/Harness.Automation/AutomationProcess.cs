using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace RimWorldAutoTestHarness.Automation;

public sealed record AutomationCommand(string Executable, string[] Arguments, string Command, string Kind,
    string? SessionName = null, bool RequiresStorage = false, bool CanCancel = false);

public sealed record AutomationLogLine(long Sequence, DateTimeOffset Time, string Stream, string Text);
public sealed record AutomationWarmIdentity(string SessionId, int Pid, string StartTimeUtc, string RunDirectory);

// 只保存有限的面板日志；完整游戏证据仍由启动器负责写入正式运行目录。
public sealed class AutomationProcess : IDisposable
{
    private const int MaximumLogCharacters = 1024 * 1024;
    private readonly object gate = new();
    private readonly Queue<AutomationLogLine> lines = new();
    private readonly Dictionary<string, long> fileOffsets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Process? process;
    private string? nativeOutput;
    private long sequence;
    private int logCharacters;
    private string status = "Running";
    private int? exitCode;
    private DateTimeOffset? endedAt;
    private bool cancelRequested;
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public AutomationCommand Command { get; }
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
    public int ProcessId { get; }
    public long ProcessStartTicks { get; }
    public Task Completion { get; }
    public string? RunDirectory { get; private set; }
    public string? EvidenceRunId { get; private set; }
    public AutomationWarmIdentity? WarmIdentity { get; }
    public int? SelectedWarmPid { get; private set; }
    public bool IsRunning { get { lock (gate) return exitCode is null && (process is null || !process.HasExited); } }

    public AutomationProcess(AutomationCommand command, string workingDirectory, AutomationWarmIdentity? warmIdentity = null)
    {
        Command = command;
        WarmIdentity = warmIdentity;
        var start = new ProcessStartInfo(command.Executable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in command.Arguments) start.ArgumentList.Add(argument);
        process = new Process { StartInfo = start };
        if (!process.Start()) throw new InvalidOperationException("无法创建命令进程。");
        // 固定非交互命令不能继承 MCP 的协议输入；立即 EOF，避免子进程等候或读取客户端消息。
        process.StandardInput.Close();
        ProcessId = process.Id;
        ProcessStartTicks = process.StartTime.ToUniversalTime().Ticks;
        Completion = ObserveAsync();
    }

    internal AutomationProcess(AutomationCommand command, Func<(int ExitCode, string Output)> execute)
    {
        Command = command;
        Completion = Task.Run(() =>
        {
            try
            {
                var result = execute();
                foreach (string line in result.Output.Split('\n')) AddLine("stdout", line.TrimEnd('\r'));
                lock (gate) { nativeOutput = result.Output; exitCode = result.ExitCode; status = exitCode == 0 ? "Completed" : "Failed"; endedAt = DateTimeOffset.UtcNow; }
            }
            catch (Exception ex)
            {
                AddLine("stderr", ex.Message);
                lock (gate) { exitCode = 1; status = "Failed"; endedAt = DateTimeOffset.UtcNow; }
            }
        });
    }

    private async Task ObserveAsync()
    {
        try
        {
            await Task.WhenAll(ReadAsync(process!.StandardOutput, "stdout"), ReadAsync(process.StandardError, "stderr"), process.WaitForExitAsync());
            lock (gate)
            {
                exitCode = process.ExitCode;
                status = cancelRequested ? "FinishedAfterCancelRequest" : exitCode == 0 ? "Completed" : "Failed";
                endedAt = DateTimeOffset.UtcNow;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            AddLine("panel", "命令监视失败：" + ex.Message);
            lock (gate) { status = "MonitorFailed"; exitCode = -1; endedAt = DateTimeOffset.UtcNow; }
        }
    }

    private async Task ReadAsync(StreamReader reader, string stream)
    {
        // 分块读取可限制无换行外部输出的内存占用。
        var buffer = new char[4096];
        var pending = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory())) != 0)
        {
            for (int i = 0; i < count; i++)
            {
                char current = buffer[i];
                if (current == '\n' || pending.Length >= 16384)
                {
                    AddLine(stream, pending.ToString().TrimEnd('\r'));
                    pending.Clear();
                }
                if (current != '\n') pending.Append(current);
            }
        }
        if (pending.Length > 0) AddLine(stream, pending.ToString().TrimEnd('\r'));
    }

    public void AddLine(string stream, string text)
    {
        lock (gate)
        {
            const string prefix = "[Harness Launcher] Run directory: ";
            if (stream == "stdout" && text.StartsWith(prefix, StringComparison.Ordinal)) RunDirectory = text[prefix.Length..].Trim();
            if (stream == "stdout" && Command.Kind == "warm" && Command.CanCancel)
            {
                Match plan = Regex.Match(text, @"^\[WarmSession\] Plan RunId: (\d{8}-\d{6}-[a-f0-9]{6})$");
                if (plan.Success) EvidenceRunId = plan.Groups[1].Value;
                Match evidence = Regex.Match(text, @"^\[WarmSession\].*\bevidence=(?:.*[\\/])(\d{8}-\d{6}-[a-f0-9]{6})\s*$");
                if (evidence.Success) EvidenceRunId = evidence.Groups[1].Value;
                Match selected = Regex.Match(text, @"^\[WarmSession\] (?:Reusing PID |Running TestPlan in persistent PID )(\d+)(?: |:)");
                if (selected.Success && int.TryParse(selected.Groups[1].Value, out int pid)) SelectedWarmPid = pid;
            }
            if (text.Length > 16384) text = text[..16384] + "（本行显示已截断）";
            lines.Enqueue(new AutomationLogLine(++sequence, DateTimeOffset.UtcNow, stream, text));
            logCharacters += text.Length;
            while (logCharacters > MaximumLogCharacters || lines.Count > 4096) logCharacters -= lines.Dequeue().Text.Length;
        }
    }

    public void MarkCancelRequested(string message)
    {
        lock (gate) { cancelRequested = true; if (exitCode is null) status = "CancelRequested"; }
        AddLine("panel", message);
    }

    public object Snapshot(long after = 0, bool includeLines = true, string? warning = null, object? liveProgress = null)
    {
        lock (gate)
            return new
            {
                id = Id, status, exitCode, startedAt = StartedAt, endedAt, processId = ProcessId,
                command = Command.Command, kind = Command.Kind, runDirectory = RunDirectory,
                cancelRequested, warning, canCancel = Command.CanCancel && exitCode is null,
                liveProgress,
                output = includeLines ? string.Join(Environment.NewLine, lines.Where(x => x.Stream == "stdout").Select(x => x.Text)) : null,
                lines = includeLines ? lines.Where(x => x.Sequence > after).Take(1000).ToArray() : [],
                nextSequence = includeLines ? lines.Where(x => x.Sequence > after).Take(1000).LastOrDefault()?.Sequence ?? after : sequence,
                firstSequence = lines.TryPeek(out AutomationLogLine? first) ? first.Sequence : sequence + 1
            };
    }

    public string Output(string stream = "stdout")
    {
        lock (gate) return stream == "stdout" && nativeOutput is not null ? nativeOutput : string.Join(Environment.NewLine, lines.Where(x => x.Stream == stream).Select(x => x.Text));
    }

    public void TailFile(string path, string stream)
    {
        lock (gate)
        {
            if (!File.Exists(path)) return;
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long offset = fileOffsets.GetValueOrDefault(path);
            if (input.Length < offset) offset = 0;
            if (input.Length - offset > 256 * 1024)
            {
                offset = input.Length - 256 * 1024;
                AddLine("panel", "本次日志读取只显示最新 256 KiB，完整内容保留在运行目录。");
            }
            input.Position = offset;
            int available = checked((int)Math.Min(256 * 1024, input.Length - offset));
            byte[] buffer = new byte[available];
            int count = 0;
            while (count < available)
            {
                int read = input.Read(buffer, count, available - count);
                if (read == 0) break;
                count += read;
            }
            foreach (string line in Encoding.UTF8.GetString(buffer, 0, count).Split('\n'))
                if (line.Length > 0) AddLine(stream, line.TrimEnd('\r'));
            fileOffsets[path] = input.Position;
        }
    }

    public void Dispose()
    {
        // 面板退出不终止启动器或游戏树，租约回收必须继续由原启动器完成。
        if (process is null) return;
        if (Completion.IsCompleted) process.Dispose();
        else _ = Completion.ContinueWith(_ => process.Dispose(), TaskScheduler.Default);
    }
}
