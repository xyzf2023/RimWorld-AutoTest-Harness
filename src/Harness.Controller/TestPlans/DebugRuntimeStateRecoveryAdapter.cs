using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal sealed class DebugRuntimeStateRecoveryAdapter : ITestPlanRecoveryAdapter
    {
        private const string StableTargetId = "DebugRuntimeState";
        private const string StateKind = "VanillaDebugRuntimeState";

        public async Task<CapturedPreState> CaptureAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            JsonObject state = await DebugRuntimeStateSemanticService.ObserveAsync(
                runtime,
                cancellationToken);
            JsonObject summary = new JsonObject();
            summary.Add("devMode", RequireBool(state, "devMode"));
            summary.Add("godMode", RequireBool(state, "godMode"));
            summary.Add("unlimitedPower", RequireBool(state, "unlimitedPower"));
            return new CapturedPreState
            {
                StableTargetId = StableTargetId,
                StateKind = StateKind,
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
            if (record == null || record.CapturedPreState == null)
                throw new InvalidOperationException("Debug runtime-state recovery requires captured pre-state.");
            if (!string.Equals(record.CapturedPreState.StateKind, StateKind, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "Unexpected captured debug state kind '" + record.CapturedPreState.StateKind + "'.");
            if (!string.Equals(record.CapturedPreState.StableTargetId, StableTargetId, StringComparison.Ordinal))
                throw new InvalidOperationException("Captured debug runtime-state target id is invalid.");

            bool devMode = RequireBool(record.CapturedPreState.Summary, "devMode");
            bool godMode = RequireBool(record.CapturedPreState.Summary, "godMode");
            bool unlimitedPower = RequireBool(record.CapturedPreState.Summary, "unlimitedPower");

            await DebugRuntimeStateSemanticService.EnsureAsync(
                runtime,
                devMode,
                godMode,
                unlimitedPower,
                cancellationToken);

            JsonObject verified = await DebugRuntimeStateSemanticService.ObserveAsync(
                runtime,
                cancellationToken);
            bool actualDev = RequireBool(verified, "devMode");
            bool actualGod = RequireBool(verified, "godMode");
            bool actualUnlimited = RequireBool(verified, "unlimitedPower");
            if (actualDev != devMode || actualGod != godMode || actualUnlimited != unlimitedPower)
            {
                return new RecoveryProof
                {
                    Kind = RecoveryProofKind.ExactRestore,
                    Status = RecoveryStatus.Failed,
                    VerificationSummary =
                        "Debug runtime-state recovery mismatch: expected devMode=" + devMode +
                        " godMode=" + godMode +
                        " unlimitedPower=" + unlimitedPower +
                        ", observed devMode=" + actualDev +
                        " godMode=" + actualGod +
                        " unlimitedPower=" + actualUnlimited + "."
                };
            }

            return new RecoveryProof
            {
                Kind = RecoveryProofKind.ExactRestore,
                Status = RecoveryStatus.Proven,
                VerificationSummary =
                    "Vanilla debug runtime state restored to devMode=" + devMode +
                    " godMode=" + godMode +
                    " unlimitedPower=" + unlimitedPower + "."
            };
        }

        private static bool RequireBool(JsonObject source, string name)
        {
            bool? value = SemanticJson.GetBool(source, name);
            if (!value.HasValue)
                throw new InvalidOperationException(
                    "Debug runtime-state recovery data is missing boolean '" + name + "'.");
            return value.Value;
        }
    }
}
