using System.Collections.Generic;
using AIIA.Core.Capabilities;

namespace AIIA.Core.Connectivity
{
    /// <summary>
    /// Encodes and decodes the Gateway capability protocol without imposing a JSON
    /// serializer (or a Unity engine reference) on AIIA.Core.
    /// </summary>
    /// <remarks>
    /// Implementations can use System.Text.Json, Newtonsoft.Json, generated converters,
    /// or another protocol. Invocation arguments remain JSON strings on the neutral core
    /// contracts; implementations should embed <see cref="CapabilityRequest.ArgumentsJson"/>
    /// as JSON rather than serializing it as an escaped string.
    /// </remarks>
    public interface IRemoteCapabilityWireCodec
    {
        /// <summary>The request content and response Accept media type, without parameters.</summary>
        string MediaType { get; }

        /// <summary>Serializes a canonical request whose Target is the routed device id.</summary>
        string SerializeInvokeRequest(CapabilityRequest request);

        /// <summary>Decodes a successful discovery response.</summary>
        IReadOnlyList<CapabilityDescriptor> DeserializeDiscoverResponse(string responseBody);

        /// <summary>
        /// Decodes an invocation response. The connection also calls this for non-success
        /// HTTP responses so a Gateway's structured CapabilityResult error can be preserved.
        /// </summary>
        CapabilityResult DeserializeInvokeResponse(string responseBody);
    }
}
