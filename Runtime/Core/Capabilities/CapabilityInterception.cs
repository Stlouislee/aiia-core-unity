using System;
using System.Threading;
using System.Threading.Tasks;

namespace AIIA.Core.Capabilities
{
    public enum CapabilityInterceptKind
    {
        Allow = 0,
        Deny = 1,
        RequireApproval = 2
    }

    /// <summary>Delete-style mutations require approval unless a caller has already denied them.</summary>
    public static class HighRiskMutation
    {
        public static bool RequiresApproval(string capabilityId)
        {
            if (string.IsNullOrWhiteSpace(capabilityId)) return false;
            string id = capabilityId;
            int split = id.LastIndexOf("__", StringComparison.Ordinal);
            if (split >= 0 && split + 2 < id.Length)
                id = id.Substring(split + 2);
            return string.Equals(id, "delete", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(id, "delete_object", StringComparison.OrdinalIgnoreCase);
        }
    }

    public sealed class CapabilityInterceptDecision
    {
        public CapabilityInterceptKind Kind { get; private set; }
        public string Reason { get; private set; }

        public static CapabilityInterceptDecision Allow()
        {
            return new CapabilityInterceptDecision { Kind = CapabilityInterceptKind.Allow };
        }

        public static CapabilityInterceptDecision Deny(string reason)
        {
            return new CapabilityInterceptDecision
            {
                Kind = CapabilityInterceptKind.Deny,
                Reason = string.IsNullOrWhiteSpace(reason) ? "Capability execution was denied." : reason
            };
        }

        public static CapabilityInterceptDecision RequireApproval(string reason)
        {
            return new CapabilityInterceptDecision
            {
                Kind = CapabilityInterceptKind.RequireApproval,
                Reason = string.IsNullOrWhiteSpace(reason) ? "This capability requires approval." : reason
            };
        }
    }

    public sealed class CapabilityInterceptContext
    {
        public CapabilityDescriptor Descriptor { get; set; }
        public CapabilityRequest Request { get; set; }
        public CapabilityCallContext CallContext { get; set; }
        public bool IsDiscovery { get; set; }
    }

    public sealed class CapabilityApprovalRequest
    {
        public string ApprovalId { get; set; }
        public CapabilityDescriptor Descriptor { get; set; }
        public CapabilityRequest Request { get; set; }
        public string Reason { get; set; }
    }

    public sealed class CapabilityInvocationRecord
    {
        public string RequestId { get; set; }
        public string AgentId { get; set; }
        public string PrincipalId { get; set; }
        public string SessionId { get; set; }
        public string CapabilityId { get; set; }
        public string ArgumentsJson { get; set; }
        public string Decision { get; set; }
        public string DecisionReason { get; set; }
        public bool Success { get; set; }
        public string ErrorCode { get; set; }
        public string OutputJson { get; set; }
        public long DurationMilliseconds { get; set; }
    }

    public interface ICapabilityInterceptor
    {
        CapabilityInterceptDecision Evaluate(CapabilityInterceptContext context);

        Task<CapabilityInterceptDecision> BeforeAsync(
            CapabilityInterceptContext context,
            CancellationToken cancellationToken);

        Task AfterAsync(CapabilityInvocationRecord record, CancellationToken cancellationToken);
    }

    public interface IApprovalProvider
    {
        Task<bool> ApproveAsync(CapabilityApprovalRequest request, CancellationToken cancellationToken);
    }

    public interface IRefreshableCapabilityProvider
    {
        Task RefreshIfStaleAsync(CapabilityCallContext context, CancellationToken cancellationToken);
    }

    public interface ICapabilityMissingReason
    {
        bool TryGetMissingReason(
            CapabilityCallContext context,
            string capabilityId,
            out string errorCode,
            out string message);
    }

    /// <summary>Base interceptor. Discovery uses <see cref="Evaluate"/>; invocation uses <see cref="BeforeAsync"/>.</summary>
    public abstract class CapabilityInterceptor : ICapabilityInterceptor
    {
        public virtual CapabilityInterceptDecision Evaluate(CapabilityInterceptContext context)
        {
            return CapabilityInterceptDecision.Allow();
        }

        public virtual Task<CapabilityInterceptDecision> BeforeAsync(
            CapabilityInterceptContext context,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Evaluate(context));
        }

        public virtual Task AfterAsync(CapabilityInvocationRecord record, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}
