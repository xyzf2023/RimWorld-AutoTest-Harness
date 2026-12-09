using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class ThingSemanticService
    {
        public static async Task<JsonObject> SpawnAsync(
            IGameRuntime runtime,
            string defName,
            int x,
            int z,
            int? stackCount,
            CancellationToken cancellationToken,
            bool factionless = false)
        {
            if (string.IsNullOrWhiteSpace(defName))
            {
                throw new ArgumentException("--def-name is required for thing-spawn.");
            }

            int count = stackCount ?? 1;
            if (count < 1)
            {
                throw new ArgumentException("--stack-count must be >= 1 for thing-spawn.");
            }

            await GameSemanticService.EnsureReadyAsync(runtime, cancellationToken);

            JsonObject cellResult = SemanticJson.ResultObject(
                await runtime.GetCellInfoAsync(x, z, cancellationToken),
                "get_cell_info returned a non-object result while validating the spawn cell.");
            JsonObject cell = SemanticJson.GetObject(cellResult, "cell");
            bool? walkable = SemanticJson.GetBool(cell, "walkable");
            int? existingCount = SemanticJson.GetInt(cell, "thingCount");

            if (!walkable.HasValue || !walkable.Value)
            {
                throw new SemanticException(
                    SemanticErrorKind.InvalidCell,
                    "Target cell is not walkable.",
                    SemanticJson.PositionObject(x, z));
            }

            if (existingCount.HasValue && existingCount.Value > 0)
            {
                JsonObject details = SemanticJson.PositionObject(x, z);
                details.Add("thingCount", existingCount.Value);
                throw new SemanticException(
                    SemanticErrorKind.InvalidCell,
                    "Target cell is not empty; thing.spawn verification requires an empty cell in v1.",
                    details);
            }

            JsonValue spawnValue;
            try
            {
                spawnValue = factionless
                    ? await RequireAgent(runtime).SpawnThingAsync(defName, x, z, count, true, cancellationToken)
                    : await runtime.SpawnThingAsync(defName, x, z, count, cancellationToken);
            }
            catch (ToolCallFailedException ex)
            {
                JsonObject details = SemanticJson.PositionObject(x, z);
                details.Add("defName", defName);
                throw new SemanticException(
                    SemanticErrorKind.DefNotFound,
                    "spawn_thing rejected defName '" + defName + "': " + ex.Message,
                    details);
            }

            JsonObject spawnResult = SemanticJson.ResultObject(
                spawnValue,
                "spawn_thing returned a non-object result.");

            bool? spawnSuccess = SemanticJson.GetBool(spawnResult, "success");
            if (spawnSuccess.HasValue && !spawnSuccess.Value)
            {
                string failureMessage = SemanticJson.GetString(spawnResult, "message");
                JsonObject operation = SemanticJson.GetObject(spawnResult, "operation");
                JsonObject operationError = SemanticJson.GetObject(operation, "Error");
                string operationErrorMessage = SemanticJson.GetString(operationError, "Message");

                JsonObject details = SemanticJson.PositionObject(x, z);
                details.Add("defName", defName);
                details.Add("failureMessage", failureMessage ?? operationErrorMessage);
                throw new SemanticException(
                    SemanticErrorKind.DefNotFound,
                    "spawn_thing failed (unknown or missing ThingDef?): " +
                    (failureMessage ?? operationErrorMessage ?? "no message"),
                    details);
            }

            string thingId = SemanticJson.GetString(spawnResult, "thingId");
            string gameId = spawnSuccess == true && spawnResult.FirstDuplicateName() == null &&
                SemanticJson.GetString(spawnResult, "defName") == defName ? SemanticJson.GetString(spawnResult, "gameId") : null;
            if (factionless && (spawnSuccess != true ||
                string.IsNullOrWhiteSpace(thingId) || string.IsNullOrWhiteSpace(gameId) ||
                SemanticJson.GetBool(spawnResult, "factionless") != true))
                throw new SemanticException(SemanticErrorKind.SpawnVerificationFailed,
                    "The spawned Thing was not verified to be factionless.", spawnResult);

            JsonObject afterResult = SemanticJson.ResultObject(
                await runtime.GetCellInfoAsync(x, z, cancellationToken),
                "get_cell_info returned a non-object result while verifying the spawn.");
            JsonObject afterCell = SemanticJson.GetObject(afterResult, "cell");
            int? afterCount = SemanticJson.GetInt(afterCell, "thingCount");
            bool containsDef = SemanticJson.CellContainsDef(afterCell, defName);

            if (!(afterCount.HasValue && afterCount.Value == 1 && containsDef))
            {
                JsonObject details = SemanticJson.PositionObject(x, z);
                details.Add("defName", defName);
                details.Add("expectedThingCount", 1);
                details.Add(
                    "observedThingCount",
                    afterCount.HasValue ? (JsonValue)new JsonNumber(afterCount.Value.ToString()) : JsonValue.Null);
                details.Add("observedContainsDef", containsDef);
                throw new SemanticException(
                    SemanticErrorKind.SpawnVerificationFailed,
                    "spawn_thing reported success but the target cell did not contain the expected Thing.",
                    details);
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "thing.spawn");
            output.Add("defName", defName);
            output.Add("target", SemanticJson.PositionObject(x, z));
            output.Add("stackCount", count);
            output.Add("spawned", true);
            output.Add("verified", true);
            if (!string.IsNullOrEmpty(thingId))
            {
                output.Add("thingId", thingId);
            }

            if (!string.IsNullOrWhiteSpace(gameId)) output.Add("gameId", gameId);
            if (factionless)
            {
                output.Add("faction", "none");
                output.Add("factionVerified", true);
            }

            output.Add("verificationBasis", "cell thingCount 0 -> 1 with defName match");
            return output;
        }

        /// <summary>
        /// 校验游戏端回执中的稳定标识、Vanish 模式和三项移除后状态。
        /// </summary>
        public static async Task<JsonObject> DestroyOwnedAsync(
            IGameRuntime runtime,
            string thingId,
            string expectedDefName,
            CancellationToken cancellationToken,
            string expectedGameId = null)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");
            if (string.IsNullOrWhiteSpace(thingId))
                throw new ArgumentException("A stable thingId is required for owned-resource removal.", "thingId");
            if (string.IsNullOrWhiteSpace(expectedDefName))
                throw new ArgumentException("An expected defName is required for owned-resource removal.", "expectedDefName");

            JsonObject result = SemanticJson.ResultObject(
                expectedGameId == null
                    ? await runtime.DestroyOwnedThingAsync(thingId, expectedDefName, cancellationToken)
                    : await RequireAgent(runtime).DestroyOwnedThingAsync(thingId, expectedDefName, expectedGameId, cancellationToken),
                "destroy_owned_thing returned a non-object result.");

            bool? success = SemanticJson.GetBool(result, "success");
            bool? removed = SemanticJson.GetBool(result, "removed");
            string returnedId = SemanticJson.GetString(result, "thingId");
            string returnedExpectedDef = SemanticJson.GetString(result, "expectedDefName");
            string resolvedDef = SemanticJson.GetString(result, "resolvedDefName");
            string gameId = SemanticJson.GetString(result, "gameId");
            string destroyMode = SemanticJson.GetString(result, "destroyMode");
            bool? spawnedBefore = SemanticJson.GetBool(result, "spawnedBefore");
            bool? destroyedBefore = SemanticJson.GetBool(result, "destroyedBefore");
            bool? destroyedAfter = SemanticJson.GetBool(result, "destroyedAfter");
            bool? spawnedAfter = SemanticJson.GetBool(result, "spawnedAfter");
            bool? resolvableAfter = SemanticJson.GetBool(result, "resolvableAfter");

            if (success != true || removed != true)
            {
                JsonObject error = SemanticJson.GetObject(result, "error");
                string code = SemanticJson.GetString(error, "code") ?? "Unknown";
                string message = SemanticJson.GetString(error, "message") ?? "no message";
                JsonObject details = new JsonObject();
                details.Add("thingId", thingId);
                details.Add("expectedDefName", expectedDefName);
                details.Add("bridgeErrorCode", code);
                details.Add("bridgeErrorMessage", message);
                throw new SemanticException(
                    SemanticErrorKind.OwnedResourceRemovalFailed,
                    "Harness-owned Thing removal failed for '" + thingId + "' (" + code + "): " + message,
                    details);
            }

            bool identityVerified =
                string.Equals(returnedId, thingId, StringComparison.Ordinal) &&
                string.Equals(returnedExpectedDef, expectedDefName, StringComparison.Ordinal) &&
                string.Equals(resolvedDef, expectedDefName, StringComparison.Ordinal) &&
                (expectedGameId == null || string.Equals(gameId, expectedGameId, StringComparison.Ordinal));
            bool stateVerified =
                result.FirstDuplicateName() == null &&
                string.Equals(destroyMode, "Vanish", StringComparison.Ordinal) &&
                (expectedGameId == null || (spawnedBefore == true && destroyedBefore == false)) &&
                destroyedAfter == true &&
                spawnedAfter == false &&
                resolvableAfter == false;

            if (!identityVerified || !stateVerified)
            {
                JsonObject details = new JsonObject();
                details.Add("thingId", thingId);
                details.Add("expectedDefName", expectedDefName);
                details.Add("returnedThingId", returnedId);
                details.Add("returnedExpectedDefName", returnedExpectedDef);
                details.Add("resolvedDefName", resolvedDef);
                details.Add("expectedGameId", expectedGameId);
                details.Add("gameId", gameId);
                details.Add("destroyMode", destroyMode);
                if (spawnedBefore.HasValue) details.Add("spawnedBefore", spawnedBefore.Value);
                if (destroyedBefore.HasValue) details.Add("destroyedBefore", destroyedBefore.Value);
                details.Add("destroyedAfter", destroyedAfter.HasValue ? (JsonValue)new JsonBool(destroyedAfter.Value) : JsonValue.Null);
                details.Add("spawnedAfter", spawnedAfter.HasValue ? (JsonValue)new JsonBool(spawnedAfter.Value) : JsonValue.Null);
                details.Add("resolvableAfter", resolvableAfter.HasValue ? (JsonValue)new JsonBool(resolvableAfter.Value) : JsonValue.Null);
                throw new SemanticException(
                    SemanticErrorKind.OwnedResourceRemovalFailed,
                    "destroy_owned_thing reported success without satisfying the full identity/state verification contract.",
                    details);
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "thing.destroy-owned");
            output.Add("thingId", thingId);
            output.Add("defName", expectedDefName);
            output.Add("removed", true);
            output.Add("destroyMode", "Vanish");
            if (spawnedBefore.HasValue) output.Add("spawnedBefore", spawnedBefore.Value);
            if (destroyedBefore.HasValue) output.Add("destroyedBefore", destroyedBefore.Value);
            output.Add("destroyedAfter", true);
            output.Add("spawnedAfter", false);
            output.Add("resolvableAfter", false);
            output.Add("verified", true);
            if (gameId != null) output.Add("gameId", gameId);
            output.Add("verificationBasis", "stable identity + Destroyed=true + Spawned=false + fresh resolver ObjectNotFound");
            return output;
        }

        private static AgentClient RequireAgent(IGameRuntime runtime) => runtime as AgentClient ??
            throw new CapabilityMissingException("The active runtime does not expose the guarded Thing fixture operation.");
    }
}
