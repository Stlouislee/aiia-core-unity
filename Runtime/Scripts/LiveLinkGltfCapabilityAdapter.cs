using System;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using LiveLink.Network;
using Newtonsoft.Json.Linq;

namespace LiveLink
{
    /// <summary>Optional asset-capability bridge; the core package does not reference glTFast.</summary>
    public static class LiveLinkGltfCapabilityAdapter
    {
        private const string MissingExtensionMessage = "optional glTF support is not installed. Add 'com.unity.cloud.gltfast' 6.1.0 or newer to this Unity project.";
        private static Func<LiveLinkManager, object, JObject, Task<MCPResponse>> _handler;
        private static Func<LiveLinkManager, JObject, CancellationToken, Task<CapabilityResult>> _capabilityHandler;

        public static void RegisterCapability(
            Func<LiveLinkManager, JObject, CancellationToken, Task<CapabilityResult>> handler)
        {
            _capabilityHandler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        internal static Task<CapabilityResult> ExecuteCapabilityAsync(
            LiveLinkManager manager,
            JObject arguments,
            CancellationToken cancellationToken)
        {
            return _capabilityHandler != null
                ? _capabilityHandler(manager, arguments, cancellationToken)
                : Task.FromResult(CapabilityResult.Error(CapabilityErrorCodes.Unavailable, MissingExtensionMessage));
        }

        public static void Register(Func<LiveLinkManager, object, JObject, Task<MCPResponse>> handler)
        {
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        internal static Task<MCPResponse> ExecuteAsync(LiveLinkManager manager, object id, JObject arguments)
        {
            if (_handler != null) return _handler(manager, id, arguments);
            return Task.FromResult(new MCPResponse
            {
                Id = id,
                Result = new
                {
                    content = new[]
                    {
                        new
                        {
                            type = "text",
                            text = "Error executing spawn_gltf: optional glTF support is not installed. Add 'com.unity.cloud.gltfast' 6.1.0 or newer to this Unity project."
                        }
                    },
                    isError = true
                }
            });
        }
    }
}
