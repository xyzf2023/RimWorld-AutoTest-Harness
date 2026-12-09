using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    /// <summary>
    /// Optional read-only directed discovery surface for the immediate children
    /// of one exact vanilla DebugActionNode parent path.
    /// </summary>
    internal interface IDeveloperActionChildrenRuntime
    {
        Task<JsonValue> ListDeveloperActionChildrenAsync(
            string parentPath,
            string category,
            string label,
            int? maxEntries,
            CancellationToken cancellationToken);
    }
}
