using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace RimWorldAutoTestHarness.Automation;

public sealed record AutomationCommand(string Executable, string[] Arguments, string Command, string Kind,
    string? SessionName = null, bool RequiresStorage = false, bool CanCancel = false, string? ExecutionMode = null);

public sealed record AutomationLogLine(long Sequence, DateTimeOffset Time, string Stream, string Text);
public sealed record AutomationWarmIdentity(string SessionId, int Pid, string StartTimeUtc, string RunDirectory);

// 只保存有限的面板日志；完整游戏证据仍由启动器负责写入正式运行目录。
public sealed class AutomationProcess : IDisposable
{
    private const int MaximumLogCharacters = 1024 * 1024;
    private readonly object gate = new();
    private readonly Queue<AutomationLogLine> lines = new();
    private sealed class FileTail
    {
        public long Offset;
    }

    private readonly ConcurrentDictionary<string, FileTail> fileTails = new(StringComparer.OrdinalIgnoreCase);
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
        try
        {
            if (!process.Start()) throw new InvalidOperationException("无法创建命令进程。");
            // 固定非交互命令不能继承 MCP 的协议输入；立即 EOF，避免子进程等候或读取客户端消息。
            process.StandardInput.Close();
            ProcessId = process.Id;
            ProcessStartTicks = process.StartTime.ToUniversalTime().Ticks;
            Completion = ObserveAsync();
        }
        catch
        {
            process.Dispose();
            throw;
        }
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
        if (!File.Exists(path)) return;
        FileTail tail = fileTails.GetOrAdd(path, static _ => new FileTail());
        lock (tail) ReadLogFile(path, stream, tail);
    }

    private void ReadLogFile(string path, string stream, FileTail tail)
    {
        // 同一个日志文件从读取偏移到推进偏移只允许一个请求进入，磁盘 I/O 不占用作业快照锁。
        long offset = tail.Offset;
        bool truncated = false;
        var parsedLines = new List<string>();
        long newOffset;
        using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            long length = input.Length;
            if (length < offset) offset = 0;
            if (length - offset > 256 * 1024)
            {
                offset = length - 256 * 1024;
                truncated = true;
            }
            input.Position = offset;
            int available = checked((int)Math.Min(256 * 1024, length - offset));
            if (available == 0) return;
            byte[] buffer = new byte[available];
            int count = 0;
            while (count < available)
            {
                int read = input.Read(buffer, count, available - count);
                if (read == 0) break;
                count += read;
            }
            if (count == 0) return;

            int start = 0;
            // 若跳过超大区间，向后对齐到首个换行符之后，避免落在 UTF-8 多字节字符中间导致乱码。
            if (truncated)
            {
                int firstLf = Array.IndexOf(buffer, (byte)'\n', 0, count);
                if (firstLf >= 0) start = firstLf + 1;
            }

            // 仅推进到最后一个换行符位置，末尾尚未写完的半行留待下次读取。
            int lastLf = Array.LastIndexOf(buffer, (byte)'\n', count - 1, count - start);
            int sliceLength;
            if (!IsRunning)
            {
                // 最后一页一次性消费完整行和末尾无换行的残余行。
                sliceLength = count - start;
                newOffset = offset + count;
            }
            else if (lastLf >= start)
            {
                sliceLength = lastLf - start + 1;
                newOffset = offset + lastLf + 1;
            }
            else
            {
                return;
            }

            if (sliceLength > 0)
            {
                foreach (string line in Encoding.UTF8.GetString(buffer, start, sliceLength).Split('\n'))
                    if (line.Length > 0) parsedLines.Add(line.TrimEnd('\r'));
            }
        }

        lock (gate)
        {
            if (truncated) AddLine("panel", "本次日志读取只显示最新 256 KiB，完整内容保留在运行目录。");
            foreach (string line in parsedLines) AddLine(stream, line);
            tail.Offset = newOffset;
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
