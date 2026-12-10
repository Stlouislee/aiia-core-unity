using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AIIA.Core.Actions
{
    public enum ActionState
    {
        Pending = 0,
        PendingApproval = 1,
        Running = 2,
        Succeeded = 3,
        Failed = 4,
        Cancelled = 5,
        Unknown = 6
    }

    public sealed class ActionProgress
    {
        public float Value { get; set; }
        public string Message { get; set; }
    }

    public sealed class ActionExecutionContext
    {
        public string ActionId { get; set; }
        public string InstanceId { get; set; }
        public string ArgumentsJson { get; set; }
        public CancellationToken CancellationToken { get; set; }
        public IProgress<ActionProgress> Progress { get; set; }
    }

    public sealed class ActionHandle
    {
        public string ActionId { get; internal set; }
        public string Name { get; internal set; }
        public string InstanceId { get; internal set; }
        public ActionState State { get; internal set; }
        public float Progress { get; internal set; }
        public string ResultJson { get; internal set; }
        public string Error { get; internal set; }
        public long? CommittedRevision { get; internal set; }
    }

    public sealed class InstanceActionRegistration
    {
        public string InstanceId { get; set; }
        public string ActionId { get; set; }
        public string Description { get; set; }
        public bool IsMutation { get; set; }
        public string InputSchema { get; set; } = "{\"type\":\"object\",\"properties\":{}}";
        public Func<bool> IsAlive { get; set; }
        public Func<ActionExecutionContext, Task<string>> Invoke { get; set; }

        public string CapabilityId
        {
            get { return (InstanceId ?? "instance") + "__" + (ActionId ?? "action"); }
        }
    }

    /// <summary>
    /// Tracks long-running actions independently of the unary capability result.
    /// Starting an action returns immediately with a handle.
    /// </summary>
    public sealed class ActionRuntime
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, ActionHandle> _actions =
            new Dictionary<string, ActionHandle>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RunningAction> _tokens =
            new Dictionary<string, RunningAction>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTimeOffset> _completedAt =
            new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> _completionOrder = new Queue<string>();
        private readonly int _completedCapacity;
        private readonly TimeSpan _completedRetention;

        public ActionRuntime() : this(1024, TimeSpan.FromMinutes(30)) { }

        /// <param name="completedCapacity">Maximum completed handles retained; running actions do not count.</param>
        /// <param name="completedRetention">Age after which completed handles are pruned.</param>
        public ActionRuntime(int completedCapacity, TimeSpan completedRetention)
        {
            if (completedCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(completedCapacity));
            if (completedRetention <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(completedRetention));
            _completedCapacity = completedCapacity;
            _completedRetention = completedRetention;
        }

        /// <summary>Removes expired/expelled completed handles and returns the number removed.</summary>
        public int PruneCompleted(DateTimeOffset utcNow)
        {
            lock (_sync) return PruneCompletedLocked(utcNow);
        }

        public ActionHandle Start(
            string name,
            string instanceId,
            string argumentsJson,
            Func<ActionExecutionContext, Task<string>> work,
            CancellationToken cancellationToken,
            TimeSpan? timeout = null,
            bool requiresApproval = false,
            Func<CancellationToken, Task<bool>> approve = null)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));
            string actionId = "act-" + Guid.NewGuid().ToString("N");
            var handle = new ActionHandle
            {
                ActionId = actionId,
                Name = name ?? "action",
                InstanceId = instanceId,
                State = requiresApproval ? ActionState.PendingApproval : ActionState.Pending,
                ResultJson = "null"
            };
            var running = new RunningAction();
            if (timeout.HasValue && timeout.Value > TimeSpan.Zero)
            {
                running.Timeout = new CancellationTokenSource();
                running.Timeout.CancelAfter(timeout.Value);
                running.Linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, running.Timeout.Token);
            }
            else
            {
                running.Linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            }
            lock (_sync)
            {
                PruneCompletedLocked(DateTimeOffset.UtcNow);
                _actions[actionId] = handle;
                _tokens[actionId] = running;
            }
            _ = RunAsync(handle, argumentsJson, work, running, cancellationToken, requiresApproval, approve);
            return Clone(handle);
        }

        public bool TryGet(string actionId, out ActionHandle handle)
        {
            lock (_sync)
            {
                ActionHandle stored;
                if (!_actions.TryGetValue(actionId ?? string.Empty, out stored))
                {
                    handle = null;
                    return false;
                }
                handle = Clone(stored);
                return true;
            }
        }

        public bool Cancel(string actionId)
        {
            RunningAction running;
            lock (_sync)
            {
                if (!_tokens.TryGetValue(actionId ?? string.Empty, out running))
                    return false;
            }
            try
            {
                running.Linked.Cancel();
                return true;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        private async Task RunAsync(
            ActionHandle handle,
            string argumentsJson,
            Func<ActionExecutionContext, Task<string>> work,
            RunningAction running,
            CancellationToken callerToken,
            bool requiresApproval,
            Func<CancellationToken, Task<bool>> approve)
        {
            try
            {
                if (requiresApproval)
                {
                    bool approved = false;
                    if (approve != null)
                    {
                        try
                        {
                            approved = await approve(running.Linked.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            approved = false;
                        }
                    }
                    if (!approved)
                    {
                        Set(handle, ActionState.Failed, handle.Progress, null, "Approval was denied or timed out.");
                        return;
                    }
                }

                running.Linked.Token.ThrowIfCancellationRequested();
                Set(handle, ActionState.Running, 0f, null, null);
                var progress = new ActionProgressReporter(handle, this);
                string result = await work(new ActionExecutionContext
                {
                    ActionId = handle.ActionId,
                    InstanceId = handle.InstanceId,
                    ArgumentsJson = argumentsJson ?? "{}",
                    CancellationToken = running.Linked.Token,
                    Progress = progress
                }).ConfigureAwait(false);
                running.Linked.Token.ThrowIfCancellationRequested();
                Set(handle, ActionState.Succeeded, 1f, string.IsNullOrWhiteSpace(result) ? "null" : result, null);
            }
            catch (OperationCanceledException)
            {
                bool timedOut = running.Timeout != null &&
                    running.Timeout.IsCancellationRequested &&
                    !callerToken.IsCancellationRequested;
                Set(handle,
                    timedOut ? ActionState.Unknown : ActionState.Cancelled,
                    handle.Progress,
                    null,
                    timedOut ? "Action timed out." : "Action was cancelled.");
            }
            catch (Exception ex)
            {
                Set(handle, ActionState.Failed, handle.Progress, null, ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                lock (_sync) _tokens.Remove(handle.ActionId);
                running.Linked.Dispose();
                if (running.Timeout != null) running.Timeout.Dispose();
            }
        }

        private sealed class ActionProgressReporter : IProgress<ActionProgress>
        {
            private readonly ActionHandle _handle;
            private readonly ActionRuntime _owner;

            internal ActionProgressReporter(ActionHandle handle, ActionRuntime owner)
            {
                _handle = handle;
                _owner = owner;
            }

            public void Report(ActionProgress value)
            {
                if (value == null) return;
                lock (_owner._sync)
                {
                    if (_handle.State != ActionState.Running) return;
                    _owner.Set(_handle, ActionState.Running, value.Value, null, null);
                }
            }
        }

        private sealed class RunningAction
        {
            public CancellationTokenSource Linked;
            public CancellationTokenSource Timeout;
        }

        private void Set(ActionHandle handle, ActionState state, float progress, string result, string error)
        {
            lock (_sync)
            {
                bool justCompleted = IsTerminal(state) && !IsTerminal(handle.State);
                handle.State = state;
                handle.Progress = progress;
                if (result != null) handle.ResultJson = result;
                if (error != null) handle.Error = error;
                if (justCompleted)
                {
                    _completedAt[handle.ActionId] = DateTimeOffset.UtcNow;
                    _completionOrder.Enqueue(handle.ActionId);
                    PruneCompletedLocked(DateTimeOffset.UtcNow);
                }
            }
        }

        private int PruneCompletedLocked(DateTimeOffset utcNow)
        {
            int removed = 0;
            while (_completionOrder.Count > 0)
            {
                string actionId = _completionOrder.Peek();
                DateTimeOffset completedAt;
                if (!_completedAt.TryGetValue(actionId, out completedAt))
                {
                    _completionOrder.Dequeue();
                    continue;
                }
                bool expired = utcNow - completedAt >= _completedRetention;
                bool overCapacity = _completedAt.Count > _completedCapacity;
                if (!expired && !overCapacity) break;
                _completionOrder.Dequeue();
                _completedAt.Remove(actionId);
                _actions.Remove(actionId);
                removed++;
            }
            return removed;
        }

        private static bool IsTerminal(ActionState state)
        {
            return state == ActionState.Succeeded || state == ActionState.Failed ||
                state == ActionState.Cancelled || state == ActionState.Unknown;
        }

        private static ActionHandle Clone(ActionHandle source)
        {
            return new ActionHandle
            {
                ActionId = source.ActionId,
                Name = source.Name,
                InstanceId = source.InstanceId,
                State = source.State,
                Progress = source.Progress,
                ResultJson = source.ResultJson,
                Error = source.Error,
                CommittedRevision = source.CommittedRevision
            };
        }
    }

    public sealed class InstanceActionCatalog
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, InstanceActionRegistration> _actions =
            new Dictionary<string, InstanceActionRegistration>(StringComparer.OrdinalIgnoreCase);

        public void Register(InstanceActionRegistration registration)
        {
            if (registration == null) throw new ArgumentNullException(nameof(registration));
            if (string.IsNullOrWhiteSpace(registration.InstanceId))
                throw new ArgumentException("InstanceId is required.", nameof(registration));
            if (string.IsNullOrWhiteSpace(registration.ActionId))
                throw new ArgumentException("ActionId is required.", nameof(registration));
            if (registration.Invoke == null)
                throw new ArgumentException("An invoke delegate is required.", nameof(registration));
            lock (_sync) _actions[registration.CapabilityId] = registration;
        }

        public bool Unregister(string capabilityId)
        {
            lock (_sync) return _actions.Remove(capabilityId ?? string.Empty);
        }

        public int UnregisterInstance(string instanceId)
        {
            lock (_sync)
            {
                var remove = new List<string>();
                foreach (KeyValuePair<string, InstanceActionRegistration> entry in _actions)
                {
                    if (string.Equals(entry.Value.InstanceId, instanceId, StringComparison.Ordinal))
                        remove.Add(entry.Key);
                }
                for (int i = 0; i < remove.Count; i++)
                    _actions.Remove(remove[i]);
                return remove.Count;
            }
        }

        public IReadOnlyList<InstanceActionRegistration> List()
        {
            lock (_sync)
            {
                var result = new List<InstanceActionRegistration>(_actions.Count);
                foreach (InstanceActionRegistration registration in _actions.Values)
                    result.Add(registration);
                return result;
            }
        }

        public Task<ActionHandle> InvokeAsync(
            ActionRuntime runtime,
            string capabilityId,
            string argumentsJson,
            CancellationToken cancellationToken)
        {
            InstanceActionRegistration registration;
            lock (_sync)
            {
                if (!_actions.TryGetValue(capabilityId ?? string.Empty, out registration))
                    throw new InvalidOperationException("Instance action '" + capabilityId + "' is not registered.");
            }
            if (registration.IsAlive != null && !registration.IsAlive())
                throw new InvalidOperationException("Instance '" + registration.InstanceId + "' is no longer available.");
            return Task.FromResult(runtime.Start(
                registration.ActionId,
                registration.InstanceId,
                argumentsJson,
                registration.Invoke,
                cancellationToken));
        }
    }
}
