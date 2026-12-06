using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AIIA.Core.Capabilities
{
    /// <summary>
    /// Discovers, authorizes and invokes local or remote capabilities. Transports adapt to
    /// this runtime; they do not own the underlying operation or its authorization path.
    /// </summary>
    public sealed class CapabilityRuntime
    {
        private sealed class Registration
        {
            public ICapabilityProvider Provider;
            public string DeviceId;
            public readonly object CacheIdentity = new object();
        }

        private readonly object _sync = new object();
        private readonly Dictionary<string, Registration> _providers =
            new Dictionary<string, Registration>(StringComparer.OrdinalIgnoreCase);
        private readonly List<ICapabilityExecutionPolicy> _policies =
            new List<ICapabilityExecutionPolicy>();
        private readonly ICapabilityRetryPolicy _retryPolicy;
        private readonly ICapabilityResultCache _resultCache;

        public CapabilityRuntime(
            IEnumerable<ICapabilityExecutionPolicy> policies = null,
            ICapabilityRetryPolicy retryPolicy = null,
            ICapabilityResultCache resultCache = null)
        {
            _retryPolicy = retryPolicy;
            _resultCache = resultCache;
            _policies.Add(new DefaultCapabilityExecutionPolicy());
            if (policies != null)
            {
                foreach (ICapabilityExecutionPolicy policy in policies)
                {
                    if (policy != null)
                        _policies.Add(policy);
                }
            }
        }

        public void RegisterProvider(ICapabilityProvider provider, string deviceId = "local")
        {
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            if (string.IsNullOrWhiteSpace(deviceId)) throw new ArgumentException("Device id is required.", nameof(deviceId));

            lock (_sync)
            {
                if (_providers.ContainsKey(deviceId))
                    throw new InvalidOperationException("A capability provider is already registered for device '" + deviceId + "'.");
                _providers.Add(deviceId, new Registration { Provider = provider, DeviceId = deviceId });
            }
        }

        public bool UnregisterProvider(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return false;
            lock (_sync) return _providers.Remove(deviceId);
        }

        public IReadOnlyList<CapabilityDescriptor> ListCapabilities(CapabilityCallContext context = null)
        {
            context = context ?? new CapabilityCallContext();
            Registration[] registrations = SnapshotProviders();
            var result = new List<CapabilityDescriptor>();

            for (int i = 0; i < registrations.Length; i++)
            {
                Registration registration = registrations[i];
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                IReadOnlyList<CapabilityDescriptor> descriptors =
                    GetProviderCapabilities(registration.Provider, context) ?? Array.Empty<CapabilityDescriptor>();

                for (int d = 0; d < descriptors.Count; d++)
                {
                    CapabilityDescriptor source = descriptors[d];
                    if (source == null || string.IsNullOrWhiteSpace(source.Id))
                        continue;

                    CapabilityDescriptor descriptor = source.Clone();
                    descriptor.DeviceId = registration.DeviceId;
                    if (!seen.Add(descriptor.Id))
                        continue;
                    if (!IsAllowed(descriptor, context, out _))
                        continue;
                    result.Add(descriptor);
                }
            }
            return result;
        }

        public async Task<CapabilityResult> InvokeAsync(
            CapabilityRequest request,
            CancellationToken cancellationToken)
        {
            if (request == null)
                return CapabilityResult.Error(CapabilityErrorCodes.InvalidRequest, "Capability request is required.");

            // Never mutate the caller's request while normalizing a URI or applying defaults.
            request = CloneRequest(request);
            string target = request.Target;
            if (string.IsNullOrWhiteSpace(target)) target = "local";
            CapabilityAddress targetAddress;
            if (target.TrimStart().StartsWith("aiia://", StringComparison.OrdinalIgnoreCase))
            {
                if (!CapabilityAddress.TryParse(target, out targetAddress))
                    return CapabilityResult.Error(CapabilityErrorCodes.InvalidRequest,
                        "Invalid AIIA capability address: " + target);
                request.Id = targetAddress.CapabilityId;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(request.Id))
                    return CapabilityResult.Error(CapabilityErrorCodes.InvalidRequest, "Capability id is required.");
                // A plain target names a device; a full AIIA URI names device + capability.
                targetAddress = new CapabilityAddress(target.Trim(), request.Id);
            }

            if (string.IsNullOrWhiteSpace(request.Id))
                return CapabilityResult.Error(CapabilityErrorCodes.InvalidRequest, "Capability id is required.");

            cancellationToken.ThrowIfCancellationRequested();
            Registration registration;
            lock (_sync) _providers.TryGetValue(targetAddress.DeviceId, out registration);
            if (registration == null)
                return CapabilityResult.Error(CapabilityErrorCodes.DeviceNotFound,
                    "No capability provider is registered for device '" + targetAddress.DeviceId + "'.");

            Func<CapabilityRequest, CancellationToken, Task<CapabilityResult>> invoke = registration.Provider.InvokeAsync;
            IReadOnlyList<CapabilityDescriptor> descriptors = registration.Provider is ICapabilityInvocationBinding binding
                ? binding.BindInvocation(request.Context, out invoke)
                : GetProviderCapabilities(registration.Provider, request.Context);
            descriptors = descriptors ?? Array.Empty<CapabilityDescriptor>();
            CapabilityDescriptor descriptor = null;
            for (int i = 0; i < descriptors.Count; i++)
            {
                if (descriptors[i] != null &&
                    string.Equals(descriptors[i].Id, request.Id, StringComparison.OrdinalIgnoreCase))
                {
                    descriptor = descriptors[i].Clone();
                    descriptor.DeviceId = registration.DeviceId;
                    break;
                }
            }

            if (descriptor == null)
                return CapabilityResult.Error(CapabilityErrorCodes.NotFound,
                    "Capability '" + request.Id + "' was not found on device '" + targetAddress.DeviceId + "'.");

            if (!IsAllowed(descriptor, request.Context, out string denialReason))
                return CapabilityResult.Error(CapabilityErrorCodes.PermissionDenied, denialReason);

            // A context-aware provider may switch its backing connection within one registration.
            ICapabilityResultCache cache = registration.Provider is ICapabilityContextAwareProvider
                ? null : _resultCache;
            request.CacheRegistration = registration.CacheIdentity;
            if (cache != null &&
                cache.TryGet(registration.DeviceId, descriptor, request, out CapabilityResult cachedResult))
            {
                return cachedResult;
            }

            int completedAttempts = 0;
            while (true)
            {
                CapabilityResult result;
                try
                {
                    result = await InvokeWithTimeoutAsync(invoke, request, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    result = CapabilityResult.Unknown(CapabilityErrorCodes.Timeout,
                        "Capability '" + request.Id + "' was canceled before a final outcome was observed. " +
                        "Its final outcome is unknown.");
                }
                catch (Exception ex)
                {
                    result = CapabilityResult.Error(CapabilityErrorCodes.ExecutionFailed,
                        ex.GetType().Name + ": " + ex.Message);
                }

                completedAttempts++;
                if (result != null && result.Success)
                    cache?.Store(registration.DeviceId, descriptor, request, result);

                TimeSpan? retryDelay;
                if (!TryGetRetryDelay(descriptor, request, result, completedAttempts, out retryDelay))
                    return result;

                cancellationToken.ThrowIfCancellationRequested();
                if (retryDelay.Value > TimeSpan.Zero)
                {
                    await Task.Delay(retryDelay.Value, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private bool TryGetRetryDelay(
            CapabilityDescriptor descriptor,
            CapabilityRequest request,
            CapabilityResult result,
            int completedAttempts,
            out TimeSpan? delay)
        {
            delay = null;
            if (_retryPolicy == null || result == null || result.Success)
                return false;

            // A policy is an explicit opt-in, never blanket permission to repeat a mutation.
            if (descriptor.Effect != CapabilityEffect.ReadOnly &&
                string.IsNullOrWhiteSpace(request.IdempotencyKey))
                return false;

            delay = _retryPolicy.GetRetryDelay(descriptor, request, result, completedAttempts);
            if (!delay.HasValue)
                return false;
            if (delay.Value < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(delay), "Retry delay cannot be negative.");
            return true;
        }

        private async Task<CapabilityResult> InvokeWithTimeoutAsync(
            Func<CapabilityRequest, CancellationToken, Task<CapabilityResult>> invoke,
            CapabilityRequest request,
            CancellationToken cancellationToken)
        {
            int timeout = request.TimeoutMilliseconds;
            if (timeout <= 0)
            {
                return await invoke(request, cancellationToken).ConfigureAwait(false)
                    ?? CapabilityResult.Error(CapabilityErrorCodes.ExecutionFailed, "Provider returned no result.");
            }

            using (var timeoutCts = new CancellationTokenSource(timeout))
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, timeoutCts.Token))
            {
                Task<CapabilityResult> invocation = invoke(request, linkedCts.Token);
                Task completed = await Task.WhenAny(invocation, Task.Delay(timeout, linkedCts.Token))
                    .ConfigureAwait(false);
                if (completed != invocation)
                {
                    if (cancellationToken.IsCancellationRequested)
                        cancellationToken.ThrowIfCancellationRequested();

                    ObserveFault(invocation);
                    return CapabilityResult.Unknown(CapabilityErrorCodes.Timeout,
                        "The runtime stopped waiting for capability '" + request.Id + "' after " +
                        timeout + " ms and requested cancellation. The provider may still be running; " +
                        "cancellation and the final outcome are unknown.");
                }

                cancellationToken.ThrowIfCancellationRequested();
                return await invocation.ConfigureAwait(false)
                    ?? CapabilityResult.Error(CapabilityErrorCodes.ExecutionFailed, "Provider returned no result.");
            }
        }

        private static IReadOnlyList<CapabilityDescriptor> GetProviderCapabilities(
            ICapabilityProvider provider,
            CapabilityCallContext context)
        {
            ICapabilityContextAwareProvider contextAware = provider as ICapabilityContextAwareProvider;
            return contextAware == null
                ? provider.GetCapabilities()
                : contextAware.GetCapabilities(context);
        }

        private bool IsAllowed(
            CapabilityDescriptor descriptor,
            CapabilityCallContext context,
            out string denialReason)
        {
            for (int i = 0; i < _policies.Count; i++)
            {
                CapabilityPolicyDecision decision = _policies[i].Evaluate(descriptor, context);
                if (!decision.IsAllowed)
                {
                    denialReason = string.IsNullOrWhiteSpace(decision.Reason)
                        ? "Capability execution was denied."
                        : decision.Reason;
                    return false;
                }
            }
            denialReason = null;
            return true;
        }

        private Registration[] SnapshotProviders()
        {
            lock (_sync)
            {
                var snapshot = new Registration[_providers.Count];
                _providers.Values.CopyTo(snapshot, 0);
                return snapshot;
            }
        }

        private static CapabilityRequest CloneRequest(CapabilityRequest request)
        {
            CapabilityCallContext context = request.Context ?? new CapabilityCallContext();
            return new CapabilityRequest
            {
                Id = request.Id,
                Target = request.Target,
                ArgumentsJson = request.ArgumentsJson,
                TimeoutMilliseconds = request.TimeoutMilliseconds,
                Context = new CapabilityCallContext
                {
                    Origin = context.Origin,
                    PrincipalId = context.PrincipalId,
                    SessionId = context.SessionId,
                    IsAuthenticated = context.IsAuthenticated,
                    AllowStateMutation = context.AllowStateMutation,
                    AllowExternalSideEffects = context.AllowExternalSideEffects
                },
                RequestId = request.RequestId,
                IdempotencyKey = request.IdempotencyKey
            };
        }

        private static void ObserveFault(Task task)
        {
            if (task == null) return;
            _ = task.ContinueWith(t => { _ = t.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }
}
