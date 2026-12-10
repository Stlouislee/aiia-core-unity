using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Agent;

namespace AIIA.Core.Perception
{
    /// <summary>
    /// Puts a visual frame on <see cref="AgentRequest.Content"/> as raw image bytes.
    /// It does not encode those bytes into a capability tool result.
    /// </summary>
    public static class PerceptionContent
    {
        public static AgentContentPart ToImageContent(PerceptionFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Modality != PerceptionModality.Visual)
                throw new InvalidOperationException("Only a visual perception frame can be injected as image content.");
            if (frame.Data == null || frame.Data.Length == 0)
                throw new InvalidOperationException("Visual perception frame has no image bytes.");
            byte[] copy = new byte[frame.Data.Length];
            Array.Copy(frame.Data, copy, frame.Data.Length);
            return AgentContentPart.FromBytes(
                AgentContentKind.Image,
                string.IsNullOrWhiteSpace(frame.MimeType) ? "image/jpeg" : frame.MimeType,
                copy,
                frame.SourceId);
        }

        public static void Inject(AgentRequest request, PerceptionFrame frame, int maxBytes = 0)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (maxBytes > 0 && frame != null && frame.Data != null && frame.Data.Length > maxBytes)
                throw new InvalidOperationException("Perception frame exceeds the byte budget.");
            AgentContentPart part = ToImageContent(frame);
            if (request.Content == null)
                request.Content = new List<AgentContentPart>();
            request.Content.Add(part);
        }

        public static async Task InjectAsync(
            AgentRequest request,
            IPerceptionSource source,
            CancellationToken cancellationToken)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (!source.IsAvailable)
                throw new InvalidOperationException(source.UnavailableReason ?? "Perception source is not available.");
            PerceptionFrame frame = await source.CaptureAsync(cancellationToken).ConfigureAwait(false);
            Inject(request, frame, source.MaxBytes);
        }
    }
}
