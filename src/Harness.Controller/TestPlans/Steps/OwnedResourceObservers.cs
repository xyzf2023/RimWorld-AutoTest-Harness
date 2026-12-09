using System;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Controller.TestPlans.Steps
{
    /// <summary>
    /// Records the stable identity of a verified SpawnThing result and links it to
    /// the exact creator MutationRecord. M3-A3 recovery consumes only this linked
    /// ownership record; no Verse object instance is retained.
    /// </summary>
    internal sealed class SpawnThingOwnedResourceObserver : ITestPlanOwnedResourceObserver
    {
        public void ObserveSuccess(
            MutationLedger ledger,
            MutationRecord record,
            object result)
        {
            if (ledger == null) throw new ArgumentNullException("ledger");
            if (record == null) throw new ArgumentNullException("record");

            JsonObject payload = result as JsonObject;
            if (payload == null)
            {
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "<SpawnThing> succeeded without a structured result required for Harness-owned resource tracking.");
            }

            string thingId = SemanticJson.GetString(payload, "thingId");
            if (string.IsNullOrWhiteSpace(thingId))
            {
                throw new TestPlanException(
                    TestPlanErrorKind.StepError,
                    "<SpawnThing> succeeded without a stable thingId required for Harness-owned resource tracking.");
            }

            ledger.RecordOwnedResource(record, thingId, "Thing");
        }
    }
}
