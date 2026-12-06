using System;
using System.Threading;
using AIIA.Core.Capabilities;

namespace LiveLink.Tools
{
    internal static class LiveLinkMcpRequestContext
    {
        private static readonly AsyncLocal<LiveLinkToolConsumer?> CurrentConsumerSlot = new AsyncLocal<LiveLinkToolConsumer?>();
        private static readonly AsyncLocal<CapabilityCallContext> TrustedContextSlot = new AsyncLocal<CapabilityCallContext>();

        public static LiveLinkToolConsumer CurrentConsumer
        {
            get
            {
                LiveLinkToolConsumer? value = CurrentConsumerSlot.Value;
                return value.HasValue ? value.Value : LiveLinkToolConsumer.External;
            }
        }

        /// <summary>Trusted metadata derived only after validating the LocalMcp process credential.</summary>
        public static CapabilityCallContext CurrentTrustedContext => TrustedContextSlot.Value;

        public static IDisposable PushConsumer(
            LiveLinkToolConsumer consumer,
            CapabilityCallContext trustedContext = null)
        {
            LiveLinkToolConsumer? previous = CurrentConsumerSlot.Value;
            CapabilityCallContext previousTrusted = TrustedContextSlot.Value;
            CurrentConsumerSlot.Value = consumer;
            TrustedContextSlot.Value = trustedContext;
            return new PopScope(previous, previousTrusted);
        }

        private sealed class PopScope : IDisposable
        {
            private readonly LiveLinkToolConsumer? _previous;
            private readonly CapabilityCallContext _previousTrusted;
            private bool _disposed;

            public PopScope(
                LiveLinkToolConsumer? previous,
                CapabilityCallContext previousTrusted)
            {
                _previous = previous;
                _previousTrusted = previousTrusted;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                CurrentConsumerSlot.Value = _previous;
                TrustedContextSlot.Value = _previousTrusted;
            }
        }
    }
}
