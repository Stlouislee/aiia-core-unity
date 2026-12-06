using System;

namespace AIIA.Core.Capabilities
{
    /// <summary>Parsed aiia://device/capability/path address.</summary>
    public readonly struct CapabilityAddress : IEquatable<CapabilityAddress>
    {
        public string DeviceId { get; }
        public string CapabilityId { get; }

        public CapabilityAddress(string deviceId, string capabilityId)
        {
            if (string.IsNullOrWhiteSpace(deviceId))
                throw new ArgumentException("A device id is required.", nameof(deviceId));
            if (string.IsNullOrWhiteSpace(capabilityId))
                throw new ArgumentException("A capability id is required.", nameof(capabilityId));

            DeviceId = deviceId.Trim();
            CapabilityId = capabilityId.Trim();
        }

        public static CapabilityAddress Parse(string value)
        {
            if (!TryParse(value, out CapabilityAddress address))
                throw new FormatException("Invalid AIIA capability address: " + value);
            return address;
        }

        public static bool TryParse(string value, out CapabilityAddress address)
        {
            address = default(CapabilityAddress);
            if (string.IsNullOrWhiteSpace(value))
                return false;

            string trimmed = value.Trim();
            if (trimmed.StartsWith("aiia://", StringComparison.OrdinalIgnoreCase))
            {
                string remainder = trimmed.Substring("aiia://".Length);
                int separator = remainder.IndexOf('/');
                if (separator <= 0 || separator == remainder.Length - 1)
                    return false;

                string device = Uri.UnescapeDataString(remainder.Substring(0, separator));
                string path = remainder.Substring(separator + 1).Trim('/');
                if (path.Length == 0 || path.IndexOf('?') >= 0 || path.IndexOf('#') >= 0)
                    return false;

                string[] segments = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < segments.Length; i++)
                    segments[i] = Uri.UnescapeDataString(segments[i]);

                string capability = segments.Length == 1 ? segments[0] : string.Join(".", segments);
                try
                {
                    address = new CapabilityAddress(device, capability);
                    return true;
                }
                catch (ArgumentException)
                {
                    return false;
                }
            }

            try
            {
                address = new CapabilityAddress("local", trimmed);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        public override string ToString()
        {
            string path = CapabilityId.Replace('.', '/');
            return "aiia://" + Uri.EscapeDataString(DeviceId) + "/" + path;
        }

        public bool Equals(CapabilityAddress other)
        {
            return string.Equals(DeviceId, other.DeviceId, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(CapabilityId, other.CapabilityId, StringComparison.OrdinalIgnoreCase);
        }

        public override bool Equals(object obj)
        {
            return obj is CapabilityAddress && Equals((CapabilityAddress)obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return (StringComparer.OrdinalIgnoreCase.GetHashCode(DeviceId) * 397) ^
                       StringComparer.OrdinalIgnoreCase.GetHashCode(CapabilityId);
            }
        }
    }
}
