using System;
using AIIA.Core.Capabilities;
using Xunit;

namespace AIIA.Core.Tests
{
    public sealed class CapabilityAddressTests
    {
        [Fact]
        public void Constructor_TrimsComponents()
        {
            var address = new CapabilityAddress("  edge-01  ", "  scene.objects.select  ");

            Assert.Equal("edge-01", address.DeviceId);
            Assert.Equal("scene.objects.select", address.CapabilityId);
        }

        [Theory]
        [InlineData(null, "capability")]
        [InlineData("", "capability")]
        [InlineData(" ", "capability")]
        [InlineData("local", null)]
        [InlineData("local", "")]
        [InlineData("local", " ")]
        public void Constructor_RequiresDeviceAndCapability(string deviceId, string capabilityId)
        {
            Assert.Throws<ArgumentException>(() => new CapabilityAddress(deviceId, capabilityId));
        }

        [Fact]
        public void ToString_EncodesDeviceAndUsesDottedCapabilityAsPath()
        {
            var address = new CapabilityAddress("edge node/01", "scene.objects.select");

            Assert.Equal("aiia://edge%20node%2F01/scene/objects/select", address.ToString());
        }

        [Fact]
        public void Parse_RoundTripsEncodedUri()
        {
            CapabilityAddress parsed = CapabilityAddress.Parse(
                "  AIIA://edge%20node%2F01/scene/objects/select  ");

            Assert.Equal("edge node/01", parsed.DeviceId);
            Assert.Equal("scene.objects.select", parsed.CapabilityId);
            Assert.Equal(parsed, new CapabilityAddress("edge node/01", "scene.objects.select"));
        }

        [Fact]
        public void Parse_UnescapesCapabilitySegmentsAndRemovesExtraSlashes()
        {
            CapabilityAddress parsed = CapabilityAddress.Parse(
                "aiia://edge//scene%20graph/object%20inspector/select/");

            Assert.Equal("edge", parsed.DeviceId);
            Assert.Equal("scene graph.object inspector.select", parsed.CapabilityId);
        }

        [Fact]
        public void Parse_BareCapabilityUsesLocalDevice()
        {
            CapabilityAddress parsed = CapabilityAddress.Parse(" scene.objects.select ");

            Assert.Equal("local", parsed.DeviceId);
            Assert.Equal("scene.objects.select", parsed.CapabilityId);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData(" ")]
        [InlineData("aiia://")]
        [InlineData("aiia://edge")]
        [InlineData("aiia://edge/")]
        [InlineData("aiia:///capability")]
        [InlineData("aiia://edge/capability?verbose=true")]
        [InlineData("aiia://edge/capability#fragment")]
        public void TryParse_RejectsMissingComponentsOrDecoratedUris(string value)
        {
            Assert.False(CapabilityAddress.TryParse(value, out _));
        }

        [Fact]
        public void Parse_InvalidAddressThrowsFormatException()
        {
            Assert.Throws<FormatException>(() => CapabilityAddress.Parse("aiia://edge"));
        }

        [Fact]
        public void Equality_AndHashCodeIgnoreCase()
        {
            var left = new CapabilityAddress("EDGE", "Scene.Objects");
            var right = new CapabilityAddress("edge", "scene.objects");

            Assert.True(left.Equals(right));
            Assert.True(left.Equals((object)right));
            Assert.Equal(left.GetHashCode(), right.GetHashCode());
            Assert.NotEqual(left, new CapabilityAddress("other", "scene.objects"));
        }
    }
}
