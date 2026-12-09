using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    /// <summary>
    /// Optional generic fixture surface over RimWorld's vanilla DebugAction tree.
    /// Discovery is read-only. Execution is policy-gated and limited by the
    /// companion to visible, active, leaf DebugActionType.Action nodes.
    /// </summary>
    internal interface IDeveloperActionRuntime
    {
        Task<JsonValue> ListDeveloperActionsAsync(
            string category,
            string label,
            string path,
            int? maxEntries,
            CancellationToken cancellationToken);

        Task<JsonValue> ExecuteDeveloperActionAsync(
            string path,
            string policy,
            CancellationToken cancellationToken);
    }
}
