using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace LiveLink.Agent.A2A
{
    /// <summary>Small managed listener used by default on Unity device hosts.</summary>
    public sealed class TcpA2AHostingTransport : IA2AHostingTransport
    {
        internal const int DefaultConnectionLimit = 64;

        private readonly IPAddress _address;
        private readonly int _configuredPort;
        private readonly object _clientsSync = new object();
        private readonly HashSet<TcpClient> _clients = new HashSet<TcpClient>();
        private TcpListener _listener;
        private CancellationTokenSource _lifetime;
        private bool _isRunning;

        public TcpA2AHostingTransport(IPAddress address, int port)
        {
            _address = address ?? throw new ArgumentNullException(nameof(address));
            if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            _configuredPort = port;
        }

        public int Port => _isRunning && _listener != null
            ? ((IPEndPoint)_listener.LocalEndpoint).Port
            : _configuredPort;
        public bool IsRunning => _isRunning;

        public void Start(
            Func<TcpClient, CancellationToken, Task> handleClientAsync,
            CancellationToken cancellationToken)
        {
            if (handleClientAsync == null) throw new ArgumentNullException(nameof(handleClientAsync));
            if (_isRunning) return;
            _listener = new TcpListener(_address, _configuredPort);
            _listener.Start();
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _isRunning = true;
            _ = Task.Run(() => AcceptClientsAsync(handleClientAsync, _lifetime.Token));
            Debug.Log($"[LiveLink-A2A] Managed listener started on port {Port}");
        }

        public void Stop()
        {
            if (!_isRunning) return;
            _isRunning = false;
            TcpClient[] clients;
            lock (_clientsSync)
            {
                clients = new TcpClient[_clients.Count];
                _clients.CopyTo(clients);
            }
            _lifetime?.Cancel();
            foreach (TcpClient client in clients)
            {
                try { client.Close(); } catch { }
            }
            _listener?.Stop();
            _lifetime?.Dispose();
            _listener = null;
            _lifetime = null;
            Debug.Log("[LiveLink-A2A] Managed listener stopped");
        }

        private async Task AcceptClientsAsync(
            Func<TcpClient, CancellationToken, Task> handler,
            CancellationToken cancellationToken)
        {
            while (_isRunning && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync();
                    if (!TryRegisterClient(client))
                        _ = Task.Run(() => RejectConnectionAsync(client));
                    else
                        _ = Task.Run(() => HandleSafelyAsync(handler, client, cancellationToken));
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

        private async Task HandleSafelyAsync(
            Func<TcpClient, CancellationToken, Task> handler,
            TcpClient client,
            CancellationToken cancellationToken)
        {
            try { await handler(client, cancellationToken); }
            catch (Exception ex) { Debug.LogError($"[LiveLink-A2A] Client handler failed: {ex.Message}"); }
            finally
            {
                lock (_clientsSync) _clients.Remove(client);
                try { client.Close(); } catch { }
            }
        }

        private bool TryRegisterClient(TcpClient client)
        {
            lock (_clientsSync)
            {
                if (_clients.Count >= DefaultConnectionLimit) return false;
                _clients.Add(client);
                return true;
            }
        }

        private async Task RejectConnectionAsync(TcpClient client)
        {
            try
            {
                byte[] payload = System.Text.Encoding.ASCII.GetBytes(
                    "HTTP/1.1 503 Service Unavailable\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
                await client.GetStream().WriteAsync(payload, 0, payload.Length);
            }
            catch { }
            finally { client.Close(); }
        }
    }
}
