using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using LiveLink.Capabilities;
using LiveLink.Network;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace LiveLink.Unity.Tests
{
    public sealed class McpProtocolIntegrationTests
    {
        [SetUp]
        public void StartDispatcher() => EditorDispatcherTestPump.Start();

        [TearDown]
        public void StopDispatcher() => EditorDispatcherTestPump.Stop();

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator ToolsList_UsesCapabilityRuntime()
        {
            var managerObject = new GameObject("McpTestManager");
            LiveLinkManager manager = managerObject.AddComponent<LiveLinkManager>();
            manager.EnsureInitialized();
            int port = GetFreePort();
            var server = new MCPHttpServer(new MCPToolHandler(manager), port);
            server.Start();
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            Task<JObject> request = null;
            try
            {
                Assert.IsTrue(server.IsRunning);
                Task<string> initialization = InitializeSessionAsync(client, port);
                while (!initialization.IsCompleted) yield return null;
                Assert.IsFalse(initialization.IsFaulted, initialization.Exception?.ToString());
                string sessionId = initialization.Result;

                request = PostAsync(client, port, new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = "list-1",
                    ["method"] = "tools/list",
                    ["params"] = new JObject()
                }, null, "embedded-agent", sessionId);
                while (!request.IsCompleted) yield return null;
                Assert.IsFalse(request.IsFaulted, request.Exception?.ToString());
                JObject response = request.Result;
                Assert.IsNull(response["error"], response.ToString());
                JArray tools = response["result"]?["tools"] as JArray;
                Assert.IsNotNull(tools);
                Assert.IsTrue(tools.ToString().Contains("scene_dump"));
                Assert.IsFalse(tools.ToString().Contains("\"spawn_object\""));
                Assert.IsFalse(tools.ToString().Contains("livelink_create_empty_object"), "A caller-declared consumer role must not reveal AgentOnly tools.");
                Assert.IsFalse(manager.IsMCPServerRunning, "The test server is independent from manager auto-start; embedded mode must not require another server.");

                request = PostAsync(client, port, new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = "list-legacy",
                    ["method"] = "tools/list",
                    ["params"] = new JObject()
                }, manager.LocalMcpAgentCredential, "embedded-agent", sessionId);
                while (!request.IsCompleted) yield return null;
                Assert.IsFalse(request.IsFaulted, request.Exception?.ToString());
                Assert.IsTrue(request.Result["result"]?["tools"]?.ToString().Contains("livelink_create_empty_object"),
                    "The optional LocalMcp per-process credential must preserve embedded visibility.");

                request = PostAsync(client, port, new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = "call-echo",
                    ["method"] = "tools/call",
                    ["params"] = new JObject
                    {
                        ["name"] = "livelink_echo",
                        ["arguments"] = new JObject
                        {
                            ["text"] = "adapter",
                            ["uppercase"] = true
                        }
                    }
                }, null, null, sessionId);
                while (!request.IsCompleted) yield return null;
                Assert.IsFalse(request.IsFaulted, request.Exception?.ToString());
                Assert.IsFalse(request.Result["result"]?["isError"]?.Value<bool>() ?? true, request.Result.ToString());
                Assert.IsTrue(request.Result["result"]?["content"]?.ToString().Contains("ADAPTER") == true,
                    "MCP adapter must preserve content/isError over protocol-neutral capability output.");
            }
            finally
            {
                client.Dispose();
                server.Dispose();
                UnityEngine.Object.DestroyImmediate(managerObject);
            }
        }

        private static async Task<string> InitializeSessionAsync(HttpClient client, int port)
        {
            JObject initialize = await PostAsync(client, port, new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = "initialize",
                ["method"] = "initialize",
                ["params"] = new JObject
                {
                    ["protocolVersion"] = MCPToolHandler.LatestMcpProtocolVersion,
                    ["capabilities"] = new JObject(),
                    ["clientInfo"] = new JObject { ["name"] = "UnityTests", ["version"] = "1.0" }
                }
            });
            if (initialize["error"] != null) throw new InvalidOperationException(initialize.ToString());
            JObject notification = await PostAsync(client, port, new JObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = "notifications/initialized",
                ["params"] = new JObject()
            }, null, null, initialize["sessionId"]?.ToString());
            if (notification["error"] != null) throw new InvalidOperationException(notification.ToString());
            return initialize["sessionId"].ToString();
        }

        private static async Task<JObject> PostAsync(
            HttpClient client,
            int port,
            JObject payload,
            string agentCredential = null,
            string declaredConsumer = null,
            string sessionId = null)
        {
            using (var content = new StringContent(payload.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json"))
            {
                content.Headers.Add("MCP-Protocol-Version", MCPToolHandler.LatestMcpProtocolVersion);
                if (sessionId != null) content.Headers.Add("MCP-Session-Id", sessionId);
                if (declaredConsumer != null) content.Headers.Add("X-LiveLink-Consumer", declaredConsumer);
                if (agentCredential != null) content.Headers.Add("X-LiveLink-Agent-Credential", agentCredential);
                using (HttpResponseMessage response = await client.PostAsync("http://127.0.0.1:" + port + "/mcp", content).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var result = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
                    if (response.Headers.TryGetValues("MCP-Session-Id", out IEnumerable<string> sessionIds))
                    {
                        using (var enumerator = sessionIds.GetEnumerator())
                        {
                            if (enumerator.MoveNext()) result["sessionId"] = enumerator.Current;
                        }
                    }
                    return result;
                }
            }
        }

        [Test]
        public void SyncFacade_DoesNotStartRejectedToolWork()
        {
            MainThreadDispatcher.Initialize();
            var managerObject = new GameObject("SyncFacadeManager");
            try
            {
                var manager = managerObject.AddComponent<LiveLinkManager>();
                manager.EnsureInitialized();
                var provider = new CountingProvider();
                var runtime = new CapabilityRuntime();
                runtime.RegisterProvider(provider);
                var adapter = new LiveLinkMcpProtocolAdapter(
                    runtime, new MCPToolHandler(manager), CapabilityOrigin.Mcp, manager);
                MCPResponse response = adapter.HandleRequest(new MCPRequest
                {
                    Id = "rejected",
                    Method = "tools/call",
                    Params = new JObject
                    {
                        ["name"] = "example.async",
                        ["arguments"] = new JObject()
                    }
                });
                Assert.IsNotNull(response.Error);
                Assert.AreEqual(0, provider.CallCount);
            }
            finally { UnityEngine.Object.DestroyImmediate(managerObject); }
        }

        private sealed class CountingProvider : ICapabilityProvider
        {
            public int CallCount { get; private set; }
            public IReadOnlyList<CapabilityDescriptor> GetCapabilities()
            {
                return new[] { new CapabilityDescriptor { Id = "example.async" } };
            }

            public Task<CapabilityResult> InvokeAsync(CapabilityRequest request, CancellationToken cancellationToken)
            {
                CallCount++;
                return Task.FromResult(CapabilityResult.Ok("{}"));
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
    }
}
