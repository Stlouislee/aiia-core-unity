using System;
using System.Collections.Generic;
using System.Reflection;
using AIIA.Core.Agent;
using AIIA.Core.Platform;
using Xunit;

namespace AIIA.Core.Tests
{
    public sealed class ProjectContractTests
    {
        [Fact]
        public void PortableCoreAssemblyReferencesContainNoUnityDependencies()
        {
            Assembly coreAssembly = typeof(AgentRequest).Assembly;

            Assert.DoesNotContain(
                coreAssembly.GetReferencedAssemblies(),
                assembly => assembly.Name.StartsWith("Unity", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void OriginalAgentAndPlatformContractsAreAvailableToPortableConsumers()
        {
            Assert.True(typeof(IAgentRuntime).IsInterface);
            Assert.Equal(typeof(IAsyncEnumerable<AgentEvent>),
                typeof(IAgentRuntime).GetMethod("RunStreamingAsync").ReturnType);
            Assert.True(typeof(IPlatformServices).IsInterface);
            Assert.True(typeof(IStorageProvider).IsInterface);
            Assert.True(typeof(ICredentialProvider).IsInterface);
            Assert.True(typeof(IConnectionFactory).IsInterface);
            Assert.True(typeof(IPlatformCapabilities).IsInterface);
        }
    }
}
