using System;
using System.Threading;
using System.Threading.Tasks;

namespace AIIA.Core.Agent
{
    public interface IVoiceInput
    {
        bool IsAvailable { get; }
        string UnavailableReason { get; }
        Task<string> TranscribeAsync(CancellationToken cancellationToken);
    }

    public interface IVoiceOutput
    {
        bool IsAvailable { get; }
        Task SpeakAsync(string text, CancellationToken cancellationToken);
        void Stop();
    }

    /// <summary>
    /// Scripted push-to-talk input. It does not capture a microphone.
    /// </summary>
    public class PushToTalkVoiceInput : IVoiceInput
    {
        private readonly object _sync = new object();
        private string _pending;

        public bool IsAvailable { get { return true; } }
        public string UnavailableReason { get { return null; } }

        public void Push(string transcript)
        {
            lock (_sync) _pending = transcript ?? string.Empty;
        }

        public Task<string> TranscribeAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                string value = _pending;
                _pending = null;
                if (value == null)
                    throw new InvalidOperationException("No transcript has been pushed.");
                return Task.FromResult(value);
            }
        }
    }

    /// <summary>
    /// Scripted speech output. The callback is the TTS stand-in; this class has no audio device.
    /// </summary>
    public class CallbackVoiceOutput : IVoiceOutput
    {
        private readonly Func<string, CancellationToken, Task> _speak;
        private readonly object _sync = new object();
        private CancellationTokenSource _current;

        public CallbackVoiceOutput(Func<string, CancellationToken, Task> speak)
        {
            _speak = speak ?? ((text, ct) => Task.CompletedTask);
        }

        public bool IsAvailable { get { return true; } }

        public async Task SpeakAsync(string text, CancellationToken cancellationToken)
        {
            CancellationTokenSource current;
            lock (_sync)
            {
                Stop();
                current = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _current = current;
            }
            try
            {
                await _speak(text ?? string.Empty, current.Token).ConfigureAwait(false);
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_current, current)) _current = null;
                }
                current.Dispose();
            }
        }

        public void Stop()
        {
            CancellationTokenSource current;
            lock (_sync)
            {
                current = _current;
                _current = null;
            }
            if (current != null)
            {
                current.Cancel();
                // SpeakAsync's finally owns disposal once the speaker's task has finished.
            }
        }
    }

    public sealed class VoiceTurnResult
    {
        public string Transcript { get; set; }
        public AgentResult Result { get; set; }
        public string SpokenText { get; set; }
    }

    /// <summary>
    /// Push-to-talk transcript, then one agent turn, then TTS. No microphone or speech model.
    /// </summary>
    public static class VoiceTurn
    {
        public static async Task<VoiceTurnResult> RunAsync(
            IVoiceInput input,
            IAgentRuntime runtime,
            IVoiceOutput output,
            CancellationToken cancellationToken,
            string agentId = null)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (runtime == null) throw new ArgumentNullException(nameof(runtime));
            if (output == null) throw new ArgumentNullException(nameof(output));
            if (!input.IsAvailable)
                throw new InvalidOperationException(input.UnavailableReason ?? "Voice input is not available.");
            if (!output.IsAvailable)
                throw new InvalidOperationException("Voice output is not available.");

            string transcript = await input.TranscribeAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(transcript))
                throw new InvalidOperationException("Push-to-talk produced an empty transcript.");

            AgentResult result = await runtime.RunAsync(new AgentRequest
            {
                AgentId = agentId,
                Message = transcript.Trim()
            }, cancellationToken).ConfigureAwait(false);

            string spoken = null;
            if (result != null && result.Success && !string.IsNullOrWhiteSpace(result.Text))
            {
                spoken = result.Text;
                await output.SpeakAsync(spoken, cancellationToken).ConfigureAwait(false);
            }

            return new VoiceTurnResult
            {
                Transcript = transcript.Trim(),
                Result = result,
                SpokenText = spoken
            };
        }
    }
}
