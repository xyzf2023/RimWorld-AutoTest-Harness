using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    // 每个工具只保留累计值；长计划的内存用量与请求次数无关。
    internal sealed class AgentRequestTimings
    {
        private sealed class Totals
        {
            public long Requests;
            public long ClientWaitTicks;
            public long ClientElapsedTicks;
            public long TimedResponses;
            public decimal AgentQueueMs;
            public decimal AgentExecuteMs;
        }

        private readonly SortedDictionary<string, Totals> tools = new SortedDictionary<string, Totals>(StringComparer.Ordinal);

        public void Record(string tool, long started, long admitted, long finished, JsonObject timing)
        {
            if (!tools.TryGetValue(tool, out var totals)) tools.Add(tool, totals = new Totals());
            totals.Requests++;
            totals.ClientWaitTicks += admitted - started;
            totals.ClientElapsedTicks += finished - started;
            long? queue = SemanticJson.GetLong(timing, "queueMs");
            long? execute = SemanticJson.GetLong(timing, "executeMs");
            if (queue >= 0 && execute >= 0)
            {
                totals.TimedResponses++;
                totals.AgentQueueMs += queue.Value;
                totals.AgentExecuteMs += execute.Value;
            }
        }

        public JsonObject ToJson()
        {
            var result = new JsonObject();
            foreach (var pair in tools)
            {
                var totals = pair.Value;
                var row = new JsonObject();
                row.Add("requests", totals.Requests);
                row.Add("clientWaitMs", (long)Math.Round(totals.ClientWaitTicks * 1000.0 / Stopwatch.Frequency));
                row.Add("clientElapsedMs", (long)Math.Round(totals.ClientElapsedTicks * 1000.0 / Stopwatch.Frequency));
                row.Add("agentTimedResponses", totals.TimedResponses);
                if (totals.TimedResponses > 0)
                {
                    row.Add("agentQueueMs", new JsonNumber(totals.AgentQueueMs.ToString(CultureInfo.InvariantCulture)));
                    row.Add("agentExecuteMs", new JsonNumber(totals.AgentExecuteMs.ToString(CultureInfo.InvariantCulture)));
                }
                result.Add(pair.Key, row);
            }
            return result;
        }
    }
}
