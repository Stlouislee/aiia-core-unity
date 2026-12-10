using System;
using System.Collections.Generic;

namespace AIIA.Core.Agent
{
    public sealed class ApplicationEvent
    {
        public string EventId { get; set; }
        public string Type { get; set; }
        public string Source { get; set; }
        public string EntityId { get; set; }
        public long TimestampUnixMs { get; set; }
        public string PayloadJson { get; set; } = "{}";
        public string Severity { get; set; } = "info";
    }

    public sealed class ApplicationEventFilter
    {
        public string Type { get; set; }
        public string Source { get; set; }
        public string MinimumSeverity { get; set; }

        public bool Matches(ApplicationEvent evt)
        {
            if (evt == null) return false;
            if (!string.IsNullOrWhiteSpace(Type) &&
                !string.Equals(Type, evt.Type, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrWhiteSpace(Source) &&
                !string.Equals(Source, evt.Source, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrWhiteSpace(MinimumSeverity) &&
                SeverityRank(evt.Severity) < SeverityRank(MinimumSeverity))
                return false;
            return true;
        }

        public static int SeverityRank(string severity)
        {
            if (string.Equals(severity, "critical", StringComparison.OrdinalIgnoreCase)) return 4;
            if (string.Equals(severity, "error", StringComparison.OrdinalIgnoreCase)) return 3;
            if (string.Equals(severity, "warning", StringComparison.OrdinalIgnoreCase)) return 2;
            return 1;
        }
    }

    public interface IApplicationEventBus
    {
        int Capacity { get; }
        int DroppedCount { get; }
        void Publish(ApplicationEvent evt);
        IDisposable Subscribe(ApplicationEventFilter filter, Action<ApplicationEvent> handler);
        IReadOnlyList<ApplicationEvent> Recent(int count);
    }

    /// <summary>
    /// Bounded in-memory bus. Oldest events are dropped. There is no durable event log.
    /// </summary>
    public sealed class InMemoryApplicationEventBus : IApplicationEventBus
    {
        private readonly object _sync = new object();
        private readonly int _capacity;
        private readonly bool _coalesceByTypeAndEntity;
        private readonly List<ApplicationEvent> _events = new List<ApplicationEvent>();
        private readonly List<Subscription> _subscriptions = new List<Subscription>();
        private int _nextId = 1;

        public InMemoryApplicationEventBus(int capacity = 1000, bool coalesceByTypeAndEntity = false)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            _capacity = capacity;
            _coalesceByTypeAndEntity = coalesceByTypeAndEntity;
        }

        public int Capacity { get { return _capacity; } }
        public int DroppedCount { get; private set; }

        public void Publish(ApplicationEvent evt)
        {
            if (evt == null) throw new ArgumentNullException(nameof(evt));
            if (string.IsNullOrWhiteSpace(evt.Type))
                throw new ArgumentException("An application event type is required.", nameof(evt));
            Subscription[] subscribers;
            lock (_sync)
            {
                if (string.IsNullOrWhiteSpace(evt.EventId))
                    evt.EventId = "evt-" + _nextId.ToString();
                if (evt.TimestampUnixMs == 0)
                    evt.TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _nextId++;
                if (_coalesceByTypeAndEntity)
                    RemoveCoalescedLocked(evt);
                _events.Add(evt);
                while (_events.Count > _capacity)
                {
                    _events.RemoveAt(0);
                    DroppedCount++;
                }
                subscribers = _subscriptions.ToArray();
            }

            for (int i = 0; i < subscribers.Length; i++)
            {
                if (subscribers[i].IsDisposed ||
                    subscribers[i].Filter != null && !subscribers[i].Filter.Matches(evt))
                    continue;
                try { subscribers[i].Handler(evt); } catch { }
            }
        }

        public IDisposable Subscribe(ApplicationEventFilter filter, Action<ApplicationEvent> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            var subscription = new Subscription(filter, handler, this);
            lock (_sync) _subscriptions.Add(subscription);
            return subscription;
        }

        public IReadOnlyList<ApplicationEvent> Recent(int count)
        {
            if (count < 1) count = 1;
            lock (_sync)
            {
                int start = Math.Max(0, _events.Count - count);
                var result = new List<ApplicationEvent>(_events.Count - start);
                for (int i = start; i < _events.Count; i++)
                    result.Add(_events[i]);
                return result;
            }
        }

        private void RemoveCoalescedLocked(ApplicationEvent evt)
        {
            for (int i = _events.Count - 1; i >= 0; i--)
            {
                ApplicationEvent existing = _events[i];
                if (string.Equals(existing.Type, evt.Type, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existing.EntityId ?? string.Empty, evt.EntityId ?? string.Empty, StringComparison.Ordinal))
                {
                    _events.RemoveAt(i);
                    return;
                }
            }
        }

        private void Unsubscribe(Subscription subscription)
        {
            lock (_sync) _subscriptions.Remove(subscription);
        }

        private sealed class Subscription : IDisposable
        {
            public readonly ApplicationEventFilter Filter;
            public readonly Action<ApplicationEvent> Handler;
            private readonly InMemoryApplicationEventBus _bus;
            private bool _disposed;

            internal bool IsDisposed { get { return _disposed; } }

            public Subscription(ApplicationEventFilter filter, Action<ApplicationEvent> handler, InMemoryApplicationEventBus bus)
            {
                Filter = filter;
                Handler = handler;
                _bus = bus;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _bus.Unsubscribe(this);
            }
        }
    }
}
