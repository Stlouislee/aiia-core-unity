using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;

namespace AIIA.Core.Connectivity
{
    /// <summary>
    /// In-process Gateway fixture. It is not a production multi-device platform.
    /// Pair it with <see cref="JsonCapabilityWireCodec"/> and <see cref="HttpRemoteCapabilityConnection"/>.
    /// </summary>
    public sealed class ReferenceCapabilityGateway : HttpMessageHandler
    {
        private readonly JsonCapabilityWireCodec _codec = new JsonCapabilityWireCodec();
        private readonly object _sync = new object();
        private readonly Dictionary<string, Entry> _entries =
            new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        public void Register(CapabilityDescriptor descriptor, Func<string, CapabilityResult> handler)
        {
            if (descriptor == null) throw new ArgumentNullException(nameof(descriptor));
            if (string.IsNullOrWhiteSpace(descriptor.Id))
                throw new ArgumentException("Capability id is required.", nameof(descriptor));
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            lock (_sync)
            {
                _entries[Key(descriptor.DeviceId, descriptor.Id)] = new Entry
                {
                    Descriptor = descriptor,
                    Handler = handler
                };
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = request.RequestUri == null ? string.Empty : request.RequestUri.AbsolutePath;
            if (request.Method == HttpMethod.Get && path.EndsWith("/capabilities", StringComparison.OrdinalIgnoreCase))
                return Json(_codec.SerializeDiscoverResponse(Snapshot()));

            if (request.Method == HttpMethod.Post &&
                path.IndexOf("/capabilities/", StringComparison.OrdinalIgnoreCase) >= 0 &&
                path.EndsWith("/invoke", StringComparison.OrdinalIgnoreCase))
            {
                string body;
                try
                {
                    body = request.Content == null
                        ? "{}"
                        : await request.Content.ReadAsStringAsync().ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                catch (Exception error) when (!(error is OperationCanceledException))
                {
                    return Json(_codec.SerializeInvokeResponse(CapabilityResult.Error(
                        CapabilityErrorCodes.InvalidRequest, error.Message)), HttpStatusCode.BadRequest);
                }
                CapabilityRequest invocation;
                try
                {
                    invocation = _codec.DeserializeInvokeRequest(body);
                }
                catch (Exception error)
                {
                    return Json(_codec.SerializeInvokeResponse(CapabilityResult.Error(
                        CapabilityErrorCodes.InvalidRequest, error.Message)), HttpStatusCode.BadRequest);
                }
                Entry entry;
                lock (_sync)
                {
                    _entries.TryGetValue(Key(invocation.Target, invocation.Id), out entry);
                }
                if (entry == null)
                {
                    return Json(_codec.SerializeInvokeResponse(
                        CapabilityResult.Error(CapabilityErrorCodes.NotFound, "Capability was not registered on the reference gateway.")),
                        HttpStatusCode.NotFound);
                }
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    return Json(_codec.SerializeInvokeResponse(entry.Handler(invocation.ArgumentsJson)));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error)
                {
                    return Json(_codec.SerializeInvokeResponse(CapabilityResult.Unknown(
                        CapabilityErrorCodes.OutcomeUnknown, error.Message)));
                }
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("{\"error\":\"not_found\"}", Encoding.UTF8, "application/json")
            };
        }

        private IReadOnlyList<CapabilityDescriptor> Snapshot()
        {
            lock (_sync)
            {
                var list = new List<CapabilityDescriptor>(_entries.Count);
                foreach (Entry entry in _entries.Values)
                    list.Add(entry.Descriptor);
                return list;
            }
        }

        private static string Key(string deviceId, string capabilityId)
        {
            return (string.IsNullOrWhiteSpace(deviceId) ? "local" : deviceId.Trim()) + "/" + capabilityId;
        }

        private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
        {
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body ?? "{}", Encoding.UTF8, JsonCapabilityWireCodec.JsonMediaType)
            };
        }

        private sealed class Entry
        {
            public CapabilityDescriptor Descriptor;
            public Func<string, CapabilityResult> Handler;
        }
    }
}
