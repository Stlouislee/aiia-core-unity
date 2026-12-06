using System;
using System.Collections.Generic;

namespace AIIA.Core.Capabilities
{
    /// <summary>Optional, explicitly bounded idempotency cache.</summary>
    public interface ICapabilityResultCache
    {
        bool TryGet(
            string deviceId,
            CapabilityDescriptor descriptor,
            CapabilityRequest request,
            out CapabilityResult result);

        void Store(
            string deviceId,
            CapabilityDescriptor descriptor,
            CapabilityRequest request,
            CapabilityResult result);
    }

    /// <summary>
    /// LRU + TTL idempotency cache. Only the runtime should enable/store entries, after both
    /// authorization and successful read-only invocation. No mutable provider result is shared.
    /// </summary>
    public sealed class CapabilityResultCache : ICapabilityResultCache
    {
        private readonly struct CacheKey : IEquatable<CacheKey>
        {
            private readonly (object, string, string, string, CapabilityOrigin, string, string,
                bool, bool, bool, string, string) _fields;

            public CacheKey(string deviceId, CapabilityDescriptor descriptor, CapabilityRequest request)
            {
                CapabilityCallContext context = request.Context ?? new CapabilityCallContext();
                _fields = (request.CacheRegistration, (deviceId ?? "local").ToUpperInvariant(),
                    descriptor.Id.ToUpperInvariant(), descriptor.Version, context.Origin, context.PrincipalId,
                    context.SessionId, context.IsAuthenticated, context.AllowStateMutation,
                    context.AllowExternalSideEffects, request.IdempotencyKey, request.ArgumentsJson);
            }

            public bool Equals(CacheKey other) => _fields.Equals(other._fields);
            public override bool Equals(object obj) => obj is CacheKey other && Equals(other);
            public override int GetHashCode() => _fields.GetHashCode();
        }

        private sealed class Entry
        {
            public CapabilityResult Result;
            public DateTimeOffset ExpiresUtc;
            public LinkedListNode<CacheKey> Node;
        }

        private readonly object _sync = new object();
        private readonly Dictionary<CacheKey, Entry> _entries = new Dictionary<CacheKey, Entry>();
        private readonly LinkedList<CacheKey> _lru = new LinkedList<CacheKey>();
        private readonly int _capacity;
        private readonly TimeSpan _ttl;
        private readonly Func<DateTimeOffset> _utcNow;

        public CapabilityResultCache(
            int capacity = 512,
            TimeSpan? ttl = null,
            Func<DateTimeOffset> utcNow = null)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (ttl.HasValue && ttl.Value <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(ttl));
            _capacity = capacity;
            _ttl = ttl ?? TimeSpan.FromSeconds(30);
            _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        }

        public int Count { get { lock (_sync) return _entries.Count; } }

        public bool TryGet(
            string deviceId,
            CapabilityDescriptor descriptor,
            CapabilityRequest request,
            out CapabilityResult result)
        {
            result = null;
            if (!IsCacheable(descriptor, request)) return false;
            var key = new CacheKey(deviceId, descriptor, request);
            lock (_sync)
            {
                if (!_entries.TryGetValue(key, out Entry entry)) return false;
                if (_utcNow() >= entry.ExpiresUtc)
                {
                    Remove(entry);
                    return false;
                }
                _lru.Remove(entry.Node);
                _lru.AddFirst(entry.Node);
                result = Clone(entry.Result);
                return true;
            }
        }

        public void Store(
            string deviceId,
            CapabilityDescriptor descriptor,
            CapabilityRequest request,
            CapabilityResult result)
        {
            if (!IsCacheable(descriptor, request) || result == null || !result.Success) return;
            var key = new CacheKey(deviceId, descriptor, request);
            lock (_sync)
            {
                if (_entries.TryGetValue(key, out Entry old)) Remove(old);
                while (_entries.Count >= _capacity && _lru.Last != null)
                {
                    if (_entries.TryGetValue(_lru.Last.Value, out Entry expired)) Remove(expired);
                }

                var entry = new Entry
                {
                    Result = Clone(result),
                    ExpiresUtc = _utcNow() + _ttl
                };
                entry.Node = _lru.AddFirst(key);
                _entries.Add(key, entry);
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _entries.Clear();
                _lru.Clear();
            }
        }

        private static bool IsCacheable(CapabilityDescriptor descriptor, CapabilityRequest request)
        {
            return descriptor != null && descriptor.Effect == CapabilityEffect.ReadOnly &&
                request != null && !string.IsNullOrWhiteSpace(request.IdempotencyKey);
        }

        private static CapabilityResult Clone(CapabilityResult result)
        {
            return new CapabilityResult
            {
                Success = result.Success,
                OutputJson = result.OutputJson,
                ErrorCode = result.ErrorCode,
                ErrorMessage = result.ErrorMessage,
                Outcome = result.Outcome
            };
        }

        private void Remove(Entry entry)
        {
            _entries.Remove(entry.Node.Value);
            _lru.Remove(entry.Node);
        }
    }
}
