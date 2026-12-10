using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AIIA.Core.Agent
{
    /// <summary>
    /// One agent turn. <see cref="Message"/> remains the text shortcut. Additional content,
    /// application context and a response schema are optional and ignored by older callers.
    /// </summary>
    public sealed class AgentRequest
    {
        public string Message { get; set; } = string.Empty;
        public string SessionId { get; set; } = "default";
        public string AgentId { get; set; }
        public string RoleId { get; set; }
        public string BindingScope { get; set; }
        public string RunId { get; set; }
        public string TriggerId { get; set; }
        public IList<AgentContentPart> Content { get; set; } = new List<AgentContentPart>();
        public AgentContext Context { get; set; }
        public AgentResponseSchema ResponseSchema { get; set; }
        public AgentRunPolicy Policy { get; set; }

        public static AgentRequest FromMessage(string message, string sessionId = "default")
        {
            return new AgentRequest
            {
                Message = message ?? string.Empty,
                SessionId = string.IsNullOrWhiteSpace(sessionId) ? "default" : sessionId
            };
        }
    }

    /// <summary>Neutral turn result. <see cref="Text"/> remains the compatibility field.</summary>
    public sealed class AgentResult
    {
        public bool Success { get; set; }
        public string SessionId { get; set; }
        public string AgentId { get; set; }
        public string RunId { get; set; }
        public string TriggerId { get; set; }
        public string Text { get; set; } = string.Empty;
        public string OutputJson { get; set; }
        public string Error { get; set; }
        public string FinishReason { get; set; }
        public AgentUsage Usage { get; set; }
        public IList<AgentContentPart> Content { get; set; } = new List<AgentContentPart>();
    }

    public sealed class AgentUsage
    {
        public int InputTokens { get; set; }
        public int OutputTokens { get; set; }
        public int TotalTokens { get; set; }
    }

    /// <summary>Optional per-run limits. Zero means unlimited for that dimension.</summary>
    public sealed class AgentRunPolicy
    {
        public bool AllowStateMutation { get; set; } = true;
        /// Null inherits AllowStateMutation; use an explicit false to deny side effects.
        public bool? AllowExternalSideEffects { get; set; }
        public int MaxToolCalls { get; set; }
        public int MaxTokens { get; set; }
        public int MaxWallTimeMilliseconds { get; set; }
    }

    public enum AgentEventType
    {
        TextDelta = 0,
        ToolCall = 1,
        ToolResult = 2,
        Completed = 3,
        Failed = 4,
        InputRequired = 5,
        ContextInjected = 6,
        ActionProgress = 7
    }

    public sealed class AgentEvent
    {
        public AgentEventType Type { get; set; }
        public string SessionId { get; set; }
        public string RunId { get; set; }
        public long Sequence { get; set; }
        public string Text { get; set; }
        public string ToolName { get; set; }
        public string ToolArguments { get; set; }
        public string CallId { get; set; }
        public string FinishReason { get; set; }
        public AgentContentPart Content { get; set; }
        public AgentUsage Usage { get; set; }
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
