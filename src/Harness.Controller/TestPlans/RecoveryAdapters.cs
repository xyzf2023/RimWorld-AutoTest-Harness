using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    /// <summary>
    /// Exact recovery for the Draft TestPlan step. The adapter captures only the
    /// pawn stable id and the drafted boolean, never a RimWorld runtime object.
    /// </summary>
    internal sealed class DraftRecoveryAdapter : ITestPlanRecoveryAdapter
    {
        public async Task<CapturedPreState> CaptureAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            string pawnId = context.ResolvePawnId(step.Attributes["pawn"]);
            PawnSnapshot snapshot = await PawnSemanticService.SnapshotAsync(
                runtime,
                pawnId,
                cancellationToken);

            JsonObject summary = new JsonObject();
            summary.Add("drafted", snapshot.Drafted);
            return new CapturedPreState
            {
                StableTargetId = pawnId,
                StateKind = "PawnDrafted",
                Summary = summary
            };
        }

        public void ObserveSuccess(MutationLedger ledger, MutationRecord record, object result)
        {
        }

        public void ObserveFailure(MutationLedger ledger, MutationRecord record, Exception exception)
        {
        }

        public async Task<RecoveryProof> RecoverAndVerifyAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            MutationRecord record,
            CancellationToken cancellationToken)
        {
            bool expected = ReadCapturedBool(record, "PawnDrafted", "drafted");
            string pawnId = record.CapturedPreState.StableTargetId;

            // ActionSemanticService.DraftAsync performs a fresh pre-read, applies the
            // requested state if needed, then reads again and verifies the result.
            await ActionSemanticService.DraftAsync(
                runtime,
                pawnId,
                expected,
                cancellationToken);

            // Keep the proof boundary explicit: Proven is based on a fresh state read,
            // not merely on a successful recovery command response.
            PawnSnapshot verified = await PawnSemanticService.SnapshotAsync(
                runtime,
                pawnId,
                cancellationToken);
            if (verified.Drafted != expected)
            {
                return Failed(
                    RecoveryProofKind.ExactRestore,
                    "Draft recovery verification mismatch for '" + pawnId +
                    "': expected drafted=" + expected +
                    ", observed drafted=" + verified.Drafted + ".");
            }

            return Proven(
                RecoveryProofKind.ExactRestore,
                "Pawn '" + pawnId + "' drafted state restored to captured value " + expected + ".");
        }

        private static bool ReadCapturedBool(
            MutationRecord record,
            string expectedStateKind,
            string property)
        {
            if (record == null || record.CapturedPreState == null)
                throw new InvalidOperationException("Recovery requires captured pre-state.");
            if (!string.Equals(record.CapturedPreState.StateKind, expectedStateKind, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "Unexpected captured state kind '" + record.CapturedPreState.StateKind + "'.");
            if (string.IsNullOrWhiteSpace(record.CapturedPreState.StableTargetId))
                throw new InvalidOperationException("Captured pre-state is missing a stable target id.");

            bool? value = SemanticJson.GetBool(record.CapturedPreState.Summary, property);
            if (!value.HasValue)
                throw new InvalidOperationException(
                    "Captured pre-state is missing boolean property '" + property + "'.");
            return value.Value;
        }

        private static RecoveryProof Proven(RecoveryProofKind kind, string summary)
        {
            return new RecoveryProof
            {
                Kind = kind,
                Status = RecoveryStatus.Proven,
                VerificationSummary = summary
            };
        }

        private static RecoveryProof Failed(RecoveryProofKind kind, string summary)
        {
            return new RecoveryProof
            {
                Kind = kind,
                Status = RecoveryStatus.Failed,
                VerificationSummary = summary
            };
        }
    }

    /// <summary>
    /// Exact recovery for the global pause state. The captured target id is a
    /// Controller-stable logical id; no game object is retained.
    /// </summary>
    internal sealed class PauseRecoveryAdapter : ITestPlanRecoveryAdapter
    {
        private const string StableTargetId = "GameState";

        public async Task<CapturedPreState> CaptureAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            bool paused = await GameSemanticService.ReadPausedAsync(runtime, cancellationToken);
            JsonObject summary = new JsonObject();
            summary.Add("paused", paused);
            return new CapturedPreState
            {
                StableTargetId = StableTargetId,
                StateKind = "GamePaused",
                Summary = summary
            };
        }

        public void ObserveSuccess(MutationLedger ledger, MutationRecord record, object result)
        {
        }

        public void ObserveFailure(MutationLedger ledger, MutationRecord record, Exception exception)
        {
        }

        public async Task<RecoveryProof> RecoverAndVerifyAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            MutationRecord record,
            CancellationToken cancellationToken)
        {
            bool expected = ReadCapturedPaused(record);
            await GameSemanticService.PauseAsync(runtime, expected, cancellationToken);

            // PauseAsync verifies the tool response; the proof additionally performs
            // an independent status read before declaring ExactRestore proven.
            bool verified = await GameSemanticService.ReadPausedAsync(runtime, cancellationToken);
            if (verified != expected)
            {
                return new RecoveryProof
                {
                    Kind = RecoveryProofKind.ExactRestore,
                    Status = RecoveryStatus.Failed,
                    VerificationSummary =
                        "Pause recovery verification mismatch: expected paused=" + expected +
                        ", observed paused=" + verified + "."
                };
            }

            return new RecoveryProof
            {
                Kind = RecoveryProofKind.ExactRestore,
                Status = RecoveryStatus.Proven,
                VerificationSummary = "Game pause state restored to captured value " + expected + "."
            };
        }

        private static bool ReadCapturedPaused(MutationRecord record)
        {
            if (record == null || record.CapturedPreState == null)
                throw new InvalidOperationException("Pause recovery requires captured pre-state.");
            if (!string.Equals(record.CapturedPreState.StateKind, "GamePaused", StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "Unexpected captured state kind '" + record.CapturedPreState.StateKind + "'.");
            if (!string.Equals(record.CapturedPreState.StableTargetId, StableTargetId, StringComparison.Ordinal))
                throw new InvalidOperationException("Pause recovery captured target id is invalid.");

            bool? value = SemanticJson.GetBool(record.CapturedPreState.Summary, "paused");
            if (!value.HasValue)
                throw new InvalidOperationException(
                    "Captured pre-state is missing boolean property 'paused'.");
            return value.Value;
        }
    }
}
