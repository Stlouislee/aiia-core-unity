using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;

namespace AIIA.Core.Connectivity
{
    /// <summary>Transport-neutral outbound connection used by remote providers.</summary>
    public interface IRemoteCapabilityConnection
    {
        Task<IReadOnlyList<CapabilityDescriptor>> DiscoverAsync(CancellationToken cancellationToken);
        Task<CapabilityResult> InvokeAsync(CapabilityRequest request, CancellationToken cancellationToken);
    }

    /// <summary>Injectable UTC clock for discovery TTL decisions.</summary>
    public interface IRemoteCapabilityClock
    {
        DateTimeOffset UtcNow { get; }
    }

    /// <summary>Selects the current remote connection without introducing a transport framework.</summary>
    public interface IRemoteCapabilityConnectionResolver
    {
        IRemoteCapabilityConnection Resolve(CapabilityCallContext context);
    }

    /// <summary>Supplies ambient host metadata for resolver decisions.</summary>
    public interface IRemoteCapabilityContextProvider
    {
        CapabilityCallContext GetContext();
    }

    /// <summary>
    /// Location-transparent provider. Discovery is explicitly refreshed and cached so the
    /// synchronous capability-list contract does not block a Unity frame on network I/O. A stale
    /// response may finish for its own caller, but cannot overwrite a newer generation in its scope.
    /// Context-aware resolver snapshots are isolated by connection identity, principal, and origin.
    /// </summary>
    public sealed class RemoteCapabilityProvider :
        ICapabilityProvider, ICapabilityContextAwareProvider, ICapabilityInvocationBinding,
        IRefreshableCapabilityProvider, ICapabilityMissingReason
    {
        private const int MaximumDiscoveryScopeCount = 64;

        private sealed class SystemClock : IRemoteCapabilityClock
        {
            public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
        }

        private sealed class FixedConnectionResolver : IRemoteCapabilityConnectionResolver
        {
            private readonly IRemoteCapabilityConnection _connection;

            internal FixedConnectionResolver(IRemoteCapabilityConnection connection)
            {
                _connection = connection;
            }

            public IRemoteCapabilityConnection Resolve(CapabilityCallContext context)
            {
                return _connection;
            }
        }

        private sealed class DiscoveryScopeKey : IEquatable<DiscoveryScopeKey>
        {
            private readonly IRemoteCapabilityConnection _connection;
            private readonly string _principalId;
            private readonly CapabilityOrigin _origin;
            private readonly bool _authenticated;
            private readonly bool _allScopes;

            private DiscoveryScopeKey(
                IRemoteCapabilityConnection connection,
                string principalId,
                CapabilityOrigin origin,
                bool authenticated,
                bool allScopes)
            {
                _connection = connection;
                _principalId = principalId;
                _origin = origin;
                _authenticated = authenticated;
                _allScopes = allScopes;
            }

            internal static DiscoveryScopeKey AllScopes(IRemoteCapabilityConnection connection)
            {
                return new DiscoveryScopeKey(connection, null, default, false, true);
            }

            internal static DiscoveryScopeKey ForContext(
                IRemoteCapabilityConnection connection,
                CapabilityCallContext context)
            {
                // Null is a concrete principal value here, never a wildcard or an omitted equality key.
                return new DiscoveryScopeKey(connection, context.PrincipalId, context.Origin,
                    context.IsAuthenticated, false);
            }

            public bool Equals(DiscoveryScopeKey other)
            {
                if (other == null || !ReferenceEquals(_connection, other._connection) ||
                    _allScopes != other._allScopes)
                    return false;
                return _allScopes ||
                    (_origin == other._origin &&
                     _authenticated == other._authenticated &&
                     string.Equals(_principalId, other._principalId, StringComparison.Ordinal));
            }

            public override bool Equals(object obj)
            {
                return Equals(obj as DiscoveryScopeKey);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = RuntimeHelpers.GetHashCode(_connection);
                    hash = (hash * 397) ^ (_allScopes ? 1 : 0);
                    if (!_allScopes)
                    {
                        hash = (hash * 397) ^ (int)_origin;
                        hash = (hash * 397) ^ _authenticated.GetHashCode();
                        hash = (hash * 397) ^ (_principalId == null
                            ? 0
                            : StringComparer.Ordinal.GetHashCode(_principalId));
                    }
                    return hash;
                }
            }
        }

        private sealed class DiscoveryScope
        {
            internal DiscoveryScope(DiscoveryScopeKey key)
            {
                Key = key;
            }

            internal DiscoveryScopeKey Key { get; }
            internal volatile IReadOnlyList<CapabilityDescriptor> Capabilities =
                Array.Empty<CapabilityDescriptor>();
            internal int RequestedGeneration;
            internal int AppliedGeneration;
            internal DateTimeOffset? LastSuccessfulRefreshUtc;
            internal bool LastRefreshSucceeded;
            internal long LastAccess;
        }

        private readonly IRemoteCapabilityConnectionResolver _connectionResolver;
        private readonly IRemoteCapabilityContextProvider _contextProvider;
        private readonly IRemoteCapabilityClock _clock;
        private readonly TimeSpan? _discoveryTimeToLive;
        private readonly bool _useAllScopes;
        private readonly object _discoverySync = new object();
        private readonly Dictionary<DiscoveryScopeKey, DiscoveryScope> _discoveryScopes =
            new Dictionary<DiscoveryScopeKey, DiscoveryScope>();
        private long _scopeAccessCounter;

        public RemoteCapabilityProvider(
            IRemoteCapabilityConnection connection,
            TimeSpan? discoveryTimeToLive = null,
            IRemoteCapabilityClock clock = null,
            IRemoteCapabilityContextProvider contextProvider = null)
            : this(
                new FixedConnectionResolver(connection ?? throw new ArgumentNullException(nameof(connection))),
                discoveryTimeToLive,
                clock,
                contextProvider)
        {
        }

        public RemoteCapabilityProvider(
            IRemoteCapabilityConnectionResolver connectionResolver,
            TimeSpan? discoveryTimeToLive,
            IRemoteCapabilityClock clock = null,
            IRemoteCapabilityContextProvider contextProvider = null)
        {
            _connectionResolver = connectionResolver ?? throw new ArgumentNullException(nameof(connectionResolver));
            if (discoveryTimeToLive.HasValue && discoveryTimeToLive.Value < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(discoveryTimeToLive));
            _discoveryTimeToLive = discoveryTimeToLive;
            _clock = clock ?? new SystemClock();
            _contextProvider = contextProvider;

            // The legacy fixed-connection constructor has one deliberately unscoped snapshot so
            // parameterless Refresh/GetCapabilities and context-aware runtime reads stay compatible.
            _useAllScopes = connectionResolver is FixedConnectionResolver;
        }

        public IReadOnlyList<CapabilityDescriptor> GetCapabilities()
        {
            return GetCapabilities(null);
        }

        public IReadOnlyList<CapabilityDescriptor> GetCapabilities(CapabilityCallContext context)
        {
            CapabilityCallContext resolverContext = GetResolverContext(context);
            IRemoteCapabilityConnection connection = ResolveConnection(resolverContext);
            lock (_discoverySync)
            {
                DiscoveryScope scope = FindScopeLocked(connection, resolverContext);
                return scope == null ? Array.Empty<CapabilityDescriptor>() : CloneDescriptors(scope.Capabilities);
            }
        }

        /// <summary>Latest requested generation in the current scope, including one in flight.</summary>
        public int DiscoveryGeneration
        {
            get
            {
                DiscoveryScope scope = GetCurrentScope();
                lock (_discoverySync) return scope == null ? 0 : scope.RequestedGeneration;
            }
        }

        /// <summary>Generation whose response owns the current scope cache; zero means no response.</summary>
        public int AppliedDiscoveryGeneration
        {
            get
            {
                DiscoveryScope scope = GetCurrentScope();
                lock (_discoverySync) return scope == null ? 0 : scope.AppliedGeneration;
            }
        }

        public int CachedDiscoveryScopeCount
        {
            get { lock (_discoverySync) return _discoveryScopes.Count; }
        }

        public DateTimeOffset? LastSuccessfulRefreshUtc
        {
            get
            {
                DiscoveryScope scope = GetCurrentScope();
                lock (_discoverySync) return scope == null ? null : scope.LastSuccessfulRefreshUtc;
            }
        }

        public bool LastRefreshSucceeded
        {
            get
            {
                DiscoveryScope scope = GetCurrentScope();
                lock (_discoverySync) return scope != null && scope.LastRefreshSucceeded;
            }
        }

        /// <summary>
        /// Stale data remains available for optimistic listing but is explicitly distinguishable.
        /// No TTL means a successful snapshot does not expire based on time.
        /// </summary>
        public bool IsDiscoveryStale => IsScopeStale(GetCurrentScope());

        public bool TryGetMissingReason(
            CapabilityCallContext context,
            string capabilityId,
            out string errorCode,
            out string message)
        {
            CapabilityCallContext resolverContext = GetResolverContext(context);
            IRemoteCapabilityConnection connection = ResolveConnection(resolverContext);
            lock (_discoverySync)
            {
                DiscoveryScope scope = FindScopeLocked(connection, resolverContext);
                errorCode = CapabilityErrorCodes.Unavailable;
                message = "Remote capability discovery for '" + (capabilityId ?? string.Empty) +
                    "' is missing, stale or unavailable. Refresh the provider before retrying.";
                return IsScopeStale(scope);
            }
        }

        public Task RefreshAsync(CancellationToken cancellationToken)
        {
            return RefreshAsync(null, cancellationToken);
        }

        public Task RefreshAsync(CapabilityCallContext context, CancellationToken cancellationToken)
        {
            context = GetResolverContext(context);
            IRemoteCapabilityConnection connection = ResolveConnection(context);
            return RefreshResolvedAsync(context, connection, cancellationToken);
        }

        /// <summary>Returns an already-completed task while the current scope generation is fresh.</summary>
        public Task RefreshIfStaleAsync(CancellationToken cancellationToken)
        {
            return RefreshIfStaleAsync(null, cancellationToken);
        }

        public Task RefreshIfStaleAsync(CapabilityCallContext context, CancellationToken cancellationToken)
        {
            context = GetResolverContext(context);
            IRemoteCapabilityConnection connection = ResolveConnection(context);
            DiscoveryScope scope;
            lock (_discoverySync) scope = FindScopeLocked(connection, context);
            return IsScopeStale(scope)
                ? RefreshResolvedAsync(context, connection, cancellationToken)
                : Task.CompletedTask;
        }

        public Task<CapabilityResult> InvokeAsync(
            CapabilityRequest request,
            CancellationToken cancellationToken)
        {
            CapabilityCallContext context = GetResolverContext(request == null ? null : request.Context);
            return ResolveConnection(context).InvokeAsync(request, cancellationToken);
        }

        IReadOnlyList<CapabilityDescriptor> ICapabilityInvocationBinding.BindInvocation(
            CapabilityCallContext context,
            out Func<CapabilityRequest, CancellationToken, Task<CapabilityResult>> invoke)
        {
            context = GetResolverContext(context);
            IRemoteCapabilityConnection connection = ResolveConnection(context);
            lock (_discoverySync)
            {
                DiscoveryScope scope = FindScopeLocked(connection, context);
                invoke = connection.InvokeAsync;
                bool stale = IsScopeStale(scope);
                return stale ? Array.Empty<CapabilityDescriptor>() : scope == null
                    ? Array.Empty<CapabilityDescriptor>()
                    : scope.Capabilities;
            }
        }

        private async Task RefreshResolvedAsync(
            CapabilityCallContext context,
            IRemoteCapabilityConnection connection,
            CancellationToken cancellationToken)
        {
            DiscoveryScope scope;
            int generation;
            lock (_discoverySync)
            {
                scope = GetOrCreateScopeLocked(connection, context);
                generation = ++scope.RequestedGeneration;
            }

            IReadOnlyList<CapabilityDescriptor> discovered;
            try
            {
                discovered = await connection.DiscoverAsync(cancellationToken).ConfigureAwait(false)
                    ?? Array.Empty<CapabilityDescriptor>();
            }
            catch
            {
                MarkRefreshFailed(scope, generation);
                throw;
            }

            DateTimeOffset completedUtc = _clock.UtcNow;
            CommitDiscovery(scope, generation, CloneDescriptors(discovered), completedUtc);
        }

        private static IReadOnlyList<CapabilityDescriptor> CloneDescriptors(IReadOnlyList<CapabilityDescriptor> source)
        {
            var copy = new CapabilityDescriptor[source.Count];
            for (int i = 0; i < source.Count; i++)
                copy[i] = source[i]?.Clone();
            return copy;
        }

        private CapabilityCallContext GetResolverContext(CapabilityCallContext requestContext)
        {
            return requestContext ?? (_contextProvider == null ? null : _contextProvider.GetContext())
                ?? new CapabilityCallContext { Origin = CapabilityOrigin.Remote };
        }

        private IRemoteCapabilityConnection ResolveConnection(CapabilityCallContext context)
        {
            return _connectionResolver.Resolve(context)
                ?? throw new InvalidOperationException("The remote capability connection resolver returned null.");
        }

        private DiscoveryScope GetCurrentScope()
        {
            CapabilityCallContext context = GetResolverContext(null);
            IRemoteCapabilityConnection connection = ResolveConnection(context);
            lock (_discoverySync) return FindScopeLocked(connection, context);
        }

        private DiscoveryScope FindScopeLocked(
            IRemoteCapabilityConnection connection,
            CapabilityCallContext context)
        {
            DiscoveryScopeKey key = CreateScopeKey(connection, context);
            DiscoveryScope scope;
            if (!_discoveryScopes.TryGetValue(key, out scope))
                return null;
            scope.LastAccess = ++_scopeAccessCounter;
            return scope;
        }

        private DiscoveryScope GetOrCreateScopeLocked(
            IRemoteCapabilityConnection connection,
            CapabilityCallContext context)
        {
            DiscoveryScope scope = FindScopeLocked(connection, context);
            if (scope != null)
                return scope;

            scope = new DiscoveryScope(CreateScopeKey(connection, context))
            {
                LastAccess = ++_scopeAccessCounter
            };
            _discoveryScopes.Add(scope.Key, scope);
            while (_discoveryScopes.Count > MaximumDiscoveryScopeCount)
                EvictLeastRecentlyUsedScopeLocked();
            return scope;
        }

        private DiscoveryScopeKey CreateScopeKey(
            IRemoteCapabilityConnection connection,
            CapabilityCallContext context)
        {
            return _useAllScopes
                ? DiscoveryScopeKey.AllScopes(connection)
                : DiscoveryScopeKey.ForContext(connection, context);
        }

        private void EvictLeastRecentlyUsedScopeLocked()
        {
            DiscoveryScope oldest = null;
            foreach (DiscoveryScope candidate in _discoveryScopes.Values)
            {
                if (oldest == null || candidate.LastAccess < oldest.LastAccess)
                    oldest = candidate;
            }
            if (oldest != null)
                _discoveryScopes.Remove(oldest.Key);
        }

        private bool IsScopeStale(DiscoveryScope scope)
        {
            lock (_discoverySync)
            {
                if (scope == null || !scope.LastSuccessfulRefreshUtc.HasValue ||
                    !scope.LastRefreshSucceeded)
                    return true;
                if (!_discoveryTimeToLive.HasValue)
                    return false;
                return _clock.UtcNow - scope.LastSuccessfulRefreshUtc.Value >= _discoveryTimeToLive.Value;
            }
        }

        private void MarkRefreshFailed(DiscoveryScope scope, int generation)
        {
            lock (_discoverySync)
            {
                if (!IsCurrentScopeLocked(scope) || generation != scope.RequestedGeneration)
                    return;
                scope.LastRefreshSucceeded = false;
            }
        }

        private void CommitDiscovery(
            DiscoveryScope scope,
            int generation,
            IReadOnlyList<CapabilityDescriptor> discovered,
            DateTimeOffset completedUtc)
        {
            lock (_discoverySync)
            {
                if (!IsCurrentScopeLocked(scope) || generation != scope.RequestedGeneration)
                    return;
                scope.Capabilities = discovered;
                scope.AppliedGeneration = generation;
                scope.LastSuccessfulRefreshUtc = completedUtc;
                scope.LastRefreshSucceeded = true;
            }
        }

        private bool IsCurrentScopeLocked(DiscoveryScope scope)
        {
            DiscoveryScope current;
            return _discoveryScopes.TryGetValue(scope.Key, out current) && ReferenceEquals(current, scope);
        }
    }
}
