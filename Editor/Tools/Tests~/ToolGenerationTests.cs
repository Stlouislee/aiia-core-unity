using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using LiveLink.Editor.Tools;
using LiveLink.Tools;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiveLink.ToolGeneration.Tests
{
    public class FixtureTools
    {
        [LiveLinkTool("generation_tests_add", Description = "Adds two integers.")]
        public static int Add(int left, int right) => left + right;

        [LiveLinkTool("generation_tests_instance")]
        public int UnsupportedInstance() => 0;

        [LiveLinkTool("generation_tests_private")]
        private static void UnsupportedPrivate() { }
    }

    public sealed class ToolGenerationTests
    {
        private static readonly LiveLinkToolGenerationTarget TestTarget = new LiveLinkToolGenerationTarget
        {
            UnityVersion = "6000.2.14f1-test",
            BuildTarget = "StandaloneWindows64",
            BuildTargetGroup = "Standalone",
            ScriptingBackend = "IL2CPP",
            Defines = new List<string> { "UNITY_STANDALONE_WIN", "Z_LAST", "A_FIRST" }
        };

        [Fact]
        public void EmitterIsDeterministicAndManifestRecordsTargetsAndSkips()
        {
            LiveLinkToolGenerationResult first = LiveLinkToolCodeGenerator.Generate(TestTarget);
            LiveLinkToolGenerationResult second = LiveLinkToolCodeGenerator.Generate(TestTarget);

            Assert.Equal(first.Source, second.Source);
            Assert.Equal(first.ManifestJson, second.ManifestJson);
            Assert.Equal("sha256-is-64-lowercase-hex", HashShape(first.Manifest.SourceSha256));
            Assert.Equal("sha256-is-64-lowercase-hex", HashShape(first.Manifest.ContentSha256));
            Assert.Equal(new[] { "A_FIRST", "UNITY_STANDALONE_WIN", "Z_LAST" }, first.Manifest.Target.Defines);
            Assert.Equal("IL2CPP", first.Manifest.Target.ScriptingBackend);
            Assert.Contains(first.Manifest.Assemblies, item => item.Name == "LiveLink.ToolGeneration.Tests" &&
                item.Sha256.Length == 64 && !string.IsNullOrWhiteSpace(item.Mvid));
            Assert.Contains(first.Manifest.Expected, item => item.ToolName == "generation_tests_add");
            Assert.Contains(first.Manifest.Skipped, item => item.ToolName == "generation_tests_instance" &&
                item.Kind == "unsupported" && item.Reason.Contains("instance", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(first.Manifest.Skipped, item => item.ToolName == "generation_tests_private" &&
                item.Kind == "unsupported" && !string.IsNullOrWhiteSpace(item.Reason));
        }

        [Fact]
        public void ManifestRejectsInvalidAbiTargetAndMissingGeneratedEvidence()
        {
            LiveLinkToolGenerationResult result = LiveLinkToolCodeGenerator.Generate(TestTarget);
            JObject abi = JObject.Parse(result.ManifestJson);
            abi["abiVersion"] = 999;
            InvalidOperationException abiError = Assert.Throws<InvalidOperationException>(() =>
                LiveLinkToolGenerationManifest.Validate(result.Source, abi.ToString(), TestTarget,
                    LiveLinkToolCodeGenerator.GeneratedAssetPath, false));
            Assert.Contains("ABI", abiError.Message, StringComparison.OrdinalIgnoreCase);

            JObject missing = JObject.Parse(result.ManifestJson);
            ((JArray)missing["generated"]).RemoveAt(0);
            InvalidOperationException missingError = Assert.Throws<InvalidOperationException>(() =>
                LiveLinkToolGenerationManifest.Validate(result.Source, missing.ToString(), TestTarget,
                    LiveLinkToolCodeGenerator.GeneratedAssetPath, false));
            Assert.Contains("expected", missingError.Message, StringComparison.OrdinalIgnoreCase);

            var changedTarget = new LiveLinkToolGenerationTarget
            {
                UnityVersion = TestTarget.UnityVersion,
                BuildTarget = TestTarget.BuildTarget,
                BuildTargetGroup = TestTarget.BuildTargetGroup,
                ScriptingBackend = TestTarget.ScriptingBackend,
                Defines = TestTarget.Defines.Concat(new[] { "UNEXPECTED_DEFINE" }).ToList()
            };
            Assert.Throws<InvalidOperationException>(() =>
                LiveLinkToolGenerationManifest.Validate(result.Source, result.ManifestJson, changedTarget,
                    LiveLinkToolCodeGenerator.GeneratedAssetPath, false));
        }

        [Fact]
        public void Il2CppValidationRejectsFallbackSkips()
        {
            LiveLinkToolGenerationResult result = LiveLinkToolCodeGenerator.Generate(TestTarget);
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
                LiveLinkToolGenerationManifest.Validate(result.Source, result.ManifestJson, TestTarget,
                    LiveLinkToolCodeGenerator.GeneratedAssetPath, true));
            Assert.Contains("IL2CPP", error.Message, StringComparison.Ordinal);
            Assert.Contains("generation_tests_instance", error.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void DiskWriteFailsClosedAndReadBackRejectsTampering()
        {
            string previousDirectory = Directory.GetCurrentDirectory();
            string temporaryDirectory = Path.Combine(Path.GetTempPath(), "opencode", "livelink-emitter-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporaryDirectory);
            try
            {
                Directory.SetCurrentDirectory(temporaryDirectory);
                LiveLinkToolGenerationResult result = LiveLinkToolCodeGenerator.Generate(TestTarget);
                Assert.Throws<InvalidOperationException>(() => LiveLinkToolCodeGenerator.WriteAndValidate(result, true));
                Assert.False(File.Exists(LiveLinkToolCodeGenerator.GeneratedAssetPath));
                Assert.False(File.Exists(LiveLinkToolCodeGenerator.ManifestAssetPath));

                LiveLinkToolCodeGenerator.WriteAndValidate(result, false);
                string source = File.ReadAllText(LiveLinkToolCodeGenerator.GeneratedAssetPath);
                string manifest = File.ReadAllText(LiveLinkToolCodeGenerator.ManifestAssetPath);
                LiveLinkToolCodeGenerator.WriteAndValidate(result, false);
                Assert.Equal(source, File.ReadAllText(LiveLinkToolCodeGenerator.GeneratedAssetPath));
                Assert.Equal(manifest, File.ReadAllText(LiveLinkToolCodeGenerator.ManifestAssetPath));
                Assert.Empty(Directory.GetFiles(temporaryDirectory, "*.tmp", SearchOption.AllDirectories));

                File.WriteAllText(LiveLinkToolCodeGenerator.ManifestAssetPath,
                    manifest + Environment.NewLine + "{ \"tampered\": true }");
                Assert.ThrowsAny<Exception>(() => LiveLinkToolGenerationManifest.Validate(source,
                    File.ReadAllText(LiveLinkToolCodeGenerator.ManifestAssetPath), TestTarget,
                    LiveLinkToolCodeGenerator.GeneratedAssetPath, false));
                LiveLinkToolCodeGenerator.InvalidateGeneratedArtifacts();
                Assert.False(File.Exists(LiveLinkToolCodeGenerator.GeneratedAssetPath));
                Assert.False(File.Exists(LiveLinkToolCodeGenerator.ManifestAssetPath));
            }
            finally
            {
                Directory.SetCurrentDirectory(previousDirectory);
                Directory.Delete(temporaryDirectory, true);
            }
        }

        [Fact]
        public async Task RoslynSmokeCompilesAndRegistersGeneratedSourceAtomically()
        {
            // A tool set with no unsupported members exercises the exact success path used by IL2CPP.
            LiveLinkToolGenerationResult result = LiveLinkToolCodeGenerator.Generate(TestTarget);
            JArray expected = (JArray)JObject.Parse(result.ManifestJson)["expected"];
            Assert.Contains(expected, item => item.Value<string>("toolName") == "generation_tests_add");
            Assembly emittedAssembly = CompileGeneratedSource(result.Source);
            Type generatedType = emittedAssembly.GetType("LiveLink.Tools.LiveLinkGeneratedTools", true);
            MethodInfo bootstrap = generatedType.GetMethod("RegisterGeneratedTools", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(bootstrap);

            LiveLinkGeneratedToolRegistration.Register("LiveLink.Tools.LiveLinkGeneratedTools",
                new[] { new LiveLinkToolDescriptor { Name = "sentinel-before-bootstrap" } });
            bootstrap.Invoke(null, null);
            List<LiveLinkToolDescriptor> registered = LiveLinkGeneratedToolRegistration.GetRegisteredTools();
            Assert.DoesNotContain(registered, item => item.Name == "sentinel-before-bootstrap");
            int expectedCount = result.Manifest.Expected.Count;
            Assert.Equal(expectedCount, registered.Count);

            // Re-running bootstrap performs one replacement, never an additive/partial registration.
            bootstrap.Invoke(null, null);
            Assert.Equal(expectedCount, LiveLinkGeneratedToolRegistration.GetRegisteredTools().Count);
            LiveLinkToolDescriptor add = Assert.Single(registered, item => item.Name == "generation_tests_add");
            object sum = await add.DirectInvoker(new JObject { ["left"] = 20, ["right"] = 22 }, CancellationToken.None);
            Assert.Equal(42, sum);
        }

        private static Assembly CompileGeneratedSource(string source)
        {
            SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp12));
            var references = AppDomain.CurrentDomain.GetAssemblies()
                .Where(assembly => !assembly.IsDynamic && !string.IsNullOrWhiteSpace(assembly.Location))
                .Select(assembly => assembly.Location).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => MetadataReference.CreateFromFile(path)).Cast<MetadataReference>().ToList();
            var compilation = CSharpCompilation.Create(
                "LiveLink.Generated.Smoke." + Guid.NewGuid().ToString("N"),
                new[] { syntaxTree }, references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, deterministic: true));

            using (var stream = new MemoryStream())
            {
                Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(stream);
                string diagnostics = string.Join(Environment.NewLine, emitted.Diagnostics
                    .Where(item => item.Severity == DiagnosticSeverity.Error).Select(item => item.ToString()).ToArray());
                Assert.True(emitted.Success, "Generated source Roslyn compilation failed:" + Environment.NewLine + diagnostics);
                return Assembly.Load(stream.ToArray());
            }
        }

        private static string HashShape(string value)
        {
            return value != null && value.Length == 64 && value.All(character =>
                character >= '0' && character <= '9' || character >= 'a' && character <= 'f')
                ? "sha256-is-64-lowercase-hex" : value;
        }
    }
}
