using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LiveLink.Agent.A2A;
using Xunit;

namespace A2A.Tests
{
    public class A2AHostServerTests
    {
        private static readonly JsonSerializerOptions s_jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };

        private static A2AHostConfig CreateTestConfig(int port = 0, string authToken = null)
        {
            return new A2AHostConfig
            {
            };
        }

        // ───────────────────── Agent Card Builder ─────────────────────

        [Fact]
        public void AgentCardBuilder_BuildsValidCard()
        {
            var config = new A2AHostConfig();
            string json = A2AAgentCardBuilder.BuildCardJson(config, "https://my-agent.example.com");

            A2AAgentCard card = JsonSerializer.Deserialize<A2AAgentCard>(json, s_jsonOptions);

            Assert.NotNull(card);
            Assert.NotNull(card.Name);
            Assert.NotNull(card.Version);
            Assert.NotNull(card.SupportedInterfaces);
            Assert.Single(card.SupportedInterfaces);
            Assert.Equal("JSONRPC", card.SupportedInterfaces[0].ProtocolBinding);
            Assert.Contains("my-agent.example.com", card.SupportedInterfaces[0].Url);
            Assert.EndsWith("/a2a", card.SupportedInterfaces[0].Url);
        }

        [Fact]
        public void AgentCardBuilder_AppendsA2aPathIfMissing()
        {
            var config = new A2AHostConfig();
            string json = A2AAgentCardBuilder.BuildCardJson(config, "https://host.example.com/api");

            A2AAgentCard card = JsonSerializer.Deserialize<A2AAgentCard>(json, s_jsonOptions);

            Assert.EndsWith("/a2a", card.SupportedInterfaces[0].Url);
        }

        [Fact]
        public void AgentCardBuilder_DefaultUrlUsesLocalhost()
        {
            var config = new A2AHostConfig();
            string json = A2AAgentCardBuilder.BuildCardJson(config, null);

            A2AAgentCard card = JsonSerializer.Deserialize<A2AAgentCard>(json, s_jsonOptions);

            Assert.Contains("localhost", card.SupportedInterfaces[0].Url);
        }

        // ───────────────────── A2AMessage.CreateAgentTextMessage ─────────────────────

        [Fact]
        public void CreateAgentTextMessage_SetsCorrectRole()
        {
            A2AMessage msg = A2AMessage.CreateAgentTextMessage("I can help with that.");

            Assert.Equal("ROLE_AGENT", msg.Role);
            Assert.Single(msg.Parts);
            Assert.Equal(PartKind.Text, msg.Parts[0].Kind);
            Assert.Equal("I can help with that.", msg.Parts[0].Text);
        }

        // ───────────────────── Host Server Integration ─────────────────────

        [Fact]
        public async Task HostServer_StartsAndServesHealthCheck()
        {
            var config = CreateTestConfigWithPort(0);
            

            var server = new A2AHostServer(config, (msg, ct) => Task.FromResult("echo: " + msg));

            try
            {
                server.Start();
                Assert.True(server.IsRunning);
                int port = server.Port;

                using (HttpClient client = CreateHttpClient())
                {
                    HttpResponseMessage response = await client.GetAsync($"http://localhost:{port}/health");
                    response.EnsureSuccessStatusCode();
                    string body = await response.Content.ReadAsStringAsync();

                    var health = JsonSerializer.Deserialize<JsonElement>(body);
                    Assert.Equal("ok", health.GetProperty("status").GetString());
                    Assert.Equal("A2A", health.GetProperty("protocol").GetString());
                }
            }
            finally
            {
                server.Dispose();
                Assert.False(server.IsRunning);
            }
        }

        [Fact]
        public async Task PublicAgentCard_IsReachableAndCustomAuthenticatorIsEnforced()
        {
            var config = CreateTestConfigWithPort(0);
            config.SetPublicUrl("https://agents.example/a2a");
            int calls = 0;
            string principalId = null;
            var server = new A2AHostServer(config, (A2ARequestContext request, CancellationToken token) =>
            {
                calls++;
                principalId = request.Principal.Id;
                return Task.FromResult("ok");
            }, new CustomTokenAuthenticator("secret"));

            try
            {
                server.Start();
                int port = server.Port;
                using (HttpClient anonymous = CreateHttpClient())
                using (HttpClient caller = CreateHttpClient())
                {
                    caller.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer secret");
                    HttpResponseMessage deniedCard = await anonymous.GetAsync(
                        "http://127.0.0.1:" + port + "/.well-known/agent-card.json");
                    Assert.Equal(HttpStatusCode.Unauthorized, deniedCard.StatusCode);

                    HttpResponseMessage cardResponse = await caller.GetAsync(
                        "http://127.0.0.1:" + port + "/.well-known/agent-card.json");
                    cardResponse.EnsureSuccessStatusCode();
                    A2AAgentCard card = JsonSerializer.Deserialize<A2AAgentCard>(
                        await cardResponse.Content.ReadAsStringAsync(), s_jsonOptions);
                    Assert.Equal("https://agents.example/a2a", card.SupportedInterfaces[0].Url);

                    var rpc = new JsonRpcRequest
                    {
                        Method = "SendMessage",
                        Id = "auth-1",
                        Params = new MessageSendParams { Message = A2AMessage.CreateUserTextMessage("hello") }
                    };
                    string body = JsonSerializer.Serialize(rpc, s_jsonOptions);
                    HttpResponseMessage deniedMessage = await anonymous.PostAsync(
                        "http://127.0.0.1:" + port + "/a2a",
                        new StringContent(body, Encoding.UTF8, "application/json"));
                    Assert.Equal(HttpStatusCode.Unauthorized, deniedMessage.StatusCode);
                    Assert.Equal(0, calls);

                    HttpResponseMessage accepted = await caller.PostAsync(
                        "http://127.0.0.1:" + port + "/a2a",
                        new StringContent(body, Encoding.UTF8, "application/json"));
                    accepted.EnsureSuccessStatusCode();
                    Assert.Equal(1, calls);
                    Assert.Equal("custom-user", principalId);
                }
            }
            finally
            {
                server.Dispose();
            }
        }

        private sealed class CustomTokenAuthenticator : IA2AAuthenticator
        {
            private readonly string _token;

            public CustomTokenAuthenticator(string token)
            {
                _token = token;
            }

            public Task<A2APrincipal> AuthenticateAsync(
                A2AAuthenticationRequest request,
                CancellationToken cancellationToken)
            {
                string authorization;
                if (request.Headers != null &&
                    request.Headers.TryGetValue("Authorization", out authorization) &&
                    authorization == "Bearer " + _token)
                {
                    return Task.FromResult(new A2APrincipal("custom-user", true));
                }
                return Task.FromResult<A2APrincipal>(null);
            }
        }

        [Fact]
        public async Task HostServer_ServesAgentCard()
        {
            var config = CreateTestConfigWithPort(0);

            var server = new A2AHostServer(config, (msg, ct) => Task.FromResult("ok"));

            try
            {
                server.Start();
                int port = server.Port;

                using (HttpClient client = CreateHttpClient())
                {
                    HttpResponseMessage response = await client.GetAsync(
                        $"http://localhost:{port}/.well-known/agent-card.json");
                    response.EnsureSuccessStatusCode();
                    string body = await response.Content.ReadAsStringAsync();

                    A2AAgentCard card = JsonSerializer.Deserialize<A2AAgentCard>(body, s_jsonOptions);
                    Assert.NotNull(card);
                    Assert.NotNull(card.Name);
                    Assert.NotNull(card.Capabilities);
                }
            }
            finally
            {
                server.Dispose();
            }
        }

        [Fact]
        public async Task HostServer_HandlesSendMessage()
        {
            var config = CreateTestConfigWithPort(0);

            var server = new A2AHostServer(config, (msg, ct) => Task.FromResult("You said: " + msg));

            try
            {
                server.Start();
                int port = server.Port;

                var rpcRequest = new JsonRpcRequest
                {
                    Method = "SendMessage",
                    Id = "test-req-1",
                    Params = new MessageSendParams { Message = A2AMessage.CreateUserTextMessage("Hello agent!") }
                };

                string requestJson = JsonSerializer.Serialize(rpcRequest, s_jsonOptions);

                using (HttpClient client = CreateHttpClient())
                {
                    var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
                    HttpResponseMessage response = await client.PostAsync(
                        $"http://localhost:{port}/a2a", content);
                    response.EnsureSuccessStatusCode();
                    string body = await response.Content.ReadAsStringAsync();

                    JsonRpcResponse result = JsonSerializer
                        .Deserialize<JsonRpcResponse>(body, s_jsonOptions);

                    Assert.NotNull(result);
                    Assert.Equal("2.0", result.JsonRpc);
                    Assert.Equal("test-req-1", result.Id);
                    Assert.Null(result.Error);
                    Assert.True(result.Result.HasValue);

                    // v1.0: result is a SendMessageResult wrapper
                    A2ASendMessageResult sendResult = result.Result.Value
                        .Deserialize<A2ASendMessageResult>(s_jsonOptions);
                    Assert.NotNull(sendResult.Message);
                    Assert.Null(sendResult.Task);
                    Assert.Equal("ROLE_AGENT", sendResult.Message.Role);
                    Assert.Equal("You said: Hello agent!", sendResult.Message.Parts[0].Text);
                }
            }
            finally
            {
                server.Dispose();
            }
        }

        [Fact]
        public async Task HostServer_ReturnsJsonRpcErrorForEmptyBody()
        {
            var config = CreateTestConfigWithPort(0);

            var server = new A2AHostServer(config, (msg, ct) => Task.FromResult("ok"));

            try
            {
                server.Start();
                int port = server.Port;

                using (HttpClient client = CreateHttpClient())
                {
                    var content = new StringContent("", Encoding.UTF8, "application/json");
                    HttpResponseMessage response = await client.PostAsync(
                        $"http://localhost:{port}/a2a", content);

                    string body = await response.Content.ReadAsStringAsync();
                    JsonRpcResponse result = JsonSerializer.Deserialize<JsonRpcResponse>(body, s_jsonOptions);

                    Assert.NotNull(result);
                    Assert.Equal("2.0", result.JsonRpc);
                    Assert.NotNull(result.Error);
                    Assert.Equal(-32700, result.Error.Code);
                }
            }
            finally
            {
                server.Dispose();
            }
        }

        [Fact]
        public async Task HostServer_Returns404ForUnknownPath()
        {
            var config = CreateTestConfigWithPort(0);

            var server = new A2AHostServer(config, (msg, ct) => Task.FromResult("ok"));

            try
            {
                server.Start();
                int port = server.Port;

                using (HttpClient client = CreateHttpClient())
                {
                    HttpResponseMessage response = await client.GetAsync(
                        $"http://localhost:{port}/nonexistent");
                    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                }
            }
            finally
            {
                server.Dispose();
            }
        }

        [Fact]
        public async Task HostServer_Auth_RejectsWithoutToken()
        {
            var config = CreateTestConfigWithPort(0, authToken: "secret-token");

            var server = new A2AHostServer(config, (msg, ct) => Task.FromResult("ok"));

            try
            {
                server.Start();
                int port = server.Port;

                using (HttpClient client = CreateHttpClient())
                {
                    HttpResponseMessage response = await client.GetAsync(
                        $"http://localhost:{port}/health");
                    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                }
            }
            finally
            {
                server.Dispose();
            }
        }

        [Fact]
        public async Task HostServer_Auth_AcceptsWithValidToken()
        {
            var config = CreateTestConfigWithPort(0, authToken: "secret-token");

            var server = new A2AHostServer(config, (msg, ct) => Task.FromResult("ok"));

            try
            {
                server.Start();
                int port = server.Port;

                using (HttpClient client = CreateHttpClient())
                {
                    client.DefaultRequestHeaders.Authorization =
                        new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "secret-token");

                    HttpResponseMessage response = await client.GetAsync(
                        $"http://localhost:{port}/health");
                    response.EnsureSuccessStatusCode();
                }
            }
            finally
            {
                server.Dispose();
            }
        }

        [Fact]
        public async Task HostServer_HandlesStreamingRequest()
        {
            var config = CreateTestConfigWithPort(0);

            var server = new A2AHostServer(config, (msg, ct) => Task.FromResult("streaming response"));

            try
            {
                server.Start();
                int port = server.Port;

                var rpcRequest = new JsonRpcRequest
                {
                    Method = "SendStreamingMessage",
                    Id = "stream-req-1",
                    Params = new MessageStreamParams { Message = A2AMessage.CreateUserTextMessage("stream test") }
                };

                string requestJson = JsonSerializer.Serialize(rpcRequest, s_jsonOptions);

                using (HttpClient client = CreateHttpClient())
                {
                    var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
                    HttpResponseMessage response = await client.PostAsync(
                        $"http://localhost:{port}/a2a", content);
                    response.EnsureSuccessStatusCode();

                    string body = await response.Content.ReadAsStringAsync();
                    Assert.Contains("event: message", body);
                    Assert.Contains("streaming response", body);
                    Assert.DoesNotContain("event: complete", body);
                    Assert.Contains("\"jsonrpc\":\"2.0\"", body);
                    Assert.Contains("\"message\"", body);
                    Assert.DoesNotContain("\"statusUpdate\"", body);
                    Assert.DoesNotContain("\"TASK_STATE_COMPLETED\"", body);
                    Assert.Equal(A2AProtocol.Version,
                        string.Join(",", response.Headers.GetValues(A2AProtocol.VersionHeader)));
                }
            }
            finally
            {
                server.Dispose();
            }
        }

        [Fact]
        public async Task HostServer_RejectsUnknownMethod()
        {
            var config = CreateTestConfigWithPort(0);

            var server = new A2AHostServer(config, (msg, ct) => Task.FromResult("ok"));

            try
            {
                server.Start();
                int port = server.Port;

                var rpcRequest = new JsonRpcRequest
                {
                    Method = "UnknownMethod",
                    Id = "test-unknown",
                    Params = new { }
                };

                string requestJson = JsonSerializer.Serialize(rpcRequest, s_jsonOptions);

                using (HttpClient client = CreateHttpClient())
                {
                    var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
                    HttpResponseMessage response = await client.PostAsync(
                        $"http://localhost:{port}/a2a", content);

                    string body = await response.Content.ReadAsStringAsync();
                    JsonRpcResponse result = JsonSerializer.Deserialize<JsonRpcResponse>(body, s_jsonOptions);

                    Assert.NotNull(result);
                    Assert.Equal("2.0", result.JsonRpc);
                    Assert.NotNull(result.Error);
                    Assert.Equal(-32601, result.Error.Code); // Method not found
                }
            }
            finally
            {
                server.Dispose();
            }
        }

        [Fact]
        public async Task HostServer_RejectsHugeBodyBeforeAllocatingIt()
        {
            var server = new A2AHostServer(CreateTestConfigWithPort(0), (message, token) => Task.FromResult("not called"));
            try
            {
                server.Start();
                using var client = new System.Net.Sockets.TcpClient();
                await client.ConnectAsync("127.0.0.1", server.Port);
                using var stream = client.GetStream();
                byte[] header = Encoding.ASCII.GetBytes(
                    "POST /a2a HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Length: 500000000\r\n\r\n");
                await stream.WriteAsync(header, 0, header.Length);
                string response = await new StreamReader(stream).ReadToEndAsync();
                Assert.StartsWith("HTTP/1.1 413", response);
                Assert.Contains("1 MiB", response);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public async Task TaskContinuation_ReturnsInputRequiredThenSameTaskCompletes()
        {
            int calls = 0;
            A2ATask previous = null;
            var server = new A2AHostServer(CreateTestConfigWithPort(0), (A2ARequestContext request, CancellationToken token) =>
            {
                calls++;
                return Task.FromResult(new A2ATurnResponse
                {
                    Text = calls == 1 ? "Which experiment?" : "Acid-base titration",
                    State = calls == 1 ? A2ATaskState.InputRequired : A2ATaskState.Completed
                });
            });
            try
            {
                server.Start();
                using var client = CreateHttpClient();
                for (int turn = 1; turn <= 2; turn++)
                {
                    var message = A2AMessage.CreateUserTextMessage("titration", previous?.ContextId);
                    if (previous != null) message.TaskId = previous.Id;
                    var rpc = new
                    {
                        jsonrpc = "2.0",
                        method = "SendMessage",
                        id = turn,
                        @params = new
                        {
                            message,
                            configuration = new A2AHostConfigurationPlaceholder()
                        }
                    };
                    string raw = JsonSerializer.Serialize(rpc, s_jsonOptions);
                    using var content = new StringContent(raw, Encoding.UTF8, "application/json");
                    using HttpResponseMessage response = await client.PostAsync(
                        $"http://127.0.0.1:{server.Port}/a2a", content);
                    string json = await response.Content.ReadAsStringAsync();
                    var responseEnvelope = JsonSerializer.Deserialize<JsonRpcResponse>(json, s_jsonOptions);
                    Assert.Null(responseEnvelope.Error);
                    var result = responseEnvelope.Result.Value.Deserialize<A2ASendMessageResult>(s_jsonOptions);
                    Assert.True(result.Task != null, json);
                    Assert.Equal(turn == 1 ? 1 : 2, calls);
                    Assert.Equal(turn == 1 ? A2ATaskState.InputRequired : A2ATaskState.Completed,
                        result.Task.Status.State);
                    if (previous != null) Assert.Equal(previous.Id, result.Task.Id);
                    Assert.Equal(turn, result.Task.Artifacts.Count);
                    if (turn == 1) previous = result.Task;
                    else Assert.Contains("Acid-base", result.Task.Status.Message.Parts[0].Text);
                }
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public async Task NumericJsonRpcIds_KeepTheirNumberTypeForSuccessAndError()
        {
            var server = new A2AHostServer(CreateTestConfigWithPort(0), (message, token) => Task.FromResult("ok"));
            try
            {
                server.Start();
                string success = "{\"jsonrpc\":\"2.0\",\"method\":\"SendMessage\",\"id\":9223372036854775807,\"params\":{\"message\":{\"messageId\":\"numeric\",\"role\":\"ROLE_USER\",\"parts\":[{\"text\":\"ping\"}],\"contextId\":\"numeric-context\"}}}";
                string failure = "{\"jsonrpc\":\"2.0\",\"method\":\"UnknownMethod\",\"id\":17,\"params\":{}}";
                using var http = CreateHttpClient();
                using (var doc = JsonDocument.Parse(await PostRaw(http, server.Port, success)))
                {
                    Assert.Equal(JsonValueKind.Number, doc.RootElement.GetProperty("id").ValueKind);
                    Assert.Equal("9223372036854775807", doc.RootElement.GetProperty("id").GetRawText());
                    Assert.True(doc.RootElement.TryGetProperty("result", out _));
                }
                using (var doc = JsonDocument.Parse(await PostRaw(http, server.Port, failure)))
                {
                    Assert.Equal(JsonValueKind.Number, doc.RootElement.GetProperty("id").ValueKind);
                    Assert.Equal(17, doc.RootElement.GetProperty("id").GetInt32());
                    Assert.Equal(-32601, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
                }
                string stream = "{\"jsonrpc\":\"2.0\",\"method\":\"SendStreamingMessage\",\"id\":43,\"params\":{\"message\":{\"messageId\":\"numeric-stream\",\"role\":\"ROLE_USER\",\"parts\":[{\"text\":\"ping\"}],\"contextId\":\"numeric-stream-context\"},\"configuration\":{}}}";
                string sse = await PostRaw(http, server.Port, stream);
                Assert.Contains("\"id\":43", sse);
                Assert.DoesNotContain("\"id\":\"43\"", sse);
            }
            finally { server.Dispose(); }
        }

        private static async Task<string> PostRaw(HttpClient client, int port, string json)
        {
            bool ownsClient = client == null;
            client = client ?? CreateHttpClient();
            try
            {
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using HttpResponseMessage response = await client.PostAsync($"http://127.0.0.1:{port}/a2a", content);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync();
            }
            finally { if (ownsClient) client.Dispose(); }
        }

        private sealed class A2AHostConfigurationPlaceholder
        {
        }

        [Fact]
        public async Task Client_ReadsProtocolErrorBeforeHttpFailure()
        {
            using var http = new A2AClient(new Uri("https://127.0.0.1/a2a"), new ProtocolErrorHandler());
            var error = await Assert.ThrowsAsync<A2AProtocolException>(
                () => http.SendMessageAsync(A2AMessage.CreateUserTextMessage("test")));
            Assert.Equal(-32003, error.Code);
            Assert.Equal("UNSUPPORTED_PUSH_NOTIFICATIONS", error.Reason);
            Assert.Equal("a2a-protocol.org", error.Domain);
        }

        private sealed class ProtocolErrorHandler : System.Net.Http.HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent(
                        "{\"jsonrpc\":\"2.0\",\"id\":\"x\",\"error\":{\"code\":-32003,\"message\":\"Push is unsupported\",\"data\":{\"reason\":\"UNSUPPORTED_PUSH_NOTIFICATIONS\",\"domain\":\"a2a-protocol.org\"}}}",
                        Encoding.UTF8, "application/json")
                });
            }
        }

        [Fact]
        public void Client_CardSelectionSkipsAnIncompatibleInterface()
        {
            Uri configured = new Uri("https://agents.example/a2a");
            Uri selected = A2AClient.SelectJsonRpcEndpoint(configured, new A2AAgentCard
            {
                SupportedInterfaces = new List<A2AInterface>
                {
                    new A2AInterface { Url = configured.ToString(), ProtocolBinding = "JSONRPC", ProtocolVersion = "0.3" },
                    new A2AInterface { Url = configured.ToString(), ProtocolBinding = "JSONRPC", ProtocolVersion = "1.0" }
                }
            });
            Assert.Equal(configured, selected);
        }

        [Fact]
        public async Task AgentCard_DeclaresBearerSecurity()
        {
            var server = new A2AHostServer(CreateTestConfigWithPort(0, authToken: "token"),
                (message, token) => Task.FromResult("ok"));
            try
            {
                server.Start();
                using var client = CreateHttpClient();
                client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "token");
                string raw = await client.GetStringAsync(
                    $"http://127.0.0.1:{server.Port}/.well-known/agent-card.json");
                using JsonDocument card = JsonDocument.Parse(raw);
                Assert.Equal("bearer", card.RootElement.GetProperty("securitySchemes")
                    .GetProperty("bearerAuth").GetProperty("scheme").GetString());
                Assert.True(card.RootElement.TryGetProperty("securityRequirements", out JsonElement _));
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public async Task UnsupportedPushMethod_ReturnsSpecCodeAndErrorInfo()
        {
            using var server = new A2AHostServer(CreateTestConfigWithPort(0), (message, token) => Task.FromResult("unused"));
            try
            {
                server.Start();
                using var client = CreateHttpClient();
                var request = new JsonRpcRequest
                {
                    Method = "GetTaskPushNotificationConfig", Id = "push-1", Params = new { }
                };
                using var content = new StringContent(JsonSerializer.Serialize(request, s_jsonOptions),
                    Encoding.UTF8, "application/json");
                using HttpResponseMessage response = await client.PostAsync(
                    $"http://127.0.0.1:{server.Port}/a2a", content);
                JsonRpcResponse reply = JsonSerializer.Deserialize<JsonRpcResponse>(
                    await response.Content.ReadAsStringAsync(), s_jsonOptions);
                Assert.Equal(-32003, reply.Error.Code);
                Assert.Contains("UNSUPPORTED_PUSH_NOTIFICATIONS", JsonSerializer.Serialize(reply.Error.Data));
                Assert.Equal("a2a-protocol.org", ((JsonElement)reply.Error.Data).GetProperty("domain").GetString());
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public async Task HostStreamingError_IsStandardJsonRpcError()
        {
            using var server = new A2AHostServer(CreateTestConfigWithPort(0),
                (A2ARequestContext _, CancellationToken token) => Task.FromException<A2ATurnResponse>(
                    new InvalidOperationException("turn failed")));
            try
            {
                server.Start();
                using var client = CreateHttpClient();
                var request = new JsonRpcRequest
                {
                    Method = "SendStreamingMessage", Id = "streaming-error",
                    Params = new MessageStreamParams { Message = A2AMessage.CreateUserTextMessage("trigger") }
                };
                using var content = new StringContent(JsonSerializer.Serialize(request, s_jsonOptions),
                    Encoding.UTF8, "application/json");
                string body = await (await client.PostAsync($"http://127.0.0.1:{server.Port}/a2a", content))
                    .Content.ReadAsStringAsync();
                using JsonDocument doc = JsonDocument.Parse(body.Split(new[] { "\ndata: ", "\n\n" }, StringSplitOptions.None)[1]);
                Assert.Equal("2.0", doc.RootElement.GetProperty("jsonrpc").GetString());
                Assert.Equal(-32006, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
                Assert.Contains("INVALID_AGENT_RESPONSE", JsonSerializer.Serialize(doc.RootElement.GetProperty("error").GetProperty("data")));
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public async Task HostStreamingEmitsIndexedArtifactThenStatus()
        {
            using var server = new A2AHostServer(CreateTestConfigWithPort(0), (A2ARequestContext request, CancellationToken token) =>
                Task.FromResult(new A2ATurnResponse { Text = "artifact body", State = A2ATaskState.Completed }));
            try
            {
                server.Start();
                using var client = CreateHttpClient();
                var rpc = new
                {
                    jsonrpc = "2.0", method = "SendStreamingMessage", id = 42,
                    @params = new { message = A2AMessage.CreateUserTextMessage("make"), configuration = new { } }
                };
                using var content = new StringContent(JsonSerializer.Serialize(rpc, s_jsonOptions),
                    Encoding.UTF8, "application/json");
                string body = await (await client.PostAsync(
                    $"http://127.0.0.1:{server.Port}/a2a", content)).Content.ReadAsStringAsync();
                var responses = new List<JsonRpcResponse>();
                foreach (string segment in body.Split(new[] { "\n\n" }, System.StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!segment.Contains("data: ")) continue;
                    string data = segment.Split(new[] { "data: " }, System.StringSplitOptions.None)[1];
                    responses.Add(JsonSerializer.Deserialize<JsonRpcResponse>(data, s_jsonOptions));
                }
                A2ATaskArtifactUpdateEvent artifact = responses
                    .Select(reply => reply.Result.Value.Deserialize<A2AStreamResponse>(s_jsonOptions))
                    .Single(reply => reply.ArtifactUpdate != null).ArtifactUpdate;
                Assert.Equal(0, artifact.Index);
                Assert.Equal("artifact body", artifact.Artifact.Parts[0].Text);
                Assert.Contains(responses, response => response.Result.Value.Deserialize<A2AStreamResponse>(s_jsonOptions)
                    .StatusUpdate?.Status.State == A2ATaskState.Completed);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public void InjectedTransport_ControlsLifecycleWithoutOwningProtocolHandling()
        {
            var transport = new RecordingTransport();
            using (var server = new A2AHostServer(CreateTestConfigWithPort(0),
                (A2ARequestContext request, CancellationToken token) =>
                    Task.FromResult(new A2ATurnResponse { Text = "ok" }), null, transport))
            {
                server.Start();
                Assert.True(transport.IsRunning);
                Assert.True(transport.Started);
                Assert.Equal(12345, transport.Port);
                server.Stop();
                Assert.False(transport.IsRunning);
                Assert.Equal(1, transport.StopCalls);
                server.Dispose();
                Assert.Equal(1, transport.StopCalls);
            }
        }

        private sealed class RecordingTransport : IA2AHostingTransport
        {
            public RecordingTransport() { Port = 12345; }
            public int Port { get; private set; }
            public bool IsRunning { get; private set; }
            public bool Started { get; private set; }
            public int StopCalls { get; private set; }
            public Func<TcpClient, CancellationToken, Task> Handler { get; private set; }

            public void Start(Func<TcpClient, CancellationToken, Task> handler,
                CancellationToken cancellationToken)
            {
                if (Started) throw new InvalidOperationException("Unexpected second transport start");
                Handler = handler;
                Started = true;
                IsRunning = true;
            }

            public void Stop()
            {
                IsRunning = false;
                StopCalls++;
            }
        }

        [Fact]
        public async Task ConcurrentFollowUps_DoNotLoseOrDuplicateExecutions()
        {
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var seen = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
            var server = new A2AHostServer(CreateTestConfigWithPort(0),
                async (A2ARequestContext request, CancellationToken token) =>
                {
                    if (!seen.TryAdd(request.MessageId, 0))
                        throw new InvalidOperationException("Duplicate execution: " + request.MessageId);
                    if (!seen.TryUpdate(request.MessageId, seen[request.MessageId] + 1,
                        seen[request.MessageId]))
                        throw new InvalidOperationException("Race updating " + request.MessageId);
                    await Task.Delay(20, token);
                    if (request.MessageId == "second") await gate.Task;
                    return new A2ATurnResponse
                    {
                        Text = request.MessageId,
                        State = seen.Count == 1 ? A2ATaskState.InputRequired : A2ATaskState.Completed
                    };
                });
            try
            {
                server.Start();
                using var client = CreateHttpClient();
                A2ATask first = await SendMessage(client, server.Port, "first", null, "default", false);
                Assert.Equal(A2ATaskState.InputRequired, first.Status.State);
                Task<A2ATask> one = SendMessage(client, server.Port, "second", first.Id, first.ContextId, false);
                Task<A2ATask> two = SendMessage(client, server.Port, "third", first.Id, first.ContextId, false);
                DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(10);
                while (server.PendingFollowUpCount < 2 && DateTimeOffset.UtcNow < deadline)
                    await Task.Delay(5);
                Assert.Equal(2, server.PendingFollowUpCount);
                gate.TrySetResult(true);
                await Task.WhenAll(one, two);
                Assert.True(seen.Count == 3, string.Join(",", seen.Keys));
                Assert.All(seen.Values, count => Assert.Equal(1, count));
                A2ATask final = await Rpc(client, server.Port, new GetTaskRequest { Id = first.Id })
                    .ContinueWith(r => r.Result.Result.Value.Deserialize<A2ATask>(s_jsonOptions));
                Assert.Equal(6, final.History.Count);
                Assert.Equal(3, final.Artifacts.Count);
                Assert.Equal(
                    new[] { "first", "second", "third" },
                    final.History.Where(message => message.Role == "ROLE_USER")
                        .Select(message => message.MessageId).OrderBy(id => id, StringComparer.Ordinal));
                Assert.Equal(0, server.PendingFollowUpCount);
            }
            finally { server.Dispose(); }
        }

        [Fact]
        public async Task CancelWhileWaitingForRun_ReturnsCanceledTaskInsteadOfHttp500()
        {
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var server = new A2AHostServer(CreateTestConfigWithPort(0),
                async (A2ARequestContext request, CancellationToken token) =>
                {
                    if (request.MessageId == "start")
                    {
                        started.TrySetResult(true);
                        await release.Task;
                    }
                    return new A2ATurnResponse { Text = request.MessageId, State = A2ATaskState.Completed };
                });
            try
            {
                server.Start();
                using var client = CreateHttpClient();
                A2ATask first = await SendMessage(client, server.Port, "start", null, "default", true);
                await started.Task;
                Task<A2ATask> followUp = SendMessage(client, server.Port, "waiting", first.Id, first.ContextId, false);
                A2ATask cancelled = await Rpc(client, server.Port, new CancelTaskRequest { Id = first.Id })
                    .ContinueWith(r => r.Result.Result.Value.Deserialize<A2ATask>(s_jsonOptions));
                Assert.Equal(A2ATaskState.Canceled, cancelled.Status.State);
                release.TrySetResult(true);
                A2ATask after = await followUp;
                Assert.Equal(A2ATaskState.Canceled, after.Status.State);
            }
            finally { server.Dispose(); }
        }

        private static async Task<A2ATask> SendMessage(
            HttpClient client, int port, string messageId, string taskId, string contextId, bool returnImmediately)
        {
            var message = A2AMessage.CreateUserTextMessage(messageId, contextId);
            message.MessageId = messageId;
            if (taskId != null) message.TaskId = taskId;
            var rpc = new JsonRpcRequest
            {
                Method = "SendMessage",
                Id = Guid.NewGuid().ToString("N"),
                Params = new MessageSendParams
                {
                    Message = message,
                    Configuration = new MessageSendConfiguration { ReturnImmediately = returnImmediately }
                }
            };
                    string requested = JsonSerializer.Serialize(rpc, s_jsonOptions);
            JsonRpcResponse envelope = await Rpc(client, port, rpc);
            string resultText = envelope.Result.Value.GetRawText();
            A2ATask task = envelope.Result.Value.Deserialize<A2ASendMessageResult>(s_jsonOptions).Task;
            if (task == null)
                throw new System.InvalidOperationException("requested=" + requested + " response=" + resultText);
            return task;
        }

        private static async Task<JsonRpcResponse> Rpc(HttpClient client, int port, JsonRpcRequest rpc, bool requireSuccess = true)
        {
            using var content = new StringContent(
                JsonSerializer.Serialize(rpc, s_jsonOptions), Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await client.PostAsync($"http://127.0.0.1:{port}/a2a", content);
            response.EnsureSuccessStatusCode();
            string json = await response.Content.ReadAsStringAsync();
            var envelope = JsonSerializer.Deserialize<JsonRpcResponse>(json, s_jsonOptions);
            if (requireSuccess) Assert.True(envelope.Error == null, json);
            return envelope;
        }

        private static Task<JsonRpcResponse> Rpc(HttpClient client, int port, GetTaskRequest request)
        {
            return Rpc(client, port, new JsonRpcRequest
            {
                Method = "GetTask", Id = Guid.NewGuid().ToString("N"), Params = request
            });
        }

        private static Task<JsonRpcResponse> Rpc(HttpClient client, int port, CancelTaskRequest request)
        {
            return Rpc(client, port, new JsonRpcRequest
            {
                Method = "CancelTask", Id = Guid.NewGuid().ToString("N"), Params = request
            });
        }

        [Fact]
        public async Task CompletedTasks_MakeRoomForNewTasksWithoutEvictingActiveOnes()
        {
            var config = CreateTestConfigWithPort(0);
            SetPrivateInt(config, "_maxTasks", 2);
            using var server = new A2AHostServer(config, (A2ARequestContext request, CancellationToken token) =>
                Task.FromResult(new A2ATurnResponse
                {
                    Text = request.MessageId,
                    State = request.MessageId == "active" ? A2ATaskState.InputRequired : A2ATaskState.Completed
                }));
            server.Start();
            using var client = CreateHttpClient();
            A2ATask active = await SendMessage(client, server.Port, "active", null, "active-context", false);
            A2ATask completed = await SendMessage(client, server.Port, "completed", null, "completed-context", false);
            A2ATask newest = await SendMessage(client, server.Port, "newest", null, "newest-context", false);

            Assert.Equal(A2ATaskState.InputRequired, active.Status.State);
            Assert.Equal(A2ATaskState.Completed, newest.Status.State);
            Assert.Equal(2, server.TaskCount);
            JsonRpcResponse activeLookup = await Rpc(client, server.Port, new GetTaskRequest { Id = active.Id });
            Assert.Equal(active.Id, activeLookup.Result.Value.Deserialize<A2ATask>(s_jsonOptions).Id);
            JsonRpcResponse oldLookup = await Rpc(client, server.Port, new JsonRpcRequest
            {
                Method = "GetTask", Id = Guid.NewGuid().ToString("N"),
                Params = new GetTaskRequest { Id = completed.Id }
            }, requireSuccess: false);
            Assert.Equal(A2AProtocol.TaskNotFoundError, oldLookup.Error.Code);
        }

        [Fact]
        public async Task TaskHistoryAndArtifacts_KeepTheNewestConfiguredBound()
        {
            var config = CreateTestConfigWithPort(0);
            SetPrivateInt(config, "_maxTaskHistory", 2);
            SetPrivateInt(config, "_maxTaskArtifacts", 1);
            using var server = new A2AHostServer(config, (A2ARequestContext request, CancellationToken token) =>
                Task.FromResult(new A2ATurnResponse
                {
                    Text = request.MessageId,
                    State = request.MessageId == "latest" ? A2ATaskState.Completed : A2ATaskState.InputRequired
                }));
            server.Start();
            using var client = CreateHttpClient();
            A2ATask task = await SendMessage(client, server.Port, "first", null, "bounded-context", false);
            await SendMessage(client, server.Port, "middle", task.Id, task.ContextId, false);
            await SendMessage(client, server.Port, "latest", task.Id, task.ContextId, false);
            A2ATask final = (await Rpc(client, server.Port, new GetTaskRequest { Id = task.Id }))
                .Result.Value.Deserialize<A2ATask>(s_jsonOptions);

            Assert.Equal(2, final.History.Count);
            Assert.Equal("latest", final.History[0].MessageId);
            Assert.Equal("latest", final.History[1].Parts[0].Text);
            A2AArtifact artifact = Assert.Single(final.Artifacts);
            Assert.Equal("latest", artifact.Parts[0].Text);
        }

        [Fact]
        public async Task ContextOwnersAndRateLimitWindows_ExpireInsteadOfGrowingForever()
        {
            var config = CreateTestConfigWithPort(0);
            SetPrivateInt(config, "_rateLimitPerMinute", 5);
            using var server = new A2AHostServer(config, (message, token) => Task.FromResult("ok"));
            server.Start();
            using var client = CreateHttpClient();
            string request = "{\"jsonrpc\":\"2.0\",\"method\":\"SendMessage\",\"id\":1,\"params\":{\"message\":{\"messageId\":\"legacy\",\"role\":\"ROLE_USER\",\"parts\":[{\"text\":\"ping\"}],\"contextId\":\"limited-context\"}}}";
            await PostRaw(client, server.Port, request);
            Assert.Equal(1, server.ContextOwnerCount);
            Assert.Equal(1, server.RateLimitClientCount);

            server.PruneExpired(DateTimeOffset.UtcNow.AddHours(2));
            Assert.Equal(0, server.ContextOwnerCount);
            Assert.Equal(0, server.RateLimitClientCount);
        }

        private static void SetPrivateInt(A2AHostConfig config, string fieldName, int value)
        {
            var field = typeof(A2AHostConfig).GetField(fieldName,
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.NotNull(field);
            field.SetValue(config, value);
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient();
            client.DefaultRequestHeaders.TryAddWithoutValidation(A2AProtocol.VersionHeader, A2AProtocol.Version);
            return client;
        }

        private static A2AHostConfig CreateTestConfigWithPort(int port, string authToken = null)
        {
            var config = new A2AHostConfig();
            SetPort(config, port);
            if (authToken != null)
            {
                SetAuthToken(config, authToken);
            }
            return config;
        }

        private static void SetPort(A2AHostConfig config, int port)
        {
            typeof(A2AHostConfig).GetField("_port",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?.SetValue(config, port);
        }

        private static void SetAuthToken(A2AHostConfig config, string token)
        {
            typeof(A2AHostConfig).GetField("_authToken",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?.SetValue(config, token);
        }
    }
}
