using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using AIIA.Core.Connectivity;
using Xunit;

namespace AIIA.Core.Tests
{
    public sealed class HttpRemoteCapabilityConnectionTests
    {
        private static readonly Uri Gateway = new Uri("https://gateway.example/v1/");

        [Fact]
        public async Task DiscoverAsync_SendsMethodPathAcceptAndAuthorizationAndDecodesDescriptors()
        {
            var handler = new RecordingHandler((_, __, ___) =>
                Task.FromResult(Response("discover")));
            var codec = new TestWireCodec();
            using (var connection = CreateConnection(
                handler,
                codec,
                _ => Task.FromResult("discovery-token")))
            {
                IReadOnlyList<CapabilityDescriptor> result = await connection.DiscoverAsync(default);

                CapabilityDescriptor descriptor = Assert.Single(result);
                Assert.Equal("discover", descriptor.Id);
            }

            RecordedRequest sent = Assert.Single(handler.Requests);
            Assert.Equal(HttpMethod.Get, sent.Method);
            Assert.Equal("https://gateway.example/v1/capabilities", sent.Uri.AbsoluteUri);
            Assert.Equal("Bearer discovery-token", sent.Authorization);
            Assert.Equal(TestWireCodec.JsonMediaType, sent.Accept);
            Assert.Null(sent.Body);
        }

        [Fact]
        public async Task InvokeAsync_SerializesCanonicalRequestAndEscapesDeviceAndCapabilitySegments()
        {
            var handler = new RecordingHandler((_, __, ___) =>
                Task.FromResult(Response("success")));
            var codec = new TestWireCodec();
            var request = TestData.Request(
                "scene.read/special ?#",
                " edge node/01 ",
                timeoutMilliseconds: 5000);
            request.RequestId = "request-123";
            request.IdempotencyKey = "idempotency-456";

            using (var connection = CreateConnection(handler, codec))
            {
                CapabilityResult result = await connection.InvokeAsync(request, default);

                Assert.True(result.Success);
                Assert.Equal("{\"remote\":true}", result.OutputJson);
            }

            RecordedRequest sent = Assert.Single(handler.Requests);
            Assert.Equal(HttpMethod.Post, sent.Method);
            Assert.Equal(
                "https://gateway.example/v1/devices/edge%20node%2F01/" +
                "capabilities/scene.read%2Fspecial%20%3F%23/invoke",
                sent.Uri.AbsoluteUri);
            Assert.Equal(
                "serialized:edge node/01:scene.read/special ?#:{\"value\":42}",
                sent.Body);
            Assert.StartsWith(TestWireCodec.JsonMediaType, sent.ContentType);
            Assert.NotSame(request, codec.LastInvokeRequest);
            Assert.Equal("edge node/01", codec.LastInvokeRequest.Target);
            Assert.Equal("scene.read/special ?#", codec.LastInvokeRequest.Id);
            Assert.Same(request.Context, codec.LastInvokeRequest.Context);
            Assert.Equal(5000, codec.LastInvokeRequest.TimeoutMilliseconds);
            Assert.Equal("request-123", codec.LastInvokeRequest.RequestId);
            Assert.Equal("idempotency-456", codec.LastInvokeRequest.IdempotencyKey);
        }

        [Fact]
        public async Task InvokeAsync_AiiaAddressUsesItsDeviceAndCanonicalCapabilityId()
        {
            var handler = new RecordingHandler((_, __, ___) =>
                Task.FromResult(Response("success")));
            var codec = new TestWireCodec();
            var request = TestData.Request("scene.read", "aiia://edge%20node/scene/read");
            // Direct callers may leave Id empty because the full address supplies it.
            request.Id = string.Empty;

            using (var connection = CreateConnection(handler, codec))
            {
                CapabilityResult result = await connection.InvokeAsync(request, default);
                Assert.True(result.Success);
            }

            Assert.Equal(
                "https://gateway.example/v1/devices/edge%20node/capabilities/scene.read/invoke",
                Assert.Single(handler.Requests).Uri.AbsoluteUri);
            Assert.Equal("scene.read", codec.LastInvokeRequest.Id);
            Assert.Equal("edge node", codec.LastInvokeRequest.Target);
        }

        [Fact]
        public async Task InvokeAsync_MismatchedAiiaCapabilityIsRejectedBeforeSerializationOrHttp()
        {
            var handler = new RecordingHandler((_, __, ___) =>
                Task.FromResult(Response("success")));
            var codec = new TestWireCodec();
            var request = TestData.Request("scene.write", "aiia://edge/scene/read");

            using (var connection = CreateConnection(handler, codec))
            {
                CapabilityResult result = await connection.InvokeAsync(request, default);
                Assert.False(result.Success);
                Assert.Equal(CapabilityErrorCodes.InvalidRequest, result.ErrorCode);
            }

            Assert.Empty(handler.Requests);
            Assert.Equal(0, codec.SerializationCount);
        }

        [Fact]
        public async Task CredentialProvider_IsAwaitedForEveryRequestAndCanRotateTokens()
        {
            var handler = new RecordingHandler((_, __, ___) =>
                Task.FromResult(Response("discover")));
            int credentialCall = 0;
            using (var connection = CreateConnection(
                handler,
                new TestWireCodec(),
                async _ =>
                {
                    await Task.Yield();
                    credentialCall++;
                    return "token-" + credentialCall.ToString(CultureInfo.InvariantCulture);
                }))
            {
                await connection.DiscoverAsync(default);
                await connection.DiscoverAsync(default);
            }

            Assert.Equal(2, credentialCall);
            Assert.Equal(2, handler.Requests.Count);
            Assert.Equal("Bearer token-1", handler.Requests[0].Authorization);
            Assert.Equal("Bearer token-2", handler.Requests[1].Authorization);
        }

        [Theory]
        [InlineData("http://gateway.example/v1/")]
        [InlineData("http://192.0.2.10/v1/")]
        [InlineData("ftp://localhost/v1/")]
        public void Constructor_RejectsInsecureOrNonHttpSchemes(string address)
        {
            var handler = new RecordingHandler((_, __, ___) =>
                Task.FromResult(Response("discover")));
            Assert.Throws<ArgumentException>(() => new HttpRemoteCapabilityConnection(
                new Uri(address), handler, new TestWireCodec()));
        }

        [Theory]
        [InlineData("http://localhost:8080/v1/")]
        [InlineData("http://127.0.0.1:8080/v1/")]
        [InlineData("http://[::1]:8080/v1/")]
        public void Constructor_AllowsHttpOnlyForExplicitLoopback(string address)
        {
            var handler = new RecordingHandler((_, __, ___) =>
                Task.FromResult(Response("discover")));
            using (new HttpRemoteCapabilityConnection(
                new Uri(address), handler, new TestWireCodec()))
            {
            }
        }

        [Fact]
        public async Task InvokeAsync_NonSuccessWithStructuredGatewayErrorPreservesCodeMessageAndOutput()
        {
            var expected = CapabilityResult.Error(
                "permission_denied_by_gateway",
                "The Gateway denied this exact operation.",
                "{\"denied\":true}");
            var codec = new TestWireCodec { InvokeResult = expected };
            var handler = new RecordingHandler((_, __, ___) =>
                Task.FromResult(Response("gateway-error", HttpStatusCode.Forbidden)));

            using (var connection = CreateConnection(handler, codec))
            {
                CapabilityResult result = await connection.InvokeAsync(
                    TestData.Request("scene.write", "edge"), default);

                Assert.Same(expected, result);
                Assert.Equal("permission_denied_by_gateway", result.ErrorCode);
                Assert.Equal("The Gateway denied this exact operation.", result.ErrorMessage);
                Assert.Equal("{\"denied\":true}", result.OutputJson);
            }
        }

        [Fact]
        public async Task InvokeAsync_NonSuccessWithMalformedBodyBecomesStructuredStatusErrorWithoutRetry()
        {
            var handler = new RecordingHandler((_, __, ___) =>
                Task.FromResult(Response("not-json", HttpStatusCode.ServiceUnavailable)));

            using (var connection = CreateConnection(handler, new TestWireCodec()))
            {
                CapabilityResult result = await connection.InvokeAsync(
                    TestData.Request("scene.write", "edge"), default);

                Assert.False(result.Success);
                Assert.Equal("http_503", result.ErrorCode);
                Assert.Equal(CapabilityOutcome.Unknown, result.Outcome);
                Assert.Contains("503", result.ErrorMessage);
                Assert.Contains("ServiceUnavailable", result.ErrorMessage);
            }

            // scene.write is a mutation; no second request is sent after the failure.
            Assert.Single(handler.Requests);
        }

        [Theory]
        [InlineData("null")]
        [InlineData("not-json")]
        public async Task DiscoverAsync_NullOrMalformedProtocolResponseThrowsInvalidData(string body)
        {
            var handler = new RecordingHandler((_, __, ___) =>
                Task.FromResult(Response(body)));
            using (var connection = CreateConnection(handler, new TestWireCodec()))
            {
                InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(
                    () => connection.DiscoverAsync(default));
                Assert.NotNull(error.Message);
            }
        }

        [Fact]
        public async Task DiscoverAsync_HttpErrorThrowsAndDoesNotDecodeBodyAsSuccess()
        {
            var codec = new TestWireCodec();
            var handler = new RecordingHandler((_, __, ___) =>
                Task.FromResult(Response("discover", HttpStatusCode.Unauthorized)));
            using (var connection = CreateConnection(handler, codec))
            {
                HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(
                    () => connection.DiscoverAsync(default));
                Assert.Contains("401", error.Message);
            }
            Assert.Equal(0, codec.DiscoveryDecodeCount);
        }

        [Theory]
        [InlineData("result:null")]
        [InlineData("not-json")]
        public async Task InvokeAsync_NullOrMalformedSuccessResultHasUnknownOutcomeNotDefiniteFailure(string body)
        {
            var handler = new RecordingHandler((_, __, ___) =>
                Task.FromResult(Response(body)));
            using (var connection = CreateConnection(handler, new TestWireCodec()))
            {
                CapabilityResult result = await connection.InvokeAsync(
                    TestData.Request("scene.read", "edge"), default);

                Assert.NotNull(result);
                Assert.False(result.Success);
                Assert.Equal(CapabilityOutcome.Unknown, result.Outcome);
                Assert.Equal(CapabilityErrorCodes.OutcomeUnknown, result.ErrorCode);
                Assert.Equal("null", result.OutputJson);
                Assert.Contains("outcome is unknown", result.ErrorMessage);
            }
        }

        [Fact]
        public async Task InvokeAsync_DeadlineReturnsTimeoutAndActuallyCancelsUnderlyingHandler()
        {
            var handler = new RecordingHandler(async (_, token, __) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return Response("success");
            });

            using (var connection = CreateConnection(
                handler,
                new TestWireCodec(),
                requestTimeout: TimeSpan.FromMilliseconds(40)))
            {
                CapabilityResult result = await connection.InvokeAsync(
                    TestData.Request("scene.write", "edge", timeoutMilliseconds: 5000),
                    default);

                Assert.False(result.Success);
                Assert.Equal(CapabilityOutcome.Unknown, result.Outcome);
                Assert.Equal(CapabilityErrorCodes.Timeout, result.ErrorCode);
                Assert.Contains("outcome is unknown", result.ErrorMessage);
            }

            Assert.Single(handler.Requests);
            Assert.True(handler.Requests[0].ObservedToken.IsCancellationRequested);
        }

        [Fact]
        public async Task DiscoverAsync_DeadlineThrowsTimeoutAndCancelsUnderlyingHandler()
        {
            var handler = new RecordingHandler(async (_, token, __) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return Response("discover");
            });

            using (var connection = CreateConnection(
                handler,
                new TestWireCodec(),
                requestTimeout: TimeSpan.FromMilliseconds(40)))
            {
                await Assert.ThrowsAsync<TimeoutException>(() => connection.DiscoverAsync(default));
            }

            Assert.Single(handler.Requests);
            Assert.True(handler.Requests[0].ObservedToken.IsCancellationRequested);
        }

        [Fact]
        public async Task InvokeAsync_CallerCancellationPropagatesAndNotTimeoutOrResult()
        {
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new RecordingHandler(async (_, token, __) =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return Response("success");
            });

            using (var caller = new CancellationTokenSource())
            using (var connection = CreateConnection(handler, new TestWireCodec()))
            {
                Task<CapabilityResult> pending = connection.InvokeAsync(
                    TestData.Request("scene.read", "edge"), caller.Token);
                await started.Task;
                caller.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
                Assert.Single(handler.Requests);
                Assert.True(handler.Requests[0].ObservedToken.IsCancellationRequested);
            }
        }

        [Fact]
        public async Task InvokeAsync_TransportFailureReturnsUnknownUnavailableWithoutRetry()
        {
            var handler = new RecordingHandler((_, __, ___) =>
                throw new HttpRequestException("connection reset"));
            using (var connection = CreateConnection(handler, new TestWireCodec()))
            {
                CapabilityResult result = await connection.InvokeAsync(
                    TestData.Request("scene.write", "edge"), default);

                Assert.False(result.Success);
                Assert.Equal(CapabilityOutcome.Unknown, result.Outcome);
                Assert.Equal(CapabilityErrorCodes.Unavailable, result.ErrorCode);
                Assert.Contains("connection reset", result.ErrorMessage);
                Assert.Contains("outcome is unknown", result.ErrorMessage);
            }
            Assert.Single(handler.Requests);
        }

        [Fact]
        public async Task PreCancelledCaller_DoesNotSerializeOrSendRequest()
        {
            var codec = new TestWireCodec();
            var handler = new RecordingHandler((_, __, ___) =>
                Task.FromResult(Response("success")));
            using (var caller = new CancellationTokenSource())
            using (var connection = CreateConnection(handler, codec))
            {
                caller.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    connection.InvokeAsync(TestData.Request("scene.read", "edge"), caller.Token));
            }

            Assert.Empty(handler.Requests);
            Assert.Equal(0, codec.SerializationCount);
        }

        private static HttpRemoteCapabilityConnection CreateConnection(
            RecordingHandler handler,
            TestWireCodec codec,
            Func<CancellationToken, Task<string>> credentialProvider = null,
            TimeSpan? requestTimeout = null)
        {
            return new HttpRemoteCapabilityConnection(
                Gateway,
                handler,
                codec,
                credentialProvider,
                requestTimeout);
        }

        private static HttpResponseMessage Response(
            string body,
            HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            return new HttpResponseMessage(statusCode)
            {
                ReasonPhrase = statusCode.ToString(),
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }

        private sealed class TestWireCodec : IRemoteCapabilityWireCodec
        {
            internal const string JsonMediaType = "application/vnd.aiia.capabilities+json";

            public string MediaType { get { return JsonMediaType; } }
            internal CapabilityRequest LastInvokeRequest { get; private set; }
            internal CapabilityResult InvokeResult { get; set; }
            internal int SerializationCount { get; private set; }
            internal int DiscoveryDecodeCount { get; private set; }

            public string SerializeInvokeRequest(CapabilityRequest request)
            {
                SerializationCount++;
                LastInvokeRequest = request;
                return "serialized:" + request.Target + ":" + request.Id + ":" + request.ArgumentsJson;
            }

            public IReadOnlyList<CapabilityDescriptor> DeserializeDiscoverResponse(string responseBody)
            {
                DiscoveryDecodeCount++;
                if (responseBody == "null")
                    return null;
                if (responseBody == "not-json")
                    throw new FormatException("Invalid discovery JSON.");
                return new[] { TestData.Descriptor(responseBody) };
            }

            public CapabilityResult DeserializeInvokeResponse(string responseBody)
            {
                if (responseBody == "result:null")
                    return null;
                if (responseBody == "not-json")
                    throw new FormatException("Invalid invocation JSON.");
                if (responseBody == "gateway-error")
                    return InvokeResult;
                if (responseBody == "success")
                    return CapabilityResult.Ok("{\"remote\":true}");
                throw new FormatException("Unknown test response: " + responseBody);
            }
        }

        private sealed class RecordedRequest
        {
            internal HttpMethod Method { get; set; }
            internal Uri Uri { get; set; }
            internal string Authorization { get; set; }
            internal string Accept { get; set; }
            internal string ContentType { get; set; }
            internal string Body { get; set; }
            internal CancellationToken ObservedToken { get; set; }
        }

        private sealed class RecordingHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, CancellationToken, int, Task<HttpResponseMessage>> _respondAsync;

            internal RecordingHandler(
                Func<HttpRequestMessage, CancellationToken, int, Task<HttpResponseMessage>> respondAsync)
            {
                _respondAsync = respondAsync ?? throw new ArgumentNullException(nameof(respondAsync));
                Requests = new List<RecordedRequest>();
            }

            internal List<RecordedRequest> Requests { get; }

            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                var recorded = new RecordedRequest
                {
                    Method = request.Method,
                    Uri = request.RequestUri,
                    Authorization = request.Headers.Authorization == null
                        ? null
                        : request.Headers.Authorization.ToString(),
                    Accept = request.Headers.Accept.ToString(),
                    ContentType = request.Content == null
                        ? null
                        : request.Content.Headers.ContentType.ToString(),
                    Body = request.Content == null
                        ? null
                        : await request.Content.ReadAsStringAsync(),
                    ObservedToken = cancellationToken
                };
                Requests.Add(recorded);
                return await _respondAsync(request, cancellationToken, Requests.Count);
            }
        }
    }
}
