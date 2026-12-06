using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using AIIA.Core.Execution;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace LiveLink
{
    /// <summary>
    /// Bounded, cancellable main-thread scheduler. Existing static enqueue APIs are retained
    /// as a compatibility facade over the portable queue used by capability invocation.
    /// </summary>
    public class MainThreadDispatcher : MonoBehaviour
    {
        private static readonly object RuntimeSync = new object();
        private static MainThreadDispatcher _instance;
        private static MainThreadWorkQueue _workQueue;
        private static int _mainThreadId;
        private static float _frameBudgetMilliseconds = 1.0f;
        private static int _maxOperationsPerFrame = 100;

        private static MainThreadWorkQueue WorkQueue
        {
            get
            {
                lock (RuntimeSync)
                {
                    if (_workQueue == null)
                        _workQueue = new MainThreadWorkQueue();
                    return _workQueue;
                }
            }
        }

        public static MainThreadDispatcher Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = FindExistingDispatcher();
                    if (_instance == null)
                    {
                        var go = new GameObject("[LiveLink] MainThreadDispatcher");
                        _instance = go.AddComponent<MainThreadDispatcher>();
                        if (Application.isPlaying) DontDestroyOnLoad(go);
                    }
                }
                return _instance;
            }
        }

        /// <summary>Maximum queued operations before a producer receives backpressure.</summary>
        public static int MaxPendingOperations
        {
            get => WorkQueue.MaxQueuedOperations;
            set => WorkQueue.MaxQueuedOperations = Mathf.Max(1, value);
        }

        /// <summary>
        /// Maximum started asynchronous operations. Lowering this does not cancel active work;
        /// queued work starts as capacity becomes available on subsequent Update calls.
        /// </summary>
        public static int MaxRunningOperations
        {
            get => WorkQueue.MaxRunningOperations;
            set => WorkQueue.MaxRunningOperations = Mathf.Max(1, value);
        }

        /// <summary>Best-effort time budget; one operation is always allowed to make progress.</summary>
        public static float FrameBudgetMilliseconds
        {
            get => _frameBudgetMilliseconds;
            set => _frameBudgetMilliseconds = Mathf.Clamp(value, 0.01f, 1000f);
        }

        public static int MaxOperationsPerFrame
        {
            get => _maxOperationsPerFrame;
            set => _maxOperationsPerFrame = Mathf.Max(1, value);
        }

        public static void Initialize()
        {
            if (_mainThreadId == 0)
                _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            lock (RuntimeSync)
            {
                // OnDestroy deliberately leaves a stopped queue to reject work until this restart.
                if (_workQueue == null || !_workQueue.IsAccepting)
                    _workQueue = new MainThreadWorkQueue();
            }
            _ = Instance;
        }

        /// <summary>
        /// Unity invokes this before scene loading when domain reload is disabled. Old operations
        /// retain their old queue/lifetime and are canceled independently of the new runtime state.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRuntimeState()
        {
            var stopped = new MainThreadWorkQueue();
            stopped.Dispose();
            MainThreadWorkQueue previous;
            lock (RuntimeSync)
            {
                previous = _workQueue;
                _workQueue = stopped;
                _instance = null;
                _mainThreadId = 0;
                _frameBudgetMilliseconds = 1.0f;
                _maxOperationsPerFrame = 100;
            }
            previous?.Dispose();
        }

        public static bool IsMainThread => Thread.CurrentThread.ManagedThreadId == _mainThreadId;

        private static MainThreadDispatcher FindExistingDispatcher()
        {
#if UNITY_2022_2_OR_NEWER
            return FindAnyObjectByType<MainThreadDispatcher>();
#else
            return FindObjectOfType<MainThreadDispatcher>();
#endif
        }

        public static void Enqueue(Action action)
        {
            if (action == null)
            {
                if (IsMainThread) Debug.LogWarning("[LiveLink] Attempted to enqueue null action.");
                return;
            }
            WorkQueue.TryEnqueue(action);
        }

        public static void EnqueueSafe(Action action, string errorContext = "MainThreadDispatcher")
        {
            if (action == null) return;
            Enqueue(() =>
            {
                try { action(); }
                catch (Exception ex)
                {
                    Debug.LogError($"[LiveLink] Error in {errorContext}: {ex.Message}\n{ex.StackTrace}");
                }
            });
        }

        public static Task<T> ExecuteAsync<T>(
            Func<T> operation,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return WorkQueue.ExecuteAsync(operation, cancellationToken);
        }

        public static Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> operation,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return WorkQueue.ExecuteAsync(operation, cancellationToken);
        }

        public static void LogSafe(string message)
        {
            if (IsMainThread) Debug.Log(message);
            else Enqueue(() => Debug.Log(message));
        }

        public static void LogWarningSafe(string message)
        {
            if (IsMainThread) Debug.LogWarning(message);
            else Enqueue(() => Debug.LogWarning(message));
        }

        public static void LogErrorSafe(string message)
        {
            if (IsMainThread) Debug.LogError(message);
            else Enqueue(() => Debug.LogError(message));
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            if (Application.isPlaying) DontDestroyOnLoad(gameObject);
        }

        private void Update()
        {
            MainThreadWorkQueue queue = WorkQueue;
            var stopwatch = Stopwatch.StartNew();
            int processedCount = 0;
            while (processedCount < MaxOperationsPerFrame && queue.TryStartNext())
            {
                processedCount++;
                if (stopwatch.Elapsed.TotalMilliseconds >= FrameBudgetMilliseconds)
                    break;
            }
        }

        private void OnDestroy()
        {
            MainThreadWorkQueue previous = null;
            lock (RuntimeSync)
            {
                if (_instance != this)
                    return;
                _instance = null;
                previous = _workQueue;
                // Keep the stopped queue so late producers reject until Initialize restarts runtime.
            }
            previous?.Dispose();
        }

        /// <summary>Cancels all pending awaitable operations and drops fire-and-forget actions.</summary>
        public static void ClearQueue()
        {
            WorkQueue.ClearQueue();
        }

        public static int PendingCount => WorkQueue.QueuedCount;
        public static int QueuedCount => WorkQueue.QueuedCount;
        public static int RunningCount => WorkQueue.RunningCount;
    }

    /// <summary>Engine-independent interface facade over Unity's main-thread queue.</summary>
    public sealed class UnityMainThreadScheduler : IExecutionScheduler
    {
        public Task<T> ExecuteAsync<T>(Func<T> operation, CancellationToken cancellationToken)
        {
            return MainThreadDispatcher.ExecuteAsync(operation, cancellationToken);
        }

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> operation,
            CancellationToken cancellationToken)
        {
            return MainThreadDispatcher.ExecuteAsync(operation, cancellationToken);
        }
    }
}
