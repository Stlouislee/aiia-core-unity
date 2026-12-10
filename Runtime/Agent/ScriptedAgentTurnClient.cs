using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace LiveLink.Agent
{
    public sealed class ScriptedAgentTurnClient : IAgentTurnClient
    {
        private readonly List<Func<AgentTurnInput, AgentTurnOutput>> _script =
            new List<Func<AgentTurnInput, AgentTurnOutput>>();
        private int _cursor;

        public IList<AgentTurnInput> Observed { get; } = new List<AgentTurnInput>();

        public ScriptedAgentTurnClient WhenContains(string text, string response, string outputJson = null)
        {
            _script.Add(input =>
            {
                if (input == null || (input.Message ?? string.Empty).IndexOf(text ?? string.Empty, StringComparison.OrdinalIgnoreCase) < 0)
                    return null;
                return new AgentTurnOutput { Text = response, OutputJson = outputJson ?? response };
            });
            return this;
        }

        public Task<AgentTurnOutput> RunAsync(AgentTurnInput input, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Observed.Add(input);
            for (int i = 0; i < _script.Count; i++)
            {
                AgentTurnOutput output = _script[(_cursor + i) % _script.Count](input);
                if (output != null)
                {
                    _cursor = (_cursor + i + 1) % Math.Max(1, _script.Count);
                    return Task.FromResult(output);
                }
            }
            return Task.FromResult(new AgentTurnOutput { Text = string.Empty });
        }
    }
}
