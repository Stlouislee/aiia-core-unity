using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace AIIA.Core.Agent
{
    public sealed class ScriptedTurn
    {
        public Func<AgentRequest, bool> Match { get; set; }
        public string Text { get; set; }
        public string OutputJson { get; set; }
        public string FinishReason { get; set; } = "stop";
        public int TotalTokens { get; set; }
        public bool Fail { get; set; }
        public string Error { get; set; }
        public string ToolName { get; set; }
        public string ToolArguments { get; set; }
    }

    /// <summary>
    /// Deterministic <see cref="IAgentRuntime"/> for tests and samples. It does not call a model.
    /// </summary>
    public sealed class ScriptedAgentRuntime : IAgentRuntime
    {
        private readonly List<ScriptedTurn> _script = new List<ScriptedTurn>();
        private int _cursor;

        public string AgentId { get; set; } = "scripted-agent";
        public IList<AgentRequest> ObservedRequests { get; } = new List<AgentRequest>();

        public ScriptedAgentRuntime Add(ScriptedTurn turn)
        {
            if (turn == null) throw new ArgumentNullException(nameof(turn));
            _script.Add(turn);
            return this;
        }

        public ScriptedAgentRuntime AddText(string contains, string text)
        {
            return Add(new ScriptedTurn
            {
                Match = request => request != null &&
                    (request.Message ?? string.Empty).IndexOf(contains ?? string.Empty, StringComparison.OrdinalIgnoreCase) >= 0,
                Text = text
            });
        }

        public Task<AgentResult> RunAsync(AgentRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request == null) throw new ArgumentNullException(nameof(request));
            ObservedRequests.Add(request);
            string agentId = string.IsNullOrWhiteSpace(request.AgentId) ? AgentId : request.AgentId;
            ScriptedTurn turn = Next(request);
            if (turn.Fail)
            {
                return Task.FromResult(new AgentResult
                {
                    Success = false,
                    AgentId = agentId,
                    SessionId = request.SessionId,
                    RunId = request.RunId ?? NewRunId(),
                    TriggerId = request.TriggerId,
                    Error = turn.Error ?? "scripted failure",
                    FinishReason = string.IsNullOrWhiteSpace(turn.FinishReason) || turn.FinishReason == "stop"
                        ? "error"
                        : turn.FinishReason
                });
            }

            string text = turn.Text ?? string.Empty;
            string output = turn.OutputJson;
            if (request.ResponseSchema != null && string.IsNullOrWhiteSpace(output))
            {
                string extracted;
                if (StructuredOutput.TryExtractJsonObject(text, out extracted))
                    output = extracted;
            }
            return Task.FromResult(new AgentResult
            {
                Success = true,
                AgentId = agentId,
                SessionId = request.SessionId,
                RunId = request.RunId ?? NewRunId(),
                TriggerId = request.TriggerId,
                Text = text,
                OutputJson = output,
                FinishReason = turn.FinishReason,
                Usage = new AgentUsage { TotalTokens = turn.TotalTokens, OutputTokens = turn.TotalTokens }
            });
        }

        public async IAsyncEnumerable<AgentEvent> RunStreamingAsync(
            AgentRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            AgentResult result = await RunAsync(request, cancellationToken).ConfigureAwait(false);
            long sequence = 1;
            if (!string.IsNullOrEmpty(result.Text))
            {
                yield return new AgentEvent
                {
                    Type = AgentEventType.TextDelta,
                    SessionId = result.SessionId,
                    RunId = result.RunId,
                    Sequence = sequence++,
                    Text = result.Text
                };
            }
            ScriptedTurn turn = _cursor == 0 ? null : _script[Math.Min(_cursor - 1, _script.Count - 1)];
            if (turn != null && !string.IsNullOrEmpty(turn.ToolName))
            {
                yield return new AgentEvent
                {
                    Type = AgentEventType.ToolCall,
                    SessionId = result.SessionId,
                    RunId = result.RunId,
                    Sequence = sequence++,
                    ToolName = turn.ToolName,
                    ToolArguments = turn.ToolArguments,
                    CallId = "call-" + result.RunId
                };
            }
            yield return new AgentEvent
            {
                Type = result.Success ? AgentEventType.Completed : AgentEventType.Failed,
                SessionId = result.SessionId,
                RunId = result.RunId,
                Sequence = sequence,
                Text = result.Success ? result.Text : result.Error,
                FinishReason = result.FinishReason,
                Usage = result.Usage
            };
        }

        private ScriptedTurn Next(AgentRequest request)
        {
            for (int i = 0; i < _script.Count; i++)
            {
                int index = (_cursor + i) % _script.Count;
                ScriptedTurn candidate = _script[index];
                if (candidate.Match == null || candidate.Match(request))
                {
                    _cursor = index + 1;
                    return candidate;
                }
            }
            return new ScriptedTurn { Text = string.Empty };
        }

        private static string NewRunId()
        {
            return "run-" + Guid.NewGuid().ToString("N");
        }
    }

    /// <summary>
    /// CI replay of a chat turn. It does not call a model. A cancelled token is not turned into a tool call.
    /// </summary>
    public sealed class ScriptedChatClient : IAgentRuntime
    {
        private readonly ScriptedAgentRuntime _runtime = new ScriptedAgentRuntime();

        public IList<AgentRequest> ObservedRequests
        {
            get { return _runtime.ObservedRequests; }
        }

        public ScriptedChatClient ToolCall(string toolName, string arguments)
        {
            _runtime.Add(new ScriptedTurn
            {
                ToolName = toolName,
                ToolArguments = arguments,
                Text = string.Empty,
                FinishReason = "tool_calls"
            });
            return this;
        }

        public ScriptedChatClient StructuredOutput(string json)
        {
            _runtime.Add(new ScriptedTurn
            {
                Text = json,
                OutputJson = json,
                FinishReason = "stop"
            });
            return this;
        }

        public ScriptedChatClient Cancelled()
        {
            _runtime.Add(new ScriptedTurn
            {
                Fail = true,
                Error = "cancelled",
                FinishReason = "cancelled"
            });
            return this;
        }

        public Task<AgentResult> RunAsync(AgentRequest request, CancellationToken cancellationToken)
        {
            return _runtime.RunAsync(request, cancellationToken);
        }

        public IAsyncEnumerable<AgentEvent> RunStreamingAsync(AgentRequest request, CancellationToken cancellationToken)
        {
            return _runtime.RunStreamingAsync(request, cancellationToken);
        }
    }
}
