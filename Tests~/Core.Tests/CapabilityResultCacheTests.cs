using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using Xunit;

namespace AIIA.Core.Tests;

public sealed class CapabilityResultCacheTests
{
    [Fact]
    public async Task OnlySameIdempotencyKeyAndIsolationScopeReusesReadSuccess()
    {
        var provider = new CountingProvider();
        var runtime = CreateRuntime(provider);
        var request = Request("key-1");

        Assert.True((await runtime.InvokeAsync(request, default)).Success);
        Assert.True((await runtime.InvokeAsync(request, default)).Success);
        Assert.Equal(1, provider.Count);

        request.Context.PrincipalId = "another-principal";
        await runtime.InvokeAsync(request, default);
        request.Context.PrincipalId = "first";
        request.ArgumentsJson = "{\"changed\":true}";
        await runtime.InvokeAsync(request, default);
        request.ArgumentsJson = "{}";
        request.IdempotencyKey = "different-key";
        await runtime.InvokeAsync(request, default);
        request.IdempotencyKey = null;
        await runtime.InvokeAsync(request, default);

        Assert.Equal(5, provider.Count);
    }

    [Fact]
    public async Task CacheSeparatesStructuredIdentityAndProviderReplacement()
    {
        var provider = new CountingProvider();
        var runtime = CreateRuntime(provider);
        var first = Request("b/c");
        first.Context.PrincipalId = "a";
        var second = Request("c");
        second.Context.PrincipalId = "a/b";
        Assert.Equal("1", (await runtime.InvokeAsync(first, default)).OutputJson);
        Assert.Equal("2", (await runtime.InvokeAsync(second, default)).OutputJson);

        second.Context.SessionId = "new-session";
        Assert.Equal("3", (await runtime.InvokeAsync(second, default)).OutputJson);
        Assert.True(runtime.UnregisterProvider("local"));
        var replacement = new CountingProvider();
        runtime.RegisterProvider(replacement);
        Assert.Equal("1", (await runtime.InvokeAsync(second, default)).OutputJson);
    }

    [Fact]
    public async Task MutationAndFailedResultsAreNeverCached()
    {
        var provider = new CountingProvider();
        provider.Effect = CapabilityEffect.StateMutation;
        var runtime = CreateRuntime(provider);
        var request = Request("mutation-key");
        request.Context.AllowStateMutation = true;

        Assert.False((await runtime.InvokeAsync(request, default)).Success);
        Assert.False((await runtime.InvokeAsync(request, default)).Success);
        Assert.Equal(2, provider.Count);
        Assert.Equal(0, provider.Cache.Count);
    }

    [Fact]
    public void TtlExpiryAndBoundedLruEvictionAreDeterministic()
    {
        var now = DateTimeOffset.UtcNow;
        var cache = new CapabilityResultCache(1, TimeSpan.FromSeconds(1), () => now);
        var descriptor = new CapabilityDescriptor { Id = "read", Effect = CapabilityEffect.ReadOnly };
        var first = Request("first");
        var second = Request("second");

        cache.Store("device", descriptor, first, CapabilityResult.Ok("first"));
        Assert.Equal(1, cache.Count);
        cache.Store("device", descriptor, second, CapabilityResult.Ok("second"));
        Assert.Equal(1, cache.Count);
        Assert.False(cache.TryGet("device", descriptor, first, out _));
        Assert.True(cache.TryGet("device", descriptor, second, out var result));
        Assert.Equal("second", result.OutputJson);

        now += TimeSpan.FromSeconds(2);
        Assert.False(cache.TryGet("device", descriptor, second, out _));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void ParameterValidationIsFailClosed()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CapabilityResultCache(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CapabilityResultCache(1, TimeSpan.Zero));
    }

    private static CapabilityRuntime CreateRuntime(CountingProvider provider)
    {
        var cache = new CapabilityResultCache(8, TimeSpan.FromMinutes(1));
        provider.Cache = cache;
        var runtime = new CapabilityRuntime(resultCache: cache);
        runtime.RegisterProvider(provider);
        return runtime;
    }

    private static CapabilityRequest Request(string key)
    {
        return new CapabilityRequest
        {
            Id = "read",
            IdempotencyKey = key,
            ArgumentsJson = "{}",
            Context = new CapabilityCallContext
            {
                Origin = CapabilityOrigin.Remote,
                PrincipalId = "first",
                AllowStateMutation = true,
                AllowExternalSideEffects = true
            }
        };
    }

    private sealed class CountingProvider : ICapabilityProvider
    {
        public int Count { get; set; }
        public CapabilityResultCache Cache { get; set; }
        public CapabilityEffect Effect { get; set; } = CapabilityEffect.ReadOnly;

        public IReadOnlyList<CapabilityDescriptor> GetCapabilities()
        {
            return new[] { new CapabilityDescriptor { Id = "read", Effect = Effect } };
        }

        public Task<CapabilityResult> InvokeAsync(CapabilityRequest request, CancellationToken cancellationToken)
        {
            Count++;
            return Task.FromResult(Effect == CapabilityEffect.ReadOnly
                ? CapabilityResult.Ok(Count.ToString())
                : CapabilityResult.Error("unavailable", "not cached"));
        }
    }
}
