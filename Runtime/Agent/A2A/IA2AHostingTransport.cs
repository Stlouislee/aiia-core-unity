using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace LiveLink.Agent.A2A
{
    /// <summary>
    /// Interchangeable listener implementation. Protocol, ownership and authorization decisions
    /// remain in A2AHostServer. This keeps a small managed-TCP path available where a full
    /// .NET-hosted server would be an unverified dependency on Unity devices.
    /// </summary>
    public interface IA2AHostingTransport
    {
        int Port { get; }
        bool IsRunning { get; }

        void Start(
            Func<TcpClient, CancellationToken, Task> handleClientAsync,
            CancellationToken cancellationToken);

        void Stop();
    }
}
