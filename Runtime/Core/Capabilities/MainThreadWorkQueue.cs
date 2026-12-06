using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AIIA.Core.Capabilities
{
    /// <summary>
    /// Engine-independent work queue driven by a host main-thread pump. Cancellation and completion
    /// update queued/running ownership exactly once; no user code or task continuation runs under the
    /// queue lock.
    /// </summary>
    public sealed class MainThreadWorkQueue : IDisposable
    {
        private enum WorkState
        {
            Created = 0,
            Queued = 1,
            Running = 2,
            Completed = 3
        }

        private abstract class WorkItem
        {
            protected WorkItem(MainThreadWorkQueue owner)
            {
                Owner = owner;
                State = WorkState.Created;
            }

            protected MainThreadWorkQueue Owner { get; }
            internal WorkState State;
            internal abstract void Execute();
            internal abstract void Cancel();
        }

        private sealed class ActionWork : WorkItem
        {
            private readonly Action _action;

            internal ActionWork(MainThreadWorkQueue owner, Action action)
                : base(owner)
            {
                _action = action;
            }

            internal override void Execute()
            {
                if (State != WorkState.Running)
                    return;

                try { _action(); }
                finally { Owner.TryCompleteRunning(this); }
            }

            internal override void Cancel()
            {
                Owner.TryCancel(this);
            }
        }

        private sealed class OperationWork<T> : WorkItem
        {
            private readonly Func<T> _syncOperation;
            private readonly Func<CancellationToken, Task<T>> _asyncOperation;
            private readonly TaskCompletionSource<T> _completion =
                new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly CancellationTokenSource _linkedLifetime;
            private readonly CancellationToken _cancellationToken;
            private CancellationTokenRegistration _registration;
            private int _lifetimeActive = 1;

            internal OperationWork(
                MainThreadWorkQueue owner,
                Func<T> operation,
                CancellationToken cancellationToken)
                : base(owner)
            {
                _syncOperation = operation;
                Task = _completion.Task;
                _linkedLifetime = CreateLifetime(owner, cancellationToken);
                _cancellationToken = _linkedLifetime.Token;
                RegisterCancellation();
            }

            internal OperationWork(
                MainThreadWorkQueue owner,
                Func<CancellationToken, Task<T>> operation,
                CancellationToken cancellationToken)
                : base(owner)
            {
                _asyncOperation = operation;
                Task = _completion.Task;
                _linkedLifetime = CreateLifetime(owner, cancellationToken);
                _cancellationToken = _linkedLifetime.Token;
                RegisterCancellation();
            }

            internal Task<T> Task { get; }

            internal override void Execute()
            {
                if (State != WorkState.Running)
                    return;

                if (_syncOperation != null)
                {
                    try
                    {
                        _cancellationToken.ThrowIfCancellationRequested();
                        CompleteResult(_syncOperation());
                    }
                    catch (OperationCanceledException) { CompleteCancellation(); }
                    catch (Exception ex) { CompleteException(ex); }
                    return;
                }

                _ = ExecuteAsyncOperation();
            }

            private async Task ExecuteAsyncOperation()
            {
                try
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    // The host starts this method on its main thread. ConfigureAwait(true) preserves
                    // Unity's synchronization context for operations which touch engine objects.
                    T result = await _asyncOperation(_cancellationToken).ConfigureAwait(true);
                    CompleteResult(result);
                }
                catch (OperationCanceledException) { CompleteCancellation(); }
                catch (Exception ex) { CompleteException(ex); }
            }

            internal override void Cancel()
            {
                if (!Owner.TryCancel(this))
                    return;
                Finish(() => _completion.TrySetCanceled());
            }

            private void CompleteResult(T result)
            {
                if (!Owner.TryCompleteRunning(this))
                    return;
                Finish(() => _completion.TrySetResult(result));
            }

            private void CompleteException(Exception exception)
            {
                if (!Owner.TryCompleteRunning(this))
                    return;
                Finish(() => _completion.TrySetException(exception));
            }

            private void CompleteCancellation()
            {
                if (!Owner.TryCompleteRunning(this))
                    return;
                Finish(() => _completion.TrySetCanceled());
            }

            private void Finish(Action complete)
            {
                try { ReleaseLifetime(); }
                finally { complete(); }
            }

            private static CancellationTokenSource CreateLifetime(
                MainThreadWorkQueue owner,
                CancellationToken cancellationToken)
            {
                owner.AddLifetime();
                try
                {
                    return CancellationTokenSource.CreateLinkedTokenSource(
                        cancellationToken, owner._lifetimeToken);
                }
                catch
                {
                    owner.RemoveLifetime();
                    throw;
                }
            }

            private void RegisterCancellation()
            {
                if (_cancellationToken.CanBeCanceled)
                    _registration = _cancellationToken.Register(Cancel);
            }

            private void ReleaseLifetime()
            {
                if (Interlocked.Exchange(ref _lifetimeActive, 0) != 1)
                    return;

                try
                {
                    _registration.Dispose();
                    _linkedLifetime.Dispose();
                }
                finally
                {
                    Owner.RemoveLifetime();
                }
            }
        }

        private readonly object _sync = new object();
        private readonly Queue<WorkItem> _queue = new Queue<WorkItem>();
        private readonly HashSet<WorkItem> _running = new HashSet<WorkItem>();
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private readonly CancellationToken _lifetimeToken;
        private int _maxQueuedOperations = 1024;
        private int _maxRunningOperations = 100;
        private int _queuedCount;
        private int _activeLifetimes;
        private bool _accepting = true;

        public MainThreadWorkQueue()
        {
            _lifetimeToken = _lifetime.Token;
        }

        public int MaxQueuedOperations
        {
            get { lock (_sync) return _maxQueuedOperations; }
            set
            {
                if (value < 1) value = 1;
                lock (_sync) _maxQueuedOperations = value;
            }
        }

        public int MaxRunningOperations
        {
            get { lock (_sync) return _maxRunningOperations; }
            set
            {
                if (value < 1) value = 1;
                lock (_sync) _maxRunningOperations = value;
            }
        }

        public int QueuedCount { get { lock (_sync) return _queuedCount; } }
        public int RunningCount { get { lock (_sync) return _running.Count; } }
        internal int ActiveLifetimeCount => Volatile.Read(ref _activeLifetimes);
        public bool IsAccepting { get { lock (_sync) return _accepting; } }

        public bool TryEnqueue(Action action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            var work = new ActionWork(this, action);
            if (TryAdmit(work))
                return true;
            work.Cancel();
            return false;
        }

        public Task<T> ExecuteAsync<T>(Func<T> operation, CancellationToken cancellationToken)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            ThrowIfStopped();
            var work = new OperationWork<T>(this, operation, cancellationToken);
            return AdmitOperation(work);
        }

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> operation,
            CancellationToken cancellationToken)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            ThrowIfStopped();
            var work = new OperationWork<T>(this, operation, cancellationToken);
            return AdmitOperation(work);
        }

        public bool TryStartNext()
        {
            WorkItem work = DequeueForStart();
            if (work == null)
                return false;

            work.Execute();
            return true;
        }

        public void ClearQueue()
        {
            WorkItem[] pending;
            lock (_sync)
            {
                pending = _queue.ToArray();
                _queue.Clear();
            }

            for (int i = 0; i < pending.Length; i++)
                pending[i].Cancel();
        }

        private void ThrowIfStopped()
        {
            lock (_sync)
            {
                if (!_accepting)
                    throw SchedulerRejected();
            }
        }

        private Task<T> AdmitOperation<T>(OperationWork<T> work)
        {
            if (!TryAdmit(work))
            {
                work.Cancel();
                throw SchedulerRejected();
            }
            return work.Task;
        }

        private static InvalidOperationException SchedulerRejected()
        {
            return new InvalidOperationException(
                "The Unity main-thread scheduler queue is full or shutting down.");
        }

        private bool TryAdmit(WorkItem work)
        {
            lock (_sync)
            {
                // A pre-canceled operation already owns no queue position and needs no rejection.
                if (work.State == WorkState.Completed)
                    return true;
                if (!_accepting || _queuedCount >= _maxQueuedOperations)
                    return false;

                work.State = WorkState.Queued;
                _queue.Enqueue(work);
                _queuedCount++;
                return true;
            }
        }

        private WorkItem DequeueForStart()
        {
            lock (_sync)
            {
                while (_queue.Count != 0)
                {
                    if (_running.Count >= _maxRunningOperations)
                        return null;

                    WorkItem work = _queue.Dequeue();
                    if (work.State != WorkState.Queued)
                        continue;

                    work.State = WorkState.Running;
                    _queuedCount--;
                    _running.Add(work);
                    return work;
                }
                return null;
            }
        }

        private bool TryCompleteRunning(WorkItem work)
        {
            lock (_sync)
            {
                if (work.State != WorkState.Running)
                    return false;
                work.State = WorkState.Completed;
                _running.Remove(work);
                return true;
            }
        }

        private bool TryCancel(WorkItem work)
        {
            lock (_sync)
            {
                if (work.State == WorkState.Completed)
                    return false;

                if (work.State == WorkState.Queued)
                    _queuedCount--;
                else if (work.State == WorkState.Running)
                    _running.Remove(work);

                work.State = WorkState.Completed;
                return true;
            }
        }

        private void AddLifetime()
        {
            Interlocked.Increment(ref _activeLifetimes);
        }

        private void RemoveLifetime()
        {
            Interlocked.Decrement(ref _activeLifetimes);
        }

        public void Dispose()
        {
            WorkItem[] pending;
            WorkItem[] running;
            lock (_sync)
            {
                if (!_accepting && _queue.Count == 0 && _running.Count == 0)
                    return;
                _accepting = false;
                pending = _queue.ToArray();
                running = new WorkItem[_running.Count];
                _running.CopyTo(running);
                _queue.Clear();
            }

            // Cancellation callbacks and ReleaseLifetime must run outside _sync.
            try
            {
                _lifetime.Cancel();
            }
            finally
            {
                for (int i = 0; i < pending.Length; i++)
                    pending[i].Cancel();
                for (int i = 0; i < running.Length; i++)
                    running[i].Cancel();
                _lifetime.Dispose();
            }
        }
    }
}
