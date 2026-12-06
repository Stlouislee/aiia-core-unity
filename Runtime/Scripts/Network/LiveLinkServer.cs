using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace LiveLink.Network
{
    public class WebSocketConnection : IDisposable
    {
        private static readonly TimeSpan DefaultWriteTimeout = TimeSpan.FromSeconds(10);

        private readonly TcpClient _client;
        private readonly NetworkStream _stream;
        private readonly string _id;
        private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _closed = new CancellationTokenSource();
        private int _isDisposed;

        public string Id => _id;
        public bool IsConnected => _client != null && _client.Connected && Volatile.Read(ref _isDisposed) == 0;

        /// <summary>Whether the transport authenticated this connection, not a client assertion.</summary>
        public bool IsAuthenticated { get; private set; }

        /// <summary>Host-selected principal identity. Packet fields cannot replace it.</summary>
        public string PrincipalId { get; private set; }

        /// <summary>Transport-observed peer locality, used only for explicitly enabled development compatibility.</summary>
        public bool IsLoopback { get; private set; }

        /// <summary>Cancelled when the peer disconnects or the listener stops.</summary>
        public CancellationToken ConnectionClosed => _closed.Token;

        public WebSocketConnection(TcpClient client)
            : this(client, false, "loopback-anonymous", LiveLinkWebSocketSecurity.IsLoopback(GetRemoteAddress(client)))
        {
        }

        internal WebSocketConnection(
            TcpClient client,
            bool isAuthenticated,
            string principalId,
            bool isLoopback)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _stream = client.GetStream();
            _id = Guid.NewGuid().ToString("N");
            IsAuthenticated = isAuthenticated;
            PrincipalId = string.IsNullOrWhiteSpace(principalId) ? "anonymous" : principalId;
            IsLoopback = isLoopback;
        }

        public Task SendAsync(string message)
        {
            return SendAsync(message, CancellationToken.None);
        }

        public async Task SendAsync(string message, CancellationToken cancellationToken)
        {
            if (!IsConnected) return;
            byte[] payload = Encoding.UTF8.GetBytes(message ?? string.Empty);
            await SendFrameAsync(payload, 0x1, cancellationToken).ConfigureAwait(false);
        }

        public async Task CloseAsync()
        {
            if (!IsConnected)
            {
                Dispose();
                return;
            }

            try
            {
                await SendFrameAsync(new byte[0], 0x8, CancellationToken.None).ConfigureAwait(false);
            }
            catch { }
            finally { Dispose(); }
        }

        internal Task SendPongAsync(byte[] payload)
        {
            return SendFrameAsync(payload ?? new byte[0], 0xA, CancellationToken.None);
        }

        internal Task SendCloseAsync(ushort statusCode)
        {
            byte[] payload = { (byte)(statusCode >> 8), (byte)(statusCode & 0xFF) };
            return SendFrameAsync(payload, 0x8, CancellationToken.None);
        }

        private async Task SendFrameAsync(byte[] payload, int opcode, CancellationToken cancellationToken)
        {
            byte[] frame = BuildFrame(payload, opcode);
            int timeout = LiveLinkServer.WriteTimeoutMilliseconds > 0
                ? LiveLinkServer.WriteTimeoutMilliseconds
                : (int)DefaultWriteTimeout.TotalMilliseconds;

            using (var timeoutCts = new CancellationTokenSource(timeout))
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, timeoutCts.Token, _closed.Token))
            {
                bool entered = false;
                try
                {
                    await _sendLock.WaitAsync(linkedCts.Token).ConfigureAwait(false);
                    entered = true;
                    if (!IsConnected) return;
                    await _stream.WriteAsync(frame, 0, frame.Length, linkedCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    Dispose();
                    throw new TimeoutException("WebSocket write deadline exceeded.");
                }
                catch
                {
                    Dispose();
                    throw;
                }
                finally
                {
                    if (entered) _sendLock.Release();
                }
            }
        }

        private static byte[] BuildFrame(byte[] payload, int opcode)
        {
            using (var ms = new MemoryStream(payload.Length + 14))
            {
                ms.WriteByte((byte)(0x80 | (opcode & 0x0F)));
                if (payload.Length <= 125)
                {
                    ms.WriteByte((byte)payload.Length);
                }
                else if (payload.Length <= 65535)
                {
                    ms.WriteByte(126);
                    ms.WriteByte((byte)(payload.Length >> 8));
                    ms.WriteByte((byte)(payload.Length & 0xFF));
                }
                else
                {
                    ms.WriteByte(127);
                    long length = payload.Length;
                    for (int i = 7; i >= 0; i--) ms.WriteByte((byte)((length >> (i * 8)) & 0xFF));
                }

                ms.Write(payload, 0, payload.Length);
                return ms.ToArray();
            }
        }

        internal static IPAddress GetRemoteAddress(TcpClient client)
        {
            try { return (client?.Client?.RemoteEndPoint as IPEndPoint)?.Address; }
            catch { return null; }
        }

        public NetworkStream Stream => _stream;
        public TcpClient Client => _client;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) != 0) return;
            try { _closed.Cancel(); } catch { }
            try { _stream?.Close(); } catch { }
            try { _client?.Close(); } catch { }
            // Socket closure releases pending I/O. Synchronization primitives are intentionally
            // left for GC because a concurrent send/read continuation may still be unwinding.
        }
    }

    public class LiveLinkServer : IDisposable
    {
        /// <summary>Address the listener binds to. Loopback unless explicitly widened.</summary>
        public static IPAddress BindAddress { get; set; } = IPAddress.Loopback;

        /// <summary>Maximum inbound text-message payload; checked before message allocation.</summary>
        public static int MaxPayloadBytes { get; set; } = 1024 * 1024;

        /// <summary>Maximum individual frame payload. The aggregate message still obeys MaxPayloadBytes.</summary>
        public static int MaxFramePayloadBytes { get; set; } = 256 * 1024;

        /// <summary>Maximum HTTP upgrade header size.</summary>
        public static int MaxHandshakeBytes { get; set; } = 16 * 1024;

        /// <summary>Maximum accepted sockets, including peers still completing their handshake.</summary>
        public static int MaxConnections { get; set; } = 32;

        /// <summary>Maximum frames in one fragmented text message.</summary>
        public static int MaxMessageFrames { get; set; } = 16;

        public static int HandshakeTimeoutMilliseconds { get; set; } = 10000;
        public static int IdleTimeoutMilliseconds { get; set; } = 120000;
        public static int ReadTimeoutMilliseconds { get; set; } = 15000;
        public static int WriteTimeoutMilliseconds { get; set; } = 10000;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private TcpListener _listener;
        private CancellationTokenSource _cancellationTokenSource;
        private readonly List<WebSocketConnection> _connectedClients = new List<WebSocketConnection>();
        private readonly HashSet<TcpClient> _pendingClients = new HashSet<TcpClient>();
        private readonly List<string> _allowedOrigins = new List<string>();
        private readonly object _clientsLock = new object();
        private volatile bool _isRunning;
        private int _port;
        private int _activeConnections;

        public event Action<string, WebSocketConnection> OnMessageReceived;
        public event Action<WebSocketConnection> OnClientConnected;
        public event Action<WebSocketConnection> OnClientDisconnected;
        public event Action<Exception> OnError;

        /// <summary>Host runtime credential validator. No bearer token is stored by the server.</summary>
        public Func<string, WebSocketAuthenticationResult> CredentialValidator { get; set; }

        /// <summary>Development-only compatibility for native peers on the same machine.</summary>
        public bool AllowUnauthenticatedLoopback { get; set; } = true;

        public int ClientCount
        {
            get { lock (_clientsLock) return _connectedClients.Count; }
        }

        public bool IsRunning => _isRunning;
        public int Port => _port;

        public void SetAllowedOrigins(IEnumerable<string> origins)
        {
            lock (_clientsLock)
            {
                _allowedOrigins.Clear();
                if (origins == null) return;
                foreach (string origin in origins)
                {
                    if (!string.IsNullOrWhiteSpace(origin)) _allowedOrigins.Add(origin.Trim());
                }
            }
        }

        public void StartServer(int port)
        {
            if (_isRunning) return;
            if (!LiveLinkWebSocketSecurity.IsLoopback(BindAddress) && CredentialValidator == null)
            {
                var error = new InvalidOperationException(
                    "A non-loopback WebSocket bind requires a host credential validator.");
                MainThreadDispatcher.LogErrorSafe("[LiveLink] " + error.Message);
                OnError?.Invoke(error);
                return;
            }

            _port = port;
            _cancellationTokenSource = new CancellationTokenSource();

            try
            {
                _listener = new TcpListener(BindAddress, port);
                _listener.Start();
                _isRunning = true;

                Debug.Log($"[LiveLink] WebSocket server started on port {port}");
                _ = AcceptConnectionsAsync(_cancellationTokenSource.Token);
            }
            catch (Exception ex)
            {
                MainThreadDispatcher.LogErrorSafe($"[LiveLink] Failed to start server: {ex.Message}");
                OnError?.Invoke(ex);
                try { _listener?.Stop(); } catch { }
                _cancellationTokenSource.Dispose();
            }
        }

        public void StopServer()
        {
            if (!_isRunning && _listener == null) return;
            _isRunning = false;
            try { _cancellationTokenSource?.Cancel(); } catch { }

            lock (_clientsLock)
            {
                foreach (var client in _connectedClients) client.Dispose();
                _connectedClients.Clear();
                foreach (TcpClient pending in _pendingClients)
                {
                    try { pending.Close(); } catch { }
                }
                _pendingClients.Clear();
            }

            try { _listener?.Stop(); } catch { }
            _listener = null;
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
            MainThreadDispatcher.EnqueueSafe(
                () => Debug.Log("[LiveLink] WebSocket server stopped."), "LiveLinkServerStopped");
        }

        private async Task AcceptConnectionsAsync(CancellationToken token)
        {
            while (_isRunning && !token.IsCancellationRequested)
            {
                TcpClient tcpClient = null;
                try
                {
                    tcpClient = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    if (!TryReserveConnection())
                    {
                        _ = RejectConnectionAsync(tcpClient, 503, "WebSocket connection limit reached.");
                        continue;
                    }

                    lock (_clientsLock) _pendingClients.Add(tcpClient);
                    _ = HandleNewClientAsync(tcpClient, token);
                }
                catch (ObjectDisposedException)
                {
                    try { tcpClient?.Close(); } catch { }
                    break;
                }
                catch (Exception ex)
                {
                    try { tcpClient?.Close(); } catch { }
                    if (_isRunning) MainThreadDispatcher.LogErrorSafe($"[LiveLink] Accept error: {ex.Message}");
                }
            }
        }

        private bool TryReserveConnection()
        {
            int limit = Math.Max(1, Math.Min(256, MaxConnections));
            while (true)
            {
                int current = Volatile.Read(ref _activeConnections);
                if (current >= limit) return false;
                if (Interlocked.CompareExchange(ref _activeConnections, current + 1, current) == current)
                    return true;
            }
        }

        private async Task RejectConnectionAsync(TcpClient tcpClient, int statusCode, string message)
        {
            try
            {
                await WriteHttpErrorAsync(tcpClient.GetStream(), statusCode, message, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch { }
            finally { try { tcpClient.Close(); } catch { } }
        }

        private async Task HandleNewClientAsync(TcpClient tcpClient, CancellationToken token)
        {
            WebSocketConnection wsConnection = null;
            ushort closeCode = 1002;
            try
            {
                NetworkStream stream = tcpClient.GetStream();
                WebSocketHandshakeDecision decision = await PerformHandshakeAsync(tcpClient, stream, token)
                    .ConfigureAwait(false);
                if (decision != null)
                {
                    bool isLoopback = LiveLinkWebSocketSecurity.IsLoopback(
                        WebSocketConnection.GetRemoteAddress(tcpClient));
                    wsConnection = new WebSocketConnection(
                        tcpClient,
                        decision.IsAuthenticated,
                        decision.PrincipalId,
                        isLoopback);

                    lock (_clientsLock)
                    {
                        _pendingClients.Remove(tcpClient);
                        _connectedClients.Add(wsConnection);
                    }

                    MainThreadDispatcher.EnqueueSafe(() =>
                    {
                        Debug.Log($"[LiveLink] Client connected. Total: {ClientCount}");
                    }, "OnClientConnected");

                    OnClientConnected?.Invoke(wsConnection);
                    await ReadLoopAsync(wsConnection, token).ConfigureAwait(false);
                    closeCode = 1000;
                }
            }
            catch (WebSocketPayloadLimitException)
            {
                closeCode = 1009;
            }
            catch (InvalidDataException)
            {
                closeCode = 1002;
            }
            catch (DecoderFallbackException)
            {
                closeCode = 1007;
            }
            catch (TimeoutException)
            {
                closeCode = 1001;
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
            catch (SocketException) { }
            catch (Exception ex)
            {
                if (_isRunning) MainThreadDispatcher.LogErrorSafe("[LiveLink] Client error: " + ex.Message);
            }
            finally
            {
                if (wsConnection != null)
                {
                    if (wsConnection.IsConnected && !token.IsCancellationRequested)
                    {
                        try { await wsConnection.SendCloseAsync(closeCode).ConfigureAwait(false); }
                        catch { }
                    }
                    RemoveClient(wsConnection);
                }

                lock (_clientsLock) _pendingClients.Remove(tcpClient);
                try { tcpClient.Close(); } catch { }
                Interlocked.Decrement(ref _activeConnections);
            }
        }

        private async Task<WebSocketHandshakeDecision> PerformHandshakeAsync(
            TcpClient tcpClient,
            NetworkStream stream,
            CancellationToken serverToken)
        {
            HandshakeRequest request;
            try
            {
                request = await ReadHandshakeRequestAsync(stream, serverToken).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                await WriteHttpErrorAsync(stream, 431, "WebSocket handshake headers are too large.", serverToken)
                    .ConfigureAwait(false);
                return null;
            }

            if (request == null || !IsValidUpgrade(request))
            {
                await WriteHttpErrorAsync(stream, 400, "Invalid WebSocket upgrade request.", serverToken)
                    .ConfigureAwait(false);
                return null;
            }

            string origin;
            string authorization;
            request.Headers.TryGetValue("Origin", out origin);
            request.Headers.TryGetValue("Authorization", out authorization);
            WebSocketHandshakeDecision decision = LiveLinkWebSocketSecurity.Authorize(
                WebSocketConnection.GetRemoteAddress(tcpClient),
                origin,
                authorization,
                SnapshotAllowedOrigins(),
                AllowUnauthenticatedLoopback,
                CredentialValidator);
            if (!decision.IsAllowed)
            {
                await WriteHttpErrorAsync(stream, decision.HttpStatusCode, decision.Error, serverToken)
                    .ConfigureAwait(false);
                return null;
            }

            string accept = Convert.ToBase64String(
                SHA1.Create().ComputeHash(Encoding.ASCII.GetBytes(
                    request.Headers["Sec-WebSocket-Key"] + WebSocketGuid)));
            string response = "HTTP/1.1 101 Switching Protocols\r\n" +
                              "Connection: Upgrade\r\n" +
                              "Upgrade: websocket\r\n" +
                              "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";
            byte[] responseBytes = Encoding.ASCII.GetBytes(response);
            int timeout = Math.Max(1, HandshakeTimeoutMilliseconds);
            using (var timeoutCts = new CancellationTokenSource(timeout))
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken, timeoutCts.Token))
            {
                await stream.WriteAsync(responseBytes, 0, responseBytes.Length, linkedCts.Token)
                    .ConfigureAwait(false);
            }

            return decision;
        }

        private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

        private async Task<HandshakeRequest> ReadHandshakeRequestAsync(
            NetworkStream stream,
            CancellationToken serverToken)
        {
            int headerLimit = Math.Max(1024, Math.Min(64 * 1024, MaxHandshakeBytes));
            int timeout = Math.Max(1, HandshakeTimeoutMilliseconds);
            using (var timeoutCts = new CancellationTokenSource(timeout))
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken, timeoutCts.Token))
            using (var received = new MemoryStream())
            {
                byte[] oneByte = new byte[1];
                int matchedTerminator = 0;
                while (received.Length < headerLimit && matchedTerminator < 4)
                {
                    int read = await stream.ReadAsync(oneByte, 0, 1, linkedCts.Token).ConfigureAwait(false);
                    if (read == 0) return null;
                    byte value = oneByte[0];
                    received.WriteByte(value);
                    matchedTerminator = (value == (matchedTerminator % 2 == 0 ? (byte)'\r' : (byte)'\n'))
                        ? matchedTerminator + 1
                        : (value == (byte)'\r' ? 1 : 0);
                }

                if (matchedTerminator != 4)
                    throw new InvalidDataException("WebSocket handshake header limit exceeded.");

                string text = Encoding.ASCII.GetString(received.ToArray());
                string[] lines = text.Split(new[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length < 2 || !lines[0].StartsWith("GET ", StringComparison.Ordinal)) return null;

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Length - 2; i++)
                {
                    string line = lines[i];
                    if (line.Length == 0) continue;
                    int colon = line.IndexOf(':');
                    if (colon <= 0) return null;
                    string name = line.Substring(0, colon).Trim();
                    string value = line.Substring(colon + 1).Trim();
                    if (name.Length == 0 || headers.ContainsKey(name)) return null;
                    headers.Add(name, value);
                }

                return new HandshakeRequest { Headers = headers };
            }
        }

        private static bool IsValidUpgrade(HandshakeRequest request)
        {
            string upgrade;
            string connection;
            string version;
            string key;
            if (!request.Headers.TryGetValue("Upgrade", out upgrade) ||
                !request.Headers.TryGetValue("Connection", out connection) ||
                !request.Headers.TryGetValue("Sec-WebSocket-Version", out version) ||
                !request.Headers.TryGetValue("Sec-WebSocket-Key", out key) ||
                !string.Equals(upgrade, "websocket", StringComparison.OrdinalIgnoreCase) || version != "13")
            {
                return false;
            }

            bool hasUpgradeToken = false;
            string[] connectionTokens = connection.Split(',');
            foreach (string connectionToken in connectionTokens)
            {
                if (string.Equals(connectionToken.Trim(), "upgrade", StringComparison.OrdinalIgnoreCase))
                    hasUpgradeToken = true;
            }
            if (!hasUpgradeToken) return false;

            try { return Convert.FromBase64String(key).Length == 16; }
            catch { return false; }
        }

        private string[] SnapshotAllowedOrigins()
        {
            lock (_clientsLock) return _allowedOrigins.ToArray();
        }

        private static async Task WriteHttpErrorAsync(
            NetworkStream stream,
            int statusCode,
            string message,
            CancellationToken serverToken)
        {
            string reason = statusCode == 401 ? "Unauthorized" :
                statusCode == 403 ? "Forbidden" :
                statusCode == 431 ? "Request Header Fields Too Large" :
                statusCode == 503 ? "Service Unavailable" : "Bad Request";
            string auth = statusCode == 401
                ? "WWW-Authenticate: Bearer realm=\"LiveLink\"\r\n"
                : string.Empty;
            string body = message + "\r\n";
            string response = "HTTP/1.1 " + statusCode + " " + reason + "\r\n" +
                              "Connection: close\r\n" +
                              "Cache-Control: no-store\r\n" +
                              "X-Content-Type-Options: nosniff\r\n" + auth +
                              "Content-Type: text/plain; charset=utf-8\r\n" +
                              "Content-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n\r\n" + body;
            byte[] bytes = Encoding.UTF8.GetBytes(response);
            using (var timeoutCts = new CancellationTokenSource(Math.Max(1, HandshakeTimeoutMilliseconds)))
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken, timeoutCts.Token))
            {
                await stream.WriteAsync(bytes, 0, bytes.Length, linkedCts.Token).ConfigureAwait(false);
            }
        }

        private async Task ReadLoopAsync(WebSocketConnection connection, CancellationToken token)
        {
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(token, connection.ConnectionClosed))
            using (MemoryStream fragmented = new MemoryStream())
            {
                int fragmentCount = 0;
                long fragmentedLength = 0;
                while (connection.IsConnected && !linkedCts.IsCancellationRequested)
                {
                    WebSocketFrame frame = await ReadFrameAsync(connection.Stream, linkedCts.Token)
                        .ConfigureAwait(false);
                    if (frame == null) break;

                    if (frame.Opcode == 0x8) break;
                    if (frame.Opcode == 0x9)
                    {
                        await connection.SendPongAsync(frame.Payload).ConfigureAwait(false);
                        continue;
                    }
                    if (frame.Opcode == 0xA) continue;

                    if (frame.Opcode == 0x1)
                    {
                        if (fragmentCount != 0)
                            throw new InvalidDataException("A new message started before fragmentation completed.");
                        if (frame.Fin)
                        {
                            DispatchText(frame.Payload, connection);
                            continue;
                        }

                        fragmented.SetLength(0);
                        fragmented.Write(frame.Payload, 0, frame.Payload.Length);
                        fragmentedLength = frame.Payload.LongLength;
                        fragmentCount = 1;
                        continue;
                    }

                    if (frame.Opcode == 0x0)
                    {
                        if (fragmentCount == 0)
                            throw new InvalidDataException("Unexpected continuation frame.");
                        int messageLimit = MaxPayloadBytes > 0 ? MaxPayloadBytes : 1024 * 1024;
                        if (++fragmentCount > Math.Max(1, Math.Min(64, MaxMessageFrames)) ||
                            frame.Payload.LongLength > messageLimit - fragmentedLength)
                        {
                            throw new WebSocketPayloadLimitException();
                        }

                        fragmented.Write(frame.Payload, 0, frame.Payload.Length);
                        fragmentedLength += frame.Payload.LongLength;
                        if (frame.Fin)
                        {
                            DispatchText(fragmented.ToArray(), connection);
                            fragmented.SetLength(0);
                            fragmentedLength = 0;
                            fragmentCount = 0;
                        }
                        continue;
                    }

                    throw new InvalidDataException("Unsupported WebSocket opcode.");
                }
            }
        }

        private void DispatchText(byte[] payload, WebSocketConnection connection)
        {
            string message = StrictUtf8.GetString(payload);
            try { OnMessageReceived?.Invoke(message, connection); }
            catch (Exception ex)
            {
                MainThreadDispatcher.LogErrorSafe("[LiveLink] Message handler error: " + ex.Message);
            }
        }

        private async Task<WebSocketFrame> ReadFrameAsync(NetworkStream stream, CancellationToken token)
        {
            int idleTimeout = Math.Max(1, IdleTimeoutMilliseconds);
            byte[] header = new byte[2];
            using (var idleCts = new CancellationTokenSource(idleTimeout))
            using (var idleLinked = CancellationTokenSource.CreateLinkedTokenSource(token, idleCts.Token))
            {
                try
                {
                    int read = await ReadExactlyAsync(stream, header, 2, idleLinked.Token).ConfigureAwait(false);
                    if (read < 2) return null;
                }
                catch (OperationCanceledException) when (idleCts.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    throw new TimeoutException("WebSocket idle deadline exceeded.");
                }
            }

            bool fin = (header[0] & 0x80) != 0;
            bool rsv = (header[0] & 0x70) != 0;
            int opcode = header[0] & 0x0F;
            bool masked = (header[1] & 0x80) != 0;
            long payloadLength = header[1] & 0x7F;
            if (rsv || !masked || !IsSupportedOpcode(opcode))
                throw new InvalidDataException("Invalid WebSocket frame header.");

            bool isControl = opcode >= 0x8;
            if (isControl && (!fin || payloadLength > 125))
                throw new InvalidDataException("Invalid fragmented control frame.");

            int readTimeout = Math.Max(1, ReadTimeoutMilliseconds);
            using (var readCts = new CancellationTokenSource(readTimeout))
            using (var readLinked = CancellationTokenSource.CreateLinkedTokenSource(token, readCts.Token))
            {
                try
                {
                    if (payloadLength == 126)
                    {
                        byte[] lengthBytes = await ReadRequiredBytesAsync(stream, 2, readLinked.Token)
                            .ConfigureAwait(false);
                        payloadLength = (lengthBytes[0] << 8) | lengthBytes[1];
                        if (payloadLength < 126) throw new InvalidDataException("Non-minimal frame length.");
                    }
                    else if (payloadLength == 127)
                    {
                        byte[] lengthBytes = await ReadRequiredBytesAsync(stream, 8, readLinked.Token)
                            .ConfigureAwait(false);
                        if ((lengthBytes[0] & 0x80) != 0)
                            throw new InvalidDataException("Invalid 64-bit WebSocket payload length.");
                        payloadLength = 0;
                        for (int i = 0; i < 8; i++) payloadLength = (payloadLength << 8) | lengthBytes[i];
                        if (payloadLength <= 65535) throw new InvalidDataException("Non-minimal frame length.");
                    }

                    int messageLimit = MaxPayloadBytes > 0 ? MaxPayloadBytes : 1024 * 1024;
                    int frameLimit = MaxFramePayloadBytes > 0
                        ? Math.Min(messageLimit, MaxFramePayloadBytes)
                        : messageLimit;
                    if (payloadLength < 0 || payloadLength > frameLimit || payloadLength > int.MaxValue)
                        throw new WebSocketPayloadLimitException();

                    byte[] maskKey = await ReadRequiredBytesAsync(stream, 4, readLinked.Token)
                        .ConfigureAwait(false);
                    byte[] payload = new byte[(int)payloadLength];
                    if (payloadLength > 0 &&
                        await ReadExactlyAsync(stream, payload, (int)payloadLength, readLinked.Token)
                            .ConfigureAwait(false) != (int)payloadLength)
                    {
                        return null;
                    }

                    for (int i = 0; i < payload.Length; i++) payload[i] ^= maskKey[i % 4];
                    return new WebSocketFrame { Fin = fin, Opcode = opcode, Payload = payload };
                }
                catch (OperationCanceledException) when (readCts.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    throw new TimeoutException("WebSocket frame read deadline exceeded.");
                }
            }
        }

        private static bool IsSupportedOpcode(int opcode)
        {
            return opcode == 0x0 || opcode == 0x1 || opcode == 0x8 || opcode == 0x9 || opcode == 0xA;
        }

        private static async Task<byte[]> ReadRequiredBytesAsync(
            NetworkStream stream,
            int count,
            CancellationToken token)
        {
            byte[] bytes = new byte[count];
            int read = await ReadExactlyAsync(stream, bytes, count, token).ConfigureAwait(false);
            if (read != count) throw new EndOfStreamException("Incomplete WebSocket frame.");
            return bytes;
        }

        private static async Task<int> ReadExactlyAsync(
            NetworkStream stream,
            byte[] buffer,
            int count,
            CancellationToken token)
        {
            int total = 0;
            while (total < count)
            {
                int read = await stream.ReadAsync(buffer, total, count - total, token).ConfigureAwait(false);
                if (read == 0) return total;
                total += read;
            }
            return total;
        }

        private void RemoveClient(WebSocketConnection client)
        {
            bool removed;
            lock (_clientsLock) removed = _connectedClients.Remove(client);
            if (!removed) return;

            MainThreadDispatcher.EnqueueSafe(() =>
            {
                Debug.Log($"[LiveLink] Client disconnected. Total: {ClientCount}");
            }, "OnClientDisconnected");

            OnClientDisconnected?.Invoke(client);
            client.Dispose();
        }

        public Task BroadcastAsync(string message)
        {
            List<WebSocketConnection> clients;
            lock (_clientsLock) clients = new List<WebSocketConnection>(_connectedClients);

            // One slow consumer must not serialize writes to every other peer. Per-connection
            // send locking still prevents interleaved frames and MaxConnections bounds this fan-out.
            var sends = new List<Task>(clients.Count);
            for (int i = 0; i < clients.Count; i++) sends.Add(SendObservedAsync(clients[i], message));
            return Task.WhenAll(sends);
        }

        private static async Task SendObservedAsync(WebSocketConnection client, string message)
        {
            try { await client.SendAsync(message).ConfigureAwait(false); }
            catch { }
        }

        public void Broadcast(string message)
        {
            _ = BroadcastAsync(message);
        }

        public Task SendAsync(WebSocketConnection client, string message)
        {
            return client.SendAsync(message);
        }

        public void Dispose()
        {
            StopServer();
        }

        private sealed class HandshakeRequest
        {
            public Dictionary<string, string> Headers;
        }

        private sealed class WebSocketFrame
        {
            public bool Fin;
            public int Opcode;
            public byte[] Payload;
        }

        private sealed class WebSocketPayloadLimitException : Exception
        {
        }
    }
}
