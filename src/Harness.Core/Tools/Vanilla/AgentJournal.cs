using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using Verse;

namespace RimWorldAutoTestHarness.Tools;

internal static class AgentJournal
{
    private sealed record Entry(long Sequence, string EntryId, string Level, string Message, string Source,
        DateTime TimestampUtc, string OperationId);
    private sealed record Operation(string OperationId, string CapabilityId, DateTime StartedAtUtc,
        DateTime CompletedAtUtc, long DurationMs, bool Success, int Status, string Error);
    private static readonly object Gate = new();
    private static readonly Queue<Entry> LogEntries = new();
    private static readonly Queue<Operation> Completed = new();
    private static long sequence;
    private static long errorCount;
    private static long warningCount;
    private static string activeId;
    private static string activeName;
    private static DateTime startedAt;
    private static int dispatchThreadId;
    private const int LogCapacity = 4096;
    private const int OperationCapacity = 1024;
    internal static long Cursor { get { lock (Gate) return sequence; } }
    internal static (long Cursor, long Errors, long Warnings, string[] ErrorSamples) CaptureLogWindow(
        long afterSequence = 0, int sampleLimit = 0)
    {
        lock (Gate)
        {
            // 队列淘汰只会减少可用样本，累计计数仍覆盖整个窗口。
            string[] samples = sampleLimit == 0 ? Array.Empty<string>() : LogEntries
                .Where(e => e.Sequence > afterSequence && e.Level == nameof(LogMessageType.Error))
                .Take(sampleLimit).Select(e => e.Message).ToArray();
            return (sequence, errorCount, warningCount, samples);
        }
    }
    internal static bool HadSaveError(long after)
    {
        lock (Gate) return LogEntries.Any(e => e.Sequence > after && e.Level == "Error" &&
            e.Message != null && e.Message.StartsWith("Exception while saving game", StringComparison.Ordinal));
    }

    internal static void Begin(string id, string name)
    {
        lock (Gate)
        {
            activeId = id;
            activeName = name;
            startedAt = DateTime.UtcNow;
            dispatchThreadId = Environment.CurrentManagedThreadId;
        }
    }

    internal static void End(string id, bool success, string error)
    {
        lock (Gate)
        {
            if (id != activeId) return;
            var end = DateTime.UtcNow;
            if (activeName != "harness/list_logs" && activeName != "harness/list_operations")
            {
                if (Completed.Count == OperationCapacity) Completed.Dequeue();
                Completed.Enqueue(new Operation(id, activeName, startedAt, end, (long)(end - startedAt).TotalMilliseconds,
                    success, success ? 1 : 2, error));
            }
            activeId = null;
            activeName = null;
        }
    }

    internal static void Add(LogMessage message)
    {
        if (message == null) return;
        lock (Gate)
        {
            if (LogEntries.Count == LogCapacity) LogEntries.Dequeue();
            long id = ++sequence;
            if (message.type == LogMessageType.Error) errorCount++;
            else if (message.type == LogMessageType.Warning) warningCount++;
            LogEntries.Enqueue(new Entry(id, id.ToString(CultureInfo.InvariantCulture), message.type.ToString(), message.text,
                "Verse.Log", DateTime.UtcNow, dispatchThreadId == Environment.CurrentManagedThreadId ? activeId : null));
        }
    }

    internal static object Logs(JsonElement args)
    {
        int limit = Limit(args, LogCapacity);
        bool hasCursor = args.TryGetProperty("afterSequence", out var cursor);
        long after = 0;
        if (hasCursor && (!long.TryParse(cursor.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out after) || after < 0))
            throw new ArgumentException("afterSequence must be a non-negative integer.");
        lock (Gate)
        {
            if (hasCursor && after >= sequence)
                return new { logs = Array.Empty<Entry>(), latestSequence = sequence, oldestSequence = LogEntries.FirstOrDefault()?.Sequence };

            var entries = hasCursor ? LogEntries.Where(e => e.Sequence > after).Take(limit) : LogEntries.TakeLast(limit);
            return new { logs = entries.ToArray(), latestSequence = sequence, oldestSequence = LogEntries.FirstOrDefault()?.Sequence };
        }
    }

    internal static object Operations(JsonElement args)
    {
        int limit = Limit(args, OperationCapacity);
        lock (Gate) return new { operations = Completed.TakeLast(limit).ToArray() };
    }

    private static int Limit(JsonElement args, int maximum)
    {
        int limit = VanillaToolCatalog.Number(args, "limit", 100);
        return limit > 0 ? Math.Min(limit, maximum) : throw new ArgumentOutOfRangeException("limit");
    }
}

[HarmonyPatch]
internal static class LogJournalPatch
{
    private static MethodBase TargetMethod() => AccessTools.Method(typeof(LogMessageQueue), "Enqueue",
        new[] { typeof(LogMessage), typeof(bool).MakeByRefType() });
    private static void Postfix(LogMessage msg) => AgentJournal.Add(msg);
}
