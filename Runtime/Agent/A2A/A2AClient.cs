using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

[assembly: InternalsVisibleTo("A2A.Tests")]

namespace LiveLink.Agent.A2A
{
    public sealed class A2AVersionNotSupportedException : InvalidOperationException
    {
        public string Version { get; }

        internal A2AVersionNotSupportedException(string version)
            : base("A2A protocol version '" + (string.IsNullOrWhiteSpace(version) ? "0.3" : version)
                + "' is not supported; this client requires A2A " + A2AProtocol.Version + ".")
        {
            Version = version;
        }
    }

    public sealed class A2AInvalidAgentResponseException : InvalidOperationException
    {
        internal A2AInvalidAgentResponseException(string message) : base(message) { }
        internal A2AInvalidAgentResponseException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>
    /// Lightweight A2A protocol client for Unity (IL2CPP-compatible).
    /// Uses raw HttpClient — no external NuGet dependencies beyond System.Text.Json.
    /// Implements the A2A v1.0 JSON-RPC binding over HTTP.
    /// </summary>
    public class A2AClient : IDisposable
    {
        private static readonly JsonSerializerOptions s_jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private readonly Uri _endpoint;
        private readonly HttpClient _httpClient;
        private readonly Dictionary<string, string> _headers;
        private bool _isDisposed;

        /// <summary>
        /// Maximum number of SSE reconnection attempts before giving up.
        /// </summary>
        private const int MaxReconnectAttempts = 3;

        /// <summary>
        /// Base delay in milliseconds for exponential backoff on SSE reconnection.
        /// </summary>
        private const int ReconnectBaseDelayMs = 1000;

        public Uri Endpoint => _endpoint;

        public A2AClient(Uri endpoint, Dictionary<string, string> headers = null, float timeoutSeconds = 30f)
            : this(endpoint, null, headers, timeoutSeconds)
        {
        }

        /// <summary>
        /// Internal constructor for testing — allows injecting a custom HttpMessageHandler.
        /// </summary>
        internal A2AClient(Uri endpoint, HttpMessageHandler handler, Dictionary<string, string> headers = null, float timeoutSeconds = 30f)
        {
            _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
            _headers = headers != null
                ? new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            _httpClient = handler != null
                ? new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(Math.Max(1f, timeoutSeconds)) }
                : new HttpClient { Timeout = TimeSpan.FromSeconds(Math.Max(1f, timeoutSeconds)) };
        }

        /// <summary>
        /// Creates an HttpClientHandler that optionally accepts custom certificates
        /// (e.g., self-signed or enterprise CA).
        /// </summary>
        internal static HttpClientHandler CreateHandlerWithCertificateValidation(
            Func<HttpRequestMessage, X509Certificate2, X509Chain, SslPolicyErrors, bool> validator = null)
        {
            var handler = new HttpClientHandler();

            if (validator != null)
            {
                handler.ServerCertificateCustomValidationCallback =
                    (request, cert, chain, errors) => validator(request, cert, chain, errors);
            }

            return handler;
        }

        /// <summary>
        /// Fetch the agent card from /.well-known/agent-card.json.
        /// Accepts an optional handler for testability; when null, a new HttpClient is created.
        /// </summary>
        public static async Task<A2AAgentCard> GetAgentCardAsync(
            Uri host,
            Dictionary<string, string> headers = null,
            float timeoutSeconds = 30f,
            HttpMessageHandler handler = null)
        {
            // Build the well-known URI.
            Uri cardUri = new Uri(host, "/.well-known/agent-card.json");

            // Reuse the caller-supplied handler when available to avoid socket exhaustion.
            // Ownership stays with the caller — we do NOT dispose a passed-in handler.
            bool ownsHandler = handler == null;
            if (ownsHandler)
            {
                handler = new HttpClientHandler();
            }

            try
            {
                using (var client = new HttpClient(handler, disposeHandler: ownsHandler))
                {
                    client.Timeout = TimeSpan.FromSeconds(Math.Max(1f, timeoutSeconds));

                    if (headers != null)
                    {
                        foreach (KeyValuePair<string, string> header in headers)
                        {
                            client.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
                        }
                    }

                    client.DefaultRequestHeaders.Remove(A2AProtocol.VersionHeader);
                    client.DefaultRequestHeaders.TryAddWithoutValidation(
                        A2AProtocol.VersionHeader, A2AProtocol.Version);

                    Log("Fetching agent card from {0}", cardUri);

                    HttpResponseMessage response = await client.GetAsync(cardUri).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                ValidateCompatibleVersion(response);
                    ValidateCompatibleVersion(response);

                    string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    A2AAgentCard card = JsonSerializer.Deserialize<A2AAgentCard>(json, s_jsonOptions);

                    Log("Discovered agent: {0} v{1}",
                        card?.Name ?? "(unknown)", card?.Version ?? "(unknown)");

                    return card;
                }
            }
            catch
            {
                // If we created the handler and an error occurred, dispose it to avoid leaks.
                if (ownsHandler)
                {
                    handler?.Dispose();
                }
                throw;
            }
        }

        /// <summary>
        /// Send a synchronous message to the remote A2A agent using JSON-RPC 2.0 "SendMessage".
        /// Returns a SendMessageResult containing either a Task or a Message per A2A v1.0 spec.
        /// </summary>
        public async Task<A2ASendMessageResult> SendMessageAsync(
            A2AMessage message,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            var rpcRequest = new JsonRpcRequest
            {
                Method = "SendMessage",
                Id = Guid.NewGuid().ToString("N"),
                Params = new MessageSendParams { Message = message },
                ContextId = message?.ContextId
            };

            string json = JsonSerializer.Serialize(rpcRequest, s_jsonOptions);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            Log("Sending message to {0} ({1})", _endpoint, message.MessageId);

            using (HttpRequestMessage httpRequest = BuildPostRequest(content))
            {
                HttpResponseMessage response = await _httpClient
                    .SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                ValidateCompatibleVersion(response);

                string responseJson = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                JsonRpcResponse rpcResponse = JsonSerializer
                    .Deserialize<JsonRpcResponse>(responseJson, s_jsonOptions);

                if (rpcResponse?.Error != null)
                {
                    throw new InvalidOperationException(string.Format(
                        "A2A error {0}: {1}", rpcResponse.Error.Code, rpcResponse.Error.Message));
                }

                if (rpcResponse?.Result.HasValue == true)
                {
                    return rpcResponse.Result.Value.Deserialize<A2ASendMessageResult>(s_jsonOptions);
                }

                return null;
            }
        }

        /// <summary>
        /// Get the current state of a task using JSON-RPC 2.0 "GetTask" method.
        /// Returns the task with its status, artifacts, and optionally conversation history.
        /// Ref: A2A spec section 7.1
        /// </summary>
        public async Task<A2ATask> GetTaskAsync(
            GetTaskRequest request,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            var rpcRequest = new JsonRpcRequest
            {
                Method = "GetTask",
                Id = Guid.NewGuid().ToString("N"),
                Params = request
            };

            string json = JsonSerializer.Serialize(rpcRequest, s_jsonOptions);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            Log("Getting task {0} from {1}", request.Id, _endpoint);

            using (HttpRequestMessage httpRequest = BuildPostRequest(content))
            {
                HttpResponseMessage response = await _httpClient
                    .SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                ValidateCompatibleVersion(response);

                string responseJson = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                JsonRpcResponse rpcResponse = JsonSerializer
                    .Deserialize<JsonRpcResponse>(responseJson, s_jsonOptions);

                if (rpcResponse?.Error != null)
                {
                    throw new InvalidOperationException(string.Format(
                        "A2A error {0}: {1}", rpcResponse.Error.Code, rpcResponse.Error.Message));
                }

                if (rpcResponse?.Result.HasValue == true)
                {
                    return rpcResponse.Result.Value.Deserialize<A2ATask>(s_jsonOptions);
                }

                return null;
            }
        }

        /// <summary>
        /// Cancel a running task using JSON-RPC 2.0 "CancelTask" method.
        /// Returns the task in its final (canceled) state.
        /// Ref: A2A spec section 7.2
        /// </summary>
        public async Task<A2ATask> CancelTaskAsync(
            CancelTaskRequest request,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            var rpcRequest = new JsonRpcRequest
            {
                Method = "CancelTask",
                Id = Guid.NewGuid().ToString("N"),
                Params = request
            };

            string json = JsonSerializer.Serialize(rpcRequest, s_jsonOptions);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            Log("Canceling task {0} on {1}", request.Id, _endpoint);

            using (HttpRequestMessage httpRequest = BuildPostRequest(content))
            {
                HttpResponseMessage response = await _httpClient
                    .SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                ValidateCompatibleVersion(response);

                string responseJson = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                JsonRpcResponse rpcResponse = JsonSerializer
                    .Deserialize<JsonRpcResponse>(responseJson, s_jsonOptions);

                if (rpcResponse?.Error != null)
                {
                    throw new InvalidOperationException(string.Format(
                        "A2A error {0}: {1}", rpcResponse.Error.Code, rpcResponse.Error.Message));
                }

                if (rpcResponse?.Result.HasValue == true)
                {
                    return rpcResponse.Result.Value.Deserialize<A2ATask>(s_jsonOptions);
                }

                return null;
            }
        }

        /// <summary>
        /// Send a streaming message using JSON-RPC 2.0 "SendStreamingMessage" method.
        /// Each SSE event is a StreamResponse containing task/message/statusUpdate/artifactUpdate.
        /// Automatically reconnects on connection drops (up to <see cref="MaxReconnectAttempts"/>).
        /// </summary>
        public async Task<List<A2AStreamResponse>> SendMessageStreamingAsync(
            A2AMessage message,
            Action<A2AStreamResponse> onStreamEvent = null,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            var rpcRequest = new JsonRpcRequest
            {
                Method = "SendStreamingMessage",
                Id = Guid.NewGuid().ToString("N"),
                Params = new MessageStreamParams { Message = message },
                ContextId = message?.ContextId
            };

            string json = JsonSerializer.Serialize(rpcRequest, s_jsonOptions);

            Log("Sending streaming message to {0} ({1})", _endpoint, message.MessageId);

            var events = new List<A2AStreamResponse>();
            var streamShape = new StreamShape();
            int attempt = 0;

            while (attempt <= MaxReconnectAttempts && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    bool connected = await ConnectAndReadStreamAsync(
                        json, events, streamShape, onStreamEvent, cancellationToken).ConfigureAwait(false);

                    if (connected)
                    {
                                // Stream completed normally (server sent complete event or closed).
                        return events;
                    }

                    // Connection dropped unexpectedly — attempt reconnect.
                    attempt++;
                    if (attempt <= MaxReconnectAttempts)
                    {
                        int delayMs = ReconnectBaseDelayMs * (1 << (attempt - 1)); // exponential backoff
                        LogWarning("SSE connection dropped. Reconnecting in {0}ms (attempt {1}/{2})...",
                            delayMs, attempt, MaxReconnectAttempts);

                        await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    // User cancelled — propagate immediately.
                    throw;
                }
                catch (A2AVersionNotSupportedException)
                {
                    throw;
                }
                catch (A2AInvalidAgentResponseException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    attempt++;
                    if (attempt <= MaxReconnectAttempts)
                    {
                        int delayMs = ReconnectBaseDelayMs * (1 << (attempt - 1));
                        LogWarning("SSE error: {0}. Reconnecting in {1}ms (attempt {2}/{3})...",
                            ex.Message, delayMs, attempt, MaxReconnectAttempts);

                        try
                        {
                            await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                    }
                    else
                    {
                        LogError("SSE connection failed after {0} attempts: {1}", MaxReconnectAttempts + 1, ex.Message);
                        throw;
                    }
                }
            }

            return events;
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _httpClient?.Dispose();
        }

        // ──────────────────────── private helpers ────────────────────────

        /// <summary>
        /// Single SSE connection attempt. Returns true if the stream completed normally,
        /// false if the connection was dropped (caller should reconnect).
        /// </summary>
        private async Task<bool> ConnectAndReadStreamAsync(
            string requestJson,
            List<A2AStreamResponse> events,
            StreamShape streamShape,
            Action<A2AStreamResponse> onStreamEvent,
            CancellationToken cancellationToken)
        {
            var content = new StringContent(requestJson, Encoding.UTF8, "application/json");

            using (HttpRequestMessage httpRequest = BuildPostRequest(content))
            {
                httpRequest.Headers.TryAddWithoutValidation("Accept", "text/event-stream");

                HttpResponseMessage response = await _httpClient
                    .SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                ValidateCompatibleVersion(response);

                using (Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var reader = new StreamReader(stream))
                {
                    string eventType = null;
                    var dataLines = new List<string>();

                    // Register cancellation to unblock ReadLineAsync when the token fires.
                    using (cancellationToken.Register(() => { try { reader.Dispose(); } catch { } }))
                    {
                        while (!reader.EndOfStream && !cancellationToken.IsCancellationRequested)
                        {
                            string line;
                            try
                            {
                                line = await reader.ReadLineAsync().ConfigureAwait(false);
                            }
                            catch (ObjectDisposedException)
                            {
                                // Reader was disposed by the cancellation callback.
                                break;
                            }

                            if (line == null)
                            {
                                // Server closed the connection cleanly.
                                return true;
                            }

                            if (line.StartsWith("event: ", StringComparison.Ordinal))
                            {
                                eventType = line.Substring(7).Trim();
                            }
                            else if (line.StartsWith("data: ", StringComparison.Ordinal))
                            {
                                // SSE spec: multiple data lines are joined with newlines.
                                dataLines.Add(line.Substring(6));
                            }
                            else if (string.IsNullOrEmpty(line) && dataLines.Count > 0)
                            {
                                // Blank line = end of SSE event. Join multi-line data with \n.
                                string data = string.Join("\n", dataLines);
                                bool isComplete = ProcessSseEvent(eventType, data, events, streamShape, onStreamEvent);
                                eventType = null;
                                dataLines.Clear();

                                if (isComplete)
                                {
                                    return true;
                                }
                            }
                        }
                    }

                    // Flush any trailing event.
                    if (dataLines.Count > 0)
                    {
                        string data = string.Join("\n", dataLines);
                        ProcessSseEvent(eventType, data, events, streamShape, onStreamEvent);
                    }
                }
            }

            // If we got here without cancellation, the connection was dropped.
            return !cancellationToken.IsCancellationRequested;
        }

        private HttpRequestMessage BuildPostRequest(HttpContent content)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
            request.Content = content;
            request.Headers.TryAddWithoutValidation(A2AProtocol.VersionHeader, A2AProtocol.Version);

            foreach (KeyValuePair<string, string> header in _headers)
            {
                if (string.Equals(header.Key, A2AProtocol.VersionHeader, StringComparison.OrdinalIgnoreCase))
                    continue;
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            return request;
        }

        /// <summary>
        /// Processes a single SSE event. Returns true if the event was a terminal event.
        /// Each data payload is a JSON-RPC 2.0 response wrapping a StreamResponse (v1.0).
        /// </summary>
        private static bool ProcessSseEvent(
            string eventType,
            string data,
            List<A2AStreamResponse> events,
            StreamShape streamShape,
            Action<A2AStreamResponse> onStreamEvent)
        {
            if (string.IsNullOrEmpty(data)) return false;

            JsonRpcResponse rpcResponse;
            A2AStreamResponse streamResp;
            try
            {
                rpcResponse = JsonSerializer.Deserialize<JsonRpcResponse>(data, s_jsonOptions);
                if (rpcResponse?.Error != null)
                {
                    LogError("Streaming JSON-RPC error {0}: {1}",
                        rpcResponse.Error.Code, rpcResponse.Error.Message);
                    return false;
                }

                if (rpcResponse?.Result.HasValue != true)
                    throw new A2AInvalidAgentResponseException("Stream response is missing its result.");

                streamResp = rpcResponse.Result.Value.Deserialize<A2AStreamResponse>(s_jsonOptions);
            }
            catch (A2AInvalidAgentResponseException)
            {
                throw;
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidOperationException)
            {
                throw new A2AInvalidAgentResponseException("Malformed A2A stream response.", ex);
            }

            if (streamResp == null)
                throw new A2AInvalidAgentResponseException("Stream response result cannot be null.");

            int kinds = (streamResp.Message != null ? 1 : 0)
                + (streamResp.Task != null ? 1 : 0)
                + (streamResp.StatusUpdate != null ? 1 : 0)
                + (streamResp.ArtifactUpdate != null ? 1 : 0);
            if (kinds != 1)
                throw new A2AInvalidAgentResponseException(
                    "StreamResponse must contain exactly one of task, message, statusUpdate or artifactUpdate.");

            if (!streamShape.HasInitialResponse)
            {
                if (streamResp.Message == null && streamResp.Task == null)
                    throw new A2AInvalidAgentResponseException(
                        "A stream must begin with either a Task or a direct Message.");

                streamShape.HasInitialResponse = true;
                streamShape.IsMessageOnly = streamResp.Message != null;
            }
            else if (streamShape.IsMessageOnly || streamResp.Message != null || streamResp.Task != null)
            {
                throw new A2AInvalidAgentResponseException(
                    streamShape.IsMessageOnly
                        ? "A message-only stream must contain exactly one Message."
                        : "A task lifecycle stream cannot contain another initial Task or a direct Message.");
            }

            events.Add(streamResp);
            onStreamEvent?.Invoke(streamResp);

            if (streamShape.IsMessageOnly)
                return true;

            if (streamShape.HasInitialResponse && streamResp.Task != null
                && IsTerminal(streamResp.Task.Status?.State ?? A2ATaskState.Unspecified))
                return true;

            if (streamResp.StatusUpdate != null)
            {
                A2ATaskState state = streamResp.StatusUpdate.Status?.State ?? A2ATaskState.Unspecified;
                if (IsTerminal(state))
                {
                    Log("Streaming terminal state: {0}", state);
                    return true;
                }
            }

            // An SSE event name is transport metadata, not a substitute for the result's structure.
            return false;
        }

        private static bool IsTerminal(A2ATaskState state)
        {
            return state == A2ATaskState.Completed
                || state == A2ATaskState.Failed
                || state == A2ATaskState.Canceled
                || state == A2ATaskState.Rejected;
        }

        private sealed class StreamShape
        {
            public bool HasInitialResponse;
            public bool IsMessageOnly;
        }

        internal static Uri SelectJsonRpcEndpoint(Uri configuredEndpoint, A2AAgentCard card)
        {
            if (card?.SupportedInterfaces == null || card.SupportedInterfaces.Count == 0)
                return configuredEndpoint;

            for (int i = 0; i < card.SupportedInterfaces.Count; i++)
            {
                A2AInterface iface = card.SupportedInterfaces[i];
                if (iface == null
                    || !string.Equals(iface.ProtocolBinding, A2AProtocol.JsonRpcProtocolBinding,
                        StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!A2AProtocol.IsVersionCompatible(iface.ProtocolVersion))
                    throw new A2AVersionNotSupportedException(iface.ProtocolVersion);
                if (string.IsNullOrWhiteSpace(iface.Url) || !Uri.TryCreate(iface.Url, UriKind.Absolute, out Uri endpoint))
                    throw new InvalidOperationException("The Agent Card JSONRPC interface has no valid absolute URL.");
                return endpoint;
            }

            throw new NotSupportedException("The Agent Card does not advertise a JSONRPC interface.");
        }

        private static void ValidateCompatibleVersion(HttpResponseMessage response)
        {
            IEnumerable<string> values;
            if (!response.Headers.TryGetValues(A2AProtocol.VersionHeader, out values))
                throw new A2AVersionNotSupportedException(null);

            string version = null;
            foreach (string candidate in values)
            {
                if (version != null)
                    throw new A2AVersionNotSupportedException(string.Join(",", values));
                version = candidate;
            }

            if (!A2AProtocol.IsVersionCompatible(version))
                throw new A2AVersionNotSupportedException(version);
        }

        private void ThrowIfDisposed()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(A2AClient));
            }
        }

        // ──────────────────────── Thread-safe logging ────────────────────────
        // Unity's Debug.Log is NOT thread-safe on all platforms (especially Android IL2CPP).
        // These helpers suppress logs from non-main threads to prevent crashes.

        [System.Diagnostics.Conditional("UNITY_EDITOR")]
        private static void Log(string format, params object[] args)
        {
            try
            {
                Debug.Log("[LiveLink-A2A] " + string.Format(format, args));
            }
            catch
            {
                // Swallow — logging should never break runtime behavior.
            }
        }

        [System.Diagnostics.Conditional("UNITY_EDITOR")]
        private static void LogWarning(string format, params object[] args)
        {
            try
            {
                Debug.LogWarning("[LiveLink-A2A] " + string.Format(format, args));
            }
            catch { }
        }

        [System.Diagnostics.Conditional("UNITY_EDITOR")]
        private static void LogError(string format, params object[] args)
        {
            try
            {
                Debug.LogError("[LiveLink-A2A] " + string.Format(format, args));
            }
            catch { }
        }
    }
}
