using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using Xunit;

namespace AIIA.Core.Tests
{
    public sealed class CapabilityReliabilityContractTests
    {
        [Fact]
        public void ResultFactoriesDistinguishDefiniteFailureFromUnknownAndLegacyCanOmitOutcome()
        {
            CapabilityResult success = CapabilityResult.Ok("{\"done\":true}");
            CapabilityResult failure = CapabilityResult.Error("bad_request", "Invalid input.");
            CapabilityResult unknown = CapabilityResult.Unknown(
                CapabilityErrorCodes.Timeout, "Stopped waiting.");

            Assert.Equal(CapabilityOutcome.Succeeded, success.Outcome);
            Assert.True(success.Success);
            Assert.Equal(CapabilityOutcome.Failed, failure.Outcome);
            Assert.False(failure.Success);
            Assert.Equal(CapabilityOutcome.Unknown, unknown.Outcome);
            Assert.False(unknown.Success);

            // Old providers using property initializers remain source- and contract-compatible.
            var legacy = new CapabilityResult { Success = false, ErrorMessage = "legacy" };
            Assert.Null(legacy.Outcome);
            Assert.Null(new CapabilityRequest().RequestId);
            Assert.Null(new CapabilityRequest().IdempotencyKey);
        }

        [Fact]
        public async Task RequestAndIdempotencyIdsSurviveAiiaUriNormalizationWithoutMutatingCaller()
        {
            var provider = new StubCapabilityProvider(
                new[] { TestData.Descriptor("scene.objects.select") });
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider, "edge node");
            CapabilityRequest original = TestData.Request(
                "ignored", "aiia://edge%20node/scene/objects/select");
            original.RequestId = "request-123";
            original.IdempotencyKey = "idempotency-456";

            CapabilityResult result = await runtime.InvokeAsync(original, default);

            Assert.True(result.Success);
            Assert.Equal("scene.objects.select", provider.LastRequest.Id);
            Assert.Equal("request-123", provider.LastRequest.RequestId);
            Assert.Equal("idempotency-456", provider.LastRequest.IdempotencyKey);
            Assert.Equal("ignored", original.Id);
        }

        [Fact]
        public async Task ExplicitPolicyCanRetryReadOnlyFailure()
        {
            int calls = 0;
            var provider = new StubCapabilityProvider(
                new[] { TestData.Descriptor("read") },
                (_, __) => Task.FromResult(++calls == 1
                    ? CapabilityResult.Error("temporary", "Try again.")
                    : CapabilityResult.Ok("\"done\"")));
            var retry = new RetryOncePolicy();
            var runtime = new CapabilityRuntime(retryPolicy: retry);
            runtime.RegisterProvider(provider);

            CapabilityResult result = await runtime.InvokeAsync(TestData.Request("read"), default);

            Assert.True(result.Success);
            Assert.Equal(2, calls);
            Assert.Equal(1, retry.DecisionCount);
        }

        [Fact]
        public async Task NoPolicyMeansNoAutomaticRetryEvenForReadOnlyUnknownOutcome()
        {
            var provider = new StubCapabilityProvider(
                new[] { TestData.Descriptor("read") },
                (_, __) => Task.FromResult(CapabilityResult.Unknown("transport_lost", "Unknown.")));
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);

            CapabilityResult result = await runtime.InvokeAsync(TestData.Request("read"), default);

            Assert.False(result.Success);
            Assert.Equal(CapabilityOutcome.Unknown, result.Outcome);
            Assert.Equal(1, provider.InvocationCount);
        }

        [Theory]
        [InlineData(CapabilityEffect.StateMutation)]
        [InlineData(CapabilityEffect.ExternalSideEffect)]
        public async Task MutationWithoutIdempotencyKeyIsNeverRetriedByStrictGate(CapabilityEffect effect)
        {
            var provider = new StubCapabilityProvider(
                new[] { TestData.Descriptor("mutate", effect) },
                (_, __) => Task.FromResult(CapabilityResult.Unknown("transport_lost", "Unknown.")));
            var retry = new RetryOncePolicy();
            var runtime = new CapabilityRuntime(retryPolicy: retry);
            runtime.RegisterProvider(provider);

            CapabilityResult result = await runtime.InvokeAsync(TestData.Request("mutate"), default);

            Assert.Equal(CapabilityOutcome.Unknown, result.Outcome);
            Assert.Equal(1, provider.InvocationCount);
            Assert.Equal(0, retry.DecisionCount);
        }

        [Fact]
        public async Task UnknownMutationIsNotRetriedByIdempotencyKeyAlone()
        {
            int calls = 0;
            var observedKeys = new List<string>();
            var provider = new StubCapabilityProvider(
                new[] { TestData.Descriptor("mutate", CapabilityEffect.StateMutation) },
                (request, _) =>
                {
                    observedKeys.Add(request.IdempotencyKey);
                    return Task.FromResult(++calls == 1
                        ? CapabilityResult.Unknown("transport_lost", "Unknown.")
                        : CapabilityResult.Ok("\"committed\""));
                });
            var runtime = new CapabilityRuntime(retryPolicy: new RetryOncePolicy());
            runtime.RegisterProvider(provider);
            CapabilityRequest request = TestData.Request("mutate");
            request.IdempotencyKey = "operation-123";

            CapabilityResult result = await runtime.InvokeAsync(request, default);

            Assert.Equal(CapabilityOutcome.Unknown, result.Outcome);
            Assert.Equal(1, calls);
            Assert.Equal(new[] { "operation-123" }, observedKeys);
        }

        [Fact]
        public async Task RuntimeTimeoutHasUnknownOutcomeAndDoesNotClaimProviderCancellation()
        {
            var provider = new StubCapabilityProvider(
                new[] { TestData.Descriptor("slow") },
                async (_, __) =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(5));
                    return CapabilityResult.Ok();
                });
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);

            CapabilityResult result = await runtime.InvokeAsync(
                TestData.Request("slow", timeoutMilliseconds: 50), default);

            Assert.False(result.Success);
            Assert.Equal(CapabilityErrorCodes.Timeout, result.ErrorCode);
            Assert.Equal(CapabilityOutcome.Unknown, result.Outcome);
            Assert.Contains("requested cancellation", result.ErrorMessage);
            Assert.Contains("may still be running", result.ErrorMessage);
            Assert.DoesNotContain("provider canceled", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("provider cancelled", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        }

        private sealed class RetryOncePolicy : ICapabilityRetryPolicy
        {
            internal int DecisionCount { get; private set; }

            public TimeSpan? GetRetryDelay(
                CapabilityDescriptor descriptor,
                CapabilityRequest request,
                CapabilityResult result,
                int completedAttempts)
            {
                DecisionCount++;
                return completedAttempts == 1 ? (TimeSpan?)TimeSpan.Zero : null;
            }
        }
    }
}
