using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LiveLink.Agent.A2A;
using Xunit;

namespace A2A.Tests;

public sealed class ProtocolCounterexampleTests
{
    private static readonly Uri Endpoint = new Uri("https://agent.example.com/a2a");
    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    [Fact]
    public async Task Client_AllowsResponseWithoutVersionHeader()
    {
        var handler = new RawHandler(_ => JsonResponse(
            "{\"jsonrpc\":\"2.0\",\"id\":\"r\",\"result\":{}}", null));
        using var client = new A2AClient(Endpoint, handler);
        A2ASendMessageResult result = await client.SendMessageAsync(A2AMessage.CreateUserTextMessage("hello"));
        Assert.NotNull(result);
        Assert.Null(result.Message);
        Assert.Null(result.Task);
    }

    [Theory]
    [InlineData("0.3")]
    [InlineData("1.1")]
    [InlineData("2.0")]
    public async Task Client_RejectsIncompatibleResponseVersion(string version)
    {
        var handler = new RawHandler(_ => JsonResponse("{\"jsonrpc\":\"2.0\",\"id\":\"r\",\"result\":{}}", version));
        using var client = new A2AClient(Endpoint, handler);
        await Assert.ThrowsAsync<A2AVersionNotSupportedException>(() =>
            client.SendMessageAsync(A2AMessage.CreateUserTextMessage("hello")));
    }

    [Fact]
    public async Task Client_VersionFailure_DoesNotBlindlyReplayStreamingRequest()
    {
        int calls = 0;
        var handler = new RawHandler(_ =>
        {
            calls++;
            return JsonResponse("{}", "2.0");
        });
        using var client = new A2AClient(Endpoint, handler);

        await Assert.ThrowsAsync<A2AVersionNotSupportedException>(() =>
            client.SendMessageStreamingAsync(A2AMessage.CreateUserTextMessage("once")));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Client_GetAndCancel_UseJsonRpcV10NamesAndVersionHeader()
    {
        var methods = new List<string>();
        var handler = new RawHandler(async request =>
        {
            Assert.Equal(A2AProtocol.Version,
                string.Join(",", request.Headers.GetValues(A2AProtocol.VersionHeader)));
            using JsonDocument body = await JsonDocument.ParseAsync(await request.Content.ReadAsStreamAsync());
            methods.Add(body.RootElement.GetProperty("method").GetString());
            return JsonResponse("{\"jsonrpc\":\"2.0\",\"id\":\"r\",\"result\":{\"id\":\"t\",\"status\":{\"state\":\"TASK_STATE_CANCELED\"}}}", A2AProtocol.Version);
        });
        using var client = new A2AClient(Endpoint, handler);

        await client.GetTaskAsync(new GetTaskRequest { Id = "t" });
        await client.CancelTaskAsync(new CancelTaskRequest { Id = "t" });
        Assert.Equal(new[] { "GetTask", "CancelTask" }, methods);
    }

    [Fact]
    public void AgentCardSelection_PrefersCompatibleJsonRpcNotRest()
    {
        Uri expected = new Uri("https://agent.example.com/jsonrpc");
        var card = new A2AAgentCard
        {
            SupportedInterfaces = new List<A2AInterface>
            {
                new A2AInterface { ProtocolBinding = "HTTP+JSON", ProtocolVersion = "1.0", Url = "https://agent.example.com/rest" },
                new A2AInterface { ProtocolBinding = "JSONRPC", ProtocolVersion = "1.0", Url = expected.AbsoluteUri }
            }
        };

        Assert.Equal(expected, A2AClient.SelectJsonRpcEndpoint(Endpoint, card));
        card.SupportedInterfaces.RemoveAt(1);
        Assert.Throws<NotSupportedException>(() => A2AClient.SelectJsonRpcEndpoint(Endpoint, card));
    }

    [Fact]
    public void AgentCardSelection_RejectsIncompatibleJsonRpcVersion()
    {
        var card = new A2AAgentCard
        {
            SupportedInterfaces = new List<A2AInterface>
            {
                new A2AInterface { ProtocolBinding = "JSONRPC", ProtocolVersion = "2.0", Url = Endpoint.AbsoluteUri }
            }
        };
        Assert.Throws<NotSupportedException>(() => A2AClient.SelectJsonRpcEndpoint(Endpoint, card));
    }

    [Theory]
    [InlineData("statusOnly")]
    [InlineData("multipleKinds")]
    [InlineData("secondMessage")]
    public async Task Client_RejectsNonSpecMessageStreamShapes(string shape)
    {
        A2AStreamResponse first = shape == "statusOnly"
            ? new A2AStreamResponse
            {
                StatusUpdate = new A2ATaskStatusUpdateEvent
                {
                    TaskId = "t", Status = new A2ATaskStatus { State = A2ATaskState.Working }
                }
            }
            : new A2AStreamResponse { Message = A2AMessage.CreateAgentTextMessage("complete") };
        if (shape == "multipleKinds") first.Task = new A2ATask { Id = "t" };

        string payload = "data: " + StreamJson(first) + "\n\n";
        if (shape == "secondMessage")
            payload += "data: " + StreamJson(new A2AStreamResponse
            {
                Message = A2AMessage.CreateAgentTextMessage("invented delta")
            }) + "\n\n";

        var handler = new RawHandler(_ => SseResponse(payload));
        using var client = new A2AClient(Endpoint, handler);

        List<A2AStreamResponse> events = null;
        if (shape == "secondMessage")
        {
            // A conforming message-only stream closes after the one complete Message, so the extra event is never consumed.
            events = await client.SendMessageStreamingAsync(A2AMessage.CreateUserTextMessage("hello"));
            Assert.Single(events);
            Assert.Equal("complete", events[0].Message.Parts[0].Text);
        }
        else
        {
            await Assert.ThrowsAsync<A2AInvalidAgentResponseException>(() =>
                client.SendMessageStreamingAsync(A2AMessage.CreateUserTextMessage("hello")));
        }
    }

    [Fact]
    public async Task Host_MissingVersion_IsVersionErrorAndStillVersionsResponse()
    {
        using var server = new A2AHostServer(CreateConfig(), (message, ct) => Task.FromResult("unused"));
        server.Start();
        using var client = new HttpClient();
        JsonRpcResponse response = await SendRpcAsync(client, server.Port, new JsonRpcRequest
        {
            Method = "GetTask", Id = "v", Params = new GetTaskRequest { Id = "missing" }
        }, includeVersion: false);

        Assert.Equal(A2AProtocol.VersionNotSupportedError, response.Error.Code);
    }

    [Fact]
    public async Task Host_PrincipalOwnsContextAndTask_ContextIdIsNotTenancy()
    {
        int callbacks = 0;
        var authenticator = new HeaderPrincipalAuthenticator();
        using var server = new A2AHostServer(CreateConfig(), (A2ARequestContext request, CancellationToken ct) =>
        {
            Interlocked.Increment(ref callbacks);
            Assert.Equal("alice", request.Principal.Id);
            return Task.FromResult("done");
        }, authenticator);
        server.Start();

        using var alice = CreateClient("alice");
        using var bob = CreateClient("bob");
        JsonRpcRequest request = TaskMessage("create", "shared", returnImmediately: true);
        A2ASendMessageResult createdResult = (await SendRpcAsync(alice, server.Port, request))
            .Result.Value.Deserialize<A2ASendMessageResult>(JsonOptions);
        string taskId = createdResult.Task.Id;

        JsonRpcResponse crossContext = await SendRpcAsync(bob, server.Port,
            Message("steal", "shared"));
        Assert.Equal(-32602, crossContext.Error.Code);

        JsonRpcResponse crossGet = await SendRpcAsync(bob, server.Port, new JsonRpcRequest
        {
            Method = "GetTask", Id = "get-bob", Params = new GetTaskRequest { Id = taskId }
        });
        Assert.Equal(A2AProtocol.TaskNotFoundError, crossGet.Error.Code);

        JsonRpcRequest mismatchedTask = Message("mismatch", "another-context");
        ((MessageSendParams)mismatchedTask.Params).Message.TaskId = taskId;
        JsonRpcResponse mismatch = await SendRpcAsync(alice, server.Port, mismatchedTask);
        Assert.Equal(-32602, mismatch.Error.Code);

        JsonRpcResponse sameContext = await SendRpcAsync(alice, server.Port, Message("continue", "shared"));
        Assert.Null(sameContext.Error);
        Assert.Equal(2, callbacks);
    }

    [Fact]
    public async Task Host_CancelTask_PropagatesCancellationAndControlsTerminalRetry()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var authenticator = new HeaderPrincipalAuthenticator();
        using var server = new A2AHostServer(CreateConfig(), async (A2ARequestContext request, CancellationToken ct) =>
        {
            started.TrySetResult(true);
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return "unreachable";
            }
            catch (OperationCanceledException)
            {
                stopped.TrySetResult(true);
                throw;
            }
        }, authenticator);
        server.Start();

        using var alice = CreateClient("alice");
        using var bob = CreateClient("bob");
        A2ASendMessageResult created = (await SendRpcAsync(alice, server.Port,
            TaskMessage("create", "cancel-context", returnImmediately: true)))
            .Result.Value.Deserialize<A2ASendMessageResult>(JsonOptions);
        string taskId = created.Task.Id;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        JsonRpcResponse crossCancel = await SendRpcAsync(bob, server.Port, new JsonRpcRequest
        {
            Method = "CancelTask", Id = "cancel-bob", Params = new CancelTaskRequest { Id = taskId }
        });
        Assert.Equal(A2AProtocol.TaskNotFoundError, crossCancel.Error.Code);

        JsonRpcResponse cancel = await SendRpcAsync(alice, server.Port, new JsonRpcRequest
        {
            Method = "CancelTask", Id = "cancel", Params = new CancelTaskRequest { Id = taskId }
        });
        A2ATask canceled = cancel.Result.Value.Deserialize<A2ATask>(JsonOptions);
        Assert.Equal(A2ATaskState.Canceled, canceled.Status.State);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));

        JsonRpcResponse secondCancel = await SendRpcAsync(alice, server.Port, new JsonRpcRequest
        {
            Method = "CancelTask", Id = "cancel-again", Params = new CancelTaskRequest { Id = taskId }
        });
        Assert.Null(secondCancel.Error);
        Assert.Equal(A2ATaskState.Canceled,
            secondCancel.Result.Value.Deserialize<A2ATask>(JsonOptions).Status.State);
    }

    [Fact]
    public async Task Host_CancelCompletedTask_ReturnsNotCancelable()
    {
        using var server = new A2AHostServer(CreateConfig(), (message, ct) => Task.FromResult("done"));
        server.Start();
        using var client = CreateClient("alice");
        A2ASendMessageResult completed = (await SendRpcAsync(client, server.Port,
            TaskMessage("create", "completed-context", returnImmediately: false)))
            .Result.Value.Deserialize<A2ASendMessageResult>(JsonOptions);
        Assert.Equal(A2ATaskState.Completed, completed.Task.Status.State);

        JsonRpcResponse cancel = await SendRpcAsync(client, server.Port, new JsonRpcRequest
        {
            Method = "CancelTask", Id = "cancel-completed",
            Params = new CancelTaskRequest { Id = completed.Task.Id }
        });
        Assert.Equal(A2AProtocol.TaskNotCancelableError, cancel.Error.Code);
    }

    [Fact]
    public async Task Host_TaskStream_StartsWithTaskAndEndsWithTerminalStatusNotMessage()
    {
        using var server = new A2AHostServer(CreateConfig(), (message, ct) => Task.FromResult("done"));
        server.Start();
        using var client = CreateClient("alice");
        using HttpResponseMessage response = await SendRawAsync(client, server.Port,
            TaskMessage("stream", "task-stream", returnImmediately: false));
        string text = await response.Content.ReadAsStringAsync();

        Assert.Contains("\"result\":{\"task\":", text);
        Assert.Contains("\"statusUpdate\":", text);
        Assert.Contains("TASK_STATE_COMPLETED", text);
        Assert.DoesNotContain("\"result\":{\"message\":", text);
    }

    private static string StreamJson(A2AStreamResponse response)
    {
        return JsonSerializer.Serialize(new JsonRpcResponse
        {
            Id = "stream", Result = JsonSerializer.SerializeToElement(response, JsonOptions)
        }, JsonOptions);
    }

    private static A2AHostConfig CreateConfig()
    {
        var config = new A2AHostConfig();
        typeof(A2AHostConfig).GetField("_port",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(config, 0);
        return config;
    }

    private static HttpClient CreateClient(string principal)
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer " + principal);
        return client;
    }

    private static JsonRpcRequest Message(string id, string context)
    {
        A2AMessage message = A2AMessage.CreateUserTextMessage("hello", context);
        message.MessageId = id;
        return new JsonRpcRequest
        {
            Method = "SendMessage", Id = id, Params = new MessageSendParams { Message = message }
        };
    }

    private static JsonRpcRequest TaskMessage(string id, string context, bool returnImmediately)
    {
        JsonRpcRequest request = Message(id, context);
        request.Method = id == "stream" ? "SendStreamingMessage" : "SendMessage";
        request.Params = new MessageSendParams
        {
            Message = ((MessageSendParams)request.Params).Message,
            Configuration = new MessageSendConfiguration { ReturnImmediately = returnImmediately }
        };
        return request;
    }

    private static async Task<JsonRpcResponse> SendRpcAsync(
        HttpClient client, int port, JsonRpcRequest request, bool includeVersion = true)
    {
        using HttpResponseMessage response = await SendRawAsync(client, port, request, includeVersion);
        Assert.Equal(A2AProtocol.Version, string.Join(",", response.Headers.GetValues(A2AProtocol.VersionHeader)));
        string json = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<JsonRpcResponse>(json, JsonOptions);
    }

    private static Task<HttpResponseMessage> SendRawAsync(
        HttpClient client, int port, JsonRpcRequest request, bool includeVersion = true)
    {
        string json = JsonSerializer.Serialize(request, JsonOptions);
        var raw = new HttpRequestMessage(HttpMethod.Post, $"http://localhost:{port}/a2a")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (includeVersion) raw.Headers.TryAddWithoutValidation(A2AProtocol.VersionHeader, A2AProtocol.Version);
        return client.SendAsync(raw);
    }

    private static HttpResponseMessage SseResponse(string payload)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "text/event-stream")
        };
        response.Headers.TryAddWithoutValidation(A2AProtocol.VersionHeader, A2AProtocol.Version);
        return response;
    }

    private static HttpResponseMessage JsonResponse(string json, string version)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (version != null) response.Headers.TryAddWithoutValidation(A2AProtocol.VersionHeader, version);
        return response;
    }

    private sealed class HeaderPrincipalAuthenticator : IA2AAuthenticator
    {
        public Task<A2APrincipal> AuthenticateAsync(A2AAuthenticationRequest request, CancellationToken cancellationToken)
        {
            if (request.Headers.TryGetValue("Authorization", out string header) && header.StartsWith("Bearer "))
                return Task.FromResult(new A2APrincipal(header.Substring(7), true));
            return Task.FromResult<A2APrincipal>(null);
        }
    }

    private sealed class RawHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;

        public RawHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
            : this(request => Task.FromResult(handler(request))) { }

        public RawHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) { _handler = handler; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _handler(request);
    }
}
