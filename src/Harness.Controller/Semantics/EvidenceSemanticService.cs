using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class EvidenceSemanticService
    {
        public static async Task<JsonObject> LogsAsync(
            IGameRuntime runtime,
            int? limit,
            string operationId,
            string severity,
            CancellationToken cancellationToken,
            string afterSequence = null)
        {
            JsonObject result = SemanticJson.ResultObject(
                await runtime.ListLogsAsync(limit, afterSequence, cancellationToken),
                "list_logs returned a non-object result.");

            JsonArray logs = new JsonArray();
            int count = 0;
            JsonValue entriesValue;
            if (result.TryGet("logs", out entriesValue) && entriesValue.IsArray)
            {
                JsonArray array = entriesValue.AsArray();
                for (int i = 0; i < array.Count; i++)
                {
                    JsonValue entry = array[i];
                    if (!entry.IsObject)
                    {
                        continue;
                    }

                    EvidenceLogEntry log = EvidenceLogEntry.Parse(entry.AsObject());
                    if (log == null)
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(operationId) &&
                        !string.Equals(log.OperationId, operationId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(severity) &&
                        !string.Equals(log.Level, severity, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    logs.Add(log.ToJsonObject());
                    count++;
                }
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "evidence.logs");
            output.Add("count", count);
            output.Add("logs", logs);
            return output;
        }

        public static async Task<JsonObject> OperationsAsync(
            IGameRuntime runtime,
            int? limit,
            string operationId,
            CancellationToken cancellationToken)
        {
            JsonObject result = SemanticJson.ResultObject(
                await runtime.ListOperationsAsync(limit, null, cancellationToken),
                "list_operations returned a non-object result.");

            JsonArray operations = new JsonArray();
            int count = 0;
            JsonValue entriesValue;
            if (result.TryGet("operations", out entriesValue) && entriesValue.IsArray)
            {
                JsonArray array = entriesValue.AsArray();
                for (int i = 0; i < array.Count; i++)
                {
                    JsonValue entry = array[i];
                    if (!entry.IsObject)
                    {
                        continue;
                    }

                    EvidenceOperation operation = EvidenceOperation.Parse(entry.AsObject());
                    if (operation == null || string.IsNullOrEmpty(operation.OperationId))
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(operationId) &&
                        !string.Equals(operation.OperationId, operationId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    operations.Add(operation.ToJsonObject());
                    count++;
                }
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "evidence.operations");
            output.Add("count", count);
            output.Add("operations", operations);
            return output;
        }
    }
}
