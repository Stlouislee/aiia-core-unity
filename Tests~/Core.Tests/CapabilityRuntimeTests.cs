using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using Xunit;

namespace AIIA.Core.Tests
{
    public sealed class CapabilityRuntimeTests
    {
        [Fact]
        public void RegisterProvider_ValidatesArguments()
        {
            var runtime = new CapabilityRuntime();
            var provider = new StubCapabilityProvider(Array.Empty<CapabilityDescriptor>());

            Assert.Throws<ArgumentNullException>(() => runtime.RegisterProvider(null));
            Assert.Throws<ArgumentException>(() => runtime.RegisterProvider(provider, " "));
            Assert.False(runtime.UnregisterProvider(null));
            Assert.False(runtime.UnregisterProvider("missing"));
        }

        [Fact]
        public void RegisterProvider_RejectsDuplicateDeviceIgnoringCase()
        {
            var runtime = new CapabilityRuntime();
            var provider = new StubCapabilityProvider(Array.Empty<CapabilityDescriptor>());
            runtime.RegisterProvider(provider, "Edge");

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
                () => runtime.RegisterProvider(provider, "EDGE"));

            Assert.Contains("EDGE", exception.Message);
        }

        [Fact]
        public async Task UnregisterProvider_RemovesDeviceRoute()
        {
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(
                new StubCapabilityProvider(new[] { TestData.Descriptor("echo") }),
                "edge");

            Assert.True(runtime.UnregisterProvider("EDGE"));
            CapabilityResult result = await runtime.InvokeAsync(TestData.Request("echo", "edge"), default);

            Assert.False(result.Success);
            Assert.Equal(CapabilityErrorCodes.DeviceNotFound, result.ErrorCode);
            Assert.False(runtime.UnregisterProvider("edge"));
        }

        [Fact]
        public async Task InvokeAsync_RoutesSameCapabilityToSelectedLocalOrRemoteDevice()
        {
            var local = new StubCapabilityProvider(
                new[] { TestData.Descriptor("echo") },
                (_, __) => Task.FromResult(CapabilityResult.Ok("\"from-local\"")));
            var remote = new StubCapabilityProvider(
                new[] { TestData.Descriptor("echo") },
                (_, __) => Task.FromResult(CapabilityResult.Ok("\"from-remote\"")));
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(local);
            runtime.RegisterProvider(remote, "edge-01");

            CapabilityResult localResult = await runtime.InvokeAsync(TestData.Request("echo"), default);
            CapabilityResult remoteResult = await runtime.InvokeAsync(
                TestData.Request("echo", "EDGE-01"), default);

            Assert.True(localResult.Success);
            Assert.True(remoteResult.Success);
            Assert.Equal("\"from-local\"", localResult.OutputJson);
            Assert.Equal("\"from-remote\"", remoteResult.OutputJson);
            Assert.Equal(1, local.InvocationCount);
            Assert.Equal(1, remote.InvocationCount);
            Assert.Equal("local", local.LastRequest.Target);
            Assert.Equal("EDGE-01", remote.LastRequest.Target);
        }

        [Fact]
        public async Task InvokeAsync_AiiaUriRoutesDeviceAndCapabilityAndPreservesRequestData()
        {
            var remote = new StubCapabilityProvider(
                new[] { TestData.Descriptor("scene.objects.select") });
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(remote, "edge node");
            CapabilityRequest original = TestData.Request(
                "ignored-id",
                " AIIA://edge%20node/scene/objects/select ",
                TestData.Context(true, true),
                2345);

            CapabilityResult result = await runtime.InvokeAsync(original, default);

            Assert.True(result.Success);
            Assert.Equal("\"scene.objects.select\"", result.OutputJson);
            Assert.Equal("scene.objects.select", remote.LastRequest.Id);
            Assert.Equal(original.Target, remote.LastRequest.Target);
            Assert.Equal(original.ArgumentsJson, remote.LastRequest.ArgumentsJson);
            Assert.Equal(2345, remote.LastRequest.TimeoutMilliseconds);
            Assert.Equal(original.Context.PrincipalId, remote.LastRequest.Context.PrincipalId);
            Assert.Equal(original.Context.Origin, remote.LastRequest.Context.Origin);
            Assert.Equal("ignored-id", original.Id);
        }

        [Fact]
        public async Task InvokeAsync_NullRequestIsInvalidRequest()
        {
            var runtime = new CapabilityRuntime();

            CapabilityResult result = await runtime.InvokeAsync(null, default);

            Assert.False(result.Success);
            Assert.Equal(CapabilityErrorCodes.InvalidRequest, result.ErrorCode);
            Assert.NotEmpty(result.ErrorMessage);
        }

        [Fact]
        public async Task InvokeAsync_MissingPlainCapabilityIdIsInvalidRequest()
        {
            var runtime = new CapabilityRuntime();

            CapabilityResult result = await runtime.InvokeAsync(TestData.Request(" "), default);

            Assert.False(result.Success);
            Assert.Equal(CapabilityErrorCodes.InvalidRequest, result.ErrorCode);
        }

        [Theory]
        [InlineData("aiia://edge")]
        [InlineData("aiia://edge/")]
        [InlineData("aiia:///capability")]
        [InlineData("aiia://edge/capability?query=true")]
        public async Task InvokeAsync_MalformedAiiaUriIsInvalidRequestWithoutDiscovery(string target)
        {
            var provider = new StubCapabilityProvider(new[] { TestData.Descriptor("capability") });
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);

            CapabilityResult result = await runtime.InvokeAsync(
                TestData.Request("capability", target), default);

            Assert.False(result.Success);
            Assert.Equal(CapabilityErrorCodes.InvalidRequest, result.ErrorCode);
            Assert.Equal(0, provider.InvocationCount);
        }

        [Fact]
        public async Task InvokeAsync_UnknownDeviceReturnsDeviceNotFoundWithoutExecution()
        {
            var provider = new StubCapabilityProvider(new[] { TestData.Descriptor("echo") });
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);

            CapabilityResult result = await runtime.InvokeAsync(
                TestData.Request("echo", "missing-device"), default);

            Assert.False(result.Success);
            Assert.Equal(CapabilityErrorCodes.DeviceNotFound, result.ErrorCode);
            Assert.Contains("missing-device", result.ErrorMessage);
            Assert.Equal(0, provider.InvocationCount);
        }

        [Fact]
        public async Task InvokeAsync_UnknownCapabilityOnKnownDeviceReturnsNotFoundWithoutExecution()
        {
            var provider = new StubCapabilityProvider(new[] { TestData.Descriptor("known") });
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);

            CapabilityResult result = await runtime.InvokeAsync(TestData.Request("unknown"), default);

            Assert.False(result.Success);
            Assert.Equal(CapabilityErrorCodes.NotFound, result.ErrorCode);
            Assert.Contains("unknown", result.ErrorMessage);
            Assert.Equal(0, provider.InvocationCount);
        }

        [Fact]
        public void ListCapabilities_UsesRegistrationDeviceForBuiltInAndRemoteDescriptors()
        {
            CapabilityDescriptor builtIn = TestData.Descriptor(
                "scene.read", deviceId: "untrusted-local-value", providerId: "builtin");
            CapabilityDescriptor remote = TestData.Descriptor(
                "robot.move",
                CapabilityEffect.StateMutation,
                deviceId: "untrusted-remote-value",
                providerId: "remote-transport");
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(new StubCapabilityProvider(new[] { builtIn, null }));
            runtime.RegisterProvider(new StubCapabilityProvider(new[] { remote }), "edge-01");

            var descriptors = runtime.ListCapabilities(TestData.Context(true, true));

            Assert.Equal(2, descriptors.Count);
            CapabilityDescriptor listedBuiltIn = Assert.Single(descriptors, d => d.Id == "scene.read");
            CapabilityDescriptor listedRemote = Assert.Single(descriptors, d => d.Id == "robot.move");
            Assert.Equal("local", listedBuiltIn.DeviceId);
            Assert.Equal("builtin", listedBuiltIn.ProviderId);
            Assert.Equal("edge-01", listedRemote.DeviceId);
            Assert.Equal("remote-transport", listedRemote.ProviderId);
            Assert.NotSame(builtIn, listedBuiltIn);
            Assert.NotSame(remote, listedRemote);
            Assert.Equal("untrusted-local-value", builtIn.DeviceId);
            Assert.Equal("untrusted-remote-value", remote.DeviceId);
        }

        [Fact]
        public void ListCapabilities_IgnoresMissingIdsAndUsesDefaultDenyByDefaultContext()
        {
            var provider = new StubCapabilityProvider(new[]
            {
                TestData.Descriptor(null),
                TestData.Descriptor(" "),
                TestData.Descriptor("read"),
                TestData.Descriptor("mutate", CapabilityEffect.StateMutation)
            });
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);

            var descriptors = runtime.ListCapabilities();

            CapabilityDescriptor descriptor = Assert.Single(descriptors);
            Assert.Equal("read", descriptor.Id);
        }

        [Theory]
        [InlineData(false, false, new[] { "read" })]
        [InlineData(true, false, new[] { "read", "mutate" })]
        [InlineData(true, true, new[] { "read", "mutate", "external" })]
        public void ListCapabilities_FiltersByEffectPermissions(
            bool allowStateMutation,
            bool allowExternalSideEffects,
            string[] expectedIds)
        {
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(new StubCapabilityProvider(new[]
            {
                TestData.Descriptor("read"),
                TestData.Descriptor("mutate", CapabilityEffect.StateMutation),
                TestData.Descriptor("external", CapabilityEffect.ExternalSideEffect)
            }));

            var descriptors = runtime.ListCapabilities(
                TestData.Context(allowStateMutation, allowExternalSideEffects));

            Assert.Equal(expectedIds.OrderBy(id => id).ToArray(), descriptors.Select(d => d.Id).OrderBy(id => id).ToArray());
        }

        [Fact]
        public void DefaultPolicy_ExternalEffectsAlsoRequireStateMutationPermission()
        {
            var policy = new DefaultCapabilityExecutionPolicy();
            CapabilityDescriptor descriptor = TestData.Descriptor(
                "external", CapabilityEffect.ExternalSideEffect);

            CapabilityPolicyDecision decision = policy.Evaluate(
                descriptor, TestData.Context(false, true));

            Assert.False(decision.IsAllowed);
            Assert.Contains("State mutation", decision.Reason);
        }

        [Theory]
        [InlineData(CapabilityEffect.ReadOnly, false, false, true)]
        [InlineData(CapabilityEffect.StateMutation, false, false, false)]
        [InlineData(CapabilityEffect.StateMutation, true, false, true)]
        [InlineData(CapabilityEffect.ExternalSideEffect, true, false, false)]
        [InlineData(CapabilityEffect.ExternalSideEffect, true, true, true)]
        public async Task InvokeAsync_EnforcesReadOnlyMutationAndExternalEffectPermissions(
            CapabilityEffect effect,
            bool allowStateMutation,
            bool allowExternalSideEffects,
            bool expectedSuccess)
        {
            var provider = new StubCapabilityProvider(new[] { TestData.Descriptor("operation", effect) });
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);

            CapabilityResult result = await runtime.InvokeAsync(
                TestData.Request(
                    "operation",
                    context: TestData.Context(allowStateMutation, allowExternalSideEffects)),
                default);

            Assert.Equal(expectedSuccess, result.Success);
            Assert.Equal(expectedSuccess ? 1 : 0, provider.InvocationCount);
            if (!expectedSuccess)
                Assert.Equal(CapabilityErrorCodes.PermissionDenied, result.ErrorCode);
        }

        [Fact]
        public async Task CapabilityHiddenFromListStillCannotBeInvokedDirectly()
        {
            var provider = new StubCapabilityProvider(new[] { TestData.Descriptor("secret.operation") });
            var runtime = new CapabilityRuntime(new[]
            {
                new DenyCapabilityPolicy("secret.operation")
            });
            runtime.RegisterProvider(provider);

            Assert.Empty(runtime.ListCapabilities(TestData.Context(true, true)));
            CapabilityResult result = await runtime.InvokeAsync(
                TestData.Request("secret.operation"), default);

            Assert.False(result.Success);
            Assert.Equal(CapabilityErrorCodes.PermissionDenied, result.ErrorCode);
            Assert.Equal("Denied by the host policy.", result.ErrorMessage);
            Assert.Equal(0, provider.InvocationCount);
        }

        [Fact]
        public async Task DuplicateCapabilities_ListOnceAndInvokeFirstDescriptor()
        {
            var first = new StubCapabilityProvider(new[]
            {
                TestData.Descriptor("echo"),
                TestData.Descriptor("ECHO")
            });
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(first);

            var descriptors = runtime.ListCapabilities(TestData.Context(true, true));
            CapabilityResult result = await runtime.InvokeAsync(TestData.Request("echo"), default);

            Assert.Single(descriptors);
            Assert.True(result.Success);
            Assert.Equal("\"echo\"", result.OutputJson);
            Assert.Equal(1, first.InvocationCount);
        }

        [Fact]
        public async Task InvokeAsync_ProviderExceptionBecomesExecutionFailedResult()
        {
            var provider = new StubCapabilityProvider(
                new[] { TestData.Descriptor("explode") },
                (_, __) => throw new InvalidOperationException("provider exploded"));
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);

            CapabilityResult result = await runtime.InvokeAsync(TestData.Request("explode"), default);

            Assert.False(result.Success);
            Assert.Equal(CapabilityErrorCodes.ExecutionFailed, result.ErrorCode);
            Assert.Contains(nameof(InvalidOperationException), result.ErrorMessage);
            Assert.Contains("provider exploded", result.ErrorMessage);
        }

        [Fact]
        public async Task InvokeAsync_NullProviderResultBecomesExecutionFailedResult()
        {
            var provider = new StubCapabilityProvider(
                new[] { TestData.Descriptor("empty") },
                (_, __) => Task.FromResult<CapabilityResult>(null));
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);

            CapabilityResult result = await runtime.InvokeAsync(TestData.Request("empty"), default);

            Assert.False(result.Success);
            Assert.Equal(CapabilityErrorCodes.ExecutionFailed, result.ErrorCode);
            Assert.Contains("no result", result.ErrorMessage);
        }

        [Fact]
        public async Task InvokeAsync_ProviderErrorIsReturnedUnchanged()
        {
            CapabilityResult expected = CapabilityResult.Error("remote_failure", "Remote operation failed.");
            var provider = new StubCapabilityProvider(
                new[] { TestData.Descriptor("remote") },
                (_, __) => Task.FromResult(expected));
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);

            CapabilityResult result = await runtime.InvokeAsync(TestData.Request("remote"), default);

            Assert.Same(expected, result);
            Assert.False(result.Success);
            Assert.Equal("remote_failure", result.ErrorCode);
        }

        [Fact]
        public async Task InvokeAsync_ProviderCancellationWithoutCallerCancellationBecomesTimeout()
        {
            var provider = new StubCapabilityProvider(
                new[] { TestData.Descriptor("cancelled") },
                (_, __) => Task.FromCanceled<CapabilityResult>(new CancellationToken(true)));
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);

            CapabilityResult result = await runtime.InvokeAsync(TestData.Request("cancelled"), default);

            Assert.False(result.Success);
            Assert.Equal(CapabilityErrorCodes.Timeout, result.ErrorCode);
        }

        [Fact]
        public async Task InvokeAsync_TimeoutReturnsPromptlyEvenWhenProviderIgnoresCancellation()
        {
            var provider = new StubCapabilityProvider(
                new[] { TestData.Descriptor("slow") },
                async (_, __) =>
                {
                    // Deliberately never observe the token: timeout must not await this operation.
                    await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                    return CapabilityResult.Ok();
                });
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);
            var stopwatch = Stopwatch.StartNew();

            CapabilityResult result = await runtime.InvokeAsync(
                TestData.Request("slow", timeoutMilliseconds: 100), default);
            stopwatch.Stop();

            Assert.False(result.Success);
            Assert.Equal(CapabilityErrorCodes.Timeout, result.ErrorCode);
            Assert.Contains("100 ms", result.ErrorMessage);
            Assert.True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(2),
                "Timeout took " + stopwatch.Elapsed + "; it appears to have awaited the provider.");
        }

        [Fact]
        public async Task InvokeAsync_CallerCancellationThrowsPromptlyEvenWhenProviderIgnoresCancellation()
        {
            var provider = new StubCapabilityProvider(
                new[] { TestData.Descriptor("slow") },
                async (_, __) =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                    return CapabilityResult.Ok();
                });
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);
            using (var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
            {
                var stopwatch = Stopwatch.StartNew();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => runtime.InvokeAsync(TestData.Request("slow", timeoutMilliseconds: 10000), caller.Token));
                stopwatch.Stop();

                Assert.True(
                    stopwatch.Elapsed < TimeSpan.FromSeconds(2),
                    "Caller cancellation took " + stopwatch.Elapsed + "; it appears to have awaited the provider.");
            }
        }

        [Fact]
        public async Task InvokeAsync_PreCancelledCallerTokenDoesNotInvokeProvider()
        {
            var provider = new StubCapabilityProvider(new[] { TestData.Descriptor("echo") });
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);
            using (var caller = new CancellationTokenSource())
            {
                caller.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => runtime.InvokeAsync(TestData.Request("echo"), caller.Token));
            }

            Assert.Equal(0, provider.InvocationCount);
        }
    }
}
