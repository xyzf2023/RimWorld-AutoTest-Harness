using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class ActionSemanticService
    {
        private static readonly TimeSpan MovePollInterval = TimeSpan.FromMilliseconds(250);

        public static async Task<JsonObject> DraftAsync(
            IGameRuntime runtime,
            string pawnId,
            bool drafted,
            CancellationToken cancellationToken)
        {
            PawnSnapshot before = await PawnSemanticService.SnapshotAsync(runtime, pawnId, cancellationToken);
            bool changed = before.Drafted != drafted;

            if (changed)
            {
                JsonObject result = SemanticJson.ResultObject(
                    await runtime.SetDraftAsync(pawnId, drafted, cancellationToken),
                    "set_draft returned a non-object result.");
            }

            PawnSnapshot after = await PawnSemanticService.SnapshotAsync(runtime, pawnId, cancellationToken);
            if (after.Drafted != drafted)
            {
                JsonObject details = new JsonObject();
                details.Add("pawnId", pawnId);
                details.Add("requestedDrafted", drafted);
                details.Add("beforeDrafted", before.Drafted);
                details.Add("afterDrafted", after.Drafted);
                throw new SemanticException(
                    SemanticErrorKind.SemanticVerificationFailed,
                    "set_draft reported success but the drafted state did not change as requested.",
                    details);
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "action.draft");
            output.Add("pawnId", pawnId);
            output.Add("requestedDrafted", drafted);
            output.Add("beforeDrafted", before.Drafted);
            output.Add("afterDrafted", after.Drafted);
            output.Add("changed", changed);
            output.Add("verified", true);
            return output;
        }

        public static async Task<JsonObject> MoveAsync(
            IGameRuntime runtime,
            string pawnId,
            int targetX,
            int targetZ,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            PawnSnapshot before = await PawnSemanticService.SnapshotAsync(runtime, pawnId, cancellationToken);
            if (before.Dead || before.Downed)
            {
                throw new SemanticException(
                    SemanticErrorKind.ActionRejected,
                    "Pawn cannot move because it is dead or downed.",
                    BuildPawnDetails(before));
            }

            if (before.X == targetX && before.Z == targetZ)
            {
                throw new SemanticException(
                    SemanticErrorKind.InvalidTarget,
                    "Target cell is the same as the pawn's current cell.",
                    BuildTargetDetails(before, targetX, targetZ));
            }

            JsonValue cellValue;
            try
            {
                cellValue = await runtime.GetCellInfoAsync(targetX, targetZ, cancellationToken);
            }
            catch (ToolCallFailedException ex)
            {
                throw new SemanticException(
                    SemanticErrorKind.InvalidTarget,
                    "Target cell was rejected by RimWorld: " + ex.Message,
                    BuildTargetDetails(before, targetX, targetZ));
            }

            JsonObject cellResult = SemanticJson.ResultObject(
                cellValue,
                "get_cell_info returned a non-object result.");
            JsonObject cell = SemanticJson.GetObject(cellResult, "cell");
            bool? walkable = SemanticJson.GetBool(cell, "walkable");
            if (!walkable.HasValue || !walkable.Value)
            {
                throw new SemanticException(
                    SemanticErrorKind.InvalidTarget,
                    "Target cell is not walkable.",
                    BuildTargetDetails(before, targetX, targetZ));
            }

            bool initialPaused = await GameSemanticService.ReadPausedAsync(runtime, cancellationToken);

            await runtime.SelectPawnAsync(pawnId, cancellationToken);

            if (!before.Drafted)
            {
                await DraftAsync(runtime, pawnId, true, cancellationToken);
            }

            long ticksBefore = await GameSemanticService.ReadTicksAsync(runtime, cancellationToken);

            JsonValue orderValue = await runtime.OpenContextMenuAtCellAsync(targetX, targetZ, cancellationToken);
            string operationId = SemanticJson.GetOperationId(orderValue);

            PawnSnapshot afterOrder = await PawnSemanticService.SnapshotAsync(runtime, pawnId, cancellationToken);
            string observedJob = afterOrder.Job;

            if (initialPaused)
            {
                await runtime.PauseGameAsync(false, cancellationToken);
            }

            System.Diagnostics.Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
            PawnSnapshot last = afterOrder;
            bool reached = false;

            while (stopwatch.Elapsed < timeout)
            {
                await Task.Delay(MovePollInterval, cancellationToken);
                last = await PawnSemanticService.SnapshotAsync(runtime, pawnId, cancellationToken);

                if (last.Dead || last.Downed)
                {
                    await RestorePauseAsync(runtime, initialPaused, cancellationToken);
                    throw new SemanticException(
                        SemanticErrorKind.ActionRejected,
                        "Pawn became dead or downed during the move.",
                        BuildMoveFailureDetails(before, targetX, targetZ, last, operationId));
                }

                if (last.X == targetX && last.Z == targetZ)
                {
                    reached = true;
                    break;
                }
            }

            long ticksEnd = await GameSemanticService.ReadTicksAsync(runtime, cancellationToken);
            await RestorePauseAsync(runtime, initialPaused, cancellationToken);

            if (!reached)
            {
                JsonObject details = BuildMoveFailureDetails(before, targetX, targetZ, last, operationId);
                details.Add("timeoutSeconds", (long)timeout.TotalSeconds);
                throw new SemanticException(
                    SemanticErrorKind.SemanticTimeout,
                    "Pawn did not reach the target cell before the timeout.",
                    details);
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "action.move");
            output.Add("pawnId", pawnId);
            output.Add("start", SemanticJson.PositionObject(before.X, before.Z));
            output.Add("target", SemanticJson.PositionObject(targetX, targetZ));
            output.Add("end", SemanticJson.PositionObject(last.X, last.Z));
            if (!string.IsNullOrEmpty(operationId))
            {
                output.Add("operationId", operationId);
            }

            if (!string.IsNullOrEmpty(observedJob))
            {
                output.Add("jobDef", observedJob);
            }

            output.Add("reached", true);
            output.Add("elapsedGameTicks", ticksEnd - ticksBefore);
            output.Add("verified", true);
            return output;
        }

        private static async Task RestorePauseAsync(
            IGameRuntime runtime,
            bool initialPaused,
            CancellationToken cancellationToken)
        {
            if (initialPaused)
            {
                await runtime.PauseGameAsync(true, cancellationToken);
            }
        }

        private static JsonObject BuildPawnDetails(PawnSnapshot pawn)
        {
            JsonObject details = new JsonObject();
            details.Add("pawnId", pawn.PawnId);
            details.Add("dead", pawn.Dead);
            details.Add("downed", pawn.Downed);
            return details;
        }

        private static JsonObject BuildTargetDetails(PawnSnapshot pawn, int targetX, int targetZ)
        {
            JsonObject details = new JsonObject();
            details.Add("pawnId", pawn.PawnId);
            details.Add("start", SemanticJson.PositionObject(pawn.X, pawn.Z));
            details.Add("target", SemanticJson.PositionObject(targetX, targetZ));
            return details;
        }

        private static JsonObject BuildMoveFailureDetails(
            PawnSnapshot pawn,
            int targetX,
            int targetZ,
            PawnSnapshot last,
            string operationId)
        {
            JsonObject details = new JsonObject();
            details.Add("pawnId", pawn.PawnId);
            details.Add("start", SemanticJson.PositionObject(pawn.X, pawn.Z));
            details.Add("target", SemanticJson.PositionObject(targetX, targetZ));
            details.Add("lastObservedPosition", SemanticJson.PositionObject(last.X, last.Z));
            details.Add("lastObservedJob", last.Job);
            if (!string.IsNullOrEmpty(operationId))
            {
                details.Add("operationId", operationId);
            }

            return details;
        }
    }
}
