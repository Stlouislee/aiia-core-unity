using System;
using System.Threading;
using System.Threading.Tasks;

namespace LiveLink.Agent
{
    public interface IVoiceInput : AIIA.Core.Agent.IVoiceInput
    {
    }

    public interface IVoiceOutput : AIIA.Core.Agent.IVoiceOutput
    {
    }

    public sealed class PushToTalkVoiceInput : AIIA.Core.Agent.PushToTalkVoiceInput
    {
    }

    public sealed class CallbackVoiceOutput : AIIA.Core.Agent.CallbackVoiceOutput
    {
        public CallbackVoiceOutput(Func<string, CancellationToken, Task> speak)
            : base(speak)
        {
        }
    }
}
