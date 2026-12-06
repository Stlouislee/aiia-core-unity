using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using LiveLink.Network;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace LiveLink.Unity.Tests
{
    public sealed class LiveLinkWebSocketSecurityTests
    {
        [SetUp]
        public void StartDispatcher() => EditorDispatcherTestPump.Start();

        [TearDown]
        public void StopDispatcher() => EditorDispatcherTestPump.Stop();

        [Test]
        public void ExternalContext_DeniesMutationAndEffectsByDefault()
        {
            var host = new GameObject("WebSocketDefaultDeny");
            host.SetActive(false);
            try
            {
                LiveLinkManager manager = host.AddComponent<LiveLinkManager>();
                manager.EnsureInitialized();
                CapabilityCallContext context = manager.CreateExternalCapabilityContext(
                    CapabilityOrigin.WebSocket, "connection", "host-principal", true);
                var policy = new DefaultCapabilityExecutionPolicy();

                Assert.IsFalse(context.AllowStateMutation);
                Assert.IsFalse(context.AllowExternalSideEffects);
                Assert.IsTrue(context.IsAuthenticated);
                Assert.AreEqual("host-principal", context.PrincipalId);
                Assert.IsTrue(policy.Evaluate(
                    new CapabilityDescriptor { Id = "read", Effect = CapabilityEffect.ReadOnly }, context).IsAllowed);
                Assert.IsFalse(policy.Evaluate(
                    new CapabilityDescriptor { Id = "mutate", Effect = CapabilityEffect.StateMutation }, context).IsAllowed);
                Assert.IsFalse(policy.Evaluate(
                    new CapabilityDescriptor { Id = "effect", Effect = CapabilityEffect.ExternalSideEffect }, context).IsAllowed);

                CapabilityResult denied = manager.Capabilities.InvokeAsync(new CapabilityRequest
                {
                    Id = "spawn_object",
                    ArgumentsJson = "{\"prefab_key\":\"does-not-exist\"}",
                    Context = new CapabilityCallContext
                    {
                        Origin = CapabilityOrigin.WebSocket,
                        PrincipalId = "forged-client-claim",
                        AllowStateMutation = true,
                        AllowExternalSideEffects = true
                    }
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Assert.IsFalse(denied.Success);
                Assert.AreEqual(CapabilityErrorCodes.PermissionDenied, denied.ErrorCode);
                StringAssert.Contains("Host configuration", denied.ErrorMessage);

                manager.AllowExternalStateMutations = true;
                manager.AllowExternalSideEffects = true;
                context = manager.CreateExternalCapabilityContext(
                    CapabilityOrigin.WebSocket, "connection", "host-principal", true);
                Assert.IsTrue(policy.Evaluate(
                    new CapabilityDescriptor { Id = "mutate", Effect = CapabilityEffect.StateMutation }, context).IsAllowed);
                Assert.IsTrue(policy.Evaluate(
                    new CapabilityDescriptor { Id = "effect", Effect = CapabilityEffect.ExternalSideEffect }, context).IsAllowed);
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [Test]
        public void LegacyCommands_MapToExistingCapabilityIds()
        {
            string id;
            bool sceneDump;
            bool ping;
            Assert.IsTrue(LiveLinkManager.TryMapLegacyCommand("spawn", out id, out sceneDump, out ping));
            Assert.AreEqual("spawn_object", id);
            Assert.IsFalse(sceneDump);
            Assert.IsFalse(ping);

            Assert.IsTrue(LiveLinkManager.TryMapLegacyCommand("move", out id, out sceneDump, out ping));
            Assert.AreEqual("transform_object", id);
            Assert.IsTrue(LiveLinkManager.TryMapLegacyCommand("destroy", out id, out sceneDump, out ping));
            Assert.AreEqual("delete_object", id);
            Assert.IsTrue(LiveLinkManager.TryMapLegacyCommand("refresh", out id, out sceneDump, out ping));
            Assert.AreEqual("scene_dump", id);
            Assert.IsTrue(sceneDump);

            Assert.IsTrue(LiveLinkManager.TryMapLegacyCommand("ping", out id, out sceneDump, out ping));
            Assert.AreEqual("read_scene_info", id);
            Assert.IsTrue(ping);
            Assert.IsFalse(LiveLinkManager.TryMapLegacyCommand("context", out id, out sceneDump, out ping),
                "Packet data cannot choose a principal or arbitrary capability property.");
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator Handshake_EnforcesOriginAndBearerIndependently()
        {
            LiveLinkManager manager = CreateManager();
            manager.AllowUnauthenticatedLoopbackWebSocket = false;
            manager.WebSocketCredentialValidator = credential => credential == "host-secret"
                ? WebSocketAuthenticationResult.Authenticated("ws-service")
                : WebSocketAuthenticationResult.Reject();
            manager.SetWebSocketAllowedOrigins(new[] { "https://tools.example.test" });
            int port = GetFreePort();
            manager.Port = port;
            manager.StartServer();
            try
            {
                Task<string> request = HandshakeRequestAsync(port, "https://tools.example.test", null);
                yield return WaitForTask(request);
                StringAssert.StartsWith("HTTP/1.1 401", request.Result);

                request = HandshakeRequestAsync(port, "https://attacker.example.test", "host-secret");
                yield return WaitForTask(request);
                StringAssert.StartsWith("HTTP/1.1 403", request.Result);

                request = HandshakeRequestAsync(port, "https://tools.example.test", "wrong");
                yield return WaitForTask(request);
                StringAssert.StartsWith("HTTP/1.1 401", request.Result);

                request = HandshakeRequestAsync(port, "https://tools.example.test", "host-secret");
                yield return WaitForTask(request);
                StringAssert.StartsWith("HTTP/1.1 101", request.Result);
            }
            finally { UnityEngine.Object.DestroyImmediate(manager.gameObject); }
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator LegacyWire_KeepsShapesAndDeniesMutationBeforeOldHandler()
        {
            LiveLinkManager manager = CreateManager();
            int port = GetFreePort();
            manager.Port = port;
            manager.StartServer();
            WsClient client = null;
            try
            {
                Task<WsClient> connect = WsClient.ConnectAsync(port);
                yield return WaitForTask(connect);
                client = connect.Result;

                Task<JObject> receive = ReadUntilRequestIdAsync(client, "ping-1");
                Task send = client.SendTextAsync(new JObject
                {
                    ["type"] = "ping",
                    ["request_id"] = "ping-1"
                }.ToString(Newtonsoft.Json.Formatting.None));
                yield return WaitForTask(send);
                yield return WaitForTask(receive);
                Assert.IsTrue(receive.Result["success"]?.Value<bool>() ?? false, receive.Result.ToString());
                Assert.AreEqual("pong", receive.Result["message"]?.ToString());
                Assert.AreEqual("response", receive.Result["type"]?.ToString());

                receive = ReadUntilRequestIdAsync(client, "spawn-1");
                send = client.SendTextAsync(new JObject
                {
                    ["type"] = "spawn",
                    ["request_id"] = "spawn-1",
                    ["payload"] = new JObject { ["prefab_key"] = "does-not-exist" }
                }.ToString(Newtonsoft.Json.Formatting.None));
                yield return WaitForTask(send);
                yield return WaitForTask(receive);
                Assert.IsFalse(receive.Result["success"]?.Value<bool>() ?? true, receive.Result.ToString());
                StringAssert.Contains("State mutation is disabled", receive.Result["message"]?.ToString());
                StringAssert.DoesNotContain("Prefab not found", receive.Result["message"]?.ToString());

                receive = client.ReadMessageAsync();
                send = client.SendTextAsync(new JObject
                {
                    ["type"] = "scene_dump",
                    ["request_id"] = "scene-1",
                    ["payload"] = new JObject { ["include_inactive"] = false }
                }.ToString(Newtonsoft.Json.Formatting.None));
                yield return WaitForTask(send);
                yield return WaitForTask(receive);
                Assert.AreEqual("scene_dump", receive.Result["type"]?.ToString(), receive.Result.ToString());
                Assert.IsNotNull(receive.Result["payload"], receive.Result.ToString());
                Assert.IsNull(receive.Result["request_id"], "Legacy scene dump is not wrapped in ResponsePacket.");
            }
            finally
            {
                client?.Dispose();
                UnityEngine.Object.DestroyImmediate(manager.gameObject);
            }
        }

        private static LiveLinkManager CreateManager()
        {
            var host = new GameObject("WebSocketSecurityTest");
            host.SetActive(false);
            LiveLinkManager manager = host.AddComponent<LiveLinkManager>();
            manager.EnsureInitialized();
            return manager;
        }

        private static IEnumerator WaitForTask(Task task)
        {
            Task timeout = Task.Delay(TimeSpan.FromSeconds(10));
            while (!task.IsCompleted && !timeout.IsCompleted) yield return null;
            Assert.IsTrue(task.IsCompleted, "Timed out waiting for WebSocket test task.");
            if (task.IsFaulted) Assert.Fail(task.Exception?.ToString());
            if (task.IsCanceled) Assert.Fail("WebSocket test task was cancelled.");
        }

        private static async Task<string> HandshakeRequestAsync(int port, string origin, string credential)
        {
            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
                NetworkStream stream = client.GetStream();
                string headers = "GET /ws HTTP/1.1\r\n" +
                                 "Host: 127.0.0.1:" + port + "\r\n" +
                                 "Upgrade: websocket\r\n" +
                                 "Connection: Upgrade\r\n" +
                                 "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n" +
                                 "Sec-WebSocket-Version: 13\r\n";
                if (origin != null) headers += "Origin: " + origin + "\r\n";
                if (credential != null) headers += "Authorization: Bearer " + credential + "\r\n";
                headers += "\r\n";
                byte[] bytes = Encoding.ASCII.GetBytes(headers);
                await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                return await ReadHeadersAsync(stream).ConfigureAwait(false);
            }
        }

        private static async Task<JObject> ReadUntilRequestIdAsync(WsClient client, string requestId)
        {
            for (int i = 0; i < 8; i++)
            {
                JObject message = await client.ReadMessageAsync().ConfigureAwait(false);
                if (message["request_id"]?.ToString() == requestId) return message;
            }
            throw new InvalidDataException("Did not receive response " + requestId + ".");
        }

        private static async Task<string> ReadHeadersAsync(NetworkStream stream)
        {
            using (var text = new MemoryStream())
            {
                byte[] one = new byte[1];
                while (text.Length < 16 * 1024)
                {
                    if (await stream.ReadAsync(one, 0, 1).ConfigureAwait(false) == 0) break;
                    text.WriteByte(one[0]);
                    string value = Encoding.ASCII.GetString(text.ToArray());
                    if (value.EndsWith("\r\n\r\n", StringComparison.Ordinal)) return value;
                }
                throw new InvalidDataException("Incomplete WebSocket handshake response.");
            }
        }

        private static int GetFreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private sealed class WsClient : IDisposable
        {
            private readonly TcpClient _client;
            private readonly NetworkStream _stream;

            private WsClient(TcpClient client)
            {
                _client = client;
                _stream = client.GetStream();
            }

            public static async Task<WsClient> ConnectAsync(int port)
            {
                var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
                NetworkStream stream = client.GetStream();
                string request = "GET /ws HTTP/1.1\r\n" +
                                 "Host: 127.0.0.1:" + port + "\r\n" +
                                 "Upgrade: websocket\r\n" +
                                 "Connection: Upgrade\r\n" +
                                 "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n" +
                                 "Sec-WebSocket-Version: 13\r\n\r\n";
                byte[] bytes = Encoding.ASCII.GetBytes(request);
                await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                string response = await ReadHeadersAsync(stream).ConfigureAwait(false);
                if (!response.StartsWith("HTTP/1.1 101", StringComparison.Ordinal))
                    throw new InvalidDataException(response);
                return new WsClient(client);
            }

            public async Task SendTextAsync(string message)
            {
                byte[] payload = Encoding.UTF8.GetBytes(message);
                using (var frame = new MemoryStream())
                {
                    frame.WriteByte(0x81);
                    if (payload.Length <= 125)
                    {
                        frame.WriteByte((byte)(0x80 | payload.Length));
                    }
                    else
                    {
                        frame.WriteByte(0x80 | 126);
                        frame.WriteByte((byte)(payload.Length >> 8));
                        frame.WriteByte((byte)(payload.Length & 0xFF));
                    }
                    byte[] mask = { 1, 2, 3, 4 };
                    frame.Write(mask, 0, mask.Length);
                    for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i % 4];
                    frame.Write(payload, 0, payload.Length);
                    byte[] frameBytes = frame.ToArray();
                    await _stream.WriteAsync(frameBytes, 0, frameBytes.Length).ConfigureAwait(false);
                }
            }

            public async Task<JObject> ReadMessageAsync()
            {
                while (true)
                {
                    byte[] header = await ReadRequiredAsync(2).ConfigureAwait(false);
                    int opcode = header[0] & 0x0F;
                    long length = header[1] & 0x7F;
                    if (length == 126)
                    {
                        byte[] extended = await ReadRequiredAsync(2).ConfigureAwait(false);
                        length = (extended[0] << 8) | extended[1];
                    }
                    else if (length == 127)
                    {
                        byte[] extended = await ReadRequiredAsync(8).ConfigureAwait(false);
                        length = 0;
                        for (int i = 0; i < 8; i++) length = (length << 8) | extended[i];
                    }
                    if ((header[1] & 0x80) != 0)
                        throw new InvalidDataException("Server frames must not be masked.");
                    if (length > 16 * 1024 * 1024) throw new InvalidDataException("Unexpected large test frame.");
                    byte[] payload = await ReadRequiredAsync((int)length).ConfigureAwait(false);
                    if (opcode == 0x8) throw new InvalidDataException("Server closed the connection.");
                    if (opcode != 0x1) continue;
                    return JObject.Parse(Encoding.UTF8.GetString(payload));
                }
            }

            private async Task<byte[]> ReadRequiredAsync(int count)
            {
                byte[] result = new byte[count];
                int offset = 0;
                while (offset < count)
                {
                    int read = await _stream.ReadAsync(result, offset, count - offset).ConfigureAwait(false);
                    if (read == 0) throw new EndOfStreamException();
                    offset += read;
                }
                return result;
            }

            public void Dispose()
            {
                try { _stream.Close(); } catch { }
                try { _client.Close(); } catch { }
            }
        }
    }
}
