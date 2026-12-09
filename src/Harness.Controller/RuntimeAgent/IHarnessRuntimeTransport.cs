using System.Threading;
using System.Threading.Tasks;

namespace RimWorldAutoTestHarness.Controller.RuntimeAgent
{
    /// <summary>
    /// Local persistent transport abstraction for the in-process Harness Runtime
    /// Agent. Future transports (TCP, shared memory) can implement this without
    /// touching semantic services.
    /// </summary>
    internal interface IHarnessRuntimeTransport
    {
        bool IsConnected { get; }

        Task ConnectAsync(string pipeName, CancellationToken cancellationToken);

        Task<string> RequestAsync(
            string requestJson,
            int timeoutSeconds,
            CancellationToken cancellationToken);

        void Disconnect();
    }
}
