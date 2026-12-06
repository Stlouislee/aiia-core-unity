using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace LiveLink.Unity.Tests
{
    internal static class EditorDispatcherTestPump
    {
        private static readonly System.Reflection.MethodInfo Update = typeof(MainThreadDispatcher)
            .GetMethod("Update", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        internal static void Start()
        {
            MainThreadDispatcher.Initialize();
            UnityEditor.EditorApplication.update += Tick;
        }

        internal static void Stop()
        {
            UnityEditor.EditorApplication.update -= Tick;
            MainThreadDispatcher.ClearQueue();
        }

        private static void Tick() => Update.Invoke(MainThreadDispatcher.Instance, null);
    }

    public sealed class MainThreadDispatcherTests
    {
        [Test]
        public void ExecuteAsync_WhenCancelledBeforeFrame_CompletesWaiter()
        {
            MainThreadDispatcher.Initialize();
            MainThreadDispatcher.ClearQueue();
            MainThreadDispatcher.MaxPendingOperations = 16;
            using (var cts = new CancellationTokenSource())
            {
                var task = MainThreadDispatcher.ExecuteAsync(() => 42, cts.Token);
                cts.Cancel();
                MainThreadDispatcher.ClearQueue();
                Assert.IsTrue(task.IsCanceled);
            }
        }

        [Test]
        public void Destroy_CancelsAlreadyRunningAwaitableWork()
        {
            MainThreadDispatcher.Initialize();
            var dispatcher = MainThreadDispatcher.Instance;
            var update = typeof(MainThreadDispatcher).GetMethod("Update",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<int> pending = MainThreadDispatcher.ExecuteAsync(async token =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
                return 42;
            });
            update.Invoke(dispatcher, null);
            Assert.IsTrue(started.Task.IsCompleted);
            UnityEngine.Object.DestroyImmediate(dispatcher.gameObject);
            typeof(MainThreadDispatcher).GetMethod("OnDestroy",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(dispatcher, null);
            Assert.IsTrue(pending.IsCanceled);
            MainThreadDispatcher.Initialize();
        }

        [Test]
        public void SubsystemReset_RejectsLateWorkUntilInitialize()
        {
            MainThreadDispatcher.Initialize();
            typeof(MainThreadDispatcher).GetMethod("ResetStaticRuntimeState",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                .Invoke(null, null);
            bool staleWorkRan = false;
            MainThreadDispatcher.Enqueue(() => staleWorkRan = true);

            MainThreadDispatcher.Initialize();
            var fresh = MainThreadDispatcher.ExecuteAsync(() => 42);
            typeof(MainThreadDispatcher).GetMethod("Update",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(MainThreadDispatcher.Instance, null);
            Assert.IsFalse(staleWorkRan);
            Assert.IsTrue(fresh.IsCompletedSuccessfully);
        }

        [Test]
        public void Queue_IsBounded()
        {
            MainThreadDispatcher.Initialize();
            MainThreadDispatcher.ClearQueue();
            MainThreadDispatcher.MaxPendingOperations = 1;
            var pending = MainThreadDispatcher.ExecuteAsync(() => 1);
            Assert.Throws<InvalidOperationException>(() => MainThreadDispatcher.ExecuteAsync(() => 2));
            MainThreadDispatcher.ClearQueue();
            Assert.IsTrue(pending.IsCanceled);
            MainThreadDispatcher.MaxPendingOperations = 1024;
        }
    }
}
