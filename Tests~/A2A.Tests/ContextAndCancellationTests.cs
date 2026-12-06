using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LiveLink.Agent.A2A;
using Microsoft.Extensions.AI;
using Xunit;

namespace A2A.Tests
{
    public class ContextAndCancellationTests
    {
        private static readonly Uri Endpoint = new Uri("https://agent.example.com/a2a");
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };

        [Fact]
        public async Task Client_ContextId_RoundTripsOnWire()
        {
            string requestBody = null;
            var handler = new ContextTestHttpHandler(async request =>
            {
                requestBody = await request.Content.ReadAsStringAsync();
                var result = new A2ASendMessageResult
                {
                    Message = A2AMessage.CreateAgentTextMessage("ok", "ctx-client")
                };
                string json = JsonSerializer.Serialize(new JsonRpcResponse
                {
                    Id = "ctx-request",
                    Result = JsonSerializer.SerializeToElement(result, JsonOptions),
                    ContextId = "ctx-client"
                }, JsonOptions);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            });

            using (var client = new A2AClient(Endpoint, handler))
            {
                A2ASendMessageResult result = await client.SendMessageAsync(
                    A2AMessage.CreateUserTextMessage("hello", "ctx-client"));

                Assert.Equal("ctx-client", result.Message.ContextId);
            }

            using (JsonDocument document = JsonDocument.Parse(requestBody))
            {
                Assert.Equal("ctx-client", document.RootElement.GetProperty("contextId").GetString());
                Assert.Equal("ctx-client", document.RootElement
                    .GetProperty("params").GetProperty("message").GetProperty("contextId").GetString());
            }
        }

        [Fact]
        public async Task HostServer_ExplicitContext_ReachesCallbackAndResponse()
        {
            string callbackContext = null;
            var server = new A2AHostServer(CreateConfig(), (message, contextId, ct) =>
            {
                callbackContext = contextId;
                return Task.FromResult("echo: " + message);
            });

            try
            {
                server.Start();
                using (HttpClient client = CreateHttpClient())
                {
                    JsonRpcResponse response = await SendAsync(
                        client,
                        server.Port,
                        new JsonRpcRequest
                        {
                            Method = "SendMessage",
                            Id = "host-context",
                            Params = new MessageSendParams
                            {
                                Message = A2AMessage.CreateUserTextMessage("hello", "ctx-host")
                            }
                        });

                    Assert.Null(response.Error);
                    Assert.Equal("ctx-host", response.ContextId);
                    A2ASendMessageResult result = response.Result.Value
                        .Deserialize<A2ASendMessageResult>(JsonOptions);
                    Assert.Equal("ctx-host", result.Message.ContextId);
                    Assert.Equal("echo: hello", result.Message.Parts[0].Text);
                }

                Assert.Equal("ctx-host", callbackContext);
            }
            finally
            {
                server.Dispose();
            }
        }

        [Fact]
        public async Task HostServer_ContextlessMessages_DoNotShareDefaultOrEachOther()
        {
            var contexts = new List<string>();
            var server = new A2AHostServer(CreateConfig(), (message, contextId, ct) =>
            {
                lock (contexts) contexts.Add(contextId);
                return Task.FromResult("ok");
            });

            try
            {
                server.Start();
                using (HttpClient client = CreateHttpClient())
                {
                    await SendAsync(client, server.Port, CreateRequest("message-1", null));
                    await SendAsync(client, server.Port, CreateRequest("message-2", null));
                }

                Assert.Equal(new[] { "message:message-1", "message:message-2" }, contexts);
                Assert.DoesNotContain("default", contexts);
                Assert.NotEqual(contexts[0], contexts[1]);
            }
            finally
            {
                server.Dispose();
            }
        }

        [Fact]
        public async Task HostServer_ClientInventedTaskIds_AreRejectedBeforeCallback()
        {
            int callbackCount = 0;
            var server = new A2AHostServer(CreateConfig(), (message, contextId, ct) =>
            {
                callbackCount++;
                return Task.FromResult("ok");
            });

            try
            {
                server.Start();
                using (HttpClient client = CreateHttpClient())
                {
                    JsonRpcResponse first = await SendAsync(client, server.Port, CreateRequest("message-1", "task-1"));
                    JsonRpcResponse second = await SendAsync(client, server.Port, CreateRequest("message-2", "task-1"));
                    Assert.Equal(A2AProtocol.TaskNotFoundError, first.Error.Code);
                    Assert.Equal(A2AProtocol.TaskNotFoundError, second.Error.Code);
                }

                Assert.Equal(0, callbackCount);
            }
            finally
            {
                server.Dispose();
            }
        }

        [Fact]
        public async Task HostAndClient_MessageOnlyStream_RoundTripsContextWithoutTaskUpdates()
        {
            string callbackContext = null;
            var server = new A2AHostServer(CreateConfig(), (message, contextId, ct) =>
            {
                callbackContext = contextId;
                return Task.FromResult("stream-ok");
            });

            try
            {
                server.Start();
                using (var client = new A2AClient(
                    new Uri($"http://localhost:{server.Port}/a2a")))
                {
                    List<A2AStreamResponse> events = await client.SendMessageStreamingAsync(
                        A2AMessage.CreateUserTextMessage("hello", "ctx-stream"));

                    Assert.Equal("ctx-stream", callbackContext);
                    Assert.Single(events);
                    Assert.Contains(events, evt => evt.Message?.ContextId == "ctx-stream");
                    Assert.DoesNotContain(events, evt => evt.StatusUpdate != null || evt.Task != null);
                }
            }
            finally
            {
                server.Dispose();
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ToolWrapper_OperationCanceledException_IsRethrown(bool streaming)
        {
            var handler = new ContextTestHttpHandler(async (request, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException("Unreachable");
            });
            var card = new A2AAgentCard
            {
                Capabilities = new A2ACapabilities { Streaming = streaming }
            };
            var wrapper = new A2AAgentToolWrapper(
                "CancelAgent", new A2AClient(Endpoint, handler), card, streaming);
            var arguments = new AIFunctionArguments(new Dictionary<string, object>
            {
                ["message"] = "cancel this turn"
            });

            using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => wrapper.InvokeAsync(arguments, cts.Token).AsTask());
            }
        }

        private static JsonRpcRequest CreateRequest(string messageId, string taskId)
        {
            A2AMessage message = A2AMessage.CreateUserTextMessage("hello");
            message.MessageId = messageId;
            message.TaskId = taskId;
            return new JsonRpcRequest
            {
                Method = "SendMessage",
                Id = messageId,
                Params = new MessageSendParams { Message = message }
            };
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient();
            client.DefaultRequestHeaders.TryAddWithoutValidation(A2AProtocol.VersionHeader, A2AProtocol.Version);
            return client;
        }

        private static async Task<JsonRpcResponse> SendAsync(
            HttpClient client,
            int port,
            JsonRpcRequest request)
        {
            string requestJson = JsonSerializer.Serialize(request, JsonOptions);
            using (var content = new StringContent(requestJson, Encoding.UTF8, "application/json"))
            using (HttpResponseMessage response = await client.PostAsync(
                $"http://localhost:{port}/a2a", content))
            {
                response.EnsureSuccessStatusCode();
                string json = await response.Content.ReadAsStringAsync();
                return JsonSerializer.Deserialize<JsonRpcResponse>(json, JsonOptions);
            }
        }

        private static A2AHostConfig CreateConfig()
        {
            var config = new A2AHostConfig();
            typeof(A2AHostConfig).GetField("_port",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?.SetValue(config, 0);
            return config;
        }

        private sealed class ContextTestHttpHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

            public ContextTestHttpHandler(
                Func<HttpRequestMessage, Task<HttpResponseMessage>> responder)
            {
                _responder = (request, _) => responder(request);
            }

            public ContextTestHttpHandler(
                Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
            {
                _responder = responder;
            }

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                return AddVersionAsync(request, cancellationToken);
            }

            private async Task<HttpResponseMessage> AddVersionAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                HttpResponseMessage response = await _responder(request, cancellationToken);
                response.Headers.TryAddWithoutValidation(A2AProtocol.VersionHeader, A2AProtocol.Version);
                return response;
            }
        }
    }
}
