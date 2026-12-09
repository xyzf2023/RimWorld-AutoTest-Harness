using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    /// <summary>
    /// Optional, built-in Agent UI surface. It stays separate from
    /// IGameRuntime so existing fakes do not need to implement UI methods.
    /// </summary>
    internal interface IUiInteractionRuntime
    {
        Task<JsonValue> GetUiStateAsync(CancellationToken cancellationToken);

        Task<JsonValue> GetUiLayoutAsync(
            string surfaceId,
            int timeoutMilliseconds,
            CancellationToken cancellationToken);

        Task<JsonValue> ClickUiTargetAsync(
            string targetId,
            int timeoutMilliseconds,
            CancellationToken cancellationToken);

        Task<JsonValue> ScrollUiTargetAsync(
            string targetId,
            double? deltaX,
            double? deltaY,
            double? targetX,
            double? targetY,
            int timeoutMilliseconds,
            CancellationToken cancellationToken);

        Task<JsonValue> PressAcceptAsync(CancellationToken cancellationToken);

        Task<JsonValue> PressCancelAsync(CancellationToken cancellationToken);

        Task<JsonValue> CloseWindowAsync(string windowType, CancellationToken cancellationToken);
    }

    internal interface IMainButtonInteractionRuntime
    {
        Task<JsonValue> ActivateMainButtonAsync(string defName, string operationId, string expectedView,
            string outcome, int timeoutMilliseconds, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Optional companion surface for real IMGUI text controls. Kept separate so
    /// stock-Agent UI fakes and deployments remain valid for non-text tests.
    /// </summary>
    internal interface IUiTextInteractionRuntime
    {
        Task<JsonValue> ReadUiSemanticStateAsync(
            string surfaceTargetId,
            int timeoutMilliseconds,
            CancellationToken cancellationToken);

        Task<JsonValue> FocusUiAsync(
            string surfaceTargetId,
            string source,
            double screenX,
            double screenY,
            double screenWidth,
            double screenHeight,
            string expectedValue,
            int timeoutMilliseconds,
            CancellationToken cancellationToken);

        Task<JsonValue> TypeTextAsync(
            string surfaceTargetId,
            string source,
            double screenX,
            double screenY,
            double screenWidth,
            double screenHeight,
            string expectedValue,
            string text,
            string mode,
            bool pressEnter,
            int timeoutMilliseconds,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Optional screenshot-only evidence surface. This is intentionally separate
    /// from IUiInteractionRuntime: taking a screenshot is an auxiliary evidence
    /// operation, not a UI action and not a reason to widen every UI fake.
    /// </summary>
    internal interface IUiEvidenceRuntime
    {
        Task<JsonValue> TakeScreenshotAsync(
            string fileName,
            bool includeTargets,
            string clipTargetId,
            int clipPadding,
            bool suppressMessage,
            CancellationToken cancellationToken);
    }
}
