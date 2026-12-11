using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Monitoring
{
    internal enum RuntimeHealthStatus
    {
        Healthy,
        Degraded,
        Error,
        Fatal
    }

    internal enum RuntimeMonitorSeverity
    {
        Evidence,
        Anomaly,
        Error,
        Fatal
    }

    internal sealed class RuntimeMonitorOptions
    {
        public int SampleIntervalMilliseconds = 1000;
        public int RequestTimeoutMilliseconds = 5000;
        public int ConsecutiveHeartbeatFailuresFatal = 3;
        public int TickStallSeconds = 15;
        public int SlowHeartbeatMilliseconds = 1500;
        public int SlowOperationMilliseconds = 5000;
        public int WarningBurstThreshold = 10;
        public int LogLimit = 500;
        public int OperationLimit = 200;

        public static RuntimeMonitorOptions Default
        {
            get { return new RuntimeMonitorOptions(); }
        }
    }

    internal sealed class RuntimeMonitorFinding
    {
        public string Code;
        public RuntimeMonitorSeverity Severity;
        public string Fingerprint;
        public string Message;
        public int Count = 1;
        public string FirstSeenAtUtc;
        public string LastSeenAtUtc;
        public string FirstCaseId;
        public string FirstPhase;
        public string FirstElement;
        public string LastCaseId;
        public string LastPhase;
        public string LastElement;
        public JsonObject Details;

        public JsonObject ToJsonObject()
        {
            JsonObject obj = new JsonObject();
            obj.Add("code", Code);
            obj.Add("severity", Severity.ToString().ToUpperInvariant());
            obj.Add("fingerprint", Fingerprint);
            obj.Add("message", Message);
            obj.Add("count", Count);
            obj.Add("firstSeenAtUtc", FirstSeenAtUtc);
            obj.Add("lastSeenAtUtc", LastSeenAtUtc);
            obj.Add("firstContext", ContextObject(FirstCaseId, FirstPhase, FirstElement));
            obj.Add("lastContext", ContextObject(LastCaseId, LastPhase, LastElement));
            if (Details != null)
            {
                obj.Add("details", Details);
            }
            return obj;
        }

        private static JsonObject ContextObject(string caseId, string phase, string element)
        {
            JsonObject context = new JsonObject();
            context.Add("caseId", caseId);
            context.Add("phase", phase);
            context.Add("element", element);
            return context;
        }
    }

    internal sealed class RuntimeMonitorResult
    {
        public string Version = "1";
        public RuntimeHealthStatus Status = RuntimeHealthStatus.Healthy;
        public string StartedAtUtc;
        public string EndedAtUtc;
        public int SampleCount;
        public int HeartbeatSuccessCount;
        public int HeartbeatFailureCount;
        public long MaxHeartbeatMilliseconds;
        public long? FirstTicksGame;
        public long? LastTicksGame;
        public bool TickProgressObserved;
        public long LogBaselineSequence;
        public long LastLogSequence;
        public int NewLogCount;
        public int NewErrorLogCount;
        public int NewWarningLogCount;
        public int NewExceptionLogCount;
        public bool LogSummaryAvailable;
        public bool LogSummaryTruncated;
        public List<string> LogErrorSamples = new List<string>();
        public int ObservedOperationCount;
        public int SlowOperationCount;
        public int? RimWorldProcessId;
        public long? BaselineWorkingSetBytes;
        public long? MaxWorkingSetBytes;
        public long? BaselinePrivateMemoryBytes;
        public long? MaxPrivateMemoryBytes;
        public double? MaxTotalProcessorTimeSeconds;
        public List<RuntimeMonitorFinding> Findings = new List<RuntimeMonitorFinding>();

        public bool HasBlockingIssue
        {
            get
            {
                return Status == RuntimeHealthStatus.Error ||
                    Status == RuntimeHealthStatus.Fatal;
            }
        }

        public JsonObject ToJsonObject()
        {
            JsonObject obj = new JsonObject();
            obj.Add("version", Version);
            obj.Add("status", Status.ToString().ToUpperInvariant());
            obj.Add("startedAtUtc", StartedAtUtc);
            obj.Add("endedAtUtc", EndedAtUtc);
            obj.Add("hasBlockingIssue", HasBlockingIssue);
            obj.Add("sampleCount", SampleCount);
            obj.Add("heartbeatSuccessCount", HeartbeatSuccessCount);
            obj.Add("heartbeatFailureCount", HeartbeatFailureCount);
            obj.Add("maxHeartbeatMilliseconds", MaxHeartbeatMilliseconds);
            AddNullableLong(obj, "firstTicksGame", FirstTicksGame);
            AddNullableLong(obj, "lastTicksGame", LastTicksGame);
            obj.Add("tickProgressObserved", TickProgressObserved);
            obj.Add("logBaselineSequence", LogBaselineSequence);
            obj.Add("lastLogSequence", LastLogSequence);
            obj.Add("newLogCount", NewLogCount);
            obj.Add("newErrorLogCount", NewErrorLogCount);
            JsonObject logSummary = new JsonObject();
            logSummary.Add("available", LogSummaryAvailable);
            logSummary.Add("source", "RuntimeAgent");
            logSummary.Add("afterSequence", LogBaselineSequence);
            logSummary.Add("throughSequence", LastLogSequence);
            logSummary.Add("scannedEntries", NewLogCount);
            logSummary.Add("errorCount", NewErrorLogCount);
            logSummary.Add("warningCount", NewWarningLogCount);
            logSummary.Add("exceptionCount", NewExceptionLogCount);
            logSummary.Add("truncated", LogSummaryTruncated);
            JsonArray samples = new JsonArray();
            foreach (string sample in LogErrorSamples) samples.Add(JsonValue.FromObject(sample));
            logSummary.Add("samples", samples);
            obj.Add("logSummary", logSummary);
            obj.Add("observedOperationCount", ObservedOperationCount);
            obj.Add("slowOperationCount", SlowOperationCount);
            if (RimWorldProcessId.HasValue) obj.Add("rimWorldProcessId", RimWorldProcessId.Value);
            else obj.Add("rimWorldProcessId", JsonValue.Null);
            AddNullableLong(obj, "baselineWorkingSetBytes", BaselineWorkingSetBytes);
            AddNullableLong(obj, "maxWorkingSetBytes", MaxWorkingSetBytes);
            AddNullableLong(obj, "baselinePrivateMemoryBytes", BaselinePrivateMemoryBytes);
            AddNullableLong(obj, "maxPrivateMemoryBytes", MaxPrivateMemoryBytes);
            if (MaxTotalProcessorTimeSeconds.HasValue)
                obj.Add("maxTotalProcessorTimeSeconds", Number(MaxTotalProcessorTimeSeconds.Value));
            else
                obj.Add("maxTotalProcessorTimeSeconds", JsonValue.Null);

            JsonArray findings = new JsonArray();
            foreach (RuntimeMonitorFinding finding in Findings)
            {
                findings.Add(finding.ToJsonObject());
            }
            obj.Add("findings", findings);
            return obj;
        }

        public void WriteToFile(string path)
        {
            File.WriteAllText(path, ToJsonObject().ToJsonString(), new UTF8Encoding(false));
        }

        internal static JsonValue Number(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return JsonValue.Null;
            }
            return new JsonNumber(value.ToString("R", CultureInfo.InvariantCulture));
        }

        private static void AddNullableLong(JsonObject obj, string name, long? value)
        {
            if (value.HasValue) obj.Add(name, value.Value);
            else obj.Add(name, JsonValue.Null);
        }
    }
}
