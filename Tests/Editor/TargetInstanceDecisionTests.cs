using System.Reflection;
using LiveLink.Tools;
using NUnit.Framework;

namespace LiveLink.Unity.Tests
{
    public sealed class TargetInstanceDecisionTests
    {
        [Test]
        public void ReflectedDiscovery_RejectsInstanceMethodsAndLeavesTargetInstanceNull()
        {
            MethodInfo instanceMethod = typeof(Fixture).GetMethod(nameof(Fixture.Say));
            MethodInfo staticMethod = typeof(Fixture).GetMethod(nameof(Fixture.Echo));
            LiveLinkToolDescriptor descriptor;

            Assert.IsFalse(LiveLinkToolRegistry.TryCreateReflectedTool(
                instanceMethod, new LiveLinkToolAttribute("fixture_say"), out descriptor));
            Assert.IsNull(descriptor);

            Assert.IsTrue(LiveLinkToolRegistry.TryCreateReflectedTool(
                staticMethod, new LiveLinkToolAttribute("fixture_echo"), out descriptor));
            Assert.IsNotNull(descriptor);
            Assert.IsNull(descriptor.TargetInstance);
            Assert.IsTrue(descriptor.Method.IsStatic);
        }

        private sealed class Fixture
        {
            public string Say()
            {
                return "instance";
            }

            public static string Echo()
            {
                return "static";
            }
        }
    }
}
