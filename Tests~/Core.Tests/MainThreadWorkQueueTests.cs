using System;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using Xunit;

namespace AIIA.Core.Tests
{
    public sealed class MainThreadWorkQueueTests
    {
        [Fact]
        public async Task AsyncNormalAndExceptionCompletionReleaseRunningSlotAndLinkedLifetime()
        {
            using (var queue = new MainThreadWorkQueue())
            {
                var normalGate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                var exceptionalGate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<int> normal = queue.ExecuteAsync(_ => normalGate.Task, default);
                Task<int> exceptional = queue.ExecuteAsync(_ => exceptionalGate.Task, default);

                Assert.Equal(2, queue.QueuedCount);
                Assert.Equal(2, queue.ActiveLifetimeCount);
                Assert.True(queue.TryStartNext());
                Assert.True(queue.TryStartNext());
                Assert.Equal(0, queue.QueuedCount);
                Assert.Equal(2, queue.RunningCount);

                normalGate.SetResult(42);
                exceptionalGate.SetException(new InvalidOperationException("expected failure"));
                Assert.Equal(42, await WithTimeout(normal));
                InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => WithTimeout(exceptional));
                Assert.Equal("expected failure", exception.Message);
                Assert.Equal(0, queue.RunningCount);
                Assert.Equal(0, queue.QueuedCount);
                Assert.Equal(0, queue.ActiveLifetimeCount);
            }
        }

        [Fact]
        public async Task MaxRunningStartsOnlyAvailableSlotAndContinuesOnNextPump()
        {
            using (var queue = new MainThreadWorkQueue())
            {
                queue.MaxRunningOperations = 1;
                var firstGate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                var secondGate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<int> first = queue.ExecuteAsync(_ => firstGate.Task, default);
                Task<int> second = queue.ExecuteAsync(_ => secondGate.Task, default);

                Assert.True(queue.TryStartNext());
                Assert.Equal(1, queue.RunningCount);
                Assert.Equal(1, queue.QueuedCount);
                Assert.False(queue.TryStartNext());
                Assert.False(second.IsCompleted);

                firstGate.SetResult(1);
                Assert.Equal(1, await WithTimeout(first));
                Assert.Equal(0, queue.RunningCount);
                Assert.Equal(1, queue.QueuedCount);

                Assert.True(queue.TryStartNext());
                secondGate.SetResult(2);
                Assert.Equal(2, await WithTimeout(second));
                Assert.Equal(0, queue.RunningCount);
                Assert.Equal(0, queue.QueuedCount);
                Assert.Equal(0, queue.ActiveLifetimeCount);
            }
        }

        [Fact]
        public async Task QueueCapacityRejectionReleasesRejectedLifetimeWithoutDisturbingCounts()
        {
            using (var queue = new MainThreadWorkQueue())
            {
                queue.MaxQueuedOperations = 1;
                var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<int> accepted = queue.ExecuteAsync(_ => gate.Task, default);

                InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
                    () => { _ = queue.ExecuteAsync(() => 99, default); });
                Assert.Contains("full or shutting down", exception.Message);
                Assert.Equal(1, queue.QueuedCount);
                Assert.Equal(0, queue.RunningCount);
                Assert.Equal(1, queue.ActiveLifetimeCount);

                Assert.True(queue.TryStartNext());
                gate.SetResult(7);
                Assert.Equal(7, await WithTimeout(accepted));
                Assert.Equal(0, queue.ActiveLifetimeCount);
            }
        }

        [Fact]
        public async Task PreCancelledOperationNeverRunsOrOccupiesQueue()
        {
            using (var queue = new MainThreadWorkQueue())
            using (var caller = new CancellationTokenSource())
            {
                caller.Cancel();
                bool ran = false;
                Task<int> canceled = queue.ExecuteAsync(() =>
                {
                    ran = true;
                    return 1;
                }, caller.Token);

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WithTimeout(canceled));
                Assert.False(queue.TryStartNext());
                Assert.False(ran);
                Assert.Equal(0, queue.QueuedCount);
                Assert.Equal(0, queue.RunningCount);
                Assert.Equal(0, queue.ActiveLifetimeCount);
            }
        }

        [Fact]
        public async Task ClearQueueCancelsOnlyQueuedWorkAndReleasesItsLifetime()
        {
            using (var queue = new MainThreadWorkQueue())
            {
                queue.MaxRunningOperations = 1;
                var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<int> running = queue.ExecuteAsync(_ => gate.Task, default);
                Task<int> queued = queue.ExecuteAsync(() => 2, default);
                Assert.True(queue.TryStartNext());

                queue.ClearQueue();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WithTimeout(queued));
                Assert.False(running.IsCompleted);
                Assert.Equal(1, queue.RunningCount);
                Assert.Equal(0, queue.QueuedCount);
                Assert.Equal(1, queue.ActiveLifetimeCount);

                gate.SetResult(1);
                Assert.Equal(1, await WithTimeout(running));
                Assert.Equal(0, queue.ActiveLifetimeCount);
            }
        }

        [Fact]
        public async Task DisposeCancelsRunningAndQueuedWorkAndRejectsNewWork()
        {
            var queue = new MainThreadWorkQueue
            {
                MaxRunningOperations = 1
            };
            var ignoredByProvider = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<int> running = queue.ExecuteAsync(_ => ignoredByProvider.Task, default);
            Task<int> queued = queue.ExecuteAsync(() => 2, default);
            Assert.True(queue.TryStartNext());

            queue.Dispose();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WithTimeout(running));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WithTimeout(queued));
            Assert.Equal(0, queue.RunningCount);
            Assert.Equal(0, queue.QueuedCount);
            Assert.Equal(0, queue.ActiveLifetimeCount);
            Assert.False(queue.IsAccepting);
            Assert.Throws<InvalidOperationException>(() => { _ = queue.ExecuteAsync(() => 3, default); });
            Assert.Equal(0, queue.ActiveLifetimeCount);

            // Late provider completion must not resurrect running state or dispose resources twice.
            ignoredByProvider.SetException(new InvalidOperationException("late provider fault"));
            ignoredByProvider.Task.Exception.ToString();
            queue.Dispose();
        }

        [Fact]
        public async Task ConstructionRacingDisposeEitherCancelsOrUsesStandardRejection()
        {
            for (int i = 0; i < 100; i++)
            {
                var queue = new MainThreadWorkQueue();
                Task<int> operation = null;
                InvalidOperationException rejection = null;
                Task producer = Task.Run(() =>
                {
                    try { operation = queue.ExecuteAsync(() => i, default); }
                    catch (InvalidOperationException exception) { rejection = exception; }
                });
                Task dispose = Task.Run(() => queue.Dispose());

                await WithTimeout(Task.WhenAll(producer, dispose));
                if (operation == null)
                {
                    Assert.NotNull(rejection);
                    Assert.Contains("full or shutting down", rejection.Message);
                }
                else
                {
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WithTimeout(operation));
                }
                Assert.Equal(0, queue.QueuedCount);
                Assert.Equal(0, queue.RunningCount);
                Assert.Equal(0, queue.ActiveLifetimeCount);
            }
        }

        [Fact]
        public async Task CancellationRacingWithStartAndDisposeCompletesWithoutDeadlock()
        {
            for (int i = 0; i < 100; i++)
            {
                var queue = new MainThreadWorkQueue();
                var caller = new CancellationTokenSource();
                var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var providerGate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<int> operation = queue.ExecuteAsync(async _ =>
                {
                    started.TrySetResult(true);
                    return await providerGate.Task.ConfigureAwait(false);
                }, caller.Token);

                Task pump = Task.Run(() => queue.TryStartNext());
                await WithTimeout(pump);
                await WithTimeout(started.Task);
                Task cancel = Task.Run(() => caller.Cancel());
                Task dispose = Task.Run(() => queue.Dispose());
                await WithTimeout(Task.WhenAll(cancel, dispose));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WithTimeout(operation));

                Assert.Equal(0, queue.RunningCount);
                Assert.Equal(0, queue.QueuedCount);
                Assert.Equal(0, queue.ActiveLifetimeCount);
                providerGate.SetResult(i);
                caller.Dispose();
            }
        }

        private static async Task<T> WithTimeout<T>(Task<T> task)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Same(task, completed);
            return await task;
        }

        private static async Task WithTimeout(Task task)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Same(task, completed);
            await task;
        }
    }
}
