using System;
using System.Threading;

namespace AIIA.Core.Agent
{
    /// <summary>
    /// Ambient per-agent budget for a turn. Tool adapters call <see cref="TryConsumeToolCall"/>
    /// without taking a Unity or model dependency. No current scope means unlimited.
    /// </summary>
    public static class AgentRunBudget
    {
        private static readonly AsyncLocal<ExecutionBudgetTracker> Current =
            new AsyncLocal<ExecutionBudgetTracker>();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ExecutionBudgetTracker, Scope> Owners =
            new System.Runtime.CompilerServices.ConditionalWeakTable<ExecutionBudgetTracker, Scope>();

        public static bool HasCurrent
        {
            get { return Current.Value != null; }
        }

        public static ExecutionBudgetTracker CurrentTracker
        {
            get { return Current.Value; }
        }

        public static IDisposable Enter(ExecutionBudgetTracker tracker)
        {
            if (tracker == null) throw new ArgumentNullException(nameof(tracker));
            lock (Owners)
            {
                Scope scope = new Scope(tracker);
                Owners.Remove(tracker);
                Owners.Add(tracker, scope);
                return scope;
            }
        }

        public static bool TryConsumeActivation(DateTimeOffset utcNow, out string reason)
        {
            ExecutionBudgetTracker tracker = Current.Value;
            if (tracker == null)
            {
                reason = null;
                return true;
            }
            if (tracker.TryConsumeActivation(utcNow))
            {
                reason = null;
                return true;
            }
            reason = tracker.ExhaustedReason(utcNow) ?? "Activation budget exhausted.";
            return false;
        }

        public static bool TryConsumeToolCall(DateTimeOffset utcNow, out string reason)
        {
            ExecutionBudgetTracker tracker = Current.Value;
            if (tracker == null)
            {
                reason = null;
                return true;
            }
            if (tracker.IsWallTimeExhausted(utcNow))
            {
                reason = tracker.ExhaustedReason(utcNow);
                return false;
            }
            if (tracker.TryConsumeToolCall())
            {
                reason = null;
                return true;
            }
            reason = tracker.ExhaustedReason(utcNow) ?? "Tool-call budget exhausted.";
            return false;
        }

        public static bool TryConsumeTokens(int tokens, DateTimeOffset utcNow, out string reason)
        {
            ExecutionBudgetTracker tracker = Current.Value;
            if (tracker == null)
            {
                reason = null;
                return true;
            }
            if (tracker.TryConsumeTokens(tokens))
            {
                reason = null;
                return true;
            }
            reason = tracker.ExhaustedReason(utcNow) ?? "Token budget exhausted.";
            return false;
        }

        private sealed class Scope : IDisposable
        {
            private readonly ExecutionBudgetTracker _previous;
            private readonly ExecutionBudgetTracker _tracker;
            private bool _disposed;

            public Scope(ExecutionBudgetTracker tracker)
            {
                _previous = Current.Value;
                _tracker = tracker;
                Current.Value = tracker;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                if (ReferenceEquals(Current.Value, _tracker))
                {
                    Scope previousScope;
                    bool disposedParent = _previous != null && Owners.TryGetValue(_previous, out previousScope) &&
                        previousScope._disposed;
                    Current.Value = disposedParent ? null : _previous;
                }
            }
        }
    }
}
