using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Agent;

namespace LiveLink.Agent
{
    public sealed class AgentTurnInput
    {
        public string AgentId { get; set; }
        public string SessionId { get; set; }
        public string Message { get; set; }
        public AgentContext Context { get; set; }
        public AgentResponseSchema ResponseSchema { get; set; }
        public IList<AgentContentPart> Content { get; set; }
    }

    public sealed class AgentTurnOutput
    {
        public bool Success { get; set; } = true;
        public string Text { get; set; }
        public string OutputJson { get; set; }
        public string Error { get; set; }
        public string FinishReason { get; set; } = "stop";
        public int TotalTokens { get; set; }
    }

    /// <summary>
    /// Optional model backend. When set, the embedded runtime does not construct an OpenAI client.
    /// </summary>
    public interface IAgentTurnClient
    {
        Task<AgentTurnOutput> RunAsync(AgentTurnInput input, CancellationToken cancellationToken);
    }
}
