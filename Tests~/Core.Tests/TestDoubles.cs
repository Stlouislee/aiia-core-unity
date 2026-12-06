using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using AIIA.Core.Connectivity;

namespace AIIA.Core.Tests
{
    internal static class TestData
    {
        internal static CapabilityDescriptor Descriptor(
            string id,
            CapabilityEffect effect = CapabilityEffect.ReadOnly,
            string deviceId = "descriptor-device",
            string providerId = "builtin")
        {
            return new CapabilityDescriptor
            {
                Id = id,
                Effect = effect,
                DeviceId = deviceId,
                ProviderId = providerId
            };
        }

        internal static CapabilityCallContext Context(
            bool allowStateMutation = false,
            bool allowExternalSideEffects = false)
        {
            return new CapabilityCallContext
            {
                Origin = CapabilityOrigin.Mcp,
                PrincipalId = "test-principal",
                IsAuthenticated = true,
                AllowStateMutation = allowStateMutation,
                AllowExternalSideEffects = allowExternalSideEffects
            };
        }

        internal static CapabilityRequest Request(
            string id,
            string target = "local",
            CapabilityCallContext context = null,
            int timeoutMilliseconds = 1000)
        {
            return new CapabilityRequest
            {
                Id = id,
                Target = target,
                ArgumentsJson = "{\"value\":42}",
                TimeoutMilliseconds = timeoutMilliseconds,
                Context = context ?? TestData.Context(true, true)
            };
        }
    }

    internal sealed class StubCapabilityProvider : ICapabilityProvider
    {
        private readonly IReadOnlyList<CapabilityDescriptor> _descriptors;
        private readonly Func<CapabilityRequest, CancellationToken, Task<CapabilityResult>> _invokeAsync;
        private int _invocationCount;

        internal StubCapabilityProvider(
            IEnumerable<CapabilityDescriptor> descriptors,
            Func<CapabilityRequest, CancellationToken, Task<CapabilityResult>> invokeAsync = null)
        {
            _descriptors = descriptors == null
                ? Array.Empty<CapabilityDescriptor>()
                : new List<CapabilityDescriptor>(descriptors);
            _invokeAsync = invokeAsync;
        }

        internal int InvocationCount { get { return Volatile.Read(ref _invocationCount); } }
        internal CapabilityRequest LastRequest { get; private set; }
        internal CancellationToken LastCancellationToken { get; private set; }

        public IReadOnlyList<CapabilityDescriptor> GetCapabilities()
        {
            return _descriptors;
        }

        public Task<CapabilityResult> InvokeAsync(
            CapabilityRequest request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _invocationCount);
            LastRequest = request;
            LastCancellationToken = cancellationToken;
            return _invokeAsync == null
                ? Task.FromResult(CapabilityResult.Ok("\"" + request.Id + "\""))
                : _invokeAsync(request, cancellationToken);
        }
    }

    internal sealed class DenyCapabilityPolicy : ICapabilityExecutionPolicy
    {
        private readonly string _capabilityId;

        internal DenyCapabilityPolicy(string capabilityId)
        {
            _capabilityId = capabilityId;
        }

        public CapabilityPolicyDecision Evaluate(
            CapabilityDescriptor descriptor,
            CapabilityCallContext context)
        {
            return string.Equals(descriptor.Id, _capabilityId, StringComparison.OrdinalIgnoreCase)
                ? CapabilityPolicyDecision.Deny("Denied by the host policy.")
                : CapabilityPolicyDecision.Allow();
        }
    }

    internal sealed class StubRemoteCapabilityConnection : IRemoteCapabilityConnection
    {
        private readonly Func<CancellationToken, Task<IReadOnlyList<CapabilityDescriptor>>> _discoverAsync;
        private readonly Func<CapabilityRequest, CancellationToken, Task<CapabilityResult>> _invokeAsync;
        private int _discoveryCount;

        internal StubRemoteCapabilityConnection(
            Func<CancellationToken, Task<IReadOnlyList<CapabilityDescriptor>>> discoverAsync,
            Func<CapabilityRequest, CancellationToken, Task<CapabilityResult>> invokeAsync = null)
        {
            _discoverAsync = discoverAsync;
            _invokeAsync = invokeAsync;
        }

        internal int DiscoveryCount { get { return Volatile.Read(ref _discoveryCount); } }
        internal CapabilityRequest LastRequest { get; private set; }
        internal CancellationToken LastCancellationToken { get; private set; }

        public Task<IReadOnlyList<CapabilityDescriptor>> DiscoverAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _discoveryCount);
            return _discoverAsync(cancellationToken);
        }

        public Task<CapabilityResult> InvokeAsync(
            CapabilityRequest request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastCancellationToken = cancellationToken;
            return _invokeAsync == null
                ? Task.FromResult(CapabilityResult.Ok())
                : _invokeAsync(request, cancellationToken);
        }
    }
}
