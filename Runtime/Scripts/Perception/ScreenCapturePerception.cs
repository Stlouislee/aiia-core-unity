using System;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Perception;
using UnityEngine;

namespace LiveLink
{
    /// <summary>
    /// On-demand capture of the rendered camera view. This is not an OS screenshot and
    /// fails when no camera exists. Callers inject the frame with PerceptionContent,
    /// not as a base64 tool result.
    /// </summary>
    public sealed class ScreenCapturePerception : IPerceptionSource
    {
        private readonly CameraCapturePerception _inner;

        public ScreenCapturePerception(Func<Camera> camera = null, int width = 256, int height = 256, int quality = 60)
        {
            _inner = new CameraCapturePerception(camera, width, height, quality, "screen.capture");
        }

        public string SourceId { get { return "screen.capture"; } }
        public PerceptionModality Modality { get { return _inner.Modality; } }
        public int MaxBytes { get { return _inner.MaxBytes; } }
        public bool IsAvailable { get { return _inner.IsAvailable; } }
        public string UnavailableReason { get { return _inner.UnavailableReason; } }

        public Task<PerceptionFrame> CaptureAsync(CancellationToken cancellationToken)
        {
            return _inner.CaptureAsync(cancellationToken);
        }
    }
}
