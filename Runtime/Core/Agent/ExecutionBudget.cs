using System;

namespace AIIA.Core.Agent
{
    public sealed class ExecutionBudget
    {
        public int MaxToolCalls { get; set; }
        public int MaxTokens { get; set; }
        public int MaxActivations { get; set; }
        public TimeSpan MaxWallTime { get; set; }

        public static ExecutionBudget Unlimited()
        {
            return new ExecutionBudget();
        }
    }

    public sealed class ExecutionBudgetTracker
    {
        private readonly ExecutionBudget _budget;
        private readonly DateTimeOffset _startedUtc;
        private readonly object _sync = new object();
        private long _toolCalls;
        private long _tokens;
        private long _activations;

        public ExecutionBudgetTracker(ExecutionBudget budget, DateTimeOffset startedUtc)
        {
            _budget = budget ?? ExecutionBudget.Unlimited();
            if (_budget.MaxToolCalls < 0 || _budget.MaxTokens < 0 || _budget.MaxActivations < 0)
                throw new ArgumentOutOfRangeException(nameof(budget));
            _startedUtc = startedUtc;
        }

        public int ToolCalls { get { lock (_sync) return ToPublicCount(_toolCalls); } }
        public int Tokens { get { lock (_sync) return ToPublicCount(_tokens); } }
        public int Activations { get { lock (_sync) return ToPublicCount(_activations); } }

        public bool TryConsumeToolCall()
        {
            lock (_sync)
            {
                if (_budget.MaxToolCalls > 0 && _toolCalls >= _budget.MaxToolCalls) return false;
                _toolCalls++;
                return true;
            }
        }

        public bool TryConsumeTokens(int tokens)
        {
            if (tokens < 0) throw new ArgumentOutOfRangeException(nameof(tokens));
            lock (_sync)
            {
                if (_budget.MaxTokens > 0 && _tokens + (long)tokens > _budget.MaxTokens) return false;
                _tokens += tokens;
                return true;
            }
        }

        public bool TryConsumeActivation(DateTimeOffset utcNow)
        {
            lock (_sync)
            {
                if (IsWallTimeExhausted(utcNow)) return false;
                if (_budget.MaxActivations > 0 && _activations >= _budget.MaxActivations) return false;
                _activations++;
                return true;
            }
        }

        public bool IsWallTimeExhausted(DateTimeOffset utcNow)
        {
            return _budget.MaxWallTime > TimeSpan.Zero && utcNow - _startedUtc >= _budget.MaxWallTime;
        }

        public string ExhaustedReason(DateTimeOffset utcNow)
        {
            lock (_sync)
            {
                if (IsWallTimeExhausted(utcNow)) return "Wall-time budget exhausted.";
                if (_budget.MaxToolCalls > 0 && _toolCalls >= _budget.MaxToolCalls)
                    return "Tool-call budget exhausted.";
                if (_budget.MaxTokens > 0 && _tokens >= _budget.MaxTokens)
                    return "Token budget exhausted.";
                if (_budget.MaxActivations > 0 && _activations >= _budget.MaxActivations)
                    return "Activation budget exhausted.";
                return null;
            }
        }

        private static int ToPublicCount(long counter)
        {
            return counter >= int.MaxValue ? int.MaxValue : (int)counter;
        }
    }
}
