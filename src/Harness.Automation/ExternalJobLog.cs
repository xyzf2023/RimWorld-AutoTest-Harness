using System.Text;

namespace RimWorldAutoTestHarness.Automation;

// 每轮按读取顺序为两路日志分配递增序号，同一条日志不会因另一文件续写而改号。
internal sealed class ExternalJobLog(string startMessage)
{
    internal sealed record Page(string Generation, long FirstSequence, long NextSequence,
        bool HasMore, AutomationLogLine[] Lines, string? Warning);

    private const int PageSize = 1000;
    private const int HistoryLineLimit = 4096;
    private const int HistoryCharacterLimit = 1024 * 1024;
    private const int ReadByteLimit = 256 * 1024;
    private readonly object gate = new();
    private readonly string generation = Guid.NewGuid().ToString("N");
    private readonly Queue<AutomationLogLine> history = new([new(1, DateTimeOffset.UtcNow, "panel", startMessage)]);
    private readonly LogFile[] files = [new("stdout"), new("stderr")];
    private long sequence = 1;
    private int historyCharacters = startMessage.Length;
    private int firstFile;

    internal Page ReadPage(string stdout, string stderr, long after, bool workerReportedDone)
    {
        lock (gate)
        {
            // 面板进程重启或日志缓存被回收后，客户端会根据代标识从头读取。
            if (after > sequence) after = 0;
            long firstSequence = history.Peek().Sequence;
            List<AutomationLogLine> page = history.Where(line => line.Sequence > after).Take(PageSize).ToList();
            bool hasMore = page.Count == PageSize;
            string? warning = after < firstSequence - 1 ? "部分较早的日志已移出面板缓存，完整内容保留在运行目录。" : null;
            if (!hasMore)
            {
                string[] paths = [stdout, stderr];
                byte[] buffer = new byte[ReadByteLimit];
                for (int i = 0; i < files.Length; i++)
                {
                    int index = (firstFile + i) % files.Length;
                    LogFile file = files[index];
                    int limit = Math.Min(PageSize, page.Count + (i == 0 ? PageSize / 2 : PageSize));
                    try
                    {
                        hasMore |= file.Read(paths[index], buffer, workerReportedDone, limit - page.Count, text =>
                        {
                            var line = new AutomationLogLine(++sequence, DateTimeOffset.UtcNow, file.Stream, text);
                            history.Enqueue(line);
                            historyCharacters += text.Length;
                            page.Add(line);
                        });
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        warning ??= $"无法续读外部任务的 {file.Stream} 日志：{ex.Message}";
                    }
                }
                firstFile = (firstFile + 1) % files.Length;
            }

            // 先返回本页，再裁剪用于重复请求和慢客户端的历史窗口。
            while (history.Count > HistoryLineLimit || historyCharacters > HistoryCharacterLimit)
                historyCharacters -= history.Dequeue().Text.Length;
            return new Page(generation, firstSequence, page.Count == 0 ? after : page[^1].Sequence,
                hasMore, page.ToArray(), warning);
        }
    }

    private sealed class LogFile(string stream)
    {
        private readonly byte[] prefix = new byte[16 * 1024];
        private long offset;
        private int prefixLength;
        private bool truncated;
        private bool firstLine = true;

        internal string Stream { get; } = stream;

        internal bool Read(string path, byte[] buffer, bool workerReportedDone, int maxLines, Action<string> addLine)
        {
            bool writerMayBeOpen = !workerReportedDone;
            FileStream input;
            try
            {
                try { input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete | (writerMayBeOpen ? FileShare.Write : FileShare.None)); }
                catch (IOException ex) when (workerReportedDone && (ex.HResult & 0xffff) == 32)
                {
                    // 摘要可能在工作进程关闭输出句柄之前落盘，继续等待它刷完最终输出。
                    writerMayBeOpen = true;
                    input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                }
            }
            catch (FileNotFoundException) when (offset == 0) { return false; }

            using (input)
            {
                long length = input.Length;
                if (length < offset) throw new IOException("日志文件短于已读取的位置。");
                input.Position = offset;
                int requested = (int)Math.Min(buffer.Length, length - offset);
                int bytes = input.ReadAtLeast(buffer.AsSpan(0, requested), requested, throwOnEndOfStream: false);
                int start = 0;
                int lines = 0;
                while (start < bytes && lines < maxLines)
                {
                    int newline = Array.IndexOf(buffer, (byte)'\n', start, bytes - start);
                    int end = newline < 0 ? bytes : newline;
                    int copy = Math.Min(end - start, prefix.Length - prefixLength);
                    buffer.AsSpan(start, copy).CopyTo(prefix.AsSpan(prefixLength));
                    prefixLength += copy;
                    truncated |= copy < end - start;
                    start = newline < 0 ? end : end + 1;
                    if (newline >= 0)
                    {
                        addLine(FinishLine());
                        lines++;
                    }
                }
                offset += start;
                if (!writerMayBeOpen && offset == length && prefixLength > 0 && lines < maxLines)
                    addLine(FinishLine());
                return offset < length || (workerReportedDone && writerMayBeOpen);
            }
        }

        private string FinishLine()
        {
            ReadOnlySpan<byte> content = prefix.AsSpan(0, prefixLength);
            if (!truncated && !content.IsEmpty && content[^1] == '\r') content = content[..^1];
            if (firstLine && content.StartsWith(Encoding.UTF8.Preamble)) content = content[Encoding.UTF8.Preamble.Length..];
            string text = Encoding.UTF8.GetString(content);
            if (truncated) text += "（本行显示已截断）";
            firstLine = false;
            prefixLength = 0;
            truncated = false;
            return text;
        }
    }
}
