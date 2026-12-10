using System;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Perception;
using UnityEngine;

namespace LiveLink
{
    /// <summary>
    /// On-demand camera capture. It does not stream frames and fails clearly when no camera exists.
    /// </summary>
    public sealed class CameraCapturePerception : IPerceptionSource
    {
        private readonly Func<Camera> _camera;
        private readonly int _width;
        private readonly int _height;
        private readonly int _quality;

        private readonly string _sourceId;
        private bool _availabilityKnown;
        private bool _available;

        public CameraCapturePerception(
            Func<Camera> camera = null,
            int width = 256,
            int height = 256,
            int quality = 60,
            string sourceId = null)
        {
            _camera = camera ?? (() => Camera.main);
            _width = Mathf.Clamp(width, 16, 1024);
            _height = Mathf.Clamp(height, 16, 1024);
            _quality = Mathf.Clamp(quality, 1, 100);
            _sourceId = string.IsNullOrWhiteSpace(sourceId) ? "camera.capture" : sourceId;
            MaxBytes = _width * _height * 3;
        }

        public string SourceId { get { return _sourceId; } }
        public PerceptionModality Modality { get { return PerceptionModality.Visual; } }
        public int MaxBytes { get; private set; }
        public bool IsAvailable
        {
            get
            {
                // Availability is synchronous and must never invoke Camera.main on a worker thread.
                // Refresh on the Unity thread. Before that, a worker cannot claim availability.
                if (!MainThreadDispatcher.IsMainThread) return _availabilityKnown && _available;
                RefreshAvailability();
                return _available;
            }
        }
        public string UnavailableReason
        {
            get { return IsAvailable ? null : "No camera is available, or availability is unknown off the Unity thread."; }
        }

        public Task<PerceptionFrame> CaptureAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!MainThreadDispatcher.IsMainThread)
            {
                return MainThreadDispatcher.ExecuteAsync(() => Capture(_camera()), cancellationToken);
            }
            Camera camera = _camera();
            RefreshAvailability();
            if (camera == null)
                throw new InvalidOperationException(UnavailableReason);
            return Task.FromResult(Capture(camera));
        }

        private void RefreshAvailability()
        {
            _available = _camera() != null;
            _availabilityKnown = true;
        }

        private PerceptionFrame Capture(Camera camera)
        {
            var texture = new RenderTexture(_width, _height, 16);
            var image = new Texture2D(_width, _height, TextureFormat.RGB24, false);
            RenderTexture previous = camera.targetTexture;
            RenderTexture active = RenderTexture.active;
            try
            {
                camera.targetTexture = texture;
                camera.Render();
                RenderTexture.active = texture;
                image.ReadPixels(new Rect(0, 0, _width, _height), 0, 0);
                image.Apply();
                byte[] jpg = ImageConversion.EncodeToJPG(image, _quality);
                return new PerceptionFrame
                {
                    SourceId = SourceId,
                    Modality = Modality,
                    MimeType = "image/jpeg",
                    Data = jpg,
                    Json = "{\"camera\":\"" + camera.name + "\",\"width\":" + _width + ",\"height\":" + _height + "}"
                };
            }
            finally
            {
                camera.targetTexture = previous;
                RenderTexture.active = active;
                UnityEngine.Object.Destroy(texture);
                UnityEngine.Object.Destroy(image);
            }
        }
    }
}
