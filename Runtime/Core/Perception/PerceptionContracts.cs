using System;
using System.Threading;
using System.Threading.Tasks;

namespace AIIA.Core.Perception
{
    public enum PerceptionModality
    {
        Structural = 0,
        Spatial = 1,
        Visual = 2,
        Auditory = 3,
        Behavioral = 4,
        Semantic = 5
    }

    public sealed class PerceptionFrame
    {
        public string SourceId { get; set; }
        public PerceptionModality Modality { get; set; }
        public DateTimeOffset CapturedUtc { get; set; } = DateTimeOffset.UtcNow;
        public string MimeType { get; set; }
        public byte[] Data { get; set; } = Array.Empty<byte>();
        public string Text { get; set; }
        public string EntityId { get; set; }
        public string Json { get; set; }
    }

    public interface IPerceptionSource
    {
        string SourceId { get; }
        PerceptionModality Modality { get; }
        bool IsAvailable { get; }
        int MaxBytes { get; }
        string UnavailableReason { get; }

        Task<PerceptionFrame> CaptureAsync(CancellationToken cancellationToken);
    }

    /// <summary>On-demand source that never assumes a device has a sensor.</summary>
    public sealed class UnavailablePerceptionSource : IPerceptionSource
    {
        public UnavailablePerceptionSource(string sourceId, PerceptionModality modality, string reason)
        {
            SourceId = sourceId ?? "unavailable";
            Modality = modality;
            UnavailableReason = reason ?? "Sensor is not available on this device.";
        }

        public string SourceId { get; private set; }
        public PerceptionModality Modality { get; private set; }
        public bool IsAvailable { get { return false; } }
        public int MaxBytes { get { return 0; } }
        public string UnavailableReason { get; private set; }

        public Task<PerceptionFrame> CaptureAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(UnavailableReason);
        }
    }
}
