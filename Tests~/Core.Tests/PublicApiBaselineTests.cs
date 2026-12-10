using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using AIIA.Core.Actions;
using AIIA.Core.Agent;
using AIIA.Core.Capabilities;
using AIIA.Core.Connectivity;
using Xunit;

namespace AIIA.Core.Tests
{
    public sealed class PublicApiBaselineTests
    {
        [Fact]
        public void AgentContractV2_IsAdditive()
        {
            Assert.NotNull(typeof(AgentRequest).GetProperty("Message"));
            Assert.NotNull(typeof(AgentRequest).GetProperty("SessionId"));
            Assert.NotNull(typeof(AgentRequest).GetProperty("Content"));
            Assert.NotNull(typeof(AgentRequest).GetProperty("Context"));
            Assert.NotNull(typeof(AgentRequest).GetProperty("ResponseSchema"));
            Assert.Equal(typeof(IAsyncEnumerable<AgentEvent>),
                typeof(IAgentRuntime).GetMethod("RunStreamingAsync").ReturnType);
        }

        [Fact]
        public void RequiredApplicationTypes_ArePublic()
        {
            Type[] required =
            {
                typeof(IContextProvider),
                typeof(IApplicationEventBus),
                typeof(AgentRunCoordinator),
                typeof(AgentHost),
                typeof(AgentCapabilityProfile),
                typeof(ActionRuntime),
                typeof(InstanceActionCatalog),
                typeof(ICapabilityInterceptor),
                typeof(IApprovalProvider),
                typeof(JsonCapabilityWireCodec),
                typeof(ReferenceCapabilityGateway),
                typeof(EntityRef)
            };
            Assert.All(required, type => Assert.True(type.IsPublic, type.FullName));
            Assert.DoesNotContain(
                typeof(AgentRequest).Assembly.GetReferencedAssemblies(),
                assembly => assembly.Name.StartsWith("Unity", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void PublicSurface_MatchesTheCheckedInBaseline()
        {
            string root = FindRepositoryRoot();
            string baselinePath = Path.Combine(root, "Tests~", "Core.Tests", "PublicApiBaseline.txt");
            string[] expected = File.ReadAllLines(baselinePath)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .Select(line => line.Trim())
                .ToArray();
            string[] actual = DumpPublicSurface().ToArray();

            string actualText = string.Join("\n", actual);
            if (Environment.GetEnvironmentVariable("AIIA_UPDATE_PUBLIC_API_BASELINE") == "1")
            {
                File.WriteAllText(baselinePath, actualText + Environment.NewLine);
                return;
            }

            Assert.NotEmpty(expected);
            Assert.Contains("property AIIA.Core.Agent.AgentRequest.Message : System.String", expected);
            Assert.Equal(string.Join("\n", expected), actualText);
        }

        private static IEnumerable<string> DumpPublicSurface()
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var lines = new List<string>();
            foreach (Type type in typeof(AgentRequest).Assembly.GetTypes())
            {
                if (!type.IsPublic || type.Namespace == null || !type.Namespace.StartsWith("AIIA.Core", StringComparison.Ordinal))
                    continue;
                if (type.Namespace.StartsWith("AIIA.Core.Tests", StringComparison.Ordinal))
                    continue;
                string kind = type.IsInterface ? "interface" : type.IsEnum ? "enum" : type.IsValueType ? "struct" : "class";
                lines.Add("type " + kind + " " + type.FullName);
                if (type.IsEnum)
                {
                    foreach (string name in Enum.GetNames(type))
                        lines.Add("enum " + type.FullName + "." + name);
                    continue;
                }
                foreach (ConstructorInfo constructor in type.GetConstructors(flags))
                {
                    string parameters = string.Join(", ", constructor.GetParameters()
                        .Select(parameter => parameter.ParameterType.ToString()));
                    lines.Add("constructor " + type.FullName + "(" + parameters + ")");
                }
                foreach (FieldInfo field in type.GetFields(flags))
                {
                    if (field.IsSpecialName) continue;
                    lines.Add("field " + type.FullName + "." + field.Name + " : " + field.FieldType);
                }
                foreach (PropertyInfo property in type.GetProperties(flags))
                    lines.Add("property " + type.FullName + "." + property.Name + " : " + property.PropertyType);
                foreach (MethodInfo method in type.GetMethods(flags))
                {
                    if (method.IsSpecialName) continue;
                    string parameters = string.Join(", ", method.GetParameters().Select(parameter => parameter.ParameterType.ToString()));
                    lines.Add("method " + type.FullName + "." + method.Name + "(" + parameters + ") : " + method.ReturnType);
                }
            }
            lines.Sort(StringComparer.Ordinal);
            return lines;
        }

        private static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "PRODUCT_TODO.md")))
                    return directory.FullName;
                directory = directory.Parent;
            }
            throw new InvalidOperationException("Could not find the repository root from " + AppContext.BaseDirectory);
        }
    }
}
