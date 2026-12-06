using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LiveLink.Editor.Tools
{
    /// <summary>Build inputs which can change generated direct invocation source.</summary>
    internal sealed class LiveLinkToolGenerationTarget
    {
        [JsonProperty("unityVersion", Order = 1)] public string UnityVersion { get; set; }
        [JsonProperty("buildTarget", Order = 2)] public string BuildTarget { get; set; }
        [JsonProperty("buildTargetGroup", Order = 3)] public string BuildTargetGroup { get; set; }
        [JsonProperty("scriptingBackend", Order = 4)] public string ScriptingBackend { get; set; }
        [JsonProperty("defines", Order = 5)] public List<string> Defines { get; set; } = new List<string>();
    }

    internal sealed class LiveLinkToolManifestMethod
    {
        [JsonProperty("id", Order = 1)] public string Id { get; set; }
        [JsonProperty("toolName", Order = 2)] public string ToolName { get; set; }
        [JsonProperty("assembly", Order = 3)] public string AssemblyName { get; set; }
        [JsonProperty("type", Order = 4)] public string TypeName { get; set; }
        [JsonProperty("method", Order = 5)] public string MethodName { get; set; }
        [JsonProperty("signature", Order = 6)] public string Signature { get; set; }
    }

    internal sealed class LiveLinkToolManifestSkip
    {
        [JsonProperty("id", Order = 1)] public string Id { get; set; }
        [JsonProperty("toolName", Order = 2)] public string ToolName { get; set; }
        [JsonProperty("kind", Order = 3)] public string Kind { get; set; }
        [JsonProperty("reason", Order = 4)] public string Reason { get; set; }
    }

    internal sealed class LiveLinkToolManifestAssembly
    {
        [JsonProperty("name", Order = 1)] public string Name { get; set; }
        [JsonProperty("version", Order = 2)] public string Version { get; set; }
        [JsonProperty("mvid", Order = 3)] public string Mvid { get; set; }
        [JsonProperty("sha256", Order = 4)] public string Sha256 { get; set; }
    }

    /// <summary>
    /// Deterministic, timestamp-free evidence for one generated source artifact.
    /// </summary>
    internal sealed class LiveLinkToolGenerationManifest
    {
        internal const string CurrentSchema = "livelink.tool-generation-manifest/v1";
        internal const int CurrentAbiVersion = 1;

        [JsonProperty("schema", Order = 1)] public string Schema { get; set; } = CurrentSchema;
        [JsonProperty("abiVersion", Order = 2)] public int AbiVersion { get; set; } = CurrentAbiVersion;
        [JsonProperty("generator", Order = 3)] public string Generator { get; set; } = "LiveLinkToolCodeGenerator";
        [JsonProperty("target", Order = 4)] public LiveLinkToolGenerationTarget Target { get; set; }
        [JsonProperty("sourcePath", Order = 5)] public string SourcePath { get; set; }
        [JsonProperty("sourceSha256", Order = 6)] public string SourceSha256 { get; set; }
        [JsonProperty("sourceByteCount", Order = 7)] public int SourceByteCount { get; set; }
        [JsonProperty("contentSha256", Order = 8)] public string ContentSha256 { get; set; }
        [JsonProperty("assemblies", Order = 9)] public List<LiveLinkToolManifestAssembly> Assemblies { get; set; } = new List<LiveLinkToolManifestAssembly>();
        [JsonProperty("expected", Order = 10)] public List<LiveLinkToolManifestMethod> Expected { get; set; } = new List<LiveLinkToolManifestMethod>();
        [JsonProperty("discovered", Order = 11)] public List<LiveLinkToolManifestMethod> Discovered { get; set; } = new List<LiveLinkToolManifestMethod>();
        [JsonProperty("generated", Order = 12)] public List<LiveLinkToolManifestMethod> Generated { get; set; } = new List<LiveLinkToolManifestMethod>();
        [JsonProperty("skipped", Order = 13)] public List<LiveLinkToolManifestSkip> Skipped { get; set; } = new List<LiveLinkToolManifestSkip>();

        internal string ComputeContentHash()
        {
            return ComputeSha256(CreateContentToken().ToString(Formatting.None));
        }

        internal string ToJson()
        {
            return ToToken().ToString(Formatting.Indented).Replace("\r\n", "\n") + "\n";
        }

        internal static LiveLinkToolGenerationManifest Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidOperationException("The generated tool manifest is empty.");
            }

            var settings = new JsonSerializerSettings { MissingMemberHandling = MissingMemberHandling.Error };
            LiveLinkToolGenerationManifest manifest = JsonConvert.DeserializeObject<LiveLinkToolGenerationManifest>(json, settings);
            if (manifest == null)
            {
                throw new InvalidOperationException("The generated tool manifest could not be deserialized.");
            }
            return manifest;
        }

        internal static void Validate(
            string source,
            string manifestJson,
            LiveLinkToolGenerationTarget expectedTarget,
            string expectedSourcePath,
            bool requireNoSkippedTools)
        {
            if (source == null) throw Failure("generated source is missing");
            LiveLinkToolGenerationManifest manifest = Parse(manifestJson);
            Require(SchemaEquals(manifest), "unsupported schema '" + manifest.Schema + "'");
            Require(manifest.AbiVersion == CurrentAbiVersion,
                "ABI version " + manifest.AbiVersion.ToString(CultureInfo.InvariantCulture) +
                " does not match required ABI " + CurrentAbiVersion.ToString(CultureInfo.InvariantCulture));
            Require(string.Equals(manifest.SourcePath, expectedSourcePath, StringComparison.Ordinal),
                "source path does not match " + expectedSourcePath);
            Require(manifest.Target != null, "target is missing");
            RequireTarget(manifest.Target, expectedTarget);
            Require(manifest.Assemblies != null && manifest.Expected != null && manifest.Discovered != null &&
                manifest.Generated != null && manifest.Skipped != null, "one or more manifest arrays are missing");

            string normalizedSource = source.Replace("\r\n", "\n");
            int byteCount = new UTF8Encoding(false).GetByteCount(normalizedSource);
            Require(manifest.SourceByteCount == byteCount, "source byte count is stale");
            Require(string.Equals(manifest.SourceSha256, ComputeSha256(normalizedSource), StringComparison.Ordinal),
                "source SHA-256 does not match the emitted file");
            string contentHash = manifest.ComputeContentHash();
            Require(string.Equals(manifest.ContentSha256, contentHash, StringComparison.Ordinal),
                "content SHA-256 does not match the manifest inputs");
            Require(normalizedSource.Contains("\"" + contentHash + "\"", StringComparison.Ordinal),
                "generated source is not bound to the manifest content hash");

            ValidateMethods(manifest.Discovered, "discovered");
            ValidateMethods(manifest.Expected, "expected");
            ValidateMethods(manifest.Generated, "generated");
            Require(UniqueIds(manifest.Skipped.Select(item => item != null ? item.Id : null)), "skipped IDs are null or duplicated");
            Require(manifest.Skipped.All(item => item != null && !string.IsNullOrWhiteSpace(item.Kind) &&
                !string.IsNullOrWhiteSpace(item.Reason)), "every skipped tool needs a kind and reason");

            string[] expectedIds = manifest.Expected.Select(item => item.Id).ToArray();
            string[] generatedIds = manifest.Generated.Select(item => item.Id).ToArray();
            Require(expectedIds.SequenceEqual(generatedIds, StringComparer.Ordinal),
                "generated tools do not exactly match expected tools; an expected method is missing");
            HashSet<string> discoveredIds = new HashSet<string>(manifest.Discovered.Select(item => item.Id), StringComparer.Ordinal);
            Require(expectedIds.All(discoveredIds.Contains), "an expected tool is absent from discovered tools");
            Require(manifest.Expected.Select(item => item.ToolName).GroupBy(name => name, StringComparer.Ordinal)
                .All(group => group.Count() == 1), "expected tool names are not unique");

            if (requireNoSkippedTools && manifest.Skipped.Count != 0)
            {
                string details = string.Join("; ", manifest.Skipped.Select(item =>
                    (string.IsNullOrWhiteSpace(item.ToolName) ? string.Empty : item.ToolName + " ") +
                    item.Id + " [" + item.Kind + "]: " + item.Reason).ToArray());
                throw Failure("IL2CPP requires direct invokers for every discovered tool. Skipped tools: " + details);
            }
        }

        internal static string ComputeSha256(string content)
        {
            return ComputeSha256(new UTF8Encoding(false).GetBytes(content.Replace("\r\n", "\n")));
        }

        internal static string ComputeSha256(byte[] content)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(content);
                var result = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) result.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return result.ToString();
            }
        }

        internal static string ComputeFileSha256(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                var result = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) result.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return result.ToString();
            }
        }

        private JObject ToToken()
        {
            return JObject.FromObject(this);
        }

        private JObject CreateContentToken()
        {
            return new JObject
            {
                ["schema"] = Schema,
                ["abiVersion"] = AbiVersion,
                ["generator"] = Generator,
                ["target"] = Target == null ? JValue.CreateNull() : JObject.FromObject(Target),
                ["sourcePath"] = SourcePath,
                ["assemblies"] = JArray.FromObject(Assemblies ?? new List<LiveLinkToolManifestAssembly>()),
                ["expected"] = JArray.FromObject(Expected ?? new List<LiveLinkToolManifestMethod>()),
                ["discovered"] = JArray.FromObject(Discovered ?? new List<LiveLinkToolManifestMethod>()),
                ["skipped"] = JArray.FromObject(Skipped ?? new List<LiveLinkToolManifestSkip>())
            };
        }

        private static bool SchemaEquals(LiveLinkToolGenerationManifest manifest)
        {
            return string.Equals(manifest.Schema, CurrentSchema, StringComparison.Ordinal);
        }

        private static void RequireTarget(LiveLinkToolGenerationTarget actual, LiveLinkToolGenerationTarget expected)
        {
            Require(expected != null, "expected target is missing");
            Require(string.Equals(actual.UnityVersion, expected.UnityVersion, StringComparison.Ordinal), "Unity version target mismatch");
            Require(string.Equals(actual.BuildTarget, expected.BuildTarget, StringComparison.Ordinal), "build target mismatch");
            Require(string.Equals(actual.BuildTargetGroup, expected.BuildTargetGroup, StringComparison.Ordinal), "build target group mismatch");
            Require(string.Equals(actual.ScriptingBackend, expected.ScriptingBackend, StringComparison.Ordinal), "scripting backend mismatch");
            Require(actual.Defines != null && expected.Defines != null, "target defines are missing");
            Require(actual.Defines.SequenceEqual(expected.Defines, StringComparer.Ordinal), "target define symbols mismatch");
        }

        private static void ValidateMethods(List<LiveLinkToolManifestMethod> methods, string name)
        {
            Require(methods.All(item => item != null && !string.IsNullOrWhiteSpace(item.Id) &&
                !string.IsNullOrWhiteSpace(item.ToolName) && !string.IsNullOrWhiteSpace(item.Signature)),
                name + " tools contain incomplete metadata");
            Require(UniqueIds(methods.Select(item => item.Id)), name + " tool IDs are null or duplicated");
            Require(methods.Select(item => item.Id).SequenceEqual(methods.Select(item => item.Id).OrderBy(id => id, StringComparer.Ordinal)),
                name + " tools are not deterministically ordered");
        }

        private static bool UniqueIds(IEnumerable<string> ids)
        {
            var unique = new HashSet<string>(StringComparer.Ordinal);
            return ids.All(id => !string.IsNullOrWhiteSpace(id) && unique.Add(id));
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw Failure(message);
        }

        private static InvalidOperationException Failure(string message)
        {
            return new InvalidOperationException("[LiveLink] Generated tool manifest validation failed: " + message);
        }
    }

    internal sealed class LiveLinkToolGenerationResult
    {
        internal int GeneratedCount { get; set; }
        internal string Source { get; set; }
        internal string ManifestJson { get; set; }
        internal LiveLinkToolGenerationManifest Manifest { get; set; }
    }

    internal static class LiveLinkToolGenerationIO
    {
        /// <summary>Atomically replaces each artifact and leaves mismatched artifacts fail-closed on interrupted pairs.</summary>
        internal static void WriteArtifacts(string sourcePath, string source, string manifestPath, string manifest)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(sourcePath));
            if (string.IsNullOrEmpty(directory)) throw new InvalidOperationException("Generated source directory is invalid.");
            Directory.CreateDirectory(directory);
            string normalizedSource = source.Replace("\r\n", "\n");
            string normalizedManifest = manifest.Replace("\r\n", "\n");
            if (File.Exists(sourcePath) && File.Exists(manifestPath) &&
                string.Equals(File.ReadAllText(sourcePath).Replace("\r\n", "\n"), normalizedSource, StringComparison.Ordinal) &&
                string.Equals(File.ReadAllText(manifestPath).Replace("\r\n", "\n"), normalizedManifest, StringComparison.Ordinal))
            {
                return;
            }

            string token = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
            string sourceTemp = sourcePath + "." + token + ".tmp";
            string manifestTemp = manifestPath + "." + token + ".tmp";
            try
            {
                File.WriteAllText(sourceTemp, normalizedSource, new UTF8Encoding(false));
                File.WriteAllText(manifestTemp, normalizedManifest, new UTF8Encoding(false));
                AtomicReplace(sourceTemp, sourcePath);
                AtomicReplace(manifestTemp, manifestPath);
            }
            finally
            {
                DeleteIfPresent(sourceTemp);
                DeleteIfPresent(manifestTemp);
            }
        }

        private static void AtomicReplace(string temporaryPath, string destinationPath)
        {
            if (!File.Exists(destinationPath))
            {
                File.Move(temporaryPath, destinationPath);
                return;
            }

            string backupPath = destinationPath + ".backup-" + Guid.NewGuid().ToString("N");
            try
            {
                File.Replace(temporaryPath, destinationPath, backupPath, true);
            }
            finally
            {
                DeleteIfPresent(temporaryPath);
                DeleteIfPresent(backupPath);
            }
        }

        private static void DeleteIfPresent(string path)
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
