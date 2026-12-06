using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using AIIA.Core.Connectivity;
using Xunit;

namespace AIIA.Core.Tests
{
    public sealed class RemoteCapabilityDiscoveryTests
    {
        [Fact]
        public async Task ClockDrivenTtlControlsStalenessAndRefreshIfStaleWithoutDroppingCache()
        {
            var clock = new FakeClock(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
            var connection = new StubRemoteCapabilityConnection(
                _ => Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(
                    new[] { TestData.Descriptor("remote.read") }));
            var provider = new RemoteCapabilityProvider(connection, TimeSpan.FromMinutes(1), clock);

            Assert.True(provider.IsDiscoveryStale);
            await provider.RefreshAsync(default);
            Assert.False(provider.IsDiscoveryStale);
            Assert.Equal(clock.UtcNow, provider.LastSuccessfulRefreshUtc);
            Assert.Equal(1, provider.DiscoveryGeneration);
            Assert.Equal(1, provider.AppliedDiscoveryGeneration);

            await provider.RefreshIfStaleAsync(default);
            Assert.Equal(1, connection.DiscoveryCount);
            clock.UtcNow = clock.UtcNow.AddMinutes(1);
            Assert.True(provider.IsDiscoveryStale);
            Assert.Single(provider.GetCapabilities());

            await provider.RefreshIfStaleAsync(default);
            Assert.Equal(2, connection.DiscoveryCount);
            Assert.False(provider.IsDiscoveryStale);
        }

        [Fact]
        public async Task SlowOldDiscoveryResponseCannotOverwriteNewerGenerationOrTimestamp()
        {
            var clock = new FakeClock(DateTimeOffset.UtcNow);
            var firstResponse = new TaskCompletionSource<IReadOnlyList<CapabilityDescriptor>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var secondResponse = new TaskCompletionSource<IReadOnlyList<CapabilityDescriptor>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            var connection = new StubRemoteCapabilityConnection(
                _ => ++calls == 1 ? firstResponse.Task : secondResponse.Task);
            var provider = new RemoteCapabilityProvider(connection, TimeSpan.FromMinutes(5), clock);

            Task firstRefresh = provider.RefreshAsync(default);
            Task secondRefresh = provider.RefreshAsync(default);
            clock.UtcNow = clock.UtcNow.AddSeconds(10);
            secondResponse.SetResult(new[] { TestData.Descriptor("new") });
            await secondRefresh;
            DateTimeOffset? newTimestamp = provider.LastSuccessfulRefreshUtc;

            clock.UtcNow = clock.UtcNow.AddSeconds(10);
            firstResponse.SetResult(new[] { TestData.Descriptor("old") });
            await firstRefresh;

            Assert.Equal("new", Assert.Single(provider.GetCapabilities()).Id);
            Assert.Equal(2, provider.DiscoveryGeneration);
            Assert.Equal(2, provider.AppliedDiscoveryGeneration);
            Assert.Equal(newTimestamp, provider.LastSuccessfulRefreshUtc);
            Assert.True(provider.LastRefreshSucceeded);
        }

        [Fact]
        public async Task LatestDiscoveryFailureDoesNotDiscardLastGoodSnapshot()
        {
            int calls = 0;
            var connection = new StubRemoteCapabilityConnection(_ =>
            {
                if (++calls == 1)
                {
                    return Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(
                        new[] { TestData.Descriptor("last-known-good") });
                }
                throw new InvalidOperationException("Discovery unavailable.");
            });
            var provider = new RemoteCapabilityProvider(connection);
            await provider.RefreshAsync(default);

            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => provider.RefreshAsync(default));

            Assert.Equal("Discovery unavailable.", error.Message);
            Assert.Equal("last-known-good", Assert.Single(provider.GetCapabilities()).Id);
            Assert.Equal(2, provider.DiscoveryGeneration);
            Assert.Equal(1, provider.AppliedDiscoveryGeneration);
            Assert.False(provider.LastRefreshSucceeded);
            Assert.True(provider.IsDiscoveryStale);
        }

        [Fact]
        public async Task ResolverAndAmbientContextAreInjectableAndInvocationUsesRequestContext()
        {
            var ambient = TestData.Context();
            var contextProvider = new FakeContextProvider(ambient);
            var discoveryConnection = new StubRemoteCapabilityConnection(
                _ => Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(Array.Empty<CapabilityDescriptor>()));
            var invocationConnection = new StubRemoteCapabilityConnection(
                _ => Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(Array.Empty<CapabilityDescriptor>()),
                (_, __) => Task.FromResult(CapabilityResult.Ok("\"resolved\"")));
            var resolver = new FakeResolver(discoveryConnection, invocationConnection);
            var provider = new RemoteCapabilityProvider(resolver, null, contextProvider: contextProvider);

            await provider.RefreshAsync(default);
            CapabilityRequest request = TestData.Request("remote");
            CapabilityResult result = await provider.InvokeAsync(request, default);

            Assert.Same(ambient, resolver.Contexts[0]);
            Assert.Same(request.Context, resolver.Contexts[1]);
            Assert.Equal("\"resolved\"", result.OutputJson);
            Assert.Same(request, invocationConnection.LastRequest);
        }

        [Fact]
        public async Task SharedConnectionSeparatesPrincipalSnapshotsAndRuntimeInvocationUsesSameScope()
        {
            int discoveries = 0;
            var connection = new StubRemoteCapabilityConnection(
                _ => Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(new[]
                {
                    TestData.Descriptor(++discoveries == 1 ? "alice.effect" : "bob.effect")
                }));
            var resolver = new SharedConnectionResolver(connection);
            var ambient = new MutableContextProvider();
            var provider = new RemoteCapabilityProvider(resolver, null, contextProvider: ambient);
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider, "edge");
            CapabilityCallContext alice = ScopedContext("alice", CapabilityOrigin.Mcp);
            CapabilityCallContext bob = ScopedContext("bob", CapabilityOrigin.Mcp);

            ambient.Context = alice;
            await provider.RefreshAsync(default);
            ambient.Context = bob;
            await provider.RefreshAsync(default);

            Assert.Equal(
                "alice.effect",
                Assert.Single(provider.GetCapabilities(ScopedContext("alice", CapabilityOrigin.Mcp))).Id);
            Assert.Equal(
                "bob.effect",
                Assert.Single(provider.GetCapabilities(ScopedContext("bob", CapabilityOrigin.Mcp))).Id);
            Assert.Equal("alice.effect", Assert.Single(runtime.ListCapabilities(alice)).Id);
            Assert.Empty(provider.GetCapabilities(ScopedContext("charlie", CapabilityOrigin.Mcp)));
            Assert.Equal(2, provider.CachedDiscoveryScopeCount);

            CapabilityResult crossPrincipal = await runtime.InvokeAsync(
                TestData.Request("alice.effect", "edge", bob), default);
            Assert.Equal(CapabilityErrorCodes.NotFound, crossPrincipal.ErrorCode);

            CapabilityResult allowed = await runtime.InvokeAsync(
                TestData.Request("alice.effect", "edge", alice), default);
            Assert.True(allowed.Success);
            Assert.Equal(alice.PrincipalId, connection.LastRequest.Context.PrincipalId);
            Assert.Equal(alice.Origin, connection.LastRequest.Context.Origin);
            Assert.Equal(2, connection.DiscoveryCount);
        }

        [Fact]
        public async Task RuntimeUsesTheConnectionWhoseDescriptorWasAuthorized()
        {
            var caller = ScopedContext("alice", CapabilityOrigin.Mcp);
            caller.AllowStateMutation = false;
            var discovered = new CapabilityDescriptor { Id = "operation", Effect = CapabilityEffect.ReadOnly };
            var trusted = new StubRemoteCapabilityConnection(
                _ => Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(new[] { discovered }));
            var different = new StubRemoteCapabilityConnection(
                _ => Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(Array.Empty<CapabilityDescriptor>()));
            var provider = new RemoteCapabilityProvider(new FakeResolver(trusted, trusted, different), null);
            await provider.RefreshAsync(caller, default);
            discovered.Effect = CapabilityEffect.StateMutation;
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider, "edge");

            Assert.True((await runtime.InvokeAsync(TestData.Request("operation", "edge", caller), default)).Success);
            Assert.NotNull(trusted.LastRequest);
            Assert.Null(different.LastRequest);
        }

        [Fact]
        public async Task SamePrincipalWithDifferentExecutionOriginHasAnIndependentScope()
        {
            int discoveries = 0;
            var connection = new StubRemoteCapabilityConnection(
                _ => Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(new[]
                {
                    TestData.Descriptor("origin-" + ++discoveries)
                }));
            var ambient = new MutableContextProvider();
            var provider = new RemoteCapabilityProvider(
                new SharedConnectionResolver(connection), null, contextProvider: ambient);

            ambient.Context = ScopedContext("same-principal", CapabilityOrigin.Mcp);
            await provider.RefreshAsync(default);
            ambient.Context = ScopedContext("same-principal", CapabilityOrigin.A2A);
            await provider.RefreshAsync(default);

            Assert.Equal(
                "origin-1",
                Assert.Single(provider.GetCapabilities(
                    ScopedContext("same-principal", CapabilityOrigin.Mcp))).Id);
            Assert.Equal(
                "origin-2",
                Assert.Single(provider.GetCapabilities(
                    ScopedContext("same-principal", CapabilityOrigin.A2A))).Id);
            Assert.Equal(2, provider.CachedDiscoveryScopeCount);
        }

        [Fact]
        public async Task DiscoveryScopeCacheIsBoundedAndEvictionDoesNotFallBackToAnotherPrincipal()
        {
            var connection = new StubRemoteCapabilityConnection(
                _ => Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(
                    new[] { TestData.Descriptor("scoped") }));
            var ambient = new MutableContextProvider();
            var provider = new RemoteCapabilityProvider(
                new SharedConnectionResolver(connection), null, contextProvider: ambient);

            for (int i = 0; i < 70; i++)
            {
                ambient.Context = ScopedContext("principal-" + i, CapabilityOrigin.Mcp);
                await provider.RefreshAsync(default);
            }

            Assert.Equal(64, provider.CachedDiscoveryScopeCount);
            Assert.Empty(provider.GetCapabilities(ScopedContext("principal-0", CapabilityOrigin.Mcp)));
            Assert.Single(provider.GetCapabilities(ScopedContext("principal-69", CapabilityOrigin.Mcp)));
            Assert.Equal(64, provider.CachedDiscoveryScopeCount);
        }

        [Fact]
        public async Task FixedConnectionAllScopesSnapshotRemainsSharedWithLegacyDefaultRefresh()
        {
            var connection = new StubRemoteCapabilityConnection(
                _ => Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(
                    new[] { TestData.Descriptor("fixed") }));
            var provider = new RemoteCapabilityProvider(connection);

            await provider.RefreshAsync(default);
            await provider.RefreshIfStaleAsync(default);

            Assert.Single(provider.GetCapabilities(ScopedContext("alice", CapabilityOrigin.Mcp)));
            Assert.Single(provider.GetCapabilities(ScopedContext("bob", CapabilityOrigin.A2A)));
            Assert.Equal(1, connection.DiscoveryCount);
            Assert.Equal(1, provider.DiscoveryGeneration);
            Assert.Equal(1, provider.AppliedDiscoveryGeneration);
        }

        private static CapabilityCallContext ScopedContext(string principalId, CapabilityOrigin origin)
        {
            return new CapabilityCallContext
            {
                PrincipalId = principalId,
                Origin = origin,
                IsAuthenticated = true,
                AllowStateMutation = true,
                AllowExternalSideEffects = true
            };
        }

        private sealed class MutableContextProvider : IRemoteCapabilityContextProvider
        {
            internal CapabilityCallContext Context { get; set; }
            public CapabilityCallContext GetContext() => Context;
        }

        private sealed class SharedConnectionResolver : IRemoteCapabilityConnectionResolver
        {
            private readonly IRemoteCapabilityConnection _connection;

            internal SharedConnectionResolver(IRemoteCapabilityConnection connection)
            {
                _connection = connection;
            }

            public IRemoteCapabilityConnection Resolve(CapabilityCallContext context) => _connection;
        }

        private sealed class FakeClock : IRemoteCapabilityClock
        {
            internal FakeClock(DateTimeOffset utcNow) { UtcNow = utcNow; }
            public DateTimeOffset UtcNow { get; set; }
        }

        private sealed class FakeContextProvider : IRemoteCapabilityContextProvider
        {
            private readonly CapabilityCallContext _context;
            internal FakeContextProvider(CapabilityCallContext context) { _context = context; }
            public CapabilityCallContext GetContext() => _context;
        }

        private sealed class FakeResolver : IRemoteCapabilityConnectionResolver
        {
            private readonly Queue<IRemoteCapabilityConnection> _connections;
            internal List<CapabilityCallContext> Contexts { get; }
                = new List<CapabilityCallContext>();

            internal FakeResolver(params IRemoteCapabilityConnection[] connections)
            {
                _connections = new Queue<IRemoteCapabilityConnection>(connections);
            }

            public IRemoteCapabilityConnection Resolve(CapabilityCallContext context)
            {
                Contexts.Add(context);
                return _connections.Dequeue();
            }
        }
    }
}
