using System;
using System.Collections.Generic;

namespace AIIA.Core.Agent
{
    public enum BusyPolicy
    {
        Drop = 0,
        Coalesce = 1,
        Queue = 2
    }

    public sealed class AgentTrigger
    {
        public string TriggerId { get; set; }
        public string EventType { get; set; }
        public string PromptTemplate { get; set; } = "An application event occurred: {type} {payload}";
        public string SessionId { get; set; } = "default";
        public TimeSpan Cooldown { get; set; } = TimeSpan.FromSeconds(2);
        public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
        public int MaxPerWindow { get; set; } = 4;
        public BusyPolicy WhenBusy { get; set; } = BusyPolicy.Coalesce;
        public bool ReadOnly { get; set; } = true;
        public Func<ApplicationEvent, bool> Predicate { get; set; }

        public bool Matches(ApplicationEvent evt)
        {
            if (evt == null) return false;
            if (!string.IsNullOrWhiteSpace(EventType) &&
                !string.Equals(EventType, evt.Type, StringComparison.OrdinalIgnoreCase))
                return false;
            return Predicate == null || Predicate(evt);
        }
    }

    public sealed class AgentActivation
    {
        public string TriggerId { get; set; }
        public string Source { get; set; }
        public string Message { get; set; }
        public string SessionId { get; set; } = "default";
        public AgentContext Context { get; set; }
        public bool AllowStateMutation { get; set; }
        public ApplicationEvent Event { get; set; }
    }

    public sealed class TriggerDecision
    {
        public bool Admit { get; set; }
        public string Reason { get; set; }
        public AgentActivation Activation { get; set; }
        public bool Queued { get; set; }
    }

    /// <summary>
    /// Decides whether an application event may start an agent run. It never calls a model.
    /// </summary>
    public sealed class AgentRunCoordinator
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, List<DateTimeOffset>> _activations =
            new Dictionary<string, List<DateTimeOffset>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AgentActivation> _coalesced =
            new Dictionary<string, AgentActivation>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<AgentActivation> _queued = new Queue<AgentActivation>();
        private readonly int _maxQueued;

        public AgentRunCoordinator(int maxQueued = 8)
        {
            _maxQueued = maxQueued < 1 ? 1 : maxQueued;
        }

        public int QueuedCount
        {
            get { lock (_sync) return _queued.Count + _coalesced.Count; }
        }

        public TriggerDecision Evaluate(
            AgentTrigger trigger,
            ApplicationEvent evt,
            bool isBusy,
            DateTimeOffset utcNow)
        {
            if (trigger == null) throw new ArgumentNullException(nameof(trigger));
            if (evt == null) throw new ArgumentNullException(nameof(evt));
            if (!trigger.Matches(evt))
                return Reject("Event does not match trigger '" + trigger.TriggerId + "'.");

            string triggerId = string.IsNullOrWhiteSpace(trigger.TriggerId) ? evt.Type : trigger.TriggerId;
            lock (_sync)
            {
                PruneLocked(triggerId, utcNow, trigger.Window);
                List<DateTimeOffset> history = GetHistoryLocked(triggerId);
                if (history.Count > 0 && trigger.Cooldown > TimeSpan.Zero &&
                    utcNow - history[history.Count - 1] < trigger.Cooldown)
                    return Reject("Trigger '" + triggerId + "' is in cooldown.");
                if (trigger.MaxPerWindow > 0 && history.Count >= trigger.MaxPerWindow)
                    return Reject("Trigger '" + triggerId + "' exceeded " + trigger.MaxPerWindow + " activations in the window.");

                AgentActivation activation = BuildActivation(trigger, evt, triggerId);
                if (isBusy)
                {
                    if (trigger.WhenBusy == BusyPolicy.Drop)
                        return Reject("Agent is busy; trigger dropped.");
                    if (trigger.WhenBusy == BusyPolicy.Coalesce)
                    {
                        if (_coalesced.Count >= _maxQueued &&
                            !_coalesced.ContainsKey(triggerId))
                            return Reject("Agent is busy; coalesced queue is full.");
                        _coalesced[triggerId] = activation;
                        return new TriggerDecision
                        {
                            Admit = false,
                            Queued = true,
                            Reason = "Agent is busy; trigger coalesced.",
                            Activation = activation
                        };
                    }
                    if (_queued.Count >= _maxQueued)
                        return Reject("trigger '" + triggerId + "' is busy; queue is full.");
                    _queued.Enqueue(activation);
                    return new TriggerDecision
                    {
                        Admit = false,
                        Queued = true,
                        Reason = "Agent is busy; trigger queued.",
                        Activation = activation
                    };
                }

                history.Add(utcNow);
                return new TriggerDecision { Admit = true, Activation = activation, Reason = "admitted" };
            }
        }

        public bool TryDequeue(out AgentActivation activation)
        {
            lock (_sync)
            {
                if (_queued.Count > 0)
                {
                    activation = _queued.Dequeue();
                    return true;
                }
                if (_coalesced.Count == 0)
                {
                    activation = null;
                    return false;
                }
                string first = null;
                foreach (string key in _coalesced.Keys)
                {
                    first = key;
                    break;
                }
                activation = _coalesced[first];
                _coalesced.Remove(first);
                return true;
            }
        }

        public void RecordActivation(string triggerId, DateTimeOffset utcNow)
        {
            if (string.IsNullOrWhiteSpace(triggerId)) return;
            lock (_sync) GetHistoryLocked(triggerId).Add(utcNow);
        }

        private static TriggerDecision Reject(string reason)
        {
            return new TriggerDecision { Admit = false, Reason = reason };
        }

        private List<DateTimeOffset> GetHistoryLocked(string triggerId)
        {
            List<DateTimeOffset> history;
            if (!_activations.TryGetValue(triggerId, out history))
            {
                history = new List<DateTimeOffset>();
                _activations.Add(triggerId, history);
            }
            return history;
        }

        private void PruneLocked(string triggerId, DateTimeOffset utcNow, TimeSpan window)
        {
            if (window <= TimeSpan.Zero) return;
            List<DateTimeOffset> history = GetHistoryLocked(triggerId);
            DateTimeOffset cutoff = utcNow - window;
            history.RemoveAll(item => item < cutoff);
        }

        private static AgentActivation BuildActivation(AgentTrigger trigger, ApplicationEvent evt, string triggerId)
        {
            string template = string.IsNullOrWhiteSpace(trigger.PromptTemplate)
                ? "An application event occurred: {type} {payload}"
                : trigger.PromptTemplate;
            string message = template
                .Replace("{type}", evt.Type ?? string.Empty)
                .Replace("{source}", evt.Source ?? string.Empty)
                .Replace("{entity}", evt.EntityId ?? string.Empty)
                .Replace("{payload}", evt.PayloadJson ?? "{}")
                .Replace("{severity}", evt.Severity ?? string.Empty);
            return new AgentActivation
            {
                TriggerId = triggerId,
                Source = evt.Source,
                Message = message,
                SessionId = string.IsNullOrWhiteSpace(trigger.SessionId) ? "default" : trigger.SessionId,
                AllowStateMutation = !trigger.ReadOnly,
                Event = evt
            };
        }
    }
}
