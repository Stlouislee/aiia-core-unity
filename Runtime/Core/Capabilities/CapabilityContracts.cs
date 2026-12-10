using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AIIA.Core.Capabilities
{
    /// <summary>Describes where a capability expects to execute.</summary>
    public enum ExecutionAffinity
    {
        Any = 0,
        MainThread = 1,
        Background = 2,
        Remote = 3
    }

    /// <summary>Classifies a capability for discovery and authorization.</summary>
    public enum CapabilityEffect
    {
        ReadOnly = 0,
        StateMutation = 1,
        ExternalSideEffect = 2
    }

    /// <summary>Identifies the transport-independent origin of a call.</summary>
    public enum CapabilityOrigin
    {
        InProcess = 0,
        Mcp = 1,
        A2A = 2,
        WebSocket = 3,
        Remote = 4
    }

    /// <summary>A stable, serializable description of an invokable capability.</summary>
    public sealed class CapabilityDescriptor
    {
        public string Id { get; set; }
        public string Version { get; set; } = "1.0";
        public string Description { get; set; } = string.Empty;
        public string InputSchema { get; set; } = "{\"type\":\"object\",\"properties\":{}}";
        public string OutputSchema { get; set; } = "{}";
        public ExecutionAffinity Affinity { get; set; }
        public CapabilityEffect Effect { get; set; }
        public string DeviceId { get; set; } = "local";
        public string ProviderId { get; set; } = string.Empty;

        public CapabilityDescriptor Clone()
        {
            return (CapabilityDescriptor)MemberwiseClone();
        }
    }

    /// <summary>
    /// Trusted call metadata supplied by the host or transport adapter. Callers cannot
    /// elevate permissions by adding headers to their serialized arguments.
    /// </summary>
    public sealed class CapabilityCallContext
    {
        public CapabilityOrigin Origin { get; set; }
        public string PrincipalId { get; set; } = "anonymous";
        public string SessionId { get; set; } = string.Empty;
        public bool IsAuthenticated { get; set; }
        public bool AllowStateMutation { get; set; }
        public bool AllowExternalSideEffects { get; set; }
        public string AgentId { get; set; }
        public string RoleId { get; set; }
        public string BindingScope { get; set; }
        public EntityRef Entity { get; set; }

        public CapabilityCallContext Clone()
        {
            return new CapabilityCallContext
            {
                Origin = Origin,
                PrincipalId = PrincipalId,
                SessionId = SessionId,
                IsAuthenticated = IsAuthenticated,
                AllowStateMutation = AllowStateMutation,
                AllowExternalSideEffects = AllowExternalSideEffects,
                AgentId = AgentId,
                RoleId = RoleId,
                BindingScope = BindingScope,
                Entity = Entity == null ? null : Entity.Clone()
            };
        }

        public static CapabilityCallContext CreateInProcess(
            string principalId = "embedded-agent",
            bool allowStateMutation = true,
            bool allowExternalSideEffects = true)
        {
            return new CapabilityCallContext
            {
                Origin = CapabilityOrigin.InProcess,
                PrincipalId = principalId,
                IsAuthenticated = true,
                AllowStateMutation = allowStateMutation,
                AllowExternalSideEffects = allowExternalSideEffects
            };
        }
    }

    /// <summary>Describes whether an invocation's final outcome is known.</summary>
    public enum CapabilityOutcome
    {
        Succeeded = 0,
        Failed = 1,
        Unknown = 2
    }

    /// <summary>A transport-independent capability invocation.</summary>
    public sealed class CapabilityRequest
    {
        public string Id { get; set; }
        public string Target { get; set; } = "local";
        public string ArgumentsJson { get; set; } = "{}";
        public int TimeoutMilliseconds { get; set; } = 30000;
        public CapabilityCallContext Context { get; set; } = new CapabilityCallContext();

        /// <summary>Optional caller correlation id. The runtime does not generate or require one.</summary>
        public string RequestId { get; set; }

        /// <summary>
        /// Optional provider-defined idempotency key. The same value is retained on explicit retries;
        /// legacy providers may ignore it.
        /// </summary>
        public string IdempotencyKey { get; set; }

        internal object CacheRegistration { get; set; }
    }

    /// <summary>A protocol-neutral invocation result.</summary>
    public sealed class CapabilityResult
    {
        public bool Success { get; set; }
        public string OutputJson { get; set; } = "null";
        public string ErrorCode { get; set; }
        public string ErrorMessage { get; set; }

        /// <summary>
        /// Explicit outcome information. Null is the backward-compatible value for results assembled
        /// directly by old providers; Unknown means execution may have occurred and must not be
        /// presented as a definite failure or safe-to-repeat mutation.
        /// </summary>
        public CapabilityOutcome? Outcome { get; set; }

        public static CapabilityResult Ok(string outputJson = "null")
        {
            return new CapabilityResult
            {
                Success = true,
                OutputJson = string.IsNullOrWhiteSpace(outputJson) ? "null" : outputJson,
                Outcome = CapabilityOutcome.Succeeded
            };
        }

        public static CapabilityResult Error(string code, string message, string outputJson = "null")
        {
            return CreateResult(false, CapabilityOutcome.Failed, code, message, outputJson);
        }

        public static CapabilityResult Unknown(string code, string message, string outputJson = "null")
        {
            return CreateResult(false, CapabilityOutcome.Unknown, code, message, outputJson);
        }

        private static CapabilityResult CreateResult(
            bool success,
            CapabilityOutcome outcome,
            string code,
            string message,
            string outputJson)
        {
            return new CapabilityResult
            {
                Success = success,
                ErrorCode = string.IsNullOrWhiteSpace(code) ? CapabilityErrorCodes.ExecutionFailed : code,
                ErrorMessage = message ?? string.Empty,
                OutputJson = string.IsNullOrWhiteSpace(outputJson) ? "null" : outputJson,
                Outcome = outcome
            };
        }
    }

    public static class CapabilityErrorCodes
    {
        public const string InvalidRequest = "invalid_request";
        public const string NotFound = "capability_not_found";
        public const string DeviceNotFound = "device_not_found";
        public const string PermissionDenied = "permission_denied";
        public const string Timeout = "capability_timeout";
        public const string Cancelled = "capability_cancelled";
        public const string ExecutionFailed = "capability_execution_failed";
        public const string Unavailable = "capability_unavailable";
        public const string OutcomeUnknown = "capability_outcome_unknown";
        public const string ApprovalRequired = "approval_required";
        public const string ApprovalDenied = "approval_denied";
    }

    public interface ICapabilityProvider
    {
        IReadOnlyList<CapabilityDescriptor> GetCapabilities();

        Task<CapabilityResult> InvokeAsync(
            CapabilityRequest request,
            CancellationToken cancellationToken);
    }

    /// <summary>Optional discovery contract for providers with caller-specific visibility.</summary>
    public interface ICapabilityContextAwareProvider
    {
        IReadOnlyList<CapabilityDescriptor> GetCapabilities(CapabilityCallContext context);
    }

    internal interface ICapabilityInvocationBinding
    {
        IReadOnlyList<CapabilityDescriptor> BindInvocation(
            CapabilityCallContext context,
            out Func<CapabilityRequest, CancellationToken, Task<CapabilityResult>> invoke);
    }

    /// <summary>
    /// Explicit opt-in retry decisions. Returning null stops retrying. The runtime additionally
    /// refuses retries for StateMutation and ExternalSideEffect capabilities without an idempotency
    /// key, even when this policy requests one.
    /// </summary>
    public interface ICapabilityRetryPolicy
    {
        TimeSpan? GetRetryDelay(
            CapabilityDescriptor descriptor,
            CapabilityRequest request,
            CapabilityResult result,
            int completedAttempts);
    }

    public readonly struct CapabilityPolicyDecision
    {
        public bool IsAllowed { get; }
        public string Reason { get; }

        private CapabilityPolicyDecision(bool isAllowed, string reason)
        {
            IsAllowed = isAllowed;
            Reason = reason;
        }

        public static CapabilityPolicyDecision Allow()
        {
            return new CapabilityPolicyDecision(true, null);
        }

        public static CapabilityPolicyDecision Deny(string reason)
        {
            return new CapabilityPolicyDecision(false, reason ?? "Capability execution was denied.");
        }
    }

    /// <summary>One policy pipeline for every transport and in-process caller.</summary>
    public interface ICapabilityExecutionPolicy
    {
        CapabilityPolicyDecision Evaluate(
            CapabilityDescriptor descriptor,
            CapabilityCallContext context);
    }

    /// <summary>Enforces effect permissions without coupling policy to a protocol.</summary>
    public sealed class DefaultCapabilityExecutionPolicy : ICapabilityExecutionPolicy
    {
        public CapabilityPolicyDecision Evaluate(
            CapabilityDescriptor descriptor,
            CapabilityCallContext context)
        {
            if (descriptor == null || context == null)
            {
                return CapabilityPolicyDecision.Deny("A descriptor and trusted call context are required.");
            }

            if (descriptor.Effect != CapabilityEffect.ReadOnly && !context.AllowStateMutation)
            {
                return CapabilityPolicyDecision.Deny(
                    "State mutation is disabled for " + descriptor.Id + ".");
            }

            if (descriptor.Effect == CapabilityEffect.ExternalSideEffect && !context.AllowExternalSideEffects)
            {
                return CapabilityPolicyDecision.Deny(
                    "External side effects are disabled for " + descriptor.Id + ".");
            }

            return CapabilityPolicyDecision.Allow();
        }
    }
}
