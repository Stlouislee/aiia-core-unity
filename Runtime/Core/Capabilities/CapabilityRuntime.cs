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
        private readonly List<ICapabilityInterceptor> _interceptors = new List<ICapabilityInterceptor>();
        private IApprovalProvider _approvalProvider;
        private TimeSpan _approvalTimeout = TimeSpan.FromSeconds(30);

        public void AddInterceptor(ICapabilityInterceptor interceptor)
        {
            if (interceptor == null) throw new ArgumentNullException(nameof(interceptor));
            lock (_sync) _interceptors.Add(interceptor);
        }

        public void SetApprovalProvider(IApprovalProvider provider, TimeSpan? timeout = null)
        {
            lock (_sync)
            {
                _approvalProvider = provider;
                if (timeout.HasValue)
                {
                    if (timeout.Value <= TimeSpan.Zero)
                        throw new ArgumentOutOfRangeException(nameof(timeout), "Approval timeout must be positive.");
                    _approvalTimeout = timeout.Value;
                }
            }
        }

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
                    if (EvaluateInterceptors(descriptor, null, context, true).Kind == CapabilityInterceptKind.Deny)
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
            CapabilityDescriptor descriptor = FindDescriptor(descriptors, request.Id, registration.DeviceId);

            if (descriptor == null)
            {
                if (registration.Provider is IRefreshableCapabilityProvider refreshable &&
                    registration.Provider is ICapabilityMissingReason missing &&
                    missing.TryGetMissingReason(request.Context, request.Id, out string missingCode, out string missingMessage))
                {
                    try
                    {
                        await refreshable.RefreshIfStaleAsync(request.Context, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        return CapabilityResult.Error(missingCode, missingMessage);
                    }
                    descriptors = registration.Provider is ICapabilityInvocationBinding rebound
                        ? rebound.BindInvocation(request.Context, out invoke)
                        : GetProviderCapabilities(registration.Provider, request.Context);
                    descriptor = FindDescriptor(descriptors, request.Id, registration.DeviceId);
                    if (descriptor == null)
                        return CapabilityResult.Error(missingCode, missingMessage);
                }
                else
                {
                    return CapabilityResult.Error(CapabilityErrorCodes.NotFound,
                        "Capability '" + request.Id + "' was not found on device '" + targetAddress.DeviceId + "'.");
                }
            }

            if (!IsAllowed(descriptor, request.Context, out string denialReason))
                return CapabilityResult.Error(CapabilityErrorCodes.PermissionDenied, denialReason);

            CapabilityInterceptDecision intercept = await EvaluateInterceptorsAsync(
                descriptor, request, cancellationToken).ConfigureAwait(false);
            if (intercept.Kind != CapabilityInterceptKind.Deny &&
                intercept.Kind != CapabilityInterceptKind.RequireApproval &&
                HighRiskMutation.RequiresApproval(descriptor.Id ?? request.Id))
            {
                intercept = CapabilityInterceptDecision.RequireApproval("High-risk mutation requires approval.");
            }
            if (intercept.Kind == CapabilityInterceptKind.Deny)
            {
                await ObserveAsync(descriptor, request, intercept.Kind.ToString(), intercept.Reason, null, cancellationToken)
                    .ConfigureAwait(false);
                return CapabilityResult.Error(CapabilityErrorCodes.PermissionDenied, intercept.Reason);
            }
            if (intercept.Kind == CapabilityInterceptKind.RequireApproval)
            {
                CapabilityResult denied = await ResolveApprovalAsync(descriptor, request, intercept, cancellationToken)
                    .ConfigureAwait(false);
                if (denied != null)
                {
                    await ObserveAsync(descriptor, request, "Deny", denied.ErrorMessage, denied, cancellationToken)
                        .ConfigureAwait(false);
                    return denied;
                }
            }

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
                if (completedAttempts == 1)
                {
                    await ObserveAsync(descriptor, request, "Allow", null, result, cancellationToken)
                        .ConfigureAwait(false);
                }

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

            // An idempotency key does not prove that a provider honors idempotency. In particular,
            // a legacy provider can receive then ignore the key. Unknown mutations must not replay.
            if (descriptor.Effect != CapabilityEffect.ReadOnly &&
                result.Outcome == CapabilityOutcome.Unknown)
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

        private static CapabilityDescriptor FindDescriptor(
            IReadOnlyList<CapabilityDescriptor> descriptors,
            string capabilityId,
            string deviceId)
        {
            if (descriptors == null) return null;
            for (int i = 0; i < descriptors.Count; i++)
            {
                if (descriptors[i] != null &&
                    string.Equals(descriptors[i].Id, capabilityId, StringComparison.OrdinalIgnoreCase))
                {
                    CapabilityDescriptor descriptor = descriptors[i].Clone();
                    descriptor.DeviceId = deviceId;
                    return descriptor;
                }
            }
            return null;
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
                Context = context.Clone(),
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

        private CapabilityInterceptDecision EvaluateInterceptors(
            CapabilityDescriptor descriptor,
            CapabilityRequest request,
            CapabilityCallContext context,
            bool isDiscovery)
        {
            ICapabilityInterceptor[] interceptors = SnapshotInterceptors();
            var interceptContext = new CapabilityInterceptContext
            {
                Descriptor = descriptor,
                Request = request,
                CallContext = context,
                IsDiscovery = isDiscovery
            };
            CapabilityInterceptDecision approval = null;
            for (int i = 0; i < interceptors.Length; i++)
            {
                CapabilityInterceptDecision decision = interceptors[i].Evaluate(interceptContext);
                if (decision == null || decision.Kind == CapabilityInterceptKind.Allow)
                    continue;
                if (decision.Kind == CapabilityInterceptKind.Deny)
                    return decision;
                approval = decision;
            }
            return approval ?? CapabilityInterceptDecision.Allow();
        }

        private static void ObserveDetachedApproval(Task<bool> approval)
        {
            _ = approval.ContinueWith(
                task => { _ = task.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        private async Task<CapabilityInterceptDecision> EvaluateInterceptorsAsync(
            CapabilityDescriptor descriptor,
            CapabilityRequest request,
            CancellationToken cancellationToken)
        {
            ICapabilityInterceptor[] interceptors = SnapshotInterceptors();
            var interceptContext = new CapabilityInterceptContext
            {
                Descriptor = descriptor,
                Request = request,
                CallContext = request.Context,
                IsDiscovery = false
            };
            var approvals = new List<CapabilityInterceptDecision>();
            for (int i = 0; i < interceptors.Length; i++)
            {
                CapabilityInterceptDecision decision = await interceptors[i]
                    .BeforeAsync(interceptContext, cancellationToken)
                    .ConfigureAwait(false);
                if (decision == null || decision.Kind == CapabilityInterceptKind.Allow)
                    continue;
                if (decision.Kind == CapabilityInterceptKind.Deny)
                    return decision;
                approvals.Add(decision);
            }
            return approvals.Count == 0
                ? CapabilityInterceptDecision.Allow()
                : approvals[approvals.Count - 1];
        }

        private async Task<CapabilityResult> ResolveApprovalAsync(
            CapabilityDescriptor descriptor,
            CapabilityRequest request,
            CapabilityInterceptDecision decision,
            CancellationToken cancellationToken)
        {
            IApprovalProvider provider;
            TimeSpan timeout;
            lock (_sync)
            {
                provider = _approvalProvider;
                timeout = _approvalTimeout;
            }
            if (provider == null)
            {
                return CapabilityResult.Error(
                    CapabilityErrorCodes.ApprovalRequired,
                    "Capability '" + descriptor.Id + "' requires approval, and no approval provider is configured.");
            }

            using (var timeoutCts = new CancellationTokenSource(timeout))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token))
            {
                bool approved;
                Task<bool> approvalTask = null;
                try
                {
                    approvalTask = provider.ApproveAsync(new CapabilityApprovalRequest
                    {
                        ApprovalId = string.IsNullOrWhiteSpace(request.RequestId)
                            ? Guid.NewGuid().ToString("N")
                            : request.RequestId,
                        Descriptor = descriptor,
                        Request = request,
                        Reason = decision.Reason
                    }, linked.Token);
                    approvalTask = approvalTask ?? Task.FromResult(false);
                    Task deadline = Task.Delay(Timeout.Infinite, linked.Token);
                    Task completed = await Task.WhenAny(approvalTask, deadline).ConfigureAwait(false);
                    if (completed != approvalTask)
                    {
                        ObserveDetachedApproval(approvalTask);
                        cancellationToken.ThrowIfCancellationRequested();
                        approved = false;
                    }
                    else
                    {
                        approved = await approvalTask.ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    approved = false;
                }
                if (approved) return null;
                return CapabilityResult.Error(
                    CapabilityErrorCodes.ApprovalDenied,
                    "Capability '" + descriptor.Id + "' was not approved.");
            }
        }

        private async Task ObserveAsync(
            CapabilityDescriptor descriptor,
            CapabilityRequest request,
            string decision,
            string reason,
            CapabilityResult result,
            CancellationToken cancellationToken)
        {
            ICapabilityInterceptor[] interceptors = SnapshotInterceptors();
            if (interceptors.Length == 0) return;
            var record = new CapabilityInvocationRecord
            {
                RequestId = request.RequestId,
                AgentId = request.Context == null ? null : request.Context.AgentId,
                PrincipalId = request.Context == null ? null : request.Context.PrincipalId,
                SessionId = request.Context == null ? null : request.Context.SessionId,
                CapabilityId = descriptor == null ? request.Id : descriptor.Id,
                ArgumentsJson = request.ArgumentsJson,
                Decision = decision,
                DecisionReason = reason,
                Success = result != null && result.Success,
                ErrorCode = result == null ? null : result.ErrorCode,
                OutputJson = result == null ? null : result.OutputJson
            };
            for (int i = 0; i < interceptors.Length; i++)
            {
                try
                {
                    await interceptors[i].AfterAsync(record, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    // An audit sink must not hide the capability result.
                }
            }
        }

        private ICapabilityInterceptor[] SnapshotInterceptors()
        {
            lock (_sync)
            {
                var snapshot = new ICapabilityInterceptor[_interceptors.Count];
                _interceptors.CopyTo(snapshot, 0);
                return snapshot;
            }
        }
    }
}
