using System;
using System.Collections.Generic;
using AIIA.Core.Capabilities;

namespace AIIA.Core.Agent
{
    public enum AgentBindingScope
    {
        Application = 0,
        Scene = 1,
        Entity = 2,
        User = 3
    }

    public sealed class AgentCapabilityProfile
    {
        public IList<string> Allow { get; set; } = new List<string>();
        public IList<string> Deny { get; set; } = new List<string>();
        public bool AllowStateMutation { get; set; }
        public bool? AllowExternalSideEffects { get; set; }
        public string EntityRootId { get; set; }
        public IList<string> AllowedEntityIds { get; set; } = new List<string>();

        public bool IsCapabilityAllowed(string capabilityId, CapabilityEffect effect)
        {
            if (Contains(Deny, capabilityId)) return false;
            if (effect != CapabilityEffect.ReadOnly && !AllowStateMutation) return false;
            if (effect == CapabilityEffect.ExternalSideEffect &&
                !(AllowExternalSideEffects ?? AllowStateMutation)) return false;
            if (Allow != null && Allow.Count > 0 && !Contains(Allow, capabilityId)) return false;
            return true;
        }

        public bool IsEntityAllowed(string entityId)
        {
            bool hasRoot = !string.IsNullOrWhiteSpace(EntityRootId);
            bool hasList = AllowedEntityIds != null && AllowedEntityIds.Count > 0;
            if (!hasRoot && !hasList) return true;
            if (string.IsNullOrWhiteSpace(entityId)) return false;
            if (hasRoot && string.Equals(EntityRootId, entityId, StringComparison.Ordinal)) return true;
            return hasList && Contains(AllowedEntityIds, entityId);
        }

        private static bool Contains(IList<string> values, string candidate)
        {
            if (values == null || string.IsNullOrWhiteSpace(candidate)) return false;
            for (int i = 0; i < values.Count; i++)
            {
                if (string.Equals(values[i], candidate, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }

    public sealed class AgentDefinition
    {
        public string AgentId { get; set; }
        public string RoleId { get; set; }
        public string DisplayName { get; set; }
        public string Instructions { get; set; }
        public AgentBindingScope Scope { get; set; } = AgentBindingScope.Application;
        public EntityRef BoundEntity { get; set; }
        public AgentCapabilityProfile Profile { get; set; } = new AgentCapabilityProfile();
        public string UserId { get; set; }

        public string SessionKey(string principalId, string sessionId)
        {
            return (AgentId ?? "agent") + ":" + (principalId ?? "anonymous") + ":" +
                (string.IsNullOrWhiteSpace(sessionId) ? "default" : sessionId.Trim());
        }
    }

    public sealed class AgentRegistration
    {
        public AgentDefinition Definition { get; set; }
        public IAgentRuntime Runtime { get; set; }
    }

    public sealed class AgentHost
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, AgentRegistration> _agents =
            new Dictionary<string, AgentRegistration>(StringComparer.OrdinalIgnoreCase);

        public int Count
        {
            get { lock (_sync) return _agents.Count; }
        }

        public void Register(AgentDefinition definition, IAgentRuntime runtime)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            if (runtime == null) throw new ArgumentNullException(nameof(runtime));
            if (string.IsNullOrWhiteSpace(definition.AgentId))
                throw new ArgumentException("AgentId is required.", nameof(definition));
            lock (_sync)
            {
                if (_agents.ContainsKey(definition.AgentId))
                    throw new InvalidOperationException("An agent is already registered as '" + definition.AgentId + "'.");
                _agents.Add(definition.AgentId, new AgentRegistration
                {
                    Definition = definition,
                    Runtime = runtime
                });
            }
        }

        public bool TryGet(string agentId, out AgentRegistration registration)
        {
            lock (_sync) return _agents.TryGetValue(agentId ?? string.Empty, out registration);
        }

        public IReadOnlyList<AgentRegistration> List()
        {
            lock (_sync)
            {
                var result = new List<AgentRegistration>(_agents.Count);
                foreach (AgentRegistration registration in _agents.Values)
                    result.Add(registration);
                return result;
            }
        }

        public bool Unregister(string agentId)
        {
            if (string.IsNullOrWhiteSpace(agentId)) return false;
            lock (_sync) return _agents.Remove(agentId);
        }
    }
}
