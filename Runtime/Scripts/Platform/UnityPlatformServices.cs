using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Execution;
using AIIA.Core.Platform;

namespace LiveLink.Platform
{
    public sealed class UnityPlatformServices : IPlatformServices
    {
        public UnityPlatformServices()
        {
            Scheduler = new UnityMainThreadScheduler();
            Connections = new UnityConnectionFactory();
            Credentials = new EnvironmentCredentialProvider();
#if UNITY_WEBGL && !UNITY_EDITOR
            Capabilities = new UnityPlatformCapabilities(false, true, false, false);
            Storage = new UnsupportedStorageProvider();
#else
            Capabilities = new UnityPlatformCapabilities(true, true, true, true);
            Storage = new FileStorageProvider();
#endif
        }

        public IExecutionScheduler Scheduler { get; }
        public IConnectionFactory Connections { get; }
        public IStorageProvider Storage { get; }
        public ICredentialProvider Credentials { get; }
        public IPlatformCapabilities Capabilities { get; }

        private sealed class UnityConnectionFactory : IConnectionFactory
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            public bool CanListen => false;
#else
            public bool CanListen => true;
#endif
            public bool CanConnect => true;
        }

        private sealed class UnityPlatformCapabilities : IPlatformCapabilities
        {
            internal UnityPlatformCapabilities(bool inbound, bool outbound, bool threads, bool files)
            {
                SupportsInboundHosting = inbound;
                SupportsOutboundConnections = outbound;
                SupportsBackgroundThreads = threads;
                SupportsFileSystem = files;
            }
            public bool SupportsInboundHosting { get; }
            public bool SupportsOutboundConnections { get; }
            public bool SupportsBackgroundThreads { get; }
            public bool SupportsFileSystem { get; }
        }

        private sealed class FileStorageProvider : IStorageProvider
        {
            public async Task<string> ReadTextAsync(string path, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string result = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return result;
            }

            public async Task WriteTextAsync(string path, string contents, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                await File.WriteAllTextAsync(path, contents, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        private sealed class UnsupportedStorageProvider : IStorageProvider
        {
            public Task<string> ReadTextAsync(string path, CancellationToken cancellationToken)
            {
                throw new PlatformNotSupportedException("Direct file storage is unavailable in WebGL; inject a browser storage provider.");
            }
            public Task WriteTextAsync(string path, string contents, CancellationToken cancellationToken)
            {
                throw new PlatformNotSupportedException("Direct file storage is unavailable in WebGL; inject a browser storage provider.");
            }
        }
    }
}
