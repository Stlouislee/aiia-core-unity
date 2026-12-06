using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using LiveLink.Agent;
using LiveLink.Capabilities;
using LiveLink.Network;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace LiveLink.Unity.Tests
{
    /// <summary>Independent MCP 2025 HTTP wire regressions; no A2A or manager test doubles.</summary>
    public sealed class Mcp2025WireTests
    {
        [SetUp]
        public void StartDispatcher() => EditorDispatcherTestPump.Start();

        [TearDown]
        public void StopDispatcher() => EditorDispatcherTestPump.Stop();

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator InitializeFirst_NotificationVersionAndUnknownTool_AreWireCompatible()
        {
            using (var fixture = new WireFixture())
            {
                Task<WireResponse> pending = fixture.PostAsync(Request("before-init", "tools/list"));
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.Forbidden, pending.Result.StatusCode, pending.Result.Body);
                Assert.AreEqual(-32002, pending.Result.Json["error"]["code"].Value<int>());
                Assert.AreEqual(0, fixture.Provider.ListCount);

                pending = fixture.PostAsync(InitializeRequest());
                while (!pending.IsCompleted) yield return null;
                WireResponse initialized = pending.Result;
                Assert.AreEqual(HttpStatusCode.OK, initialized.StatusCode, initialized.Body);
                Assert.IsNotEmpty(initialized.SessionId);
                Assert.AreEqual(MCPToolHandler.LatestMcpProtocolVersion, initialized.ProtocolVersion);
                Assert.AreEqual(MCPToolHandler.LatestMcpProtocolVersion,
                    initialized.Json["result"]["protocolVersion"].ToString());
                Assert.IsFalse(initialized.Json["result"]["capabilities"]["tools"]["listChanged"].Value<bool>());

                string session = initialized.SessionId;
                pending = fixture.PostAsync(Request("before-ready", "tools/list"), session,
                    MCPToolHandler.LatestMcpProtocolVersion);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.Forbidden, pending.Result.StatusCode, pending.Result.Body);
                Assert.AreEqual(-32002, pending.Result.Json["error"]["code"].Value<int>());
                Assert.AreEqual(0, fixture.Provider.ListCount, "Rejected discovery must not reach the runtime.");

                pending = fixture.PostAsync(Request("ping-before-ready", "ping"), session,
                    MCPToolHandler.LatestMcpProtocolVersion);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.OK, pending.Result.StatusCode, pending.Result.Body);
                Assert.IsNull(pending.Result.Json["error"]);

                pending = fixture.PostAsync(Notification("notifications/initialized"), session,
                    MCPToolHandler.LatestMcpProtocolVersion);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.Accepted, pending.Result.StatusCode, pending.Result.Body);
                Assert.AreEqual(string.Empty, pending.Result.Body);
                Assert.AreEqual(0, pending.Result.ContentLength);

                pending = fixture.PostAsync(Request("wrong-version", "tools/list"), session, "2025-06-18");
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.BadRequest, pending.Result.StatusCode, pending.Result.Body);
                Assert.AreEqual(-32602, pending.Result.Json["error"]["code"].Value<int>());
                Assert.AreEqual(0, fixture.Provider.ListCount);

                // A missing Streamable version header defaults to 2025-03-26, so it cannot
                // silently switch this latest-version session to another protocol revision.
                pending = fixture.PostAsync(Request("missing-version", "tools/list"), session);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.BadRequest, pending.Result.StatusCode, pending.Result.Body);
                Assert.AreEqual(0, fixture.Provider.ListCount);

                pending = fixture.PostAsync(Request("list", "tools/list"), session,
                    MCPToolHandler.LatestMcpProtocolVersion);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.OK, pending.Result.StatusCode, pending.Result.Body);
                Assert.IsTrue(pending.Result.Json["result"]["tools"].ToString().Contains("example.echo"));
                Assert.AreEqual(1, fixture.Provider.ListCount);

                pending = fixture.PostAsync(ToolCall("unknown", "example.missing"), session,
                    MCPToolHandler.LatestMcpProtocolVersion);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.OK, pending.Result.StatusCode, pending.Result.Body);
                Assert.AreEqual(-32602, pending.Result.Json["error"]["code"].Value<int>());
                Assert.AreEqual(0, fixture.Provider.InvocationCount);

                pending = fixture.PostAsync(ToolCall("echo", "example.echo"), session,
                    MCPToolHandler.LatestMcpProtocolVersion);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.OK, pending.Result.StatusCode, pending.Result.Body);
                Assert.IsNull(pending.Result.Json["error"], pending.Result.Body);
                Assert.AreEqual(1, fixture.Provider.InvocationCount);
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator Older2025Client_CanUseSpecifiedMissingHeaderDefault()
        {
            using (var fixture = new WireFixture())
            {
                Task<WireResponse> pending = fixture.PostAsync(InitializeRequest("2025-03-26"));
                while (!pending.IsCompleted) yield return null;
                string session = pending.Result.SessionId;
                Assert.AreEqual("2025-03-26", pending.Result.Json["result"]["protocolVersion"].ToString());

                pending = fixture.PostAsync(Notification("notifications/initialized"), session);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.Accepted, pending.Result.StatusCode, pending.Result.Body);

                pending = fixture.PostAsync(Request("legacy-default", "tools/list"), session);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.OK, pending.Result.StatusCode, pending.Result.Body);
                Assert.IsNull(pending.Result.Json["error"], pending.Result.Body);
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator Initialize2026Request_NeverClaimsToBeA2026Endpoint()
        {
            using (var fixture = new WireFixture())
            {
                Task<WireResponse> pending = fixture.PostAsync(InitializeRequest("2026-01-01"));
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.OK, pending.Result.StatusCode, pending.Result.Body);
                Assert.AreEqual(MCPToolHandler.LatestMcpProtocolVersion,
                    pending.Result.Json["result"]["protocolVersion"].ToString());
                Assert.AreEqual(MCPToolHandler.LatestMcpProtocolVersion, pending.Result.ProtocolVersion);
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator OriginValidation_RejectsBeforeExecution_AndMatchesAllowListExactly()
        {
            string[] savedOrigins = MCPHttpServer.AllowedOrigins.ToArray();
            const string allowedOrigin = "https://allowed.example";
            MCPHttpServer.AllowedOrigins.Clear();
            MCPHttpServer.AllowedOrigins.Add(allowedOrigin);
            try
            {
                using (var fixture = new WireFixture())
                {
                    Task<WireResponse> pending = fixture.PostAsync(InitializeRequest());
                    while (!pending.IsCompleted) yield return null;
                    string session = pending.Result.SessionId;
                    pending = fixture.PostAsync(Notification("notifications/initialized"), session,
                        MCPToolHandler.LatestMcpProtocolVersion);
                    while (!pending.IsCompleted) yield return null;
                    Assert.AreEqual(HttpStatusCode.Accepted, pending.Result.StatusCode, pending.Result.Body);

                    pending = fixture.PostAsync(ToolCall("evil-origin", "example.echo"), session,
                        MCPToolHandler.LatestMcpProtocolVersion, "https://allowed.example.evil.invalid");
                    while (!pending.IsCompleted) yield return null;
                    Assert.AreEqual(HttpStatusCode.Forbidden, pending.Result.StatusCode, pending.Result.Body);
                    Assert.IsNull(pending.Result.AllowOrigin);
                    Assert.AreEqual(0, fixture.Provider.InvocationCount);

                    pending = fixture.PostAsync(ToolCall("allowed-origin", "example.echo"), session,
                        MCPToolHandler.LatestMcpProtocolVersion, allowedOrigin);
                    while (!pending.IsCompleted) yield return null;
                    Assert.AreEqual(HttpStatusCode.OK, pending.Result.StatusCode, pending.Result.Body);
                    Assert.AreEqual(allowedOrigin, pending.Result.AllowOrigin);
                    Assert.AreEqual(1, fixture.Provider.InvocationCount);

                    pending = fixture.PostAsync(ToolCall("null-origin", "example.echo"), session,
                        MCPToolHandler.LatestMcpProtocolVersion, "null");
                    while (!pending.IsCompleted) yield return null;
                    Assert.AreEqual(HttpStatusCode.Forbidden, pending.Result.StatusCode, pending.Result.Body);
                    Assert.AreEqual(1, fixture.Provider.InvocationCount);
                }
            }
            finally
            {
                MCPHttpServer.AllowedOrigins.Clear();
                foreach (string origin in savedOrigins) MCPHttpServer.AllowedOrigins.Add(origin);
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator RawHttpBodyHeaderAndFramingLimits_Return4xxWithoutDispatch()
        {
            using (var fixture = new WireFixture())
            {
                Task<string> pending = fixture.RawHttpAsync(
                    "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Length: 4194305\r\n\r\n");
                while (!pending.IsCompleted) yield return null;
                Assert.IsTrue(pending.Result.StartsWith("HTTP/1.1 413 "), pending.Result);

                pending = fixture.RawHttpAsync(
                    "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1\r\nX-Filler: " + new string('a', 33 * 1024) +
                    "\r\nContent-Length: 0\r\n\r\n");
                while (!pending.IsCompleted) yield return null;
                Assert.IsTrue(pending.Result.StartsWith("HTTP/1.1 431 "), pending.Result);

                pending = fixture.RawHttpAsync(
                    "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1\r\n" +
                    "Content-Length: 2\r\nTransfer-Encoding: chunked\r\n\r\n{}");
                while (!pending.IsCompleted) yield return null;
                Assert.IsTrue(pending.Result.StartsWith("HTTP/1.1 400 "), pending.Result);

                Assert.AreEqual(0, fixture.Provider.InvocationCount);
                Assert.AreEqual(0, fixture.Provider.ListCount);
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator LocalMcpCredentialPolicy_SurvivesInitializedStreamableFlow()
        {
            using (var fixture = new WireFixture(useCountingProvider: false))
            {
                Task<WireResponse> pending = fixture.PostAsync(InitializeRequest());
                while (!pending.IsCompleted) yield return null;
                string session = pending.Result.SessionId;
                pending = fixture.PostAsync(Notification("notifications/initialized"), session,
                    MCPToolHandler.LatestMcpProtocolVersion);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.Accepted, pending.Result.StatusCode, pending.Result.Body);

                pending = fixture.PostAsync(Request("external", "tools/list"), session,
                    MCPToolHandler.LatestMcpProtocolVersion, declaredConsumer: "embedded-agent");
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.OK, pending.Result.StatusCode, pending.Result.Body);
                Assert.IsFalse(pending.Result.Body.Contains("livelink_create_empty_object"),
                    "A caller-declared role must not become an authority grant.");

                pending = fixture.PostAsync(Request("embedded", "tools/list"), session,
                    MCPToolHandler.LatestMcpProtocolVersion,
                    agentCredential: fixture.Manager.LocalMcpAgentCredential,
                    declaredConsumer: "embedded-agent");
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.OK, pending.Result.StatusCode, pending.Result.Body);
                Assert.IsTrue(pending.Result.Body.Contains("livelink_create_empty_object"),
                    "The random per-process LocalMcp credential must still authenticate.");

                pending = fixture.PostAsync(ToolCall("external-mutation", "set_active"), session,
                    MCPToolHandler.LatestMcpProtocolVersion);
                while (!pending.IsCompleted) yield return null;
                StringAssert.Contains("State mutation is disabled", pending.Result.Body);
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator LocalMcpSdk_A2ATurnCannotInheritTheLocalAgentGrant()
        {
            using (var fixture = new WireFixture(useCountingProvider: false))
            using (var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            {
                fixture.Manager.AllowExternalStateMutations = true;
                Task<McpClient> connection = AgentMcpClientFactory.CreateLocalClientAsync(
                    "http://127.0.0.1:" + fixture.Port + "/mcp", AgentMcpHttpTransportMode.StreamableHttp,
                    5, cancellation.Token, fixture.Manager.LocalMcpAgentCredential, allowMutation: true);
                while (!connection.IsCompleted) yield return null;
                McpClient client = connection.GetAwaiter().GetResult();
                Task dispose;
                try
                {
                    Task<CallToolResult> denied;
                    using (CapabilityAIFunction.BeginSessionScope(
                        CapabilityOrigin.A2A, "A2A 主体", "context-1", true, false))
                    {
                        denied = client.CallToolAsync("set_active", cancellationToken: cancellation.Token).AsTask();
                    }
                    while (!denied.IsCompleted) yield return null;
                    CallToolResult result = denied.GetAwaiter().GetResult();
                    Assert.IsTrue(result.IsError == true);
                    StringAssert.Contains("State mutation is disabled",
                        ((TextContentBlock)result.Content[0]).Text);

                    var visible = client.ListToolsAsync(cancellationToken: cancellation.Token).AsTask();
                    while (!visible.IsCompleted) yield return null;
                    Assert.IsTrue(visible.GetAwaiter().GetResult().Any(tool => tool.Name == "set_active"));
                }
                finally
                {
                    dispose = client.DisposeAsync().AsTask();
                }
                while (!dispose.IsCompleted) yield return null;
                dispose.GetAwaiter().GetResult();
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator LegacySseQuerySession_RemainsUsableWithoutVersionHeaders()
        {
            using (var fixture = new WireFixture(useCountingProvider: false))
            using (TcpClient sse = new TcpClient())
            {
                Task connect = sse.ConnectAsync(IPAddress.Loopback, fixture.Port);
                while (!connect.IsCompleted) yield return null;
                NetworkStream stream = sse.GetStream();
                byte[] get = Encoding.ASCII.GetBytes(
                    "GET /sse HTTP/1.1\r\nHost: 127.0.0.1\r\nAccept: text/event-stream\r\n\r\n");
                Task write = stream.WriteAsync(get, 0, get.Length);
                while (!write.IsCompleted) yield return null;

                // The HTTP header terminator is CRLF+CRLF, while the endpoint event ends in
                // LF+LF. Reading to the latter also tolerates both writes arriving together.
                Task<string> read = ReadUntilAsync(stream, "\n\n");
                while (!read.IsCompleted) yield return null;
                Assert.IsTrue(read.Result.StartsWith("HTTP/1.1 200 "), read.Result);
                const string endpointMarker = "/mcp?sessionId=";
                int start = read.Result.IndexOf(endpointMarker, StringComparison.Ordinal);
                Assert.GreaterOrEqual(start, 0, read.Result);
                start += endpointMarker.Length;
                int end = read.Result.IndexOfAny(new[] { '\r', '\n' }, start);
                string session = read.Result.Substring(start, end - start);

                Task<WireResponse> pending = fixture.PostAsync(
                    InitializeRequest(), querySessionId: session);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.Accepted, pending.Result.StatusCode, pending.Result.Body);
                Assert.IsEmpty(pending.Result.Body);
                read = ReadUntilAsync(stream, "\n\n");
                while (!read.IsCompleted) yield return null;
                StringAssert.Contains("event: message", read.Result);
                StringAssert.Contains("\"protocolVersion\"", read.Result);

                pending = fixture.PostAsync(Notification("notifications/initialized"), querySessionId: session);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.Accepted, pending.Result.StatusCode, pending.Result.Body);

                pending = fixture.PostAsync(Request("legacy-list", "tools/list"), querySessionId: session);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(HttpStatusCode.Accepted, pending.Result.StatusCode, pending.Result.Body);
                read = ReadUntilAsync(stream, "\n\n");
                while (!read.IsCompleted) yield return null;
                StringAssert.Contains("event: message", read.Result);
                StringAssert.Contains("\"id\":\"legacy-list\"", read.Result);
                StringAssert.Contains("\"tools\"", read.Result);
                sse.Close();
            }
        }

        private static JObject Request(string id, string method)
        {
            return new JObject
            {
                ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method,
                ["params"] = new JObject()
            };
        }

        private static JObject InitializeRequest(string protocolVersion = MCPToolHandler.LatestMcpProtocolVersion)
        {
            JObject request = Request("initialize", "initialize");
            request["params"] = new JObject
            {
                ["protocolVersion"] = protocolVersion,
                ["capabilities"] = new JObject(),
                ["clientInfo"] = new JObject { ["name"] = "wire-tests", ["version"] = "1.0" }
            };
            return request;
        }

        private static JObject Notification(string method)
        {
            return new JObject
            {
                ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = new JObject()
            };
        }

        private static JObject ToolCall(string id, string name)
        {
            JObject request = Request(id, "tools/call");
            request["params"] = new JObject
            {
                ["name"] = name, ["arguments"] = new JObject()
            };
            return request;
        }

        private static async Task<string> ReadUntilAsync(NetworkStream stream, string marker)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            using (var output = new MemoryStream())
            {
                byte[] buffer = new byte[1024];
                while (true)
                {
                    int count = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token);
                    if (count == 0) break;
                    output.Write(buffer, 0, count);
                    string text = Encoding.ASCII.GetString(output.ToArray());
                    if (text.Contains(marker)) return text;
                    if (output.Length > 64 * 1024) throw new IOException("Unbounded test read.");
                }
                return Encoding.ASCII.GetString(output.ToArray());
            }
        }

        private sealed class CountingProvider : ICapabilityProvider
        {
            public int ListCount { get; private set; }
            public int InvocationCount { get; private set; }

            public IReadOnlyList<CapabilityDescriptor> GetCapabilities()
            {
                ListCount++;
                return new[]
                {
                    new CapabilityDescriptor
                    {
                        Id = "example.echo",
                        Description = "Counting wire-test tool.",
                        Effect = CapabilityEffect.ReadOnly
                    }
                };
            }

            public Task<CapabilityResult> InvokeAsync(
                CapabilityRequest request,
                CancellationToken cancellationToken)
            {
                InvocationCount++;
                return Task.FromResult(CapabilityResult.Ok("{\"message\":\"ok\",\"data\":{}}"));
            }
        }

        private sealed class WireResponse
        {
            public HttpStatusCode StatusCode;
            public string Body;
            public string SessionId;
            public string ProtocolVersion;
            public string AllowOrigin;
            public long? ContentLength;
            public JObject Json => string.IsNullOrEmpty(Body) ? null : JObject.Parse(Body);
        }

        private sealed class WireFixture : IDisposable
        {
            private readonly GameObject _managerObject;
            private readonly MCPHttpServer _server;
            private readonly HttpClient _client;
            public readonly int Port;
            public readonly LiveLinkManager Manager;
            public readonly CountingProvider Provider;

            public WireFixture(bool useCountingProvider = true)
            {
                MainThreadDispatcher.Initialize();
                _managerObject = new GameObject("Mcp2025WireTests");
                Manager = _managerObject.AddComponent<LiveLinkManager>();
                Manager.EnsureInitialized();
                Port = GetFreePort();
                if (useCountingProvider)
                {
                    Provider = new CountingProvider();
                    var runtime = new CapabilityRuntime();
                    runtime.RegisterProvider(Provider);
                    var adapter = new LiveLinkMcpProtocolAdapter(
                        runtime, new MCPToolHandler(Manager), CapabilityOrigin.Mcp, Manager);
                    _server = new MCPHttpServer(adapter, Port);
                }
                else
                {
                    _server = new MCPHttpServer(new MCPToolHandler(Manager), Port);
                }
                _server.Start();
                Assert.IsTrue(_server.IsRunning);
                _client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            }

            public async Task<WireResponse> PostAsync(
                JObject payload,
                string sessionId = null,
                string protocolVersion = null,
                string origin = null,
                string agentCredential = null,
                string declaredConsumer = null,
                string querySessionId = null)
            {
                string uri = "http://127.0.0.1:" + Port + "/mcp";
                if (!string.IsNullOrEmpty(querySessionId))
                    uri += "?sessionId=" + Uri.EscapeDataString(querySessionId);
                using (var request = new HttpRequestMessage(HttpMethod.Post, uri))
                using (var content = new StringContent(
                    payload.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json"))
                {
                    request.Content = content;
                    request.Headers.Accept.ParseAdd("application/json");
                    request.Headers.Accept.ParseAdd("text/event-stream");
                    if (sessionId != null) request.Headers.TryAddWithoutValidation("MCP-Session-Id", sessionId);
                    if (protocolVersion != null)
                        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", protocolVersion);
                    if (origin != null) request.Headers.TryAddWithoutValidation("Origin", origin);
                    if (agentCredential != null)
                        request.Headers.TryAddWithoutValidation("X-LiveLink-Agent-Credential", agentCredential);
                    if (declaredConsumer != null)
                        request.Headers.TryAddWithoutValidation("X-LiveLink-Consumer", declaredConsumer);
                    using (HttpResponseMessage response = await _client.SendAsync(request))
                    {
                        return new WireResponse
                        {
                            StatusCode = response.StatusCode,
                            Body = await response.Content.ReadAsStringAsync(),
                            SessionId = Header(response, "MCP-Session-Id"),
                            ProtocolVersion = Header(response, "MCP-Protocol-Version"),
                            AllowOrigin = Header(response, "Access-Control-Allow-Origin"),
                            ContentLength = response.Content.Headers.ContentLength
                        };
                    }
                }
            }

            public async Task<string> RawHttpAsync(string rawRequest)
            {
                using (var client = new TcpClient())
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                {
                    await client.ConnectAsync(IPAddress.Loopback, Port);
                    NetworkStream stream = client.GetStream();
                    byte[] bytes = Encoding.ASCII.GetBytes(rawRequest);
                    await stream.WriteAsync(bytes, 0, bytes.Length, timeout.Token);
                    using (var response = new MemoryStream())
                    {
                        byte[] buffer = new byte[4096];
                        while (true)
                        {
                            int count = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token);
                            if (count == 0) break;
                            response.Write(buffer, 0, count);
                        }
                        return Encoding.UTF8.GetString(response.ToArray());
                    }
                }
            }

            public void Dispose()
            {
                _client.Dispose();
                _server.Dispose();
                UnityEngine.Object.DestroyImmediate(_managerObject);
            }

            private static string Header(HttpResponseMessage response, string name)
            {
                return response.Headers.TryGetValues(name, out IEnumerable<string> values)
                    ? string.Join(",", values)
                    : null;
            }

            private static int GetFreePort()
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                listener.Stop();
                return port;
            }
        }
    }
}
