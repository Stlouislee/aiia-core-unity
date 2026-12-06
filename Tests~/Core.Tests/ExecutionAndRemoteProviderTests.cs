using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using AIIA.Core.Connectivity;
using AIIA.Core.Execution;
using Xunit;

namespace AIIA.Core.Tests
{
    public sealed class DirectExecutionSchedulerTests
    {
        [Fact]
        public async Task ExecuteAsync_SynchronousOperationReturnsItsValue()
        {
            IExecutionScheduler scheduler = new DirectExecutionScheduler();

            int result = await scheduler.ExecuteAsync(() => 42, default);

            Assert.Equal(42, result);
        }

        [Fact]
        public async Task ExecuteAsync_AsynchronousOperationUsesAndReturnsSuppliedOperation()
        {
            var scheduler = new DirectExecutionScheduler();
            CancellationToken observedToken = default;
            using (var caller = new CancellationTokenSource())
            {
                string result = await scheduler.ExecuteAsync<string>(async token =>
                {
                    observedToken = token;
                    await Task.Yield();
                    return "done";
                }, caller.Token);

                Assert.Equal("done", result);
                Assert.Equal(caller.Token, observedToken);
            }
        }

        [Fact]
        public async Task ExecuteAsync_PreCancelledTokenDoesNotRunEitherOperation()
        {
            var scheduler = new DirectExecutionScheduler();
            using (var caller = new CancellationTokenSource())
            {
                caller.Cancel();
                bool ran = false;

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scheduler.ExecuteAsync(
                    () =>
                    {
                        ran = true;
                        return 1;
                    }, caller.Token));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scheduler.ExecuteAsync(
                    _ =>
                    {
                        ran = true;
                        return Task.FromResult(1);
                    }, caller.Token));

                Assert.False(ran);
            }
        }

        [Fact]
        public async Task ExecuteAsync_NullOperationsThrowArgumentNullException()
        {
            var scheduler = new DirectExecutionScheduler();

            await Assert.ThrowsAsync<ArgumentNullException>(
                () => scheduler.ExecuteAsync((Func<int>)null, default));
            await Assert.ThrowsAsync<ArgumentNullException>(() => scheduler.ExecuteAsync(
                (Func<CancellationToken, Task<int>>)null, default));
        }
    }

    public sealed class RemoteCapabilityProviderTests
    {
        [Fact]
        public void Constructor_RequiresConnection()
        {
            Assert.Throws<ArgumentNullException>(() => new RemoteCapabilityProvider(null));
        }

        [Fact]
        public async Task Discovery_IsExplicitlyRefreshedAndCachedWithoutBlockingGetCapabilities()
        {
            CancellationToken observedToken = default;
            IReadOnlyList<CapabilityDescriptor> discovered = new[]
            {
                TestData.Descriptor("remote.operation", providerId: "remote-transport")
            };
            var connection = new StubRemoteCapabilityConnection(token =>
            {
                observedToken = token;
                return Task.FromResult(discovered);
            });
            var provider = new RemoteCapabilityProvider(connection);

            Assert.Empty(provider.GetCapabilities());
            using (var caller = new CancellationTokenSource())
            {
                await provider.RefreshAsync(caller.Token);
                IReadOnlyList<CapabilityDescriptor> firstRead = provider.GetCapabilities();
                IReadOnlyList<CapabilityDescriptor> secondRead = provider.GetCapabilities();

                Assert.Equal(discovered[0].Id, Assert.Single(firstRead).Id);
                Assert.Equal(discovered[0].Id, Assert.Single(secondRead).Id);
                firstRead[0].Id = "mutated-by-caller";
                Assert.Equal(discovered[0].Id, Assert.Single(provider.GetCapabilities()).Id);
                Assert.Equal(1, connection.DiscoveryCount);
                Assert.Equal(caller.Token, observedToken);
            }
        }

        [Fact]
        public async Task RefreshAsync_NullDiscoveryResultIsCachedAsEmptyList()
        {
            var connection = new StubRemoteCapabilityConnection(
                _ => Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(null));
            var provider = new RemoteCapabilityProvider(connection);

            await provider.RefreshAsync(default);

            Assert.Empty(provider.GetCapabilities());
            Assert.NotNull(provider.GetCapabilities());
        }

        [Fact]
        public async Task RefreshAsync_ReplacesPreviouslyCachedDescriptors()
        {
            int refresh = 0;
            var connection = new StubRemoteCapabilityConnection(_ =>
            {
                refresh++;
                IReadOnlyList<CapabilityDescriptor> result = new[]
                {
                    TestData.Descriptor("generation-" + refresh)
                };
                return Task.FromResult(result);
            });
            var provider = new RemoteCapabilityProvider(connection);

            await provider.RefreshAsync(default);
            await provider.RefreshAsync(default);

            CapabilityDescriptor descriptor = Assert.Single(provider.GetCapabilities());
            Assert.Equal("generation-2", descriptor.Id);
        }

        [Fact]
        public async Task InvokeAsync_ForwardsOriginalRequestAndCancellationTokenAndResult()
        {
            CapabilityResult expected = CapabilityResult.Ok("{\"remote\":true}");
            var connection = new StubRemoteCapabilityConnection(
                _ => Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(Array.Empty<CapabilityDescriptor>()),
                (request, token) => Task.FromResult(expected));
            var provider = new RemoteCapabilityProvider(connection);
            CapabilityRequest request = TestData.Request("remote.operation", "aiia://edge/remote/operation");
            using (var caller = new CancellationTokenSource())
            {
                CapabilityResult result = await provider.InvokeAsync(request, caller.Token);

                Assert.Same(expected, result);
                Assert.Same(request, connection.LastRequest);
                Assert.Equal(caller.Token, connection.LastCancellationToken);
            }
        }

        [Fact]
        public async Task Provider_IntegratesWithRuntimeAsRemoteDevice()
        {
            var connection = new StubRemoteCapabilityConnection(
                _ => Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(new[]
                {
                    TestData.Descriptor("scene.read", deviceId: "wrong-from-wire", providerId: "remote-transport")
                }),
                (_, __) => Task.FromResult(CapabilityResult.Ok("\"remote-scene\"")));
            var provider = new RemoteCapabilityProvider(connection);
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider, "edge");

            await provider.RefreshAsync(default);
            CapabilityDescriptor descriptor = Assert.Single(runtime.ListCapabilities(TestData.Context()));
            CapabilityResult result = await runtime.InvokeAsync(
                TestData.Request("unused", "aiia://edge/scene/read"), default);

            Assert.Equal("edge", descriptor.DeviceId);
            Assert.Equal("remote-transport", descriptor.ProviderId);
            Assert.True(result.Success);
            Assert.Equal("\"remote-scene\"", result.OutputJson);
            Assert.Equal("scene.read", connection.LastRequest.Id);
        }
    }
}
