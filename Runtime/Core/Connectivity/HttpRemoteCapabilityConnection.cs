using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;

namespace AIIA.Core.Connectivity
{
    /// <summary>
    /// HTTP Capability Gateway connection. The Gateway base address is an API root;
    /// for example, https://gateway.example/v1/ uses GET capabilities and
    /// POST devices/{deviceId}/capabilities/{capabilityId}/invoke below that root.
    /// </summary>
    /// <remarks>
    /// HTTPS is required except for explicit loopback development endpoints. There is no
    /// implicit retry: a mutation is never replayed after an ambiguous transport outcome.
    /// Discovery caching, generations, and last-known-good policy belong to the provider.
    /// </remarks>
    public sealed class HttpRemoteCapabilityConnection : IRemoteCapabilityConnection, IDisposable
    {
        public const string DiscoveryRelativePath = "capabilities";

        private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(30);

        private readonly HttpClient _httpClient;
        private readonly IRemoteCapabilityWireCodec _codec;
        private readonly Func<CancellationToken, Task<string>> _credentialProvider;
        private readonly Uri _gatewayBaseAddress;
        private readonly string _mediaType;
        private readonly bool _ownsHttpClient;
        private bool _disposed;

        /// <summary>Uses an existing HttpClient; the caller retains ownership of it.</summary>
        public HttpRemoteCapabilityConnection(
            Uri gatewayBaseAddress,
            HttpClient httpClient,
            IRemoteCapabilityWireCodec codec,
            Func<CancellationToken, Task<string>> credentialProvider = null,
            TimeSpan? requestTimeout = null)
        {
            if (httpClient == null) throw new ArgumentNullException(nameof(httpClient));
            _httpClient = httpClient;
            _gatewayBaseAddress = ValidateGatewayBaseAddress(gatewayBaseAddress);
            _codec = codec ?? throw new ArgumentNullException(nameof(codec));
            _credentialProvider = credentialProvider;
            RequestTimeout = ValidateRequestTimeout(requestTimeout);
            _mediaType = ValidateMediaType(codec.MediaType);
        }

        /// <summary>
        /// Creates an HttpClient around an injected handler. Disposing this connection
        /// disposes that client and the handler chain.
        /// </summary>
        public HttpRemoteCapabilityConnection(
            Uri gatewayBaseAddress,
            HttpMessageHandler handler,
            IRemoteCapabilityWireCodec codec,
            Func<CancellationToken, Task<string>> credentialProvider = null,
            TimeSpan? requestTimeout = null)
            : this(
                gatewayBaseAddress,
                CreateHttpClient(handler),
                codec,
                credentialProvider,
                requestTimeout)
        {
            _ownsHttpClient = true;
        }

        /// <summary>
        /// Maximum time for one HTTP operation. A positive CapabilityRequest timeout
        /// further shortens invocation timeout. Use Timeout.InfiniteTimeSpan to disable
        /// only this connection-level deadline; caller cancellation still applies.
        /// </summary>
        public TimeSpan RequestTimeout { get; }

        public async Task<IReadOnlyList<CapabilityDescriptor>> DiscoverAsync(
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            using (var request = new HttpRequestMessage(
                HttpMethod.Get,
                new Uri(_gatewayBaseAddress, DiscoveryRelativePath)))
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(_mediaType));
                GatewayResponse response = await SendAsync(
                    request, RequestTimeout, "discovery", cancellationToken).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    throw new HttpRequestException(
                        "Gateway discovery failed with HTTP " + response.StatusDescription + ".");
                }

                try
                {
                    IReadOnlyList<CapabilityDescriptor> descriptors =
                        _codec.DeserializeDiscoverResponse(response.Body);
                    if (descriptors == null)
                        throw new InvalidDataException("Gateway discovery response decoded to null.");
                    return descriptors;
                }
                catch (Exception ex)
                {
                    if (ex is InvalidDataException && ex.InnerException == null)
                        throw;
                    throw new InvalidDataException("Gateway discovery response was malformed.", ex);
                }
            }
        }

        public async Task<CapabilityResult> InvokeAsync(
            CapabilityRequest request,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            CapabilityRequest routedRequest;
            string relativePath;
            string routingError;
            if (!TryCreateInvocation(request, out routedRequest, out relativePath, out routingError))
                return CapabilityResult.Error(CapabilityErrorCodes.InvalidRequest, routingError);

            cancellationToken.ThrowIfCancellationRequested();

            string requestBody = _codec.SerializeInvokeRequest(routedRequest);
            if (requestBody == null)
                throw new InvalidDataException("The capability wire codec returned a null request body.");

            using (var httpRequest = new HttpRequestMessage(
                HttpMethod.Post,
                new Uri(_gatewayBaseAddress, relativePath)))
            {
                httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(_mediaType));
                httpRequest.Content = new StringContent(requestBody, Encoding.UTF8, _mediaType);

                GatewayResponse response;
                TimeSpan timeout = GetInvocationTimeout(routedRequest);
                bool dispatchStarted = false;
                try
                {
                    response = await SendAsync(
                        httpRequest, timeout, "invocation", cancellationToken,
                        () => dispatchStarted = true).ConfigureAwait(false);
                }
                catch (TimeoutException ex)
                {
                    if (!dispatchStarted)
                        return CapabilityResult.Error(CapabilityErrorCodes.Timeout, ex.Message);
                    return CapabilityResult.Unknown(
                        CapabilityErrorCodes.Timeout,
                        ex.Message + " The invocation may have reached the Gateway; its final outcome is unknown.");
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is IOException)
                {
                    if (!dispatchStarted)
                        return CapabilityResult.Error(CapabilityErrorCodes.Unavailable, ex.Message);
                    return CapabilityResult.Unknown(
                        CapabilityErrorCodes.Unavailable,
                        "Gateway invocation transport failed: " + ex.Message +
                        " The request may have been sent; its final outcome is unknown.");
                }

                if (!response.IsSuccessStatusCode)
                    return DecodeHttpError(response);

                try
                {
                    CapabilityResult result = _codec.DeserializeInvokeResponse(response.Body);
                    return result ?? CapabilityResult.Unknown(
                        CapabilityErrorCodes.OutcomeUnknown,
                        "Gateway returned HTTP " + response.StatusDescription +
                        ", but the invocation response decoded to null. The final outcome is unknown.");
                }
                catch (Exception ex)
                {
                    return CapabilityResult.Unknown(
                        CapabilityErrorCodes.OutcomeUnknown,
                        "Gateway returned HTTP " + response.StatusDescription +
                        ", but the invocation response was malformed: " + ex.Message +
                        " The final outcome is unknown.");
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_ownsHttpClient)
                _httpClient.Dispose();
        }

        private static HttpClient CreateHttpClient(HttpMessageHandler handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            return new HttpClient(handler, true);
        }

        private static Uri ValidateGatewayBaseAddress(Uri gatewayBaseAddress)
        {
            if (gatewayBaseAddress == null)
                throw new ArgumentNullException(nameof(gatewayBaseAddress));
            if (!gatewayBaseAddress.IsAbsoluteUri)
                throw new ArgumentException("The Gateway base address must be absolute.", nameof(gatewayBaseAddress));
            if (!string.IsNullOrEmpty(gatewayBaseAddress.Query) ||
                !string.IsNullOrEmpty(gatewayBaseAddress.Fragment))
            {
                throw new ArgumentException(
                    "The Gateway base address cannot contain a query or fragment.",
                    nameof(gatewayBaseAddress));
            }

            bool https = string.Equals(gatewayBaseAddress.Scheme, Uri.UriSchemeHttps,
                StringComparison.OrdinalIgnoreCase);
            bool loopbackHttp = string.Equals(gatewayBaseAddress.Scheme, Uri.UriSchemeHttp,
                StringComparison.OrdinalIgnoreCase) && gatewayBaseAddress.IsLoopback;
            if (!https && !loopbackHttp)
            {
                throw new ArgumentException(
                    "Gateway connections require HTTPS; HTTP is allowed only for loopback endpoints.",
                    nameof(gatewayBaseAddress));
            }

            string normalized = gatewayBaseAddress.AbsoluteUri;
            if (!normalized.EndsWith("/", StringComparison.Ordinal))
                normalized += "/";
            return new Uri(normalized, UriKind.Absolute);
        }

        private static TimeSpan ValidateRequestTimeout(TimeSpan? requestTimeout)
        {
            TimeSpan value = requestTimeout ?? DefaultRequestTimeout;
            if (value != Timeout.InfiniteTimeSpan && value <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(requestTimeout),
                    "Request timeout must be positive or Timeout.InfiniteTimeSpan.");
            return value;
        }

        private static string ValidateMediaType(string mediaType)
        {
            if (string.IsNullOrWhiteSpace(mediaType))
                throw new ArgumentException("The wire codec must supply a media type.", nameof(mediaType));
            return new MediaTypeHeaderValue(mediaType.Trim()).ToString();
        }

        private TimeSpan GetInvocationTimeout(CapabilityRequest request)
        {
            if (request.TimeoutMilliseconds <= 0)
                return RequestTimeout;

            TimeSpan requestTimeout = TimeSpan.FromMilliseconds(request.TimeoutMilliseconds);
            return RequestTimeout == Timeout.InfiniteTimeSpan || requestTimeout < RequestTimeout
                ? requestTimeout
                : RequestTimeout;
        }

        private static bool TryCreateInvocation(
            CapabilityRequest request,
            out CapabilityRequest routedRequest,
            out string relativePath,
            out string error)
        {
            routedRequest = null;
            relativePath = null;
            error = null;
            if (request == null)
            {
                error = "Capability request is required.";
                return false;
            }

            string target = string.IsNullOrWhiteSpace(request.Target) ? "local" : request.Target.Trim();
            CapabilityAddress address;
            try
            {
                if (target.StartsWith("aiia://", StringComparison.OrdinalIgnoreCase))
                {
                    if (!CapabilityAddress.TryParse(target, out address))
                    {
                        error = "Invalid AIIA capability address: " + request.Target;
                        return false;
                    }
                    if (!string.IsNullOrWhiteSpace(request.Id) &&
                        !string.Equals(request.Id.Trim(), address.CapabilityId,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        error = "The request capability id does not match its AIIA target address.";
                        return false;
                    }
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(request.Id))
                    {
                        error = "Capability id is required.";
                        return false;
                    }
                    address = new CapabilityAddress(target, request.Id);
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is UriFormatException)
            {
                error = ex.Message;
                return false;
            }

            // Do not mutate the caller's object. Codec and path see the same canonical route.
            routedRequest = new CapabilityRequest
            {
                Id = address.CapabilityId,
                Target = address.DeviceId,
                ArgumentsJson = request.ArgumentsJson,
                TimeoutMilliseconds = request.TimeoutMilliseconds,
                Context = request.Context,
                RequestId = request.RequestId,
                IdempotencyKey = request.IdempotencyKey
            };
            relativePath = "devices/" + Uri.EscapeDataString(address.DeviceId) +
                           "/capabilities/" + Uri.EscapeDataString(address.CapabilityId) + "/invoke";
            return true;
        }

        private CapabilityResult DecodeHttpError(GatewayResponse response)
        {
            string httpErrorCode = "http_" + ((int)response.StatusCode)
                .ToString(CultureInfo.InvariantCulture);
            string statusMessage = "Gateway invocation failed with HTTP " +
                                   response.StatusDescription + ".";

            try
            {
                CapabilityResult gatewayError = _codec.DeserializeInvokeResponse(response.Body);
                if (gatewayError != null && !gatewayError.Success &&
                    !string.IsNullOrWhiteSpace(gatewayError.ErrorCode))
                {
                    // Preserve Gateway error code, message, and output verbatim.
                    return gatewayError;
                }

                string detail = gatewayError != null ? gatewayError.ErrorMessage : null;
                return UnstructuredHttpFailure(response, httpErrorCode,
                    string.IsNullOrWhiteSpace(detail) ? statusMessage : statusMessage + " " + detail,
                    gatewayError == null ? "null" : gatewayError.OutputJson);
            }
            catch (Exception ex)
            {
                return UnstructuredHttpFailure(response, httpErrorCode,
                    statusMessage + " The error response was malformed: " + ex.Message);
            }
        }

        private static CapabilityResult UnstructuredHttpFailure(
            GatewayResponse response, string errorCode, string message, string outputJson = "null")
        {
            // A proxy can generate a timeout or 5xx after a downstream operation committed.
            if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.RequestTimeout)
                return CapabilityResult.Unknown(errorCode, message + " The final outcome is unknown.", outputJson);
            return CapabilityResult.Error(errorCode, message, outputJson);
        }

        private async Task<GatewayResponse> SendAsync(
            HttpRequestMessage request,
            TimeSpan timeout,
            string operation,
            CancellationToken cancellationToken,
            Action onDispatch = null)
        {
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                if (timeout != Timeout.InfiniteTimeSpan)
                    linkedCts.CancelAfter(timeout);

                try
                {
                    if (_credentialProvider != null)
                    {
                        Task<string> credentialTask = _credentialProvider(linkedCts.Token);
                        if (credentialTask == null)
                            throw new InvalidOperationException("The credential provider returned a null task.");
                        string credential = await credentialTask.ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(credential))
                        {
                            request.Headers.Authorization =
                                new AuthenticationHeaderValue("Bearer", credential);
                        }
                    }

                    linkedCts.Token.ThrowIfCancellationRequested();
                    onDispatch?.Invoke();
                    using (HttpResponseMessage response = await _httpClient.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        linkedCts.Token).ConfigureAwait(false))
                    {
                        string body;
                        // ReadAsStringAsync has no token on all Unity-supported runtimes.
                        // Disposing the response on cancellation also aborts an in-flight body read.
                        using (CancellationTokenRegistration registration =
                            linkedCts.Token.Register(() => response.Dispose()))
                        {
                            body = response.Content == null
                                ? string.Empty
                                : await ReadBoundedBodyAsync(response.Content, linkedCts.Token).ConfigureAwait(false);
                        }

                        return new GatewayResponse(response.StatusCode, response.ReasonPhrase, body);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    throw CreateTimeout(operation, timeout, ex);
                }
                catch (ObjectDisposedException ex) when (linkedCts.IsCancellationRequested)
                {
                    if (cancellationToken.IsCancellationRequested)
                        throw new OperationCanceledException("Gateway request was cancelled.", ex, cancellationToken);
                    throw CreateTimeout(operation, timeout, ex);
                }
                catch (HttpRequestException ex) when (linkedCts.IsCancellationRequested)
                {
                    if (cancellationToken.IsCancellationRequested)
                        throw new OperationCanceledException("Gateway request was cancelled.", ex, cancellationToken);
                    throw CreateTimeout(operation, timeout, ex);
                }
            }
        }

        private static async Task<string> ReadBoundedBodyAsync(
            HttpContent content,
            CancellationToken cancellationToken)
        {
            const int maxBytes = 1024 * 1024;
            using (Stream input = await content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var output = new System.IO.MemoryStream())
            {
                var buffer = new byte[8192];
                while (true)
                {
                    int count = await input.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                    if (count == 0) break;
                    if (output.Length + count > maxBytes)
                        throw new IOException("Gateway response body exceeds the 1 MiB limit.");
                    output.Write(buffer, 0, count);
                }
                return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
            }
        }

        private static TimeoutException CreateTimeout(string operation, TimeSpan timeout, Exception inner)
        {
            return new TimeoutException(
                "Gateway " + operation + " exceeded " +
                timeout.TotalMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms.",
                inner);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(HttpRemoteCapabilityConnection));
        }

        private sealed class GatewayResponse
        {
            internal GatewayResponse(HttpStatusCode statusCode, string reasonPhrase, string body)
            {
                StatusCode = statusCode;
                ReasonPhrase = reasonPhrase;
                Body = body ?? string.Empty;
            }

            internal HttpStatusCode StatusCode { get; }
            private string ReasonPhrase { get; }
            internal string Body { get; }
            internal bool IsSuccessStatusCode
            {
                get { return (int)StatusCode >= 200 && (int)StatusCode <= 299; }
            }
            internal string StatusDescription
            {
                get
                {
                    int code = (int)StatusCode;
                    return code.ToString(CultureInfo.InvariantCulture) +
                           (string.IsNullOrWhiteSpace(ReasonPhrase) ? string.Empty : " " + ReasonPhrase);
                }
            }
        }
    }
}
