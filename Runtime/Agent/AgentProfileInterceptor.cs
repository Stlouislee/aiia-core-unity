using System;
using AIIA.Core.Agent;
using AIIA.Core.Capabilities;

namespace LiveLink.Agent
{
    /// <summary>
    /// Applies a per-agent capability profile. Profiles are looked up from the trusted AgentId,
    /// never from a model-supplied argument.
    /// </summary>
    public sealed class AgentProfileInterceptor : CapabilityInterceptor
    {
        private readonly Func<string, AgentCapabilityProfile> _profiles;

        public AgentProfileInterceptor(Func<string, AgentCapabilityProfile> profiles)
        {
            _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        }

        public override CapabilityInterceptDecision Evaluate(CapabilityInterceptContext context)
        {
            string agentId = context == null || context.CallContext == null ? null : context.CallContext.AgentId;
            if (string.IsNullOrWhiteSpace(agentId))
                return CapabilityInterceptDecision.Deny("A nonempty AgentId is required for profile-checked capability calls.");
            AgentCapabilityProfile profile = _profiles(agentId);
            if (profile == null)
                return CapabilityInterceptDecision.Deny("Agent '" + agentId + "' has no registered capability profile.");
            string capabilityId = context.Descriptor == null ? null : context.Descriptor.Id;
            CapabilityEffect effect = context.Descriptor == null ? CapabilityEffect.ReadOnly : context.Descriptor.Effect;
            if (!profile.IsCapabilityAllowed(capabilityId, effect))
            {
                return CapabilityInterceptDecision.Deny(
                    "Agent '" + agentId + "' cannot call '" + capabilityId + "'.");
            }
            string entityId = context.CallContext.Entity == null ? null : context.CallContext.Entity.EntityId;
            if (!string.IsNullOrWhiteSpace(entityId) && !profile.IsEntityAllowed(entityId))
            {
                return CapabilityInterceptDecision.Deny(
                    "Agent '" + agentId + "' cannot act on entity '" + entityId + "'.");
            }
            return CapabilityInterceptDecision.Allow();
        }
    }
}
