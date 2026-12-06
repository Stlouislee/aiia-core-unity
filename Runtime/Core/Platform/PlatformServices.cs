using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Execution;

namespace AIIA.Core.Platform
{
    public interface IPlatformCapabilities
    {
        bool SupportsInboundHosting { get; }
        bool SupportsOutboundConnections { get; }
        bool SupportsBackgroundThreads { get; }
        bool SupportsFileSystem { get; }
    }

    public interface IConnectionFactory
    {
        bool CanListen { get; }
        bool CanConnect { get; }
    }

    public interface IStorageProvider
    {
        Task<string> ReadTextAsync(string path, CancellationToken cancellationToken);
        Task WriteTextAsync(string path, string contents, CancellationToken cancellationToken);
    }

    public interface ICredentialProvider
    {
        string GetCredential(string name);
    }

    public interface IPlatformServices
    {
        IExecutionScheduler Scheduler { get; }
        IConnectionFactory Connections { get; }
        IStorageProvider Storage { get; }
        ICredentialProvider Credentials { get; }
        IPlatformCapabilities Capabilities { get; }
    }

    public sealed class EnvironmentCredentialProvider : ICredentialProvider
    {
        public string GetCredential(string name)
        {
            return string.IsNullOrWhiteSpace(name)
                ? null
                : System.Environment.GetEnvironmentVariable(name);
        }
    }
}
