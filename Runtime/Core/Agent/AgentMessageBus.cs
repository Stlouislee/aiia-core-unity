using System;
using System.Collections.Generic;

namespace AIIA.Core.Agent
{
    public sealed class AgentMessage
    {
        public string MessageId { get; set; }
        public string FromAgentId { get; set; }
        public string ToAgentId { get; set; }
        public string Topic { get; set; }
        public string PayloadJson { get; set; } = "{}";
        public long TimestampUnixMs { get; set; }
    }

    public interface IAgentMessageBus
    {
        void Publish(AgentMessage message);
        IDisposable Subscribe(string agentId, Action<AgentMessage> handler);
        int DroppedCount { get; }
    }

    /// <summary>
    /// In-process mailbox. A message is delivered to its recipient, or to every subscriber
    /// when <see cref="AgentMessage.ToAgentId"/> is empty. This is not an orchestrator.
    /// </summary>
    public sealed class InMemoryAgentMessageBus : IAgentMessageBus
    {
        private readonly object _sync = new object();
        private readonly int _capacity;
        private readonly List<Subscription> _subscriptions = new List<Subscription>();
        private readonly Queue<AgentMessage> _recent = new Queue<AgentMessage>();
        private int _nextId = 1;

        public InMemoryAgentMessageBus(int capacity = 256)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            _capacity = capacity;
        }

        public int DroppedCount { get; private set; }

        public void Publish(AgentMessage message)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            if (string.IsNullOrWhiteSpace(message.FromAgentId))
                throw new ArgumentException("FromAgentId is required.", nameof(message));
            Subscription[] subscribers;
            lock (_sync)
            {
                if (string.IsNullOrWhiteSpace(message.MessageId))
                    message.MessageId = "msg-" + _nextId.ToString();
                if (message.TimestampUnixMs == 0)
                    message.TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _nextId++;
                _recent.Enqueue(message);
                while (_recent.Count > _capacity)
                {
                    _recent.Dequeue();
                    DroppedCount++;
                }
                subscribers = _subscriptions.ToArray();
            }

            for (int i = 0; i < subscribers.Length; i++)
            {
                if (!subscribers[i].Accepts(message)) continue;
                // Mailboxes are best-effort. One handler cannot prevent another handler's delivery
                // or abort the application's event-producing call.
                try { subscribers[i].Handler(message); } catch { }
            }
        }

        public IDisposable Subscribe(string agentId, Action<AgentMessage> handler)
        {
            if (string.IsNullOrWhiteSpace(agentId))
                throw new ArgumentException("AgentId is required.", nameof(agentId));
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            var subscription = new Subscription(agentId, handler, this);
            lock (_sync) _subscriptions.Add(subscription);
            return subscription;
        }

        public IReadOnlyList<AgentMessage> Recent()
        {
            lock (_sync) return new List<AgentMessage>(_recent);
        }

        private void Unsubscribe(Subscription subscription)
        {
            lock (_sync) _subscriptions.Remove(subscription);
        }

        private sealed class Subscription : IDisposable
        {
            private readonly string _agentId;
            private readonly InMemoryAgentMessageBus _bus;
            private bool _disposed;
            public readonly Action<AgentMessage> Handler;

            public Subscription(string agentId, Action<AgentMessage> handler, InMemoryAgentMessageBus bus)
            {
                _agentId = agentId;
                Handler = handler;
                _bus = bus;
            }

            public bool Accepts(AgentMessage message)
            {
                if (_disposed) return false;
                if (string.IsNullOrWhiteSpace(message.ToAgentId)) return true;
                return string.Equals(message.ToAgentId, _agentId, StringComparison.OrdinalIgnoreCase);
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
