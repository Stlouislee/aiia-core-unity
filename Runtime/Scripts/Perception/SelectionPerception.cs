using System;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Perception;
using UnityEngine;

namespace LiveLink
{
    public enum SelectionRaySource
    {
        CameraCenter = 0,
        Pointer = 1,
        Gaze = 2,
        Hand = 3
    }

    /// <summary>
    /// Runtime selection. This does not read UnityEditor.Selection, which is empty in a Player.
    /// </summary>
    public sealed class SelectionPerception : IPerceptionSource
    {
        private readonly Func<Ray> _ray;
        private readonly float _distance;
        private readonly SelectionRaySource _source;

        public SelectionPerception(Func<Ray> ray = null, float distance = 100f, SelectionRaySource source = SelectionRaySource.CameraCenter)
        {
            _ray = ray ?? DefaultRay;
            _distance = distance;
            _source = source;
        }

        public string SourceId { get { return "selection." + _source.ToString().ToLowerInvariant(); } }
        public PerceptionModality Modality { get { return PerceptionModality.Behavioral; } }
        public bool IsAvailable { get { return true; } }
        public int MaxBytes { get { return 2048; } }
        public string UnavailableReason { get { return null; } }
        public string LastEntityId { get; private set; }

        public Task<PerceptionFrame> CaptureAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!MainThreadDispatcher.IsMainThread)
                return MainThreadDispatcher.ExecuteAsync(Capture, cancellationToken);
            return Task.FromResult(Capture());
        }

        private PerceptionFrame Capture()
        {
            Ray ray = _ray();
            RaycastHit hit;
            bool found = Physics.Raycast(ray, out hit, _distance);
            LastEntityId = found ? hit.collider.gameObject.name : null;
            string json = found
                ? "{\"entity\":\"" + hit.collider.gameObject.name + "\",\"distance\":" + hit.distance.ToString("0.###") + "}"
                : "{\"entity\":null}";
            return new PerceptionFrame
            {
                SourceId = SourceId,
                Modality = Modality,
                EntityId = LastEntityId,
                Json = json,
                Text = LastEntityId,
                MimeType = "application/json"
            };
        }

        private static Ray DefaultRay()
        {
            Camera camera = Camera.main;
            if (camera == null) return new Ray(Vector3.zero, Vector3.forward);
            return new Ray(camera.transform.position, camera.transform.forward);
        }
    }

    public sealed class OptionalSensorPerception : IPerceptionSource
    {
        private readonly IPerceptionSource _inner;

        public OptionalSensorPerception(string sourceId, PerceptionModality modality, IPerceptionSource inner = null)
        {
            SourceId = sourceId;
            Modality = modality;
            _inner = inner;
            UnavailableReason = sourceId + " is not available on this device.";
        }

        public string SourceId { get; private set; }
        public PerceptionModality Modality { get; private set; }
        public bool IsAvailable { get { return _inner != null && _inner.IsAvailable; } }
        public int MaxBytes { get { return _inner == null ? 0 : _inner.MaxBytes; } }
        public string UnavailableReason { get; private set; }

        public Task<PerceptionFrame> CaptureAsync(CancellationToken cancellationToken)
        {
            if (!IsAvailable)
                throw new InvalidOperationException(UnavailableReason);
            return _inner.CaptureAsync(cancellationToken);
        }
    }
}
