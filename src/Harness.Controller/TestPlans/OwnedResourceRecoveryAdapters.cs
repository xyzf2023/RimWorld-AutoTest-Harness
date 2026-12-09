using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    /// <summary>
    /// M3-A3 recovery adapter for SpawnThing. Capture stores only immutable request
    /// metadata. The M3-A1 ownership observer records the stable thingId after the
    /// semantic spawn succeeds; this adapter then binds that id to the capture and,
    /// only when ResourceRecoveryPolicy covers the complete case, removes and
    /// independently verifies the linked Harness-owned Thing.
    /// </summary>
    internal sealed class SpawnThingRecoveryAdapter : ITestPlanRecoveryAdapter
    {
        private const string StateKind = "HarnessOwnedThingCreation";

        public Task<CapturedPreState> CaptureAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            TestStepModel step,
            CancellationToken cancellationToken)
        {
            if (context == null) throw new ArgumentNullException("context");
            if (step == null) throw new ArgumentNullException("step");

            string defName = context.ResolveString(step.Attributes["defName"]);
            int x = context.ResolveInt(step.Attributes["x"], "<SpawnThing x>");
            int z = context.ResolveInt(step.Attributes["z"], "<SpawnThing z>");
            if (string.IsNullOrWhiteSpace(defName))
                throw new InvalidOperationException("SpawnThing recovery capture requires a non-empty defName.");

            JsonObject summary = new JsonObject();
            summary.Add("defName", defName);
            summary.Add("x", x);
            summary.Add("z", z);
            summary.Add("loadGeneration", context.SnapshotDomain.LoadGeneration);
            return Task.FromResult(new CapturedPreState
            {
                StableTargetId = null,
                StateKind = StateKind,
                Summary = summary
            });
        }

        public void ObserveSuccess(
            MutationLedger ledger,
            MutationRecord record,
            object result)
        {
            ValidateRecord(record);
            JsonObject payload = result as JsonObject;
            if (payload == null)
                throw new InvalidOperationException("SpawnThing recovery requires a structured semantic result.");

            string thingId = SemanticJson.GetString(payload, "thingId");
            string resultDefName = SemanticJson.GetString(payload, "defName");
            string expectedDefName = ReadCapturedDefName(record);
            if (string.IsNullOrWhiteSpace(thingId))
                throw new InvalidOperationException("SpawnThing recovery requires the stable thingId from the semantic result.");
            if (!string.Equals(resultDefName, expectedDefName, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "SpawnThing recovery identity mismatch: captured defName='" + expectedDefName +
                    "', result defName='" + resultDefName + "'.");

            if (record.OwnedResources.Count != 1)
                throw new InvalidOperationException(
                    "SpawnThing recovery requires exactly one linked Harness-owned resource; observed " +
                    record.OwnedResources.Count + ".");
            OwnedResourceRecord owned = record.OwnedResources[0];
            if (!string.Equals(owned.StableId, thingId, StringComparison.Ordinal) ||
                !string.Equals(owned.ResourceKind, "Thing", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "SpawnThing linked ownership record does not match the semantic result stable identity.");
            }

            record.CapturedPreState.StableTargetId = thingId;
            string gameId = SemanticJson.GetString(payload, "gameId");
            if (!string.IsNullOrWhiteSpace(gameId)) record.CapturedPreState.Summary.Add("gameId", gameId);
        }

        public void ObserveFailure(
            MutationLedger ledger,
            MutationRecord record,
            Exception exception)
        {
            // Execution failure remains authoritative. If a side effect occurred but
            // no stable ownership identity was observed, the ledger stays
            // FailedPossiblyMutated/untrusted rather than guessing a cleanup target.
        }

        public async Task<RecoveryProof> RecoverAndVerifyAsync(
            IGameRuntime runtime,
            TestPlanContext context,
            MutationRecord record,
            CancellationToken cancellationToken)
        {
            ValidateRecord(record);
            string thingId = record.CapturedPreState.StableTargetId;
            string defName = ReadCapturedDefName(record);
            if (string.IsNullOrWhiteSpace(thingId))
                throw new InvalidOperationException("SpawnThing recovery has no captured stable thingId.");
            if (record.OwnedResources.Count != 1)
                throw new InvalidOperationException(
                    "SpawnThing recovery requires exactly one linked Harness-owned resource.");

            OwnedResourceRecord owned = record.OwnedResources[0];
            if (owned.Epoch != record.Epoch ||
                !string.Equals(owned.StableId, thingId, StringComparison.Ordinal) ||
                !string.Equals(owned.ResourceKind, "Thing", StringComparison.Ordinal) ||
                (owned.ResourceEffect & ResourceEffect.CreatesHarnessOwned) == 0)
            {
                throw new InvalidOperationException(
                    "SpawnThing recovery refused an ownership record that does not exactly match its creator mutation.");
            }

            JsonObject removed = await ThingSemanticService.DestroyOwnedAsync(
                runtime,
                thingId,
                defName,
                cancellationToken,
                SemanticJson.GetString(record.CapturedPreState.Summary, "gameId"));
            bool? verified = SemanticJson.GetBool(removed, "verified");
            bool? isRemoved = SemanticJson.GetBool(removed, "removed");
            if (verified != true || isRemoved != true)
            {
                return new RecoveryProof
                {
                    Kind = RecoveryProofKind.ResourceRemoved,
                    Status = RecoveryStatus.Failed,
                    VerificationSummary =
                        "Owned Thing removal semantic service returned without verified removal for '" + thingId + "'."
                };
            }

            return new RecoveryProof
            {
                Kind = RecoveryProofKind.ResourceRemoved,
                Status = RecoveryStatus.Proven,
                VerificationSummary =
                    "Harness-owned Thing '" + thingId + "' (" + defName +
                    ") was removed with DestroyMode.Vanish and independently verified absent from live map Thing resolution."
            };
        }

        internal static async Task<JsonObject> RemoveOwnedAsync(
            IGameRuntime runtime, TestPlanContext context, string thingId, CancellationToken cancellationToken)
        {
            MutationLedger ledger = context.Mutations;
            long generation = context.SnapshotDomain.LoadGeneration;
            var creators = ledger.Mutations.Where(record =>
                record.Epoch == ledger.CurrentEpoch && record.Element == "SpawnThing" &&
                record.Outcome == MutationExecutionOutcome.Succeeded &&
                record.CapturedPreState != null && record.CapturedPreState.StableTargetId == thingId &&
                SemanticJson.GetLong(record.CapturedPreState.Summary, "loadGeneration") == generation &&
                record.OwnedResources.Count == 1 && record.OwnedResources[0].RecoveryStatus == RecoveryStatus.NotAttempted)
                .Take(2).ToArray();
            if (string.IsNullOrWhiteSpace(thingId) || creators.Length != 1)
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "<RemoveOwnedThing> requires one live SpawnThing identity owned by this case in the current loaded game.");

            MutationRecord creator = creators[0];
            string defName = ReadCapturedDefName(creator);
            string gameId = SemanticJson.GetString(creator.CapturedPreState.Summary, "gameId");
            if (string.IsNullOrWhiteSpace(gameId))
                throw new TestPlanException(TestPlanErrorKind.StepError,
                    "<RemoveOwnedThing> requires the Game identity from the original SpawnThing receipt.");

            JsonObject removed = await ThingSemanticService.DestroyOwnedAsync(runtime, thingId, defName, cancellationToken, gameId);
            ledger.ApplyRecoveryProof(creator, new RecoveryProof
            {
                Kind = RecoveryProofKind.ResourceRemoved,
                Status = RecoveryStatus.Proven,
                VerificationSummary = "RemoveOwnedThing verified physical removal of '" + thingId + "' with DestroyMode.Vanish."
            });
            return removed;
        }

        private static void ValidateRecord(MutationRecord record)
        {
            if (record == null || record.CapturedPreState == null)
                throw new InvalidOperationException("SpawnThing recovery requires captured creation metadata.");
            if (!string.Equals(record.CapturedPreState.StateKind, StateKind, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "Unexpected SpawnThing captured state kind '" + record.CapturedPreState.StateKind + "'.");
            if ((record.RecoveryCapability & RecoveryCapability.DestroyCreatedResource) == 0 ||
                (record.ResourceEffect & ResourceEffect.CreatesHarnessOwned) == 0)
            {
                throw new InvalidOperationException(
                    "SpawnThing recovery record does not declare the required owned-resource metadata.");
            }
        }

        private static string ReadCapturedDefName(MutationRecord record)
        {
            string defName = SemanticJson.GetString(record.CapturedPreState.Summary, "defName");
            if (string.IsNullOrWhiteSpace(defName))
                throw new InvalidOperationException("SpawnThing recovery capture is missing defName.");
            return defName;
        }
    }
}
