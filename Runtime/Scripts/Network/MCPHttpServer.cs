using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using UnityEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using LiveLink.Network;
using LiveLink.Tools;
using LiveLink.Capabilities;

namespace LiveLink
{
    internal sealed class McpHttpRequest
    {
        public string Method { get; }
        public string Path { get; }
        public Dictionary<string, string> Headers { get; }
        public Dictionary<string, string> Query { get; }
        public string Body { get; }

        public McpHttpRequest(
            string method,
            string path,
            Dictionary<string, string> headers,
            Dictionary<string, string> query,
            string body)
        {
            Method = method;
            Path = path;
            Headers = headers;
            Query = query;
            Body = body;
        }
    }

    internal sealed class McpHttpRequestException : IOException
    {
        public int StatusCode { get; }

        public McpHttpRequestException(int statusCode, string message)
            : base(message)
        {
            StatusCode = statusCode;
        }
    }

    internal sealed class McpSseConnection : IDisposable
    {
        private static readonly TimeSpan WriteDeadline = TimeSpan.FromSeconds(30);
        private readonly TcpClient _client;
        private readonly NetworkStream _stream;
        private readonly CancellationToken _serverCancellationToken;
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);
        private bool _isDisposed;

        public bool IsConnected => _client != null && _client.Connected && !_isDisposed;

        public McpSseConnection(
            TcpClient client,
            NetworkStream stream,
            CancellationToken serverCancellationToken = default(CancellationToken))
        {
            _client = client;
            _stream = stream;
            _serverCancellationToken = serverCancellationToken;
        }

        public async Task SendEventAsync(string eventType, string data)
        {
            await SendRawAsync($"event: {eventType}\ndata: {data}\n\n");
        }

        public async Task SendCommentAsync(string comment)
        {
            await SendRawAsync($": {comment}\n\n");
        }

        private async Task SendRawAsync(string payload)
        {
            if (_isDisposed)
            {
                return;
            }

            byte[] buffer = Encoding.UTF8.GetBytes(payload);
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(_serverCancellationToken))
            {
                deadline.CancelAfter(WriteDeadline);
                await _writeLock.WaitAsync(deadline.Token).ConfigureAwait(false);
                try
                {
                    if (_isDisposed)
                    {
                        return;
                    }

                    await _stream.WriteAsync(buffer, 0, buffer.Length, deadline.Token).ConfigureAwait(false);
                    await _stream.FlushAsync(deadline.Token).ConfigureAwait(false);
                }
                catch
                {
                    Close();
                    throw;
                }
                finally
                {
                    _writeLock.Release();
                }
            }
        }

        public void Close()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;

            try { _stream?.Close(); } catch { }
            try { _client?.Close(); } catch { }
        }

        public void Dispose()
        {
            Close();
        }
    }

    /// <summary>
    /// Represents an active MCP session tied to an SSE connection.
    /// </summary>
    internal class MCPSession
    {
        public string SessionId { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime LastActivityAt { get; set; }
        /// <summary>True after a successful initialize response (not the lifecycle notification).</summary>
        public bool IsInitialized { get; set; }
        public bool HasReceivedInitializedNotification { get; set; }
        public string ProtocolVersion { get; set; }
        public McpSseConnection SseConnection { get; set; }
        public JObject ClientInfo { get; set; }

        public MCPSession(string sessionId, McpSseConnection sseConnection)
        {
            SessionId = sessionId;
            CreatedAt = DateTime.UtcNow;
            LastActivityAt = DateTime.UtcNow;
            IsInitialized = false;
            SseConnection = sseConnection;
        }

        public bool IsExpired(TimeSpan timeout)
        {
            return DateTime.UtcNow - LastActivityAt > timeout;
        }

        public void UpdateActivity()
        {
            LastActivityAt = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// HTTP server for MCP (Model Context Protocol) using HTTP + SSE transport.
    /// Uses raw sockets instead of HttpListener so it works on IL2CPP/mobile targets.
    /// </summary>
    public class MCPHttpServer : IDisposable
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
        /// An empty allow-list omits the header entirely, so browsers refuse the response.
        /// </remarks>
        public static readonly System.Collections.Generic.HashSet<string> AllowedOrigins =
            new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);

        // Origin validation is browser request rejection, not client authorization. Non-browser
        // MCP clients normally omit Origin and continue to use the external-auth policy below.
        static bool IsOriginAllowed(string requestOrigin)
        {
            return string.IsNullOrEmpty(requestOrigin) || AllowedOrigins.Contains(requestOrigin);
        }

        /// <summary>
        /// Emits an allow-origin header only for an origin on the list.
        /// </summary>
        static string AllowOriginHeader(string requestOrigin)
        {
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
        /// The Origin header of a request, or null when there is none.
        /// </summary>
        /// <remarks>
        /// Separate from <see cref="AllowOriginHeader"/> because the response writers only receive a
        /// stream; the origin has to be carried down from whoever parsed the request. A response
        /// written without it emits no allow-origin header at all, which fails closed.
        /// </remarks>
        static string OriginOf(McpHttpRequest request)
            => request?.Headers != null && request.Headers.TryGetValue("Origin", out string origin)
                ? origin
                : null;

        /// <summary>
        /// Loopback address for the native listener.
        /// </summary>
        /// <remarks>
        /// Use an authenticated TLS gateway for access from outside this host.
        /// </remarks>
        public static System.Net.IPAddress BindAddress { get; set; } = System.Net.IPAddress.Loopback;

        private const int MaxHeaderBytes = 32 * 1024;
        private const int MaxBodyBytes = 4 * 1024 * 1024;
        private static readonly TimeSpan ReadRequestDeadline = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan WriteResponseDeadline = TimeSpan.FromSeconds(30);
        private const string SupportedMcpProtocolVersion = MCPToolHandler.LatestMcpProtocolVersion;

        private TcpListener _listener;
        private CancellationTokenSource _cancellationTokenSource;
        private readonly LiveLinkMcpProtocolAdapter _mcpHandler;
        private readonly int _port;

        /// <summary>
        /// Optional handler for web chat requests. Receives (messageJson, cancellationToken) and
        /// returns an async enumerable of JSON-encoded AgentResponseUpdate objects.
        /// </summary>
        public Func<string, CancellationToken, IAsyncEnumerable<string>> ChatStreamHandler { get; set; }

        /// <summary>
        /// When <c>true</c>, every MCP request and response body is written to the Unity log.
        /// Mirrors <c>LiveLinkManager.DebugLogging</c> and defaults to <c>false</c>.
        /// </summary>
        /// <remarks>
        /// Tool arguments and tool results can contain user data, so the payloads are never
        /// logged unless this is switched on explicitly. Logging them unconditionally also
        /// costs a full string copy per call on the request path.
        /// </remarks>
        public bool DebugLogging { get; set; }

        private bool _isRunning;
        private readonly Dictionary<string, MCPSession> _sessions = new Dictionary<string, MCPSession>();
        private readonly object _sessionsLock = new object();
        private readonly TimeSpan _sessionTimeout = TimeSpan.FromMinutes(5);
        private readonly TimeSpan _cleanupInterval = TimeSpan.FromSeconds(30);

        public bool IsRunning => _isRunning;
        public int Port => _port;
        public int ClientCount { get { lock (_sessionsLock) { return _sessions.Count; } } }

        public MCPHttpServer(LiveLinkMcpProtocolAdapter mcpHandler, int port = 8081)
        {
            _mcpHandler = mcpHandler;
            _port = port;
        }

        /// <summary>Compatibility constructor that wraps the legacy kernel in the new runtime.</summary>
        public MCPHttpServer(MCPToolHandler legacyHandler, int port = 8081)
        {
            // Compatibility construction must retain the manager's full external host policy,
            // not create a subset runtime that accidentally restores built-in mutations.
            if (legacyHandler == null) throw new ArgumentNullException(nameof(legacyHandler));
            _mcpHandler = legacyHandler.Manager.GetHttpMcpProtocolAdapter();
            _port = port;
        }

        public void Start()
        {
            if (_isRunning)
            {
                return;
            }

            try
            {
                IPAddress address = BindAddress;
                if (address == null || !IPAddress.IsLoopback(address))
                    throw new InvalidOperationException("MCP listens on loopback only; use an authenticated gateway for network access.");
                _listener = new TcpListener(address, _port);
                _listener.Start();
                _isRunning = true;

                _cancellationTokenSource = new CancellationTokenSource();
                Task.Run(() => AcceptClientsAsync(_cancellationTokenSource.Token));
                Task.Run(() => SessionCleanupLoopAsync(_cancellationTokenSource.Token));

                Debug.Log($"[LiveLink-MCP] HTTP+SSE server started on port {_port}");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[LiveLink-MCP] Failed to start HTTP server: {ex.Message}");
                _isRunning = false;
            }
        }

        public void Stop()
        {
            if (!_isRunning)
            {
                return;
            }

            _isRunning = false;
            _cancellationTokenSource?.Cancel();

            List<MCPSession> sessionsToClose;
            lock (_sessionsLock)
            {
                sessionsToClose = _sessions.Values.ToList();
                _sessions.Clear();
            }

            foreach (var session in sessionsToClose)
            {
                try { session.SseConnection?.Close(); } catch { }
            }

            try
            {
                _listener?.Stop();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[LiveLink-MCP] Error stopping HTTP server: {ex.Message}");
            }

            Debug.Log("[LiveLink-MCP] HTTP server stopped");
        }

        private async Task AcceptClientsAsync(CancellationToken cancellationToken)
        {
            while (_isRunning && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync();
                    _ = Task.Run(() => HandleClientAsync(client, cancellationToken));
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (InvalidOperationException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!_isRunning)
                    {
                        break;
                    }

                    MainThreadDispatcher.LogErrorSafe($"[LiveLink-MCP] Error accepting client: {ex.Message}");
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
        {
            bool keepConnectionOpen = false;
            NetworkStream stream = null;

            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = (int)ReadRequestDeadline.TotalMilliseconds;
                client.SendTimeout = (int)WriteResponseDeadline.TotalMilliseconds;
                stream = client.GetStream();

                McpHttpRequest request;
                using (var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    // Bound the complete raw header/body read. Each response write has its own
                    // deadline below, so a stalled peer cannot hold a Unity worker indefinitely.
                    readDeadline.CancelAfter(ReadRequestDeadline);
                    request = await ReadHttpRequestAsync(stream, readDeadline.Token).ConfigureAwait(false);
                }
                if (request == null)
                {
                    return;
                }

                string origin = OriginOf(request);
                if (!IsOriginAllowed(origin))
                {
                    // DNS-rebinding protection applies whether or not a response is readable by
                    // browser script. Omitting CORS headers alone is not request authorization.
                    await WriteHttpResponseAsync(
                        stream,
                        403,
                        "application/json",
                        JsonConvert.SerializeObject(new { error = "Browser Origin is not allowed." }),
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (request.Method == "OPTIONS")
                {
                    await WriteHttpResponseAsync(stream, 204, requestOrigin: origin);
                    return;
                }

                switch (request.Path)
                {
                    case "/mcp":
                    case "/mcp/":
                        if (request.Method == "POST")
                        {
                            await HandleMCPRequestAsync(request, stream);
                        }
                        else if (request.Method == "GET")
                        {
                            await WriteSseHeadersAsync(stream, origin);
                            keepConnectionOpen = true;
                            await HandleSSEConnectionAsync(new McpSseConnection(client, stream, cancellationToken), cancellationToken, false);
                        }
                        else
                        {
                            await WriteHttpResponseAsync(stream, 405, requestOrigin: origin);
                        }
                        break;

                    case "/sse":
                    case "/sse/":
                        if (request.Method == "GET")
                        {
                            await WriteSseHeadersAsync(stream, origin);
                            keepConnectionOpen = true;
                            await HandleSSEConnectionAsync(new McpSseConnection(client, stream, cancellationToken), cancellationToken, true);
                        }
                        else
                        {
                            await WriteHttpResponseAsync(stream, 405, requestOrigin: origin);
                        }
                        break;

                    case "/health":
                    case "/":
                        await WriteHttpResponseAsync(
                            stream,
                            200,
                            "application/json",
                            JsonConvert.SerializeObject(new
                            {
                                status = "ok",
                                protocol = "MCP",
                                version = "1.0",
                                transport = "HTTP+SSE"
                            }),
                            requestOrigin: origin);
                        break;

                    case "/chat":
                    case "/chat/":
                        await WriteHttpResponseAsync(
                            stream, 200, "text/html; charset=utf-8", GetChatHtml(), requestOrigin: origin);
                        break;

                    case "/chat/api":
                    case "/chat/api/":
                        if (request.Method == "POST")
                        {
                            keepConnectionOpen = true;
                            await HandleChatApiAsync(request, stream, cancellationToken);
                        }
                        else
                        {
                            await WriteHttpResponseAsync(stream, 405, requestOrigin: origin);
                        }
                        break;

                    default:
                        await WriteHttpResponseAsync(stream, 404, requestOrigin: origin);
                        break;
                }
            }
            catch (McpHttpRequestException ex)
            {
                if (!keepConnectionOpen && stream != null && stream.CanWrite)
                {
                    try
                    {
                        await WriteHttpResponseAsync(
                            stream, ex.StatusCode, "text/plain; charset=utf-8", ex.Message,
                            cancellationToken: cancellationToken).ConfigureAwait(false);
                    }
                    catch { }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (!keepConnectionOpen && stream != null && stream.CanWrite)
                {
                    try { await WriteHttpResponseAsync(stream, 408, cancellationToken: cancellationToken); }
                    catch { }
                }
            }
            catch (OperationCanceledException)
            {
                // Server shutdown.
            }
            catch (Exception ex)
            {
                MainThreadDispatcher.LogErrorSafe($"[LiveLink-MCP] Error handling request: {ex.Message}");
                if (!keepConnectionOpen && stream != null && stream.CanWrite)
                {
                    try
                    {
                        await WriteHttpResponseAsync(stream, 500, cancellationToken: cancellationToken);
                    }
                    catch { }
                }
            }
            finally
            {
                if (!keepConnectionOpen)
                {
                    try { stream?.Close(); } catch { }
                    try { client?.Close(); } catch { }
                }
            }
        }

        private async Task HandleMCPRequestAsync(McpHttpRequest request, NetworkStream stream)
        {
            string origin = OriginOf(request);
            var mcpHeaders = new Dictionary<string, string>
            {
                { "MCP-Protocol-Version", SupportedMcpProtocolVersion }
            };

            MCPRequest mcpRequest = null;
            try
            {
                string legacySessionId = null;
                request.Query?.TryGetValue("sessionId", out legacySessionId);
                request.Headers.TryGetValue("MCP-Session-Id", out string streamableSessionId);
                bool usesLegacySseSession = !string.IsNullOrEmpty(legacySessionId);
                bool usesStreamableSession = !string.IsNullOrEmpty(streamableSessionId);
                string sessionId = legacySessionId ?? streamableSessionId;

                string requestBody = request.Body ?? string.Empty;
                if (DebugLogging)
                {
                    MainThreadDispatcher.LogSafe($"[LiveLink-MCP] Received request (Session: {sessionId ?? "none"}): {requestBody}");
                }

                mcpRequest = PacketSerializer.ParseMCPRequest(requestBody);
                if (mcpRequest == null || string.IsNullOrWhiteSpace(mcpRequest.Method))
                {
                    await WriteMcpErrorAsync(
                        stream, null, -32700, "Parse error", 400, mcpHeaders, origin).ConfigureAwait(false);
                    return;
                }

                if (usesLegacySseSession && usesStreamableSession && legacySessionId != streamableSessionId)
                {
                    await WriteMcpErrorAsync(
                        stream, mcpRequest.Id, -32600, "Conflicting MCP session identifiers.",
                        400, mcpHeaders, origin).ConfigureAwait(false);
                    return;
                }

                MCPSession session = null;
                if (!string.IsNullOrEmpty(sessionId))
                {
                    lock (_sessionsLock)
                    {
                        _sessions.TryGetValue(sessionId, out session);
                    }
                    if (session == null)
                    {
                        await WriteMcpErrorAsync(
                            stream, mcpRequest.Id, -32001, "MCP session was not found or has expired.",
                            404, mcpHeaders, origin).ConfigureAwait(false);
                        return;
                    }
                    lock (_sessionsLock)
                    {
                        session.UpdateActivity();
                        if (!string.IsNullOrEmpty(session.ProtocolVersion))
                            mcpHeaders["MCP-Protocol-Version"] = session.ProtocolVersion;
                    }
                    mcpHeaders["MCP-Session-Id"] = sessionId;
                }

                string method = mcpRequest.Method;
                bool isInitialize = method == "initialize";
                bool isInitializedNotification = method == "notifications/initialized";

                if (!isInitialize && session == null)
                {
                    await WriteMcpErrorAsync(
                        stream, mcpRequest.Id, -32002,
                        "Session not initialized. Send 'initialize' first and use the returned MCP-Session-Id.",
                        403, mcpHeaders, origin).ConfigureAwait(false);
                    MainThreadDispatcher.LogWarningSafe($"[LiveLink-MCP] Rejected request before initialize: {method}");
                    return;
                }

                if (isInitialize && session != null &&
                    (usesStreamableSession || session.IsInitialized))
                {
                    await WriteMcpErrorAsync(
                        stream, mcpRequest.Id, -32600, "MCP session is already initialized.",
                        400, mcpHeaders, origin).ConfigureAwait(false);
                    return;
                }

                if (!TryValidateProtocolVersion(
                    request, isInitialize, usesLegacySseSession, session, out string protocolError))
                {
                    await WriteMcpErrorAsync(
                        stream, mcpRequest.Id, -32602, protocolError,
                        400, mcpHeaders, origin).ConfigureAwait(false);
                    return;
                }

                if (!isInitialize && !session.IsInitialized)
                {
                    await WriteMcpErrorAsync(
                        stream, mcpRequest.Id, -32002, "Session not initialized. Send 'initialize' first.",
                        403, mcpHeaders, origin).ConfigureAwait(false);
                    return;
                }

                if (!isInitialize && !isInitializedNotification && method != "ping" &&
                    !session.HasReceivedInitializedNotification)
                {
                    await WriteMcpErrorAsync(
                        stream, mcpRequest.Id, -32002,
                        "Session initialization is incomplete. Send 'notifications/initialized' before other requests.",
                        403, mcpHeaders, origin).ConfigureAwait(false);
                    return;
                }

                LiveLinkToolConsumer consumer = ParseConsumer(request, out CapabilityCallContext trustedContext);
                MCPResponse mcpResponse;
                try
                {
                    if (isInitialize || isInitializedNotification)
                    {
                        using (LiveLinkMcpRequestContext.PushConsumer(consumer, trustedContext))
                        {
                            mcpResponse = await _mcpHandler.HandleRequestAsync(mcpRequest).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        mcpResponse = await MainThreadDispatcher.ExecuteAsync(
                            ct => ProcessRequestOnMainThreadAsync(mcpRequest, consumer, ct, trustedContext),
                            _cancellationTokenSource.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    MainThreadDispatcher.LogErrorSafe($"[LiveLink-MCP] Error processing request '{method}': {ex}");
                    mcpResponse = new MCPResponse
                    {
                        Id = mcpRequest.Id,
                        Error = new MCPError { Code = -32603, Message = $"Internal error: {ex.Message}" }
                    };
                }

                if (isInitialize && mcpResponse != null && mcpResponse.Error == null)
                {
                    if (session == null)
                    {
                        sessionId = Guid.NewGuid().ToString("N");
                        session = new MCPSession(sessionId, null);
                        lock (_sessionsLock)
                        {
                            _sessions.Add(sessionId, session);
                        }
                    }
                    CompleteInitialization(mcpRequest, mcpResponse, session);
                    mcpHeaders["MCP-Session-Id"] = sessionId;
                    mcpHeaders["MCP-Protocol-Version"] = session.ProtocolVersion;
                }
                else if (isInitializedNotification && (mcpResponse == null || mcpResponse.Error == null))
                {
                    lock (_sessionsLock)
                    {
                        session.HasReceivedInitializedNotification = true;
                        session.UpdateActivity();
                    }
                }

                if (mcpRequest.Id == null || mcpResponse == null)
                {
                    // Accepted JSON-RPC notifications never have a JSON-RPC response body.
                    await WriteHttpResponseAsync(
                        stream, 202, headers: mcpHeaders, requestOrigin: origin).ConfigureAwait(false);
                    return;
                }

                string responseBody = PacketSerializer.Serialize(mcpResponse);
                if (usesLegacySseSession && session?.SseConnection != null)
                {
                    // The legacy SSE transport returns JSON-RPC responses on the enduring SSE
                    // connection, not on the POST body's channel (202 acknowledges the POST only).
                    await SendSSEEventAsync(session.SseConnection, "message", responseBody).ConfigureAwait(false);
                    await WriteHttpResponseAsync(stream, 202, headers: mcpHeaders, requestOrigin: origin)
                        .ConfigureAwait(false);
                    return;
                }
                await WriteHttpResponseAsync(
                    stream, 200, "application/json", responseBody, mcpHeaders, origin).ConfigureAwait(false);
                if (DebugLogging)
                {
                    MainThreadDispatcher.LogSafe($"[LiveLink-MCP] Sent response: {responseBody}");
                }
            }
            catch (OperationCanceledException) when (_cancellationTokenSource.IsCancellationRequested)
            {
                // Server shutdown; HandleClientAsync closes the socket.
            }
            catch (Exception ex)
            {
                MainThreadDispatcher.LogErrorSafe($"[LiveLink-MCP] Error handling MCP request: {ex.Message}");
                await WriteHttpResponseAsync(stream, 500, headers: mcpHeaders, requestOrigin: origin).ConfigureAwait(false);
            }
        }

        private static bool TryValidateProtocolVersion(
            McpHttpRequest request,
            bool isInitialize,
            bool usesLegacySseSession,
            MCPSession session,
            out string error)
        {
            error = null;
            request.Headers.TryGetValue("MCP-Protocol-Version", out string suppliedVersion);
            if (string.IsNullOrEmpty(suppliedVersion))
            {
                // Legacy SSE clients predate this header. For Streamable HTTP the MCP spec's
                // backwards-compatible default is 2025-03-26, which must still agree with the
                // version negotiated by initialize.
                if (usesLegacySseSession)
                    return true;
                suppliedVersion = MCPToolHandler.LegacyDefaultMcpProtocolVersion;
            }

            if (!MCPToolHandler.IsSupportedMcpProtocolVersion(suppliedVersion))
            {
                error = "Unsupported MCP-Protocol-Version: " + suppliedVersion;
                return false;
            }

            if (!isInitialize && !string.IsNullOrEmpty(session?.ProtocolVersion) &&
                suppliedVersion != session.ProtocolVersion)
            {
                error = "MCP-Protocol-Version does not match the negotiated session version '" +
                    session.ProtocolVersion + "'.";
                return false;
            }
            return true;
        }

        private Task WriteMcpErrorAsync(
            NetworkStream stream,
            object id,
            int code,
            string message,
            int httpStatus,
            Dictionary<string, string> headers,
            string origin)
        {
            return WriteHttpResponseAsync(
                stream,
                httpStatus,
                "application/json",
                JsonConvert.SerializeObject(new
                {
                    jsonrpc = "2.0",
                    id = id,
                    error = new { code = code, message = message }
                }),
                headers,
                origin);
        }

        private async Task HandleSSEConnectionAsync(McpSseConnection connection, CancellationToken cancellationToken, bool emitLegacyEndpointEvent)
        {
            string sessionId = Guid.NewGuid().ToString("N");
            MCPSession session = null;

            try
            {
                session = new MCPSession(sessionId, connection);
                lock (_sessionsLock)
                {
                    _sessions[sessionId] = session;
                }

                MainThreadDispatcher.LogSafe($"[LiveLink-MCP] SSE client connected (Session: {sessionId})");

                if (emitLegacyEndpointEvent)
                {
                    string endpointUri = $"/mcp?sessionId={sessionId}";
                    await SendSSEEventAsync(connection, "endpoint", endpointUri);
                }

                while (_isRunning && !cancellationToken.IsCancellationRequested && connection.IsConnected)
                {
                    await Task.Delay(30000, cancellationToken);
                    if (_isRunning && connection.IsConnected)
                    {
                        await connection.SendCommentAsync("heartbeat");
                    }
                }
            }
            catch (TaskCanceledException)
            {
            }
            catch (Exception ex)
            {
                MainThreadDispatcher.LogSafe($"[LiveLink-MCP] SSE client disconnected (Session: {sessionId}): {ex.Message}");
            }
            finally
            {
                if (session != null)
                {
                    lock (_sessionsLock)
                    {
                        _sessions.Remove(sessionId);
                    }
                    MainThreadDispatcher.LogSafe($"[LiveLink-MCP] Session {sessionId} removed (SSE disconnected)");
                }

                connection.Close();
            }
        }

        private async Task SessionCleanupLoopAsync(CancellationToken cancellationToken)
        {
            while (_isRunning && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_cleanupInterval, cancellationToken);

                    List<string> expiredSessions = new List<string>();
                    lock (_sessionsLock)
                    {
                        foreach (var kvp in _sessions)
                        {
                            if (kvp.Value.IsExpired(_sessionTimeout))
                            {
                                expiredSessions.Add(kvp.Key);
                            }
                        }

                        foreach (var sessionId in expiredSessions)
                        {
                            var session = _sessions[sessionId];
                            _sessions.Remove(sessionId);
                            try { session.SseConnection?.Close(); } catch { }
                        }
                    }

                    if (expiredSessions.Count > 0)
                    {
                        MainThreadDispatcher.LogSafe($"[LiveLink-MCP] Cleaned up {expiredSessions.Count} expired session(s)");
                    }
                }
                catch (TaskCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    MainThreadDispatcher.LogErrorSafe($"[LiveLink-MCP] Error in session cleanup loop: {ex.Message}");
                }
            }
        }

        private async Task SendSSEEventAsync(McpSseConnection connection, string eventType, string data)
        {
            try
            {
                await connection.SendEventAsync(eventType, data);
            }
            catch (Exception ex)
            {
                MainThreadDispatcher.LogWarningSafe($"[LiveLink-MCP] Failed to send SSE event: {ex.Message}");
            }
        }

        public void BroadcastSSE(string eventType, string data)
        {
            List<MCPSession> activeSessions;
            lock (_sessionsLock)
            {
                activeSessions = _sessions.Values.ToList();
            }

            foreach (var session in activeSessions)
            {
                if (session.SseConnection != null)
                {
                    _ = SendSSEEventAsync(session.SseConnection, eventType, data);
                }
            }
        }

        public void Dispose()
        {
            Stop();
            _cancellationTokenSource?.Dispose();
            _listener = null;
        }

        // ───────────────────── Web Chat API ─────────────────────

        private async Task HandleChatApiAsync(McpHttpRequest request, NetworkStream stream, CancellationToken cancellationToken)
        {
            if (ChatStreamHandler == null)
            {
                await WriteHttpResponseAsync(stream, 503, "application/json",
                    JsonConvert.SerializeObject(new { error = "Chat handler not configured." }),
                    requestOrigin: OriginOf(request));
                return;
            }

            string requestBody = request.Body ?? "{}";

            // Write SSE headers
            var headerBuilder = new StringBuilder();
            headerBuilder.Append("HTTP/1.1 200 OK\r\n");
            headerBuilder.Append("Content-Type: text/event-stream\r\n");
            headerBuilder.Append("Cache-Control: no-cache\r\n");
            headerBuilder.Append("Connection: close\r\n");
            headerBuilder.Append(AllowOriginHeader(OriginOf(request)));
            headerBuilder.Append("Access-Control-Allow-Methods: POST, OPTIONS\r\n");
            headerBuilder.Append("Access-Control-Allow-Headers: Content-Type\r\n");
            headerBuilder.Append("\r\n");
            byte[] headerBytes = Encoding.ASCII.GetBytes(headerBuilder.ToString());
            await WriteWithDeadlineAsync(stream, headerBytes, cancellationToken).ConfigureAwait(false);

            try
            {
                await foreach (string json in ChatStreamHandler(requestBody, cancellationToken).ConfigureAwait(false))
                {
                    if (cancellationToken.IsCancellationRequested) break;

                    byte[] eventBytes = Encoding.UTF8.GetBytes($"data: {json}\n\n");
                    await WriteWithDeadlineAsync(stream, eventBytes, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Client disconnected or cancelled — expected
            }
            catch (Exception ex)
            {
                MainThreadDispatcher.LogErrorSafe($"[LiveLink-Chat] Stream error: {ex.Message}");
            }
            finally
            {
                byte[] doneBytes = Encoding.UTF8.GetBytes("data: [DONE]\n\n");
                try
                {
                    await WriteWithDeadlineAsync(stream, doneBytes, cancellationToken).ConfigureAwait(false);
                }
                catch { }
            }
        }

        private static string GetChatHtml()
        {
            return @"<!DOCTYPE html>
<html lang=""en"">
<head>
<meta charset=""UTF-8"">
<meta name=""viewport"" content=""width=device-width, initial-scale=1.0"">
<title>LiveLink Agent Chat</title>
<style>
  * { box-sizing: border-box; margin: 0; padding: 0; }
  body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; background: #1a1a2e; color: #e0e0e0; height: 100vh; display: flex; flex-direction: column; }
  #header { padding: 12px 16px; background: #16213e; border-bottom: 1px solid #0f3460; display: flex; align-items: center; gap: 12px; }
  #header h1 { font-size: 16px; font-weight: 600; color: #e94560; }
  #header .status { font-size: 12px; color: #888; }
  #messages { flex: 1; overflow-y: auto; padding: 16px; display: flex; flex-direction: column; gap: 8px; }
  .msg { max-width: 80%; padding: 10px 14px; border-radius: 12px; font-size: 14px; line-height: 1.5; word-wrap: break-word; white-space: pre-wrap; }
  .msg.user { align-self: flex-end; background: #0f3460; color: #fff; border-bottom-right-radius: 4px; }
  .msg.agent { align-self: flex-start; background: #16213e; border: 1px solid #0f3460; border-bottom-left-radius: 4px; }
  .msg.system { align-self: center; color: #888; font-size: 12px; font-style: italic; }
  .msg.error { align-self: center; color: #e94560; font-size: 13px; background: rgba(233,69,96,0.1); border: 1px solid rgba(233,69,96,0.3); }
  .msg.tool { align-self: flex-start; background: #1a1a3e; border: 1px solid #333; font-size: 12px; font-family: monospace; color: #aaa; }
  .msg .label { font-size: 11px; color: #888; margin-bottom: 4px; }
  #input-area { padding: 12px 16px; background: #16213e; border-top: 1px solid #0f3460; display: flex; gap: 8px; }
  #input { flex: 1; padding: 10px 14px; border: 1px solid #0f3460; border-radius: 8px; background: #1a1a2e; color: #e0e0e0; font-size: 14px; outline: none; resize: none; min-height: 42px; max-height: 120px; font-family: inherit; }
  #input:focus { border-color: #e94560; }
  #send { padding: 10px 20px; background: #e94560; color: #fff; border: none; border-radius: 8px; font-size: 14px; cursor: pointer; font-weight: 600; }
  #send:hover { background: #c73650; }
  #send:disabled { background: #444; cursor: not-allowed; }
  #stop { padding: 10px 16px; background: #444; color: #fff; border: none; border-radius: 8px; font-size: 14px; cursor: pointer; display: none; }
  #stop:hover { background: #666; }
  .spinner { display: inline-block; width: 12px; height: 12px; border: 2px solid #555; border-top-color: #e94560; border-radius: 50%; animation: spin 0.8s linear infinite; margin-right: 6px; vertical-align: middle; }
  @keyframes spin { to { transform: rotate(360deg); } }
</style>
</head>
<body>
  <div id=""header"">
    <h1>🤖 LiveLink Agent</h1>
    <span class=""status"" id=""status"">Ready</span>
  </div>
  <div id=""messages""></div>
  <div id=""input-area"">
    <textarea id=""input"" placeholder=""Type a message..."" rows=""1""></textarea>
    <button id=""send"" onclick=""sendMsg()"">Send</button>
    <button id=""stop"" onclick=""stopStream()"">Stop</button>
  </div>
<script>
const msgs = document.getElementById('messages');
const input = document.getElementById('input');
const sendBtn = document.getElementById('send');
const stopBtn = document.getElementById('stop');
const statusEl = document.getElementById('status');
let controller = null;

input.addEventListener('keydown', e => {
  if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); sendMsg(); }
});
input.addEventListener('input', () => {
  input.style.height = 'auto';
  input.style.height = Math.min(input.scrollHeight, 120) + 'px';
});

function addMsg(text, cls) {
  const d = document.createElement('div');
  d.className = 'msg ' + cls;
  d.textContent = text;
  msgs.appendChild(d);
  msgs.scrollTop = msgs.scrollHeight;
  return d;
}

async function sendMsg() {
  const text = input.value.trim();
  if (!text) return;
  input.value = '';
  input.style.height = 'auto';

  addMsg(text, 'user');
  const agentEl = addMsg('', 'agent');
  agentEl.innerHTML = '<span class=""spinner""></span> Thinking...';

  sendBtn.disabled = true;
  sendBtn.style.display = 'none';
  stopBtn.style.display = 'inline-block';
  statusEl.textContent = 'Streaming...';

  controller = new AbortController();
  try {
    const resp = await fetch('/chat/api', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ message: text }),
      signal: controller.signal
    });

    const reader = resp.body.getReader();
    const decoder = new TextDecoder();
    let buffer = '';
    let fullText = '';
    let tools = [];

    while (true) {
      const { done, value } = await reader.read();
      if (done) break;
      buffer += decoder.decode(value, { stream: true });

      const lines = buffer.split('\n');
      buffer = lines.pop();
      for (const line of lines) {
        if (!line.startsWith('data: ')) continue;
        const data = line.slice(6).trim();
        if (data === '[DONE]') break;
        try {
          const update = JSON.parse(data);
          if (update.text) fullText += update.text;
          if (update.contents) {
            for (const c of update.contents) {
              if (c.type === 'FunctionCall') {
                tools.push('🔧 ' + (c.name || '?'));
              }
            }
          }
        } catch {}
      }
      agentEl.innerHTML = (tools.length ? '<div style=""font-size:11px;color:#888;margin-bottom:4px"">' + tools.join(', ') + '</div>' : '') + escHtml(fullText) + ' ▌';
    }
    agentEl.innerHTML = (tools.length ? '<div style=""font-size:11px;color:#888;margin-bottom:4px"">' + tools.join(', ') + '</div>' : '') + escHtml(fullText || '(no response)');
  } catch (e) {
    if (e.name === 'AbortError') {
      agentEl.textContent = '⏹ Stopped.';
    } else {
      agentEl.className = 'msg error';
      agentEl.textContent = 'Error: ' + e.message;
    }
  } finally {
    sendBtn.disabled = false;
    sendBtn.style.display = 'inline-block';
    stopBtn.style.display = 'none';
    statusEl.textContent = 'Ready';
    controller = null;
    msgs.scrollTop = msgs.scrollHeight;
  }
}

function stopStream() {
  if (controller) controller.abort();
}

function escHtml(s) {
  return s.replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;');
}
</script>
</body>
</html>";
        }

        private async Task<MCPResponse> ProcessRequestOnMainThreadAsync(
            MCPRequest mcpRequest,
            LiveLinkToolConsumer consumer,
            CancellationToken cancellationToken,
            CapabilityCallContext trustedContext)
        {
            using (LiveLinkMcpRequestContext.PushConsumer(consumer, trustedContext))
            {
                return await _mcpHandler.HandleRequestAsync(mcpRequest, cancellationToken).ConfigureAwait(true);
            }
        }

        private void CompleteInitialization(
            MCPRequest mcpRequest,
            MCPResponse mcpResponse,
            MCPSession session)
        {
            JObject result = mcpResponse.Result as JObject ?? JObject.FromObject(mcpResponse.Result);
            string negotiatedVersion = result?["protocolVersion"]?.ToString();
            if (!MCPToolHandler.IsSupportedMcpProtocolVersion(negotiatedVersion))
                negotiatedVersion = SupportedMcpProtocolVersion;

            lock (_sessionsLock)
            {
                session.ProtocolVersion = negotiatedVersion;
                session.IsInitialized = true;
                session.HasReceivedInitializedNotification = false;
                session.UpdateActivity();
                if (mcpRequest.Params != null && mcpRequest.Params["clientInfo"] != null)
                {
                    session.ClientInfo = mcpRequest.Params["clientInfo"] as JObject;
                }
            }

            MainThreadDispatcher.LogSafe($"[LiveLink-MCP] Session {session.SessionId} initialized ({negotiatedVersion})");
        }

        private LiveLinkToolConsumer ParseConsumer(McpHttpRequest request, out CapabilityCallContext context)
        {
            context = null;
            // Only the optional legacy LocalMcp client can know this unserialized per-process
            // credential. X-LiveLink-Consumer itself is never accepted as an authority grant.
            string expected = _mcpHandler.LocalMcpAgentCredential;
            if (!string.IsNullOrEmpty(expected) && request?.Headers != null &&
                request.Headers.TryGetValue("X-LiveLink-Agent-Credential", out string supplied) &&
                string.Equals(expected, supplied, StringComparison.Ordinal))
            {
                // The per-process credential authenticates the local transport, not a user role.
                // Detailed A2A identity flags are only read after this credential has matched.
                request.Headers.TryGetValue("X-AIIA-Allow-Mutation", out string allowMutation);
                if (!request.Headers.TryGetValue("X-AIIA-Origin", out string origin))
                {
                    bool allow = allowMutation == null || allowMutation == "true";
                    context = CapabilityCallContext.CreateInProcess("embedded-agent-local-mcp", allow, allow);
                    return LiveLinkToolConsumer.EmbeddedAgent;
                }

                if ((origin != "a2a" && origin != "in-process") ||
                    !TryDecodeMetadata(request, "X-AIIA-Principal", out string principal) ||
                    !TryDecodeMetadata(request, "X-AIIA-Session-Id", out string session))
                    return LiveLinkToolConsumer.External;

                request.Headers.TryGetValue("X-AIIA-Allow-External-Side-Effects", out string allowExternal);
                TryDecodeMetadata(request, "X-AIIA-Agent-Id", out string agentId);
                TryDecodeMetadata(request, "X-AIIA-Role-Id", out string roleId);
                bool isAuthenticated = !request.Headers.ContainsKey("X-AIIA-Anonymous");
                bool allowEffects = isAuthenticated && allowMutation == "true";
                context = new CapabilityCallContext
                {
                    Origin = origin == "a2a" ? CapabilityOrigin.A2A : CapabilityOrigin.InProcess,
                    PrincipalId = principal,
                    SessionId = session,
                    IsAuthenticated = isAuthenticated,
                    AllowStateMutation = allowEffects,
                    AllowExternalSideEffects = allowEffects && allowExternal == "true",
                    AgentId = agentId,
                    RoleId = roleId
                };
            }
            return LiveLinkToolConsumer.External;
        }

        private static bool TryDecodeMetadata(McpHttpRequest request, string header, out string value)
        {
            value = null;
            if (!request.Headers.TryGetValue(header, out string encoded)) return false;
            try
            {
                value = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
                return !string.IsNullOrWhiteSpace(value);
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private async Task<McpHttpRequest> ReadHttpRequestAsync(
            NetworkStream stream,
            CancellationToken cancellationToken)
        {
            using (var headerBuffer = new MemoryStream())
            {
                byte[] readBuffer = new byte[4096];

                while (true)
                {
                    int read = await stream.ReadAsync(
                        readBuffer, 0, readBuffer.Length, cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        if (headerBuffer.Length == 0)
                        {
                            return null;
                        }

                        throw new McpHttpRequestException(
                            400, "Connection closed before the HTTP request completed.");
                    }

                    headerBuffer.Write(readBuffer, 0, read);

                    int headerEndIndex = FindHeaderEnd(headerBuffer.GetBuffer(), (int)headerBuffer.Length);
                    if (headerEndIndex >= 0)
                    {
                        if (headerEndIndex + 4 > MaxHeaderBytes)
                        {
                            throw new McpHttpRequestException(
                                431, "HTTP headers exceeded the allowed limit.");
                        }
                        return await ParseHttpRequestAsync(
                            stream, headerBuffer.ToArray(), headerEndIndex, cancellationToken).ConfigureAwait(false);
                    }

                    if (headerBuffer.Length > MaxHeaderBytes)
                    {
                        throw new McpHttpRequestException(
                            431, "HTTP headers exceeded the allowed limit.");
                    }
                }
            }
        }

        private async Task<McpHttpRequest> ParseHttpRequestAsync(
            NetworkStream stream,
            byte[] requestBytes,
            int headerEndIndex,
            CancellationToken cancellationToken)
        {
            string headerText = Encoding.ASCII.GetString(requestBytes, 0, headerEndIndex);
            string[] headerLines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (headerLines.Length == 0)
            {
                throw new McpHttpRequestException(400, "HTTP request line was missing.");
            }

            string[] requestLineParts = headerLines[0].Split(
                new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (requestLineParts.Length != 3 || !IsHttpToken(requestLineParts[0]) ||
                requestLineParts[2] != "HTTP/1.1" && requestLineParts[2] != "HTTP/1.0")
            {
                throw new McpHttpRequestException(400, "HTTP request line was invalid.");
            }

            string method = requestLineParts[0].ToUpperInvariant();
            string requestTarget = requestLineParts[1];

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < headerLines.Length; i++)
            {
                string line = headerLines[i];
                int separatorIndex = line.IndexOf(':');
                if (separatorIndex <= 0)
                {
                    // Do not silently ignore folded or malformed security-relevant headers.
                    throw new McpHttpRequestException(400, "HTTP header was malformed.");
                }

                string name = line.Substring(0, separatorIndex);
                string value = line.Substring(separatorIndex + 1).Trim();
                if (!IsHttpToken(name) || ContainsInvalidHeaderValueCharacter(value) ||
                    headers.ContainsKey(name))
                {
                    throw new McpHttpRequestException(400, "HTTP header was malformed or duplicated.");
                }
                headers.Add(name, value);
            }

            bool hasTransferEncoding = headers.TryGetValue("Transfer-Encoding", out string transferEncoding);
            if (hasTransferEncoding)
            {
                if (headers.ContainsKey("Content-Length"))
                    throw new McpHttpRequestException(
                        400, "Content-Length cannot be combined with Transfer-Encoding.");
                throw new McpHttpRequestException(
                    400, "Transfer-Encoding is not supported; send a bounded Content-Length body.");
            }

            int contentLength = 0;
            if (headers.TryGetValue("Content-Length", out string contentLengthValue))
            {
                if (!int.TryParse(contentLengthValue, out contentLength) || contentLength < 0)
                    throw new McpHttpRequestException(400, "Invalid HTTP Content-Length.");
                if (contentLength > MaxBodyBytes)
                    throw new McpHttpRequestException(
                        413, "HTTP request body exceeded the allowed limit.");
            }

            int bodyStartIndex = headerEndIndex + 4;
            int bufferedBodyLength = Math.Max(0, requestBytes.Length - bodyStartIndex);
            byte[] bodyBytes = Array.Empty<byte>();

            if (contentLength > 0)
            {
                bodyBytes = new byte[contentLength];
                int copyLength = Math.Min(bufferedBodyLength, contentLength);
                if (copyLength > 0)
                {
                    Array.Copy(requestBytes, bodyStartIndex, bodyBytes, 0, copyLength);
                }

                int totalBodyBytes = copyLength;
                while (totalBodyBytes < contentLength)
                {
                    int read = await stream.ReadAsync(
                        bodyBytes, totalBodyBytes, contentLength - totalBodyBytes,
                        cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        throw new McpHttpRequestException(
                            400, "Connection closed while reading the HTTP request body.");
                    }

                    totalBodyBytes += read;
                }
            }

            Uri requestUri;
            try { requestUri = CreateRequestUri(requestTarget); }
            catch (UriFormatException)
            {
                throw new McpHttpRequestException(400, "HTTP request target was invalid.");
            }
            string body = bodyBytes.Length > 0 ? Encoding.UTF8.GetString(bodyBytes) : string.Empty;

            return new McpHttpRequest(
                method,
                requestUri.AbsolutePath,
                headers,
                ParseQueryString(requestUri.Query),
                body);
        }

        private static bool IsHttpToken(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            const string separators = "()<>@,;:\\\"/[]?={} \t";
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c <= 32 || c >= 127 || separators.IndexOf(c) >= 0)
                    return false;
            }
            return true;
        }

        private static bool ContainsInvalidHeaderValueCharacter(string value)
        {
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c < 32 && c != '\t' || c == 127)
                    return true;
            }
            return false;
        }

        private static int FindHeaderEnd(byte[] buffer, int length)
        {
            for (int i = 0; i <= length - 4; i++)
            {
                if (buffer[i] == '\r' &&
                    buffer[i + 1] == '\n' &&
                    buffer[i + 2] == '\r' &&
                    buffer[i + 3] == '\n')
                {
                    return i;
                }
            }

            return -1;
        }

        private static Uri CreateRequestUri(string requestTarget)
        {
            if (string.IsNullOrEmpty(requestTarget) || requestTarget == "*")
            {
                return new Uri("http://localhost/");
            }

            if (requestTarget.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                requestTarget.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return new Uri(requestTarget);
            }

            return new Uri($"http://localhost{requestTarget}");
        }

        private static Dictionary<string, string> ParseQueryString(string queryString)
        {
            var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(queryString))
            {
                return query;
            }

            string trimmed = queryString.TrimStart('?');
            if (string.IsNullOrEmpty(trimmed))
            {
                return query;
            }

            string[] pairs = trimmed.Split('&');
            foreach (var pair in pairs)
            {
                if (string.IsNullOrEmpty(pair))
                {
                    continue;
                }

                int separatorIndex = pair.IndexOf('=');
                string key;
                string value;

                if (separatorIndex >= 0)
                {
                    key = pair.Substring(0, separatorIndex);
                    value = pair.Substring(separatorIndex + 1);
                }
                else
                {
                    key = pair;
                    value = string.Empty;
                }

                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                query[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value);
            }

            return query;
        }

        private async Task WriteHttpResponseAsync(
            NetworkStream stream,
            int statusCode,
            string contentType = null,
            string body = "",
            Dictionary<string, string> headers = null,
            string requestOrigin = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            byte[] bodyBytes = string.IsNullOrEmpty(body)
                ? Array.Empty<byte>()
                : Encoding.UTF8.GetBytes(body);

            var builder = new StringBuilder();
            builder.Append("HTTP/1.1 ")
                .Append(statusCode)
                .Append(' ')
                .Append(GetStatusDescription(statusCode))
                .Append("\r\n");
            builder.Append("Server: UnityLiveLinkMCP\r\n");
            builder.Append(AllowOriginHeader(requestOrigin));
            builder.Append("Access-Control-Allow-Methods: POST, GET, OPTIONS\r\n");
            builder.Append("Access-Control-Allow-Headers: Content-Type, Accept, Origin, MCP-Protocol-Version, MCP-Session-Id, Last-Event-ID, X-LiveLink-Consumer, X-LiveLink-Agent-Credential\r\n");
            if (!string.IsNullOrEmpty(AllowOriginHeader(requestOrigin)))
                builder.Append("Access-Control-Expose-Headers: MCP-Session-Id, MCP-Protocol-Version\r\n");

            if (!string.IsNullOrEmpty(contentType))
            {
                builder.Append("Content-Type: ").Append(contentType).Append("\r\n");
            }

            if (headers != null)
            {
                foreach (var header in headers)
                {
                    builder.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
                }
            }

            builder.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n");
            builder.Append("Connection: close\r\n");
            builder.Append("\r\n");

            byte[] headerBytes = Encoding.ASCII.GetBytes(builder.ToString());
            await WriteWithDeadlineAsync(stream, headerBytes, cancellationToken).ConfigureAwait(false);

            if (bodyBytes.Length > 0)
            {
                await WriteWithDeadlineAsync(stream, bodyBytes, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task WriteSseHeadersAsync(NetworkStream stream, string requestOrigin = null)
        {
            var builder = new StringBuilder();
            builder.Append("HTTP/1.1 200 OK\r\n");
            builder.Append("Server: UnityLiveLinkMCP\r\n");
            builder.Append("Content-Type: text/event-stream\r\n");
            builder.Append("Cache-Control: no-cache\r\n");
            builder.Append("Connection: keep-alive\r\n");
            builder.Append(AllowOriginHeader(requestOrigin));
            builder.Append("Access-Control-Allow-Methods: POST, GET, OPTIONS\r\n");
            builder.Append("Access-Control-Allow-Headers: Content-Type, Accept, Origin, MCP-Protocol-Version, MCP-Session-Id, Last-Event-ID, X-LiveLink-Consumer, X-LiveLink-Agent-Credential\r\n");
            if (!string.IsNullOrEmpty(AllowOriginHeader(requestOrigin)))
                builder.Append("Access-Control-Expose-Headers: MCP-Session-Id, MCP-Protocol-Version\r\n");
            builder.Append("\r\n");

            byte[] headerBytes = Encoding.ASCII.GetBytes(builder.ToString());
            await WriteWithDeadlineAsync(stream, headerBytes).ConfigureAwait(false);
        }

        private async Task WriteWithDeadlineAsync(
            NetworkStream stream,
            byte[] bytes,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            CancellationToken serverToken = _cancellationTokenSource != null
                ? _cancellationTokenSource.Token
                : CancellationToken.None;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, serverToken))
            {
                deadline.CancelAfter(WriteResponseDeadline);
                await stream.WriteAsync(bytes, 0, bytes.Length, deadline.Token).ConfigureAwait(false);
                await stream.FlushAsync(deadline.Token).ConfigureAwait(false);
            }
        }

        private static string GetStatusDescription(int statusCode)
        {
            switch (statusCode)
            {
                case 200:
                    return "OK";
                case 202:
                    return "Accepted";
                case 204:
                    return "No Content";
                case 400:
                    return "Bad Request";
                case 408:
                    return "Request Timeout";
                case 413:
                    return "Payload Too Large";
                case 431:
                    return "Request Header Fields Too Large";
                case 401:
                    return "Unauthorized";
                case 403:
                    return "Forbidden";
                case 404:
                    return "Not Found";
                case 405:
                    return "Method Not Allowed";
                case 500:
                    return "Internal Server Error";
                case 503:
                    return "Service Unavailable";
                default:
                    return "OK";
            }
        }
    }
}
