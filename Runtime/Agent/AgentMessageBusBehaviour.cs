using AIIA.Core.Agent;
using UnityEngine;

namespace LiveLink.Agent
{
    /// <summary>Scene-local mailbox shared by embedded agents. Not a remote transport.</summary>
    [AddComponentMenu("LiveLink/Agent Message Bus")]
    public sealed class AgentMessageBusBehaviour : MonoBehaviour
    {
        private readonly InMemoryAgentMessageBus _bus = new InMemoryAgentMessageBus();

        public IAgentMessageBus Bus
        {
            get { return _bus; }
        }

        public void Publish(string fromAgentId, string toAgentId, string topic, string payloadJson)
        {
            _bus.Publish(new AgentMessage
            {
                FromAgentId = fromAgentId,
                ToAgentId = toAgentId,
                Topic = topic,
                PayloadJson = string.IsNullOrWhiteSpace(payloadJson) ? "{}" : payloadJson
            });
        }
    }
}
