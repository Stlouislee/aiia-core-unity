using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AIIA.Core.Agent
{
    public sealed class AgentRequest
    {
        public string Message { get; set; } = string.Empty;
        public string SessionId { get; set; } = "default";
    }

    public sealed class AgentResult
    {
        public bool Success { get; set; }
        public string SessionId { get; set; }
        public string Text { get; set; } = string.Empty;
        public string Error { get; set; }
    }

    public enum AgentEventType
    {
        TextDelta = 0,
        ToolCall = 1,
        ToolResult = 2,
        Completed = 3,
        Failed = 4
    }

    public sealed class AgentEvent
    {
        public AgentEventType Type { get; set; }
        public string SessionId { get; set; }
        public string Text { get; set; }
        public string ToolName { get; set; }
        public string ToolArguments { get; set; }
    }

    /// <summary>AIIA-owned agent API; Microsoft Agent Framework is one backend.</summary>
    public interface IAgentRuntime
    {
        Task<AgentResult> RunAsync(AgentRequest request, CancellationToken cancellationToken);

        IAsyncEnumerable<AgentEvent> RunStreamingAsync(
            AgentRequest request,
            CancellationToken cancellationToken);
    }
}
