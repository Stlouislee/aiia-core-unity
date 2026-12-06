using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace LiveLink.Agent.A2A
{
    /// <summary>
    /// HTTP server for A2A (Agent-to-Agent) hosting using raw TCP sockets.
    /// IL2CPP-compatible — no HttpListener dependency.
    ///
    /// Endpoints:
    ///   GET  /.well-known/agent-card.json  — agent discovery
    ///   POST /a2a                           — send message, receive response
    ///   GET  /a2a/stream                    — SSE streaming (future)
    ///   GET  /health                        — health check
    /// </summary>
    public class A2AHostServer : IDisposable
    {

        /// <summary>
        /// Origins permitted to call this server from a browser. Empty = none, which is the default.
        /// </summary>
        /// <remarks>
        /// Was a hardcoded <c>Access-Control-Allow-Origin: *</c>. Combined with a loopback listener
        /// that is not a mild setting — it means ANY web page the developer visits while the editor is
        /// running can script requests to 127.0.0.1, mutate the scene and drain the API key, because
        /// the browser will happily deliver a cross-origin response the server said was allowed. A
        /// local-only listener is not protection against the browser; the browser is already inside.
        /// An empty allow-list rejects browser-originated requests before dispatch.
        /// </remarks>
        public static readonly System.Collections.Generic.HashSet<string> AllowedOrigins =
            new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Origin of the request being served on the current async flow.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The response writers only receive a <see cref="NetworkStream"/>, and the JSON-RPC handlers
        /// between them and the connection carry a <c>JsonRpcRequest</c> — an object that deliberately
        /// knows nothing about HTTP. Threading an origin parameter down through them would put a
        /// transport detail into five signatures that exist to be transport-agnostic.
        /// </para>
        /// <para>
        /// <see cref="System.Threading.AsyncLocal{T}"/> and not a field: the server accepts connections
        /// concurrently, and a field would let one browser's origin be echoed in another's response —
        /// which is precisely the confusion the allow-list is here to prevent. An AsyncLocal is set per
        /// connection and flows only into that connection's continuations.
        /// </para>
        /// </remarks>
        static readonly System.Threading.AsyncLocal<string> s_RequestOrigin =
            new System.Threading.AsyncLocal<string>();

        /// <summary>
        /// The Origin header of a request, or null when there is none.
        /// </summary>
        static string OriginOf(A2AHttpRequest request)
            => request?.Headers != null && request.Headers.TryGetValue("Origin", out string origin)
                ? origin
                : null;

        /// <summary>
        /// Emits an allow-origin header only for an origin on the list.
        /// </summary>
        /// <remarks>
        /// Returns nothing when the origin is absent or unlisted, so a response written outside a
        /// connection's flow fails closed rather than guessing.
        /// </remarks>
        static string AllowOriginHeader()
        {
            string requestOrigin = s_RequestOrigin.Value;

            if (string.IsNullOrEmpty(requestOrigin) || !AllowedOrigins.Contains(requestOrigin))
            {
                return string.Empty;
            }

            // Echo the specific origin, never "*", and mark the response as varying by Origin so a
            // shared cache cannot serve one site's allowed response to another.
            return "Access-Control-Allow-Origin: " + requestOrigin + "\r\n"
                 + "Vary: Origin\r\n";
        }

        /// <summary>
        /// Address the listener binds to. Loopback unless explicitly widened.
        /// </summary>
        /// <remarks>
        /// Was IPAddress.Any — every network interface — on a server with no authentication of any
        /// kind, started automatically by default. Any machine on the same LAN or coffee-shop Wi-Fi
        /// could drive the editor's scene graph and spend the developer's API key. Loopback is the
        /// only safe default for a local tool; exposing it beyond the machine has to be a deliberate,
        /// visible act by the person who owns the machine.
        /// </remarks>
        public static System.Net.IPAddress BindAddress { get; set; } = System.Net.IPAddress.Loopback;

        private static readonly JsonSerializerOptions s_jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private const int MaxHeaderBytes = 32 * 1024;

        private readonly A2AHostConfig _config;
        private readonly Func<A2ARequestContext, CancellationToken, Task<string>> _handleRequestAsync;
        private readonly IA2AAuthenticator _authenticator;
        private readonly string _agentCardJson;
        private readonly ConcurrentDictionary<string, string> _contextOwners =
            new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, HostedTask> _tasks =
            new ConcurrentDictionary<string, HostedTask>(StringComparer.Ordinal);

        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private bool _isRunning;

        // Rate limiting: IP -> (windowStart, count)
        private readonly ConcurrentDictionary<string, (DateTime windowStart, int count)> _rateLimits =
            new ConcurrentDictionary<string, (DateTime, int)>();

        public bool IsRunning => _isRunning;
        public int Port => _isRunning && _listener != null
            ? ((IPEndPoint)_listener.LocalEndpoint).Port
            : _config.Port;

        /// <summary>
        /// Creates a new A2A host server.
        /// </summary>
        /// <param name="config">Hosting configuration.</param>
        /// <param name="handleMessageAsync">
        /// Callback that processes a user message and returns the agent's text response.
        /// Signature: (string userMessage, CancellationToken ct) => Task&lt;string&gt; agentResponse
        /// </param>
        public A2AHostServer(
            A2AHostConfig config,
            Func<string, CancellationToken, Task<string>> handleMessageAsync)
            : this(config, WrapLegacyHandler(handleMessageAsync), null)
        {
        }

        /// <summary>Compatibility callback with the validated A2A context id.</summary>
        public A2AHostServer(
            A2AHostConfig config,
            Func<string, string, CancellationToken, Task<string>> handleMessageAsync,
            IA2AAuthenticator authenticator = null)
            : this(config, WrapContextHandler(handleMessageAsync), authenticator)
        {
        }

        /// <summary>
        /// Creates a host with an injectable authenticator. The callback receives a trusted principal
        /// and server-owned context/task binding; neither is inferred from untrusted tool arguments.
        /// </summary>
        public A2AHostServer(
            A2AHostConfig config,
            Func<A2ARequestContext, CancellationToken, Task<string>> handleRequestAsync,
            IA2AAuthenticator authenticator)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _handleRequestAsync = handleRequestAsync ?? throw new ArgumentNullException(nameof(handleRequestAsync));
            _authenticator = authenticator ?? new SingleBearerAuthenticator(config.AuthToken);
            _agentCardJson = A2AAgentCardBuilder.BuildCardJson(config, null);
        }

        private static Func<A2ARequestContext, CancellationToken, Task<string>> WrapLegacyHandler(
            Func<string, CancellationToken, Task<string>> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            return (request, cancellationToken) => handler(request.Text, cancellationToken);
        }

        private static Func<A2ARequestContext, CancellationToken, Task<string>> WrapContextHandler(
            Func<string, string, CancellationToken, Task<string>> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            return (request, cancellationToken) => handler(request.Text, request.ContextId, cancellationToken);
        }

        public void Start()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            Debug.LogWarning("[LiveLink-A2A] Native TCP hosting is unavailable in WebGL. Use an outbound agent connection instead.");
            return;
#else
            if (_isRunning) return;

            try
            {
                IPAddress address = BindAddress;
                if (address == null || (!IPAddress.IsLoopback(address) &&
                    _authenticator is SingleBearerAuthenticator bearer && !bearer.RequiresToken))
                    throw new InvalidOperationException("Non-loopback A2A hosting requires authentication.");
                _listener = new TcpListener(address, _config.Port);
                _listener.Start();
                _isRunning = true;

                _cts = new CancellationTokenSource();
                Task.Run(() => AcceptClientsAsync(_cts.Token));

                Debug.Log($"[LiveLink-A2A] Host server started on port {_config.Port}");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[LiveLink-A2A] Failed to start host server: {ex.Message}");
                _isRunning = false;
            }
#endif
        }

        public void Stop()
        {
            if (!_isRunning) return;

            _isRunning = false;
            _cts?.Cancel();
            foreach (KeyValuePair<string, HostedTask> pair in _tasks)
            {
                try { pair.Value.Cancellation.Cancel(); } catch (ObjectDisposedException) { }
            }

            try
            {
                _listener?.Stop();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[LiveLink-A2A] Error stopping host server: {ex.Message}");
            }

            Debug.Log("[LiveLink-A2A] Host server stopped");
        }

        public void Dispose()
        {
            Stop();
            foreach (KeyValuePair<string, HostedTask> pair in _tasks)
                pair.Value.Cancellation.Dispose();
            _tasks.Clear();
            _cts?.Dispose();
            _listener = null;
        }

        // ──────────────────────── Request handling ────────────────────────

        private async Task AcceptClientsAsync(CancellationToken ct)
        {
            while (_isRunning && !ct.IsCancellationRequested)
            {
                try
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync();
                    _ = Task.Run(() => HandleClientAsync(client, ct));
                }
                catch (ObjectDisposedException) { break; }
                catch (InvalidOperationException) { break; }
                catch (Exception ex)
                {
                    if (!_isRunning) break;
                    Debug.LogError($"[LiveLink-A2A] Error accepting client: {ex.Message}");
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            NetworkStream stream = null;
            try
            {
                client.NoDelay = true;
                stream = client.GetStream();

                A2AHttpRequest request = await ReadHttpRequestAsync(stream);
                if (request == null) return;

                // Every response written below this line — including the ones written from inside the
                // JSON-RPC handlers — reads the origin from here. Set before the first write, or the
                // preflight goes out without an allow-origin header and the browser never sends the
                // real request.
                s_RequestOrigin.Value = OriginOf(request);
                if (!string.IsNullOrEmpty(s_RequestOrigin.Value) && !AllowedOrigins.Contains(s_RequestOrigin.Value))
                {
                    await WriteJsonResponseAsync(stream, 403, new { error = "Browser Origin is not allowed." });
                    return;
                }

                // CORS preflight
                if (request.Method == "OPTIONS")
                {
                    await WriteHttpResponseAsync(stream, 204);
                    return;
                }

                IPAddress clientAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                string clientIp = clientAddress?.ToString() ?? "unknown";

                A2APrincipal principal;
                try
                {
                    principal = await _authenticator.AuthenticateAsync(
                        new A2AAuthenticationRequest(request.Headers, clientIp), ct);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[LiveLink-A2A] Authentication rejected a request: {ex.Message}");
                    principal = null;
                }

                if (principal == null || (!principal.IsAuthenticated &&
                    (clientAddress == null || !IPAddress.IsLoopback(clientAddress))))
                {
                    await WriteJsonResponseAsync(stream, 401, new { error = "Unauthorized" });
                    return;
                }
                request.Principal = principal;

                // Rate limit check
                if (!CheckRateLimit(clientIp))
                {
                    await WriteJsonResponseAsync(stream, 429, new { error = "Rate limit exceeded" });
                    return;
                }

                // Route
                await RouteRequestAsync(request, stream, ct);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[LiveLink-A2A] Error handling request: {ex.Message}");
                if (stream != null && stream.CanWrite)
                {
                    try { await WriteHttpResponseAsync(stream, 500); } catch { }
                }
            }
            finally
            {
                try { stream?.Close(); } catch { }
                try { client?.Close(); } catch { }
            }
        }

        private async Task RouteRequestAsync(A2AHttpRequest request, NetworkStream stream, CancellationToken ct)
        {
            string path = request.Path;

            // Agent card discovery
            if (path == "/.well-known/agent-card.json" && request.Method == "GET")
            {
                await WriteRawJsonResponseAsync(stream, 200, _agentCardJson);
                return;
            }

            // A2A message endpoint
            if ((path == "/a2a" || path == "/a2a/") && request.Method == "POST")
            {
                await HandleSendMessageAsync(request, stream, request.Principal, ct);
                return;
            }

            // Health check
            if ((path == "/health" || path == "/") && request.Method == "GET")
            {
                await WriteJsonResponseAsync(stream, 200, new
                {
                    status = "ok",
                    protocol = "A2A",
                    version = "1.0",
                    agent = _config.AgentName
                });
                return;
            }

            await WriteJsonResponseAsync(stream, 404, new { error = "Not found" });
        }

        private async Task HandleSendMessageAsync(
            A2AHttpRequest request,
            NetworkStream stream,
            A2APrincipal principal,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(request.Body))
            {
                await WriteJsonRpcErrorResponseAsync(stream, null, -32700, "Empty request body");
                return;
            }

            JsonRpcRequest rpcRequest;
            try
            {
                rpcRequest = JsonSerializer.Deserialize<JsonRpcRequest>(request.Body, s_jsonOptions);
            }
            catch (JsonException ex)
            {
                await WriteJsonRpcErrorResponseAsync(stream, null, -32700, $"Parse error: {ex.Message}");
                return;
            }

            if (rpcRequest == null || string.IsNullOrEmpty(rpcRequest.Method))
            {
                await WriteJsonRpcErrorResponseAsync(stream, rpcRequest?.Id, -32600, "Invalid Request: missing method");
                return;
            }

            string requestedVersion = request.Headers.TryGetValue(A2AProtocol.VersionHeader, out string version)
                ? version
                : null;
            if (!A2AProtocol.IsVersionCompatible(requestedVersion))
            {
                await WriteJsonRpcErrorResponseAsync(stream, rpcRequest.Id,
                    A2AProtocol.VersionNotSupportedError,
                    "A2A version " + (string.IsNullOrWhiteSpace(requestedVersion) ? "0.3" : requestedVersion)
                    + " is not supported; use " + A2AProtocol.Version + ".");
                return;
            }

            // Route by JSON-RPC method
            switch (rpcRequest.Method)
            {
                case "SendMessage":
                    await HandleJsonRpcSendMessageAsync(rpcRequest, stream, principal, ct);
                    break;

                case "SendStreamingMessage":
                    await HandleJsonRpcStreamMessageAsync(rpcRequest, stream, principal, ct);
                    break;

                case "GetTask":
                    await HandleGetTaskAsync(rpcRequest, stream, principal);
                    break;

                case "CancelTask":
                    await HandleCancelTaskAsync(rpcRequest, stream, principal);
                    break;

                default:
                    await WriteJsonRpcErrorResponseAsync(stream, rpcRequest.Id, -32601,
                        $"Method not found: {rpcRequest.Method}");
                    break;
            }
        }

        private async Task HandleJsonRpcSendMessageAsync(
            JsonRpcRequest rpcRequest,
            NetworkStream stream,
            A2APrincipal principal,
            CancellationToken ct)
        {
            A2AMessage message = ExtractMessageFromParams(rpcRequest.Params);
            if (!TryValidateMessage(message, out string userText, out string validationError))
            {
                await WriteJsonRpcErrorResponseAsync(stream, rpcRequest.Id, -32602, validationError);
                return;
            }

            bool taskMode = ExtractConfiguration(rpcRequest.Params) != null;
            if (!TryPrepareRequest(rpcRequest, message, userText, principal, taskMode,
                    out PreparedRequest prepared, out int errorCode, out string errorMessage))
            {
                await WriteJsonRpcErrorResponseAsync(stream, rpcRequest.Id, errorCode, errorMessage);
                return;
            }

            HostedTask task = prepared.Task;
            if (task == null)
            {
                try
                {
                    string response = await _handleRequestAsync(prepared.Context, ct);
                    var result = new A2ASendMessageResult
                    {
                        Message = A2AMessage.CreateAgentTextMessage(response, prepared.Context.ContextId)
                    };
                    await WriteJsonRpcSuccessResponseAsync(stream, rpcRequest.Id,
                        JsonSerializer.Serialize(result, s_jsonOptions), prepared.Context.ContextId);
                }
                catch (OperationCanceledException)
                {
                    await WriteJsonRpcErrorResponseAsync(stream, rpcRequest.Id, -32000, "Agent request timed out");
                }
                catch (Exception ex)
                {
                    await WriteJsonRpcErrorResponseAsync(stream, rpcRequest.Id, -32000, "Agent error: " + ex.Message);
                }
                return;
            }

            if (prepared.Configuration.ReturnImmediately)
            {
                _ = ProcessTaskInBackgroundAsync(task);
                await WriteSendTaskSuccessAsync(stream, rpcRequest.Id, task);
                return;
            }

            await ProcessTaskAsync(task);
            await WriteSendTaskSuccessAsync(stream, rpcRequest.Id, task);
        }

        private async Task HandleJsonRpcStreamMessageAsync(
            JsonRpcRequest rpcRequest,
            NetworkStream stream,
            A2APrincipal principal,
            CancellationToken ct)
        {
            A2AMessage message = ExtractMessageFromParams(rpcRequest.Params);
            if (!TryValidateMessage(message, out string userText, out string validationError))
            {
                await WriteJsonRpcErrorResponseAsync(stream, rpcRequest.Id, -32602, validationError);
                return;
            }

            if (!_config.EnableStreaming)
            {
                await WriteJsonRpcErrorResponseAsync(stream, rpcRequest.Id,
                    A2AProtocol.UnsupportedOperationError, "Streaming is not enabled");
                return;
            }

            bool taskMode = ExtractConfiguration(rpcRequest.Params) != null;
            if (!TryPrepareRequest(rpcRequest, message, userText, principal, taskMode,
                    out PreparedRequest prepared, out int errorCode, out string errorMessage))
            {
                await WriteJsonRpcErrorResponseAsync(stream, rpcRequest.Id, errorCode, errorMessage);
                return;
            }

            await HandleStreamingRequestAsync(prepared, rpcRequest.Id, stream, ct);
        }

        /// <summary>
        /// Extracts the A2AMessage from JSON-RPC params (which may be a JsonElement or already deserialized).
        /// </summary>
        private static A2AMessage ExtractMessageFromParams(object @params)
        {
            if (@params == null) return null;

            if (@params is A2AMessage msg) return msg;

            if (@params is JsonElement element)
            {
                // Try MessageSendParams / MessageStreamParams structure first
                if (element.TryGetProperty("message", out JsonElement messageElement))
                {
                    return messageElement.Deserialize<A2AMessage>(s_jsonOptions);
                }

                // Fallback: try direct message deserialization
                return element.Deserialize<A2AMessage>(s_jsonOptions);
            }

            return null;
        }

        private static bool TryValidateMessage(A2AMessage message, out string text, out string error)
        {
            text = ExtractText(message);
            if (message == null)
            {
                error = "Invalid params: missing message";
                return false;
            }
            if (string.IsNullOrWhiteSpace(text))
            {
                error = "Message must contain at least one text part";
                return false;
            }
            error = null;
            return true;
        }

        private static MessageSendConfiguration ExtractConfiguration(object @params)
        {
            if (@params is JsonElement element
                && element.ValueKind == JsonValueKind.Object
                && element.TryGetProperty("configuration", out JsonElement configuration)
                && configuration.ValueKind == JsonValueKind.Object)
            {
                return configuration.Deserialize<MessageSendConfiguration>(s_jsonOptions);
            }
            return null;
        }

        private bool TryPrepareRequest(
            JsonRpcRequest rpcRequest,
            A2AMessage message,
            string userText,
            A2APrincipal principal,
            bool createTask,
            out PreparedRequest prepared,
            out int errorCode,
            out string errorMessage)
        {
            prepared = null;
            errorCode = -32602;
            errorMessage = null;

            string suppliedContext = !string.IsNullOrWhiteSpace(message.ContextId)
                ? message.ContextId.Trim()
                : string.IsNullOrWhiteSpace(rpcRequest.ContextId) ? null : rpcRequest.ContextId.Trim();
            string suppliedTaskId = string.IsNullOrWhiteSpace(message.TaskId) ? null : message.TaskId.Trim();

            if (suppliedTaskId != null)
            {
                if (!_tasks.TryGetValue(suppliedTaskId, out HostedTask existing)
                    || !string.Equals(existing.Principal.Id, principal.Id, StringComparison.Ordinal))
                {
                    errorCode = A2AProtocol.TaskNotFoundError;
                    errorMessage = "Task not found.";
                    return false;
                }

                if (suppliedContext != null
                    && !string.Equals(suppliedContext, existing.ContextId, StringComparison.Ordinal))
                {
                    errorMessage = "The supplied contextId does not match the referenced task.";
                    return false;
                }

                errorCode = A2AProtocol.UnsupportedOperationError;
                errorMessage = "Follow-up messages to an existing task are not supported by this host.";
                return false;
            }

            string contextId = suppliedContext;
            if (contextId == null)
            {
                string messageId = string.IsNullOrWhiteSpace(message.MessageId)
                    ? Guid.NewGuid().ToString("N")
                    : message.MessageId.Trim();
                contextId = "message:" + messageId;
            }

            string owner = _contextOwners.GetOrAdd(contextId, principal.Id);
            if (!string.Equals(owner, principal.Id, StringComparison.Ordinal))
            {
                errorMessage = "The contextId is already bound to a different authenticated principal.";
                return false;
            }

            MessageSendConfiguration configuration = ExtractConfiguration(rpcRequest.Params);
            HostedTask task = null;
            string taskId = null;
            if (createTask)
            {
                // Task ids are generated by the server. A client supplied taskId must reference an existing task.
                do { taskId = "task:" + Guid.NewGuid().ToString("N"); }
                while (_tasks.ContainsKey(taskId));
                task = new HostedTask(taskId, contextId, principal, message, _cts?.Token ?? CancellationToken.None);
                if (!_tasks.TryAdd(taskId, task))
                    throw new InvalidOperationException("Failed to reserve a unique A2A task id.");
            }

            var requestContext = new A2ARequestContext(
                principal, contextId, taskId, message.MessageId, userText);
            prepared = new PreparedRequest(requestContext, configuration, task);
            return true;
        }

        private async Task HandleGetTaskAsync(JsonRpcRequest request, NetworkStream stream, A2APrincipal principal)
        {
            if (!TryReadTaskRequest(request.Params, out GetTaskRequest taskRequest, out string validationError))
            {
                await WriteJsonRpcErrorResponseAsync(stream, request.Id, -32602, validationError);
                return;
            }

            if (!_tasks.TryGetValue(taskRequest.Id, out HostedTask task)
                || !string.Equals(task.Principal.Id, principal.Id, StringComparison.Ordinal))
            {
                await WriteJsonRpcErrorResponseAsync(stream, request.Id,
                    A2AProtocol.TaskNotFoundError, "Task not found.");
                return;
            }

            await WriteTaskSuccessAsync(stream, request.Id, task, taskRequest.HistoryLength);
        }

        private async Task HandleCancelTaskAsync(JsonRpcRequest request, NetworkStream stream, A2APrincipal principal)
        {
            if (!TryReadTaskRequest(request.Params, out GetTaskRequest taskRequest, out string validationError))
            {
                await WriteJsonRpcErrorResponseAsync(stream, request.Id, -32602, validationError);
                return;
            }

            if (!_tasks.TryGetValue(taskRequest.Id, out HostedTask task)
                || !string.Equals(task.Principal.Id, principal.Id, StringComparison.Ordinal))
            {
                await WriteJsonRpcErrorResponseAsync(stream, request.Id,
                    A2AProtocol.TaskNotFoundError, "Task not found.");
                return;
            }

            bool cancelled = false;
            lock (task.Sync)
            {
                if (!IsTerminal(task.Status.State))
                {
                    task.Status = new A2ATaskStatus
                    {
                        State = A2ATaskState.Canceled,
                        Timestamp = Timestamp()
                    };
                    cancelled = true;
                }
            }

            if (cancelled)
            {
                task.Cancellation.Cancel();
                await WriteTaskSuccessAsync(stream, request.Id, task, null);
                return;
            }

            if (task.Status.State == A2ATaskState.Canceled)
            {
                await WriteTaskSuccessAsync(stream, request.Id, task, null);
                return;
            }

            await WriteJsonRpcErrorResponseAsync(stream, request.Id,
                A2AProtocol.TaskNotCancelableError, "Task is already in a terminal state.");
        }

        private static bool TryReadTaskRequest(object @params, out GetTaskRequest request, out string error)
        {
            request = null;
            error = null;
            if (@params is JsonElement element && element.ValueKind == JsonValueKind.Object)
            {
                request = element.Deserialize<GetTaskRequest>(s_jsonOptions);
            }

            if (request == null || string.IsNullOrWhiteSpace(request.Id))
            {
                error = "Invalid params: task id is required.";
                return false;
            }
            request.Id = request.Id.Trim();
            if (request.HistoryLength < 0)
            {
                error = "Invalid params: historyLength cannot be negative.";
                return false;
            }
            return true;
        }

        private Task WriteTaskSuccessAsync(NetworkStream stream, string id, HostedTask task, int? historyLength)
        {
            A2ATask snapshot = Snapshot(task, historyLength);
            return WriteJsonRpcSuccessResponseAsync(stream, id,
                JsonSerializer.Serialize(snapshot, s_jsonOptions), snapshot.ContextId);
        }

        private Task WriteSendTaskSuccessAsync(NetworkStream stream, string id, HostedTask task)
        {
            A2ATask snapshot = Snapshot(task);
            var result = new A2ASendMessageResult { Task = snapshot };
            return WriteJsonRpcSuccessResponseAsync(stream, id,
                JsonSerializer.Serialize(result, s_jsonOptions), snapshot.ContextId);
        }

        private async Task ProcessTaskInBackgroundAsync(HostedTask task)
        {
            await ProcessTaskAsync(task).ConfigureAwait(false);
        }

        private async Task ProcessTaskAsync(HostedTask task)
        {
            try
            {
                string response = await _handleRequestAsync(task.Request, task.Cancellation.Token)
                    .ConfigureAwait(false);
                lock (task.Sync)
                {
                    if (IsTerminal(task.Status.State)) return;
                    A2AMessage agentMessage = A2AMessage.CreateAgentTextMessage(response, task.ContextId);
                    agentMessage.TaskId = task.Id;
                    task.History.Add(agentMessage);
                    task.Status = new A2ATaskStatus
                    {
                        State = A2ATaskState.Completed,
                        Message = agentMessage,
                        Timestamp = Timestamp()
                    };
                }
            }
            catch (OperationCanceledException)
            {
                lock (task.Sync)
                {
                    if (!IsTerminal(task.Status.State))
                    {
                        task.Status = new A2ATaskStatus
                        {
                            State = A2ATaskState.Canceled,
                            Timestamp = Timestamp()
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                lock (task.Sync)
                {
                    if (IsTerminal(task.Status.State)) return;
                    task.Status = new A2ATaskStatus
                    {
                        State = A2ATaskState.Failed,
                        Message = A2AMessage.CreateAgentTextMessage(ex.Message, task.ContextId),
                        Timestamp = Timestamp()
                    };
                }
            }
        }

        private static A2ATask Snapshot(HostedTask task, int? historyLength = null)
        {
            lock (task.Sync)
            {
                int count = historyLength.HasValue
                    ? Math.Min(historyLength.Value, task.History.Count)
                    : task.History.Count;
                var history = new List<A2AMessage>(count);
                if (count > 0)
                    history.AddRange(task.History.GetRange(task.History.Count - count, count));
                var artifacts = task.Artifacts.Count > 0 || historyLength.HasValue
                    ? new List<A2AArtifact>(task.Artifacts)
                    : null;
                return new A2ATask
                {
                    Id = task.Id,
                    ContextId = task.ContextId,
                    Status = task.Status,
                    History = historyLength == 0 ? null : history,
                    Artifacts = artifacts
                };
            }
        }

        private static string Timestamp() => DateTime.UtcNow.ToString("O");

        private static bool IsTerminal(A2ATaskState state)
        {
            return state == A2ATaskState.Completed || state == A2ATaskState.Failed
                || state == A2ATaskState.Canceled || state == A2ATaskState.Rejected;
        }

        private async Task HandleStreamingRequestAsync(
            PreparedRequest prepared,
            string requestId,
            NetworkStream stream,
            CancellationToken ct)
        {
            await WriteSseHeadersAsync(stream);
            HostedTask task = prepared.Task;

            if (task != null)
            {
                await WriteStreamResponseAsync(stream, requestId, prepared.Context.ContextId,
                    new A2AStreamResponse { Task = Snapshot(task) });
                await ProcessTaskAsync(task);
                A2ATask terminal = Snapshot(task);
                await WriteStreamResponseAsync(stream, requestId, prepared.Context.ContextId,
                    new A2AStreamResponse
                    {
                        StatusUpdate = new A2ATaskStatusUpdateEvent
                        {
                            TaskId = terminal.Id,
                            ContextId = terminal.ContextId,
                            Status = terminal.Status
                        }
                    });
                return;
            }

            try
            {
                string agentResponse = await _handleRequestAsync(prepared.Context, ct);
                // This callback returns one complete response. Do not fabricate token deltas or Task updates.
                await WriteStreamResponseAsync(stream, requestId, prepared.Context.ContextId,
                    new A2AStreamResponse
                    {
                        Message = A2AMessage.CreateAgentTextMessage(agentResponse, prepared.Context.ContextId)
                    });
            }
            catch (OperationCanceledException)
            {
                await WriteSseEventAsync(stream, "error", "{\"error\":\"Agent request timed out\"}");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[LiveLink-A2A] SSE agent error: {ex.Message}");
                await WriteSseEventAsync(stream, "error", $"{{\"error\":\"{EscapeJson(ex.Message)}\"}}");
            }
        }

        private Task WriteStreamResponseAsync(
            NetworkStream stream,
            string requestId,
            string contextId,
            A2AStreamResponse response)
        {
            return WriteSseEventAsync(stream, "message", JsonSerializer.Serialize(new JsonRpcResponse
            {
                Id = requestId,
                Result = JsonSerializer.SerializeToElement(response, s_jsonOptions),
                ContextId = contextId
            }, s_jsonOptions));
        }

        // ──────────────────────── Auth & Rate Limiting ────────────────────────

        private bool CheckRateLimit(string clientIp)
        {
            if (_config.RateLimitPerMinute <= 0) return true;

            DateTime now = DateTime.UtcNow;
            var entry = _rateLimits.AddOrUpdate(
                clientIp,
                _ => (now, 1),
                (_, existing) =>
                {
                    if ((now - existing.windowStart).TotalMinutes >= 1)
                    {
                        return (now, 1);
                    }
                    return (existing.windowStart, existing.count + 1);
                });

            return entry.count <= _config.RateLimitPerMinute;
        }

        // ──────────────────────── HTTP I/O ────────────────────────

        private async Task<A2AHttpRequest> ReadHttpRequestAsync(NetworkStream stream)
        {
            using (var headerBuffer = new MemoryStream())
            {
                byte[] readBuffer = new byte[4096];

                while (true)
                {
                    int read = await stream.ReadAsync(readBuffer, 0, readBuffer.Length);
                    if (read == 0)
                    {
                        return headerBuffer.Length == 0 ? null
                            : throw new IOException("Connection closed before HTTP request completed.");
                    }

                    headerBuffer.Write(readBuffer, 0, read);

                    int headerEnd = FindHeaderEnd(headerBuffer.GetBuffer(), (int)headerBuffer.Length);
                    if (headerEnd >= 0)
                    {
                        return ParseHttpRequest(stream, headerBuffer.ToArray(), headerEnd);
                    }

                    if (headerBuffer.Length > MaxHeaderBytes)
                    {
                        throw new InvalidDataException("HTTP headers exceeded the allowed limit.");
                    }
                }
            }
        }

        private A2AHttpRequest ParseHttpRequest(NetworkStream stream, byte[] requestBytes, int headerEndIndex)
        {
            string headerText = Encoding.ASCII.GetString(requestBytes, 0, headerEndIndex);
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) throw new InvalidDataException("HTTP request line was missing.");

            string[] parts = lines[0].Split(' ');
            if (parts.Length < 2) throw new InvalidDataException("HTTP request line was invalid.");

            string method = parts[0].Trim().ToUpperInvariant();
            string path = parts[1].Trim();

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrEmpty(line)) continue;
                int sep = line.IndexOf(':');
                if (sep <= 0) continue;
                headers[line.Substring(0, sep).Trim()] = line.Substring(sep + 1).Trim();
            }

            // Read body
            int contentLength = 0;
            if (headers.TryGetValue("Content-Length", out string clValue))
            {
                int.TryParse(clValue, out contentLength);
            }

            int bodyStart = headerEndIndex + 4;
            int buffered = Math.Max(0, requestBytes.Length - bodyStart);
            byte[] bodyBytes = Array.Empty<byte>();

            if (contentLength > 0)
            {
                bodyBytes = new byte[contentLength];
                int copyLen = Math.Min(buffered, contentLength);
                if (copyLen > 0) Array.Copy(requestBytes, bodyStart, bodyBytes, 0, copyLen);

                int total = copyLen;
                while (total < contentLength)
                {
                    int read = stream.Read(bodyBytes, total, contentLength - total);
                    if (read == 0) throw new IOException("Connection closed while reading body.");
                    total += read;
                }
            }

            string body = bodyBytes.Length > 0 ? Encoding.UTF8.GetString(bodyBytes) : string.Empty;

            return new A2AHttpRequest(method, path, headers, body);
        }

        private async Task WriteHttpResponseAsync(
            NetworkStream stream, int statusCode,
            string contentType = null, string body = "")
        {
            byte[] bodyBytes = string.IsNullOrEmpty(body)
                ? Array.Empty<byte>()
                : Encoding.UTF8.GetBytes(body);

            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(statusCode).Append(' ')
              .Append(GetStatusDescription(statusCode)).Append("\r\n");
            sb.Append("Server: UnityLiveLinkA2A\r\n");
            sb.Append(A2AProtocol.VersionHeader).Append(": ").Append(A2AProtocol.Version).Append("\r\n");
            sb.Append(AllowOriginHeader());
            sb.Append("Access-Control-Allow-Methods: POST, GET, OPTIONS\r\n");
            sb.Append("Access-Control-Allow-Headers: Content-Type, Accept, Authorization, A2A-Version\r\n");
            sb.Append("Access-Control-Expose-Headers: A2A-Version\r\n");

            if (!string.IsNullOrEmpty(contentType))
            {
                sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            }

            sb.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n");
            sb.Append("Connection: close\r\n");
            sb.Append("\r\n");

            byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
            if (bodyBytes.Length > 0)
            {
                await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length);
            }
            await stream.FlushAsync();
        }

        private Task WriteJsonResponseAsync(NetworkStream stream, int statusCode, object obj)
        {
            string json = JsonSerializer.Serialize(obj, s_jsonOptions);
            return WriteHttpResponseAsync(stream, statusCode, "application/json", json);
        }

        private Task WriteRawJsonResponseAsync(NetworkStream stream, int statusCode, string rawJson)
        {
            return WriteHttpResponseAsync(stream, statusCode, "application/json", rawJson);
        }

        private Task WriteJsonRpcSuccessResponseAsync(
            NetworkStream stream,
            string requestId,
            string resultJson,
            string contextId = null)
        {
            string contextField = string.IsNullOrEmpty(contextId)
                ? string.Empty
                : $",\"contextId\":\"{EscapeJson(contextId)}\"";
            string responseJson = $"{{\"jsonrpc\":\"2.0\",\"id\":\"{EscapeJson(requestId)}\",\"result\":{resultJson}{contextField}}}";
            return WriteHttpResponseAsync(stream, 200, "application/json", responseJson);
        }

        private Task WriteJsonRpcErrorResponseAsync(NetworkStream stream, string requestId, int code, string message)
        {
            string idField = requestId != null ? $"\"{EscapeJson(requestId)}\"" : "null";
            string responseJson = $"{{\"jsonrpc\":\"2.0\",\"id\":{idField},\"error\":{{\"code\":{code},\"message\":\"{EscapeJson(message)}\"}}}}";
            return WriteHttpResponseAsync(stream, 200, "application/json", responseJson);
        }

        private async Task WriteSseHeadersAsync(NetworkStream stream)
        {
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 200 OK\r\n");
            sb.Append("Server: UnityLiveLinkA2A\r\n");
            sb.Append(A2AProtocol.VersionHeader).Append(": ").Append(A2AProtocol.Version).Append("\r\n");
            sb.Append("Content-Type: text/event-stream\r\n");
            sb.Append("Cache-Control: no-cache\r\n");
            sb.Append("Connection: keep-alive\r\n");
            sb.Append(AllowOriginHeader());
            sb.Append("Access-Control-Expose-Headers: A2A-Version\r\n");
            sb.Append("\r\n");

            byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
            await stream.FlushAsync();
        }

        private async Task WriteSseEventAsync(NetworkStream stream, string eventType, string data)
        {
            string payload = $"event: {eventType}\ndata: {data}\n\n";
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            await stream.WriteAsync(bytes, 0, bytes.Length);
            await stream.FlushAsync();
        }

        // ──────────────────────── Helpers ────────────────────────

        private static string ExtractText(A2AMessage message)
        {
            if (message?.Parts == null) return string.Empty;

            var sb = new StringBuilder();
            for (int i = 0; i < message.Parts.Count; i++)
            {
                A2APart part = message.Parts[i];
                if (part.Kind == PartKind.Text && !string.IsNullOrEmpty(part.Text))
                {
                    sb.Append(part.Text);
                }
            }

            return sb.ToString();
        }

        private static int FindHeaderEnd(byte[] buffer, int length)
        {
            for (int i = 0; i <= length - 4; i++)
            {
                if (buffer[i] == '\r' && buffer[i + 1] == '\n' &&
                    buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                {
                    return i;
                }
            }
            return -1;
        }

        private static string GetStatusDescription(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 204: return "No Content";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 429: return "Too Many Requests";
                case 500: return "Internal Server Error";
                case 504: return "Gateway Timeout";
                default: return "OK";
            }
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r");
        }

        // ──────────────────────── Internal types ────────────────────────

        private sealed class SingleBearerAuthenticator : IA2AAuthenticator
        {
            private readonly string _token;

            public SingleBearerAuthenticator(string token) { _token = token; }
            public bool RequiresToken => !string.IsNullOrEmpty(_token);

            public Task<A2APrincipal> AuthenticateAsync(
                A2AAuthenticationRequest request,
                CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(_token))
                    return Task.FromResult(new A2APrincipal("anonymous", false));

                string authorization;
                if (request.Headers.TryGetValue("Authorization", out authorization)
                    && authorization == "Bearer " + _token)
                {
                    return Task.FromResult(new A2APrincipal("default-bearer", true));
                }
                return Task.FromResult<A2APrincipal>(null);
            }
        }

        private sealed class PreparedRequest
        {
            public readonly A2ARequestContext Context;
            public readonly MessageSendConfiguration Configuration;
            public readonly HostedTask Task;

            public PreparedRequest(
                A2ARequestContext context,
                MessageSendConfiguration configuration,
                HostedTask task)
            {
                Context = context;
                Configuration = configuration;
                Task = task;
            }
        }

        private sealed class HostedTask
        {
            public readonly object Sync = new object();
            public readonly string Id;
            public readonly string ContextId;
            public readonly A2APrincipal Principal;
            public readonly A2ARequestContext Request;
            public readonly CancellationTokenSource Cancellation;
            public readonly List<A2AArtifact> Artifacts = new List<A2AArtifact>();
            public readonly List<A2AMessage> History = new List<A2AMessage>();
            public A2ATaskStatus Status;

            public HostedTask(
                string id,
                string contextId,
                A2APrincipal principal,
                A2AMessage userMessage,
                CancellationToken serverLifetime)
            {
                Id = id;
                ContextId = contextId;
                Principal = principal;
                Cancellation = CancellationTokenSource.CreateLinkedTokenSource(serverLifetime);
                Request = new A2ARequestContext(
                    principal, contextId, id, userMessage.MessageId, ExtractText(userMessage));
                userMessage.TaskId = id;
                userMessage.ContextId = contextId;
                History.Add(userMessage);
                Status = new A2ATaskStatus { State = A2ATaskState.Working, Timestamp = Timestamp() };
            }
        }

        private sealed class A2AHttpRequest
        {
            public string Method { get; }
            public string Path { get; }
            public Dictionary<string, string> Headers { get; }
            public string Body { get; }
            public A2APrincipal Principal { get; set; }

            public A2AHttpRequest(string method, string path, Dictionary<string, string> headers, string body)
            {
                Method = method;
                Path = path;
                Headers = headers;
                Body = body;
            }
        }
    }
}
