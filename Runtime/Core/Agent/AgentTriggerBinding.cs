using System;
using System.Threading;
using System.Threading.Tasks;

namespace AIIA.Core.Agent
{
    /// <summary>Serializes admission and completion-driven queue draining for one trigger.</summary>
    public sealed class AgentTriggerBinding : IDisposable
    {
        private readonly IApplicationEventBus _bus;
        private readonly AgentRunCoordinator _coordinator;
        private readonly AgentTrigger _trigger;
        private readonly Func<AgentActivation, CancellationToken, Task<AgentResult>> _activate;
        private readonly Func<bool> _isBusy;
        private readonly IDisposable _subscription;
        private readonly object _sync = new object();
        private int _activations;
        private int _suppressed;
        private bool _active;
        private bool _disposed;

        public AgentTriggerBinding(
            IApplicationEventBus bus,
            AgentRunCoordinator coordinator,
            AgentTrigger trigger,
            Func<AgentActivation, CancellationToken, Task<AgentResult>> activate,
            Func<bool> isBusy = null)
        {
            _bus = bus ?? throw new ArgumentNullException(nameof(bus));
            _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
            _trigger = trigger ?? throw new ArgumentNullException(nameof(trigger));
            _activate = activate ?? throw new ArgumentNullException(nameof(activate));
            _isBusy = isBusy ?? (() => false);
            _subscription = _bus.Subscribe(
                new ApplicationEventFilter { Type = trigger.EventType }, OnEvent);
        }

        public int Activations { get { lock (_sync) return _activations; } }
        public int Suppressed { get { lock (_sync) return _suppressed; } }

        public void Dispose()
        {
            lock (_sync) _disposed = true;
            _subscription.Dispose();
        }

        private void OnEvent(ApplicationEvent evt)
        {
            lock (_sync)
            {
                if (_disposed) return;
                TriggerDecision decision = _coordinator.Evaluate(
                    _trigger, evt, IsBusyLocked(), DateTimeOffset.UtcNow);
                if (!decision.Admit)
                {
                    _suppressed++;
                    return;
                }
                StartLocked(decision.Activation);
            }
        }

        private bool IsBusyLocked()
        {
            return _active || _isBusy();
        }

        private void StartLocked(AgentActivation activation)
        {
            _active = true;
            _activations++;
            Task<AgentResult> task = null;
            try
            {
                task = _activate(activation, CancellationToken.None);
            }
            catch (Exception)
            {
                // Activation failures must not escape the event publisher or lose queued work.
            }
            if (task == null) task = Task.FromResult<AgentResult>(null);
            _ = task.ContinueWith(
                ObserveCompletion,
                CancellationToken.None,
                TaskContinuationOptions.DenyChildAttach | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        private void ObserveCompletion(Task<AgentResult> task)
        {
            _ = task.Exception; // Mark faulted activation tasks observed before draining the queue.
            lock (_sync)
            {
                _active = false;
                while (!_disposed && !IsBusyLocked())
                {
                    AgentActivation queued;
                    if (!_coordinator.TryDequeue(out queued)) break;
                    TriggerDecision next = _coordinator.Evaluate(
                        _trigger, queued.Event, false, DateTimeOffset.UtcNow);
                    if (!next.Admit)
                    {
                        _suppressed++;
                        continue;
                    }
                    StartLocked(next.Activation);
                    break;
                }
            }
        }
    }
}
