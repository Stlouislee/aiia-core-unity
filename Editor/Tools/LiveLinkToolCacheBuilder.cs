using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using LiveLink.Tools;

namespace LiveLink.Editor.Tools
{
    /// <summary>
    /// Editor script that builds the tool cache at edit-time and before builds.
    /// Scans assemblies for [LiveLinkTool] attributes and generates a cache asset.
    /// </summary>
    [InitializeOnLoad]
    public class LiveLinkToolCacheBuilder : IPreprocessBuildWithReport
    {
        private const string CacheAssetPath = "Assets/LiveLink/Resources/LiveLinkToolCache.asset";
        private const string ResourcesPath = "Assets/LiveLink/Resources";
        private const string CacheAssetName = "LiveLinkToolCache";

        public int callbackOrder => 0;

        static LiveLinkToolCacheBuilder()
        {
            // Delay execution to avoid issues during assembly reload
            EditorApplication.delayCall += OnEditorReady;
        }

        private static void OnEditorReady()
        {
            // Auto-rebuild cache if it doesn't exist or is stale
            if (!HasValidCache())
            {
                Debug.Log("[LiveLink] Tool cache not found or stale. Rebuilding...");
                RebuildCache();
            }
        }

        public void OnPreprocessBuild(BuildReport report)
        {
            Debug.Log("[LiveLink] Preprocessing build - rebuilding tool cache and direct invocation manifest...");
            try
            {
                BuildSummary summary = report.summary;
                if (summary.platform != EditorUserBuildSettings.activeBuildTarget)
                {
                    throw new InvalidOperationException(
                        $"Switch the active Editor target to {summary.platform} before building. " +
                        "The generated invokers must be discovered from assemblies compiled for the build target.");
                }

                NamedBuildTarget namedTarget = NamedBuildTarget.FromBuildTargetGroup(summary.platformGroup);
                if (summary.platformGroup == BuildTargetGroup.Standalone)
                {
                    StandaloneBuildSubtarget subtarget = summary.GetSubtarget<StandaloneBuildSubtarget>();
                    if (subtarget != EditorUserBuildSettings.standaloneBuildSubtarget)
                        throw new InvalidOperationException($"Switch the active Standalone subtarget to {subtarget} before building.");
                    if (subtarget == StandaloneBuildSubtarget.Server)
                        namedTarget = NamedBuildTarget.Server;
                }

                LiveLinkToolGenerationTarget target = LiveLinkToolCodeGenerator.CaptureTarget(summary.platform, namedTarget);
                bool requireDirectInvocation = target.ScriptingBackend == nameof(ScriptingImplementation.IL2CPP);
                RebuildCache(requireDirectInvocation, target);
                LiveLinkToolCodeGenerator.ValidateOnDisk(requireDirectInvocation, target);
                AssetDatabase.SaveAssets();
            }
            catch (Exception exception)
            {
                // IPreprocessBuildWithReport must throw to abort the Player build. Logging alone is
                // deliberately insufficient, especially when IL2CPP cannot use the fallback path.
                throw new BuildFailedException("[LiveLink] Direct tool generation/build gate failed: " + exception);
            }
        }

        /// <summary>
        /// Checks if a valid cache exists.
        /// </summary>
        public static bool HasValidCache()
        {
            var cache = LoadCacheAsset();
            if (cache == null)
                return false;

            return !cache.IsStale;
        }

        /// <summary>
        /// Loads the cache asset from Resources.
        /// </summary>
        public static LiveLinkToolCacheAsset LoadCacheAsset()
        {
            return AssetDatabase.LoadAssetAtPath<LiveLinkToolCacheAsset>(CacheAssetPath);
        }

        /// <summary>
        /// Rebuilds the tool cache by scanning assemblies for [LiveLinkTool] attributes.
        /// </summary>
        [MenuItem("LiveLink/Rebuild Tool Cache", false, 50)]
        public static void RebuildCache()
        {
            RebuildCache(UsesIl2CppBackend());
        }

        internal static void RebuildCache(bool requireDirectInvocation, LiveLinkToolGenerationTarget target = null)
        {
            try
            {
                EditorUtility.DisplayProgressBar("LiveLink Tool Cache", "Scanning assemblies...", 0f);
                var (tools, assemblies) = ScanAssembliesForTools();
                var hashes = BuildAssemblyHashes(assemblies);

                LiveLinkToolGenerationResult generation = null;
                Exception generationFailure = null;
                try
                {
                    EditorUtility.DisplayProgressBar("LiveLink Tool Cache", "Generating direct invocation stubs...", 0.65f);
                    generation = target == null
                        ? LiveLinkToolCodeGenerator.Generate()
                        : LiveLinkToolCodeGenerator.Generate(target);
                    ValidateCacheCoverage(tools, generation.Manifest, requireDirectInvocation);
                    LiveLinkToolCodeGenerator.WriteAndValidate(generation, requireDirectInvocation);
                }
                catch (Exception exception)
                {
                    if (requireDirectInvocation)
                    {
                        // Do not touch the cache or claim success. The caller aborts an IL2CPP build.
                        throw;
                    }
                    generationFailure = exception;
                    LiveLinkToolCodeGenerator.InvalidateGeneratedArtifacts();
                    Debug.LogError("[LiveLink] Direct invocation generation failed; the cache/reflection " +
                        "fallback remains available only for Editor/non-IL2CPP development: " + exception);
                }

                EditorUtility.DisplayProgressBar("LiveLink Tool Cache", "Building cache asset...", 0.85f);
                var cache = GetOrCreateCacheAsset();
                cache.SetContent(DateTime.UtcNow.Ticks, hashes, tools);
                EditorUtility.SetDirty(cache);
                AssetDatabase.SaveAssets();

                if (generationFailure == null)
                {
                    AssetDatabase.ImportAsset(LiveLinkToolCodeGenerator.GeneratedAssetPath,
                        ImportAssetOptions.ForceSynchronousImport);
                    AssetDatabase.ImportAsset(LiveLinkToolCodeGenerator.ManifestAssetPath,
                        ImportAssetOptions.ForceSynchronousImport);
                    Debug.Log($"[LiveLink] Tool cache rebuilt; {generation.GeneratedCount} expected direct tools " +
                        $"validated against {LiveLinkToolCodeGenerator.ManifestAssetPath}.");
                }
                else
                {
                    Debug.LogWarning($"[LiveLink] CACHE_FALLBACK_ONLY: cache/reflection rebuilt for {tools.Count} tools; " +
                        "direct generation did not succeed and no direct-generation success is claimed.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[LiveLink] Failed to rebuild tool cache: {ex}");
                throw;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private static bool UsesIl2CppBackend()
        {
            BuildTargetGroup group = BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget);
            NamedBuildTarget target = NamedBuildTarget.FromBuildTargetGroup(group);
            return PlayerSettings.GetScriptingBackend(target) == ScriptingImplementation.IL2CPP;
        }

        private static void ValidateCacheCoverage(
            List<LiveLinkToolCacheEntry> tools,
            LiveLinkToolGenerationManifest manifest,
            bool requireDirectInvocation)
        {
            if (!requireDirectInvocation) return;
            string[] cachedKeys = tools.Select(GetCacheMethodKey).OrderBy(key => key, StringComparer.Ordinal).ToArray();
            string[] generatedKeys = manifest.Generated.Select(item =>
                item.AssemblyName + ":" + item.TypeName + "." + item.MethodName)
                .OrderBy(key => key, StringComparer.Ordinal).ToArray();
            if (!cachedKeys.SequenceEqual(generatedKeys, StringComparer.Ordinal))
            {
                throw new InvalidOperationException("[LiveLink] IL2CPP cache/direct coverage mismatch. Cached: " +
                    string.Join(", ", cachedKeys) + ". Generated: " + string.Join(", ", generatedKeys));
            }
        }

        private static string GetCacheMethodKey(LiveLinkToolCacheEntry entry)
        {
            return entry.AssemblyName + ":" + entry.TypeName + "." + entry.MethodName;
        }

        /// <summary>
        /// Scans all non-system assemblies for [LiveLinkTool] attributes.
        /// </summary>
        private static (List<LiveLinkToolCacheEntry> tools, List<Assembly> assemblies) ScanAssembliesForTools()
        {
            var tools = new List<LiveLinkToolCacheEntry>();
            var assemblies = new List<Assembly>();

            var allAssemblies = AppDomain.CurrentDomain.GetAssemblies();
            float totalAssemblies = allAssemblies.Length;
            int processedAssemblies = 0;

            for (int i = 0; i < allAssemblies.Length; i++)
            {
                Assembly assembly = allAssemblies[i];
                processedAssemblies++;

                if (!IsAssemblyAllowed(assembly, null))
                    continue;

                assemblies.Add(assembly);

                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types;
                }
                catch
                {
                    continue;
                }

                if (types == null)
                    continue;

                for (int j = 0; j < types.Length; j++)
                {
                    Type type = types[j];
                    if (type == null)
                        continue;

                    BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static |
                        BindingFlags.Instance | BindingFlags.DeclaredOnly;
                    MethodInfo[] methods = type.GetMethods(flags);

                    for (int k = 0; k < methods.Length; k++)
                    {
                        MethodInfo method = methods[k];
                        LiveLinkToolAttribute attribute = method.GetCustomAttribute<LiveLinkToolAttribute>(false);
                        if (attribute == null)
                            continue;

                        var entry = CreateCacheEntry(type, method, attribute);
                        if (entry != null)
                        {
                            tools.Add(entry);
                            Debug.Log($"[LiveLink] Found tool: {entry.ToolName} ({type.FullName}.{method.Name})");
                        }
                    }
                }

                // Update progress
                float progress = processedAssemblies / totalAssemblies * 0.5f;
                EditorUtility.DisplayProgressBar("LiveLink Tool Cache", $"Scanning {assembly.GetName().Name}...", progress);
            }

            return (tools, assemblies);
        }

        /// <summary>
        /// Creates a cache entry from a method and its attribute.
        /// </summary>
        private static LiveLinkToolCacheEntry CreateCacheEntry(Type declaringType, MethodInfo method, LiveLinkToolAttribute attribute)
        {
            string toolName = attribute.Name?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(toolName))
            {
                Debug.LogWarning($"[LiveLink] Ignoring tool with empty name on method: {declaringType.FullName}.{method.Name}");
                return null;
            }

            if (!method.IsStatic)
            {
                Debug.LogWarning($"[LiveLink] Ignoring non-static tool method: {declaringType.FullName}.{method.Name}");
                return null;
            }

            // Build parameter cache
            var parameters = new List<LiveLinkToolParameterCache>();
            ParameterInfo[] methodParams = method.GetParameters();
            for (int i = 0; i < methodParams.Length; i++)
            {
                ParameterInfo param = methodParams[i];
                LiveLinkToolParameterAttribute paramAttr = param.GetCustomAttribute<LiveLinkToolParameterAttribute>(false);

                string paramName = paramAttr != null && !string.IsNullOrWhiteSpace(paramAttr.Name)
                    ? paramAttr.Name.Trim()
                    : param.Name;

                string defaultValueJson = null;
                if (param.HasDefaultValue && param.DefaultValue != null)
                {
                    try
                    {
                        defaultValueJson = Newtonsoft.Json.JsonConvert.SerializeObject(param.DefaultValue);
                    }
                    catch
                    {
                        defaultValueJson = param.DefaultValue?.ToString();
                    }
                }

                bool required = LiveLinkToolParameterRules.ResolveRequired(param, paramAttr != null && paramAttr.Required);

                parameters.Add(new LiveLinkToolParameterCache(
                    paramName,
                    paramAttr?.Description ?? string.Empty,
                    param.ParameterType.AssemblyQualifiedName,
                    required,
                    param.HasDefaultValue,
                    defaultValueJson,
                    i
                ));
            }

            // Build input schema
            var inputSchema = BuildInputSchema(parameters);

            return new LiveLinkToolCacheEntry(
                toolName,
                attribute.Description ?? string.Empty,
                attribute.Category ?? string.Empty,
                attribute.Tags?.ToList() ?? new List<string>(),
                attribute.Visibility,
                attribute.RequiresMainThread,
                attribute.IsMutation,
                declaringType.Assembly.GetName().Name,
                declaringType.FullName,
                method.Name,
                inputSchema.ToString(Newtonsoft.Json.Formatting.None),
                parameters
            );
        }

        /// <summary>
        /// Builds the input schema JSON from parameter cache.
        /// </summary>
        private static Newtonsoft.Json.Linq.JObject BuildInputSchema(List<LiveLinkToolParameterCache> parameters)
        {
            var properties = new Newtonsoft.Json.Linq.JObject();
            var required = new Newtonsoft.Json.Linq.JArray();

            for (int i = 0; i < parameters.Count; i++)
            {
                var param = parameters[i];
                Newtonsoft.Json.Linq.JObject schema = BuildTypeSchema(param.ParameterTypeName);

                if (!string.IsNullOrWhiteSpace(param.Description))
                {
                    schema["description"] = param.Description;
                }

                properties[param.Name] = schema;

                if (param.Required)
                {
                    required.Add(param.Name);
                }
            }

            var result = new Newtonsoft.Json.Linq.JObject
            {
                ["type"] = "object",
                ["properties"] = properties
            };

            if (required.Count > 0)
            {
                result["required"] = required;
            }

            return result;
        }

        /// <summary>
        /// Builds a JSON schema for a type.
        /// </summary>
        private static Newtonsoft.Json.Linq.JObject BuildTypeSchema(string assemblyQualifiedName)
        {
            Type type = Type.GetType(assemblyQualifiedName);
            if (type == null)
            {
                return new Newtonsoft.Json.Linq.JObject { ["type"] = "object" };
            }

            type = Nullable.GetUnderlyingType(type) ?? type;

            if (type == typeof(string))
                return new Newtonsoft.Json.Linq.JObject { ["type"] = "string" };
            if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte))
                return new Newtonsoft.Json.Linq.JObject { ["type"] = "integer" };
            if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
                return new Newtonsoft.Json.Linq.JObject { ["type"] = "number" };
            if (type == typeof(bool))
                return new Newtonsoft.Json.Linq.JObject { ["type"] = "boolean" };
            if (type.IsArray || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)))
            {
                var itemType = type.IsArray ? type.GetElementType() : type.GetGenericArguments()[0];
                return new Newtonsoft.Json.Linq.JObject
                {
                    ["type"] = "array",
                    ["items"] = BuildTypeSchema(itemType.AssemblyQualifiedName)
                };
            }

            return new Newtonsoft.Json.Linq.JObject { ["type"] = "object" };
        }

        /// <summary>
        /// Builds assembly hashes for staleness detection.
        /// </summary>
        private static List<AssemblyHashEntry> BuildAssemblyHashes(List<Assembly> assemblies)
        {
            var hashes = new List<AssemblyHashEntry>();
            for (int i = 0; i < assemblies.Count; i++)
            {
                Assembly assembly = assemblies[i];
                string hash = LiveLinkToolCacheAsset.ComputeAssemblyHash(assembly);
                hashes.Add(new AssemblyHashEntry(assembly.GetName().Name, hash));
            }
            return hashes;
        }

        /// <summary>
        /// Gets or creates the cache asset.
        /// </summary>
        private static LiveLinkToolCacheAsset GetOrCreateCacheAsset()
        {
            var cache = LoadCacheAsset();
            if (cache != null)
                return cache;

            // Create directory if needed
            if (!Directory.Exists(ResourcesPath))
            {
                Directory.CreateDirectory(ResourcesPath);
            }

            cache = ScriptableObject.CreateInstance<LiveLinkToolCacheAsset>();
            AssetDatabase.CreateAsset(cache, CacheAssetPath);
            AssetDatabase.SaveAssets();

            Debug.Log($"[LiveLink] Created new tool cache asset at {CacheAssetPath}");
            return cache;
        }

        /// <summary>
        /// Checks if an assembly should be scanned.
        /// </summary>
        private static bool IsAssemblyAllowed(Assembly assembly, IReadOnlyList<string> allowList)
        {
            if (assembly == null)
                return false;

            string assemblyName = assembly.GetName().Name;
            if (string.IsNullOrEmpty(assemblyName))
                return false;

            // Skip system assemblies
            if (assemblyName.StartsWith("System", StringComparison.OrdinalIgnoreCase) ||
                assemblyName.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) ||
                assemblyName.StartsWith("mscorlib", StringComparison.OrdinalIgnoreCase) ||
                assemblyName.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase) ||
                assemblyName.StartsWith("Unity", StringComparison.OrdinalIgnoreCase) ||
                assemblyName.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase) ||
                assemblyName.StartsWith("UnityEditor", StringComparison.OrdinalIgnoreCase) ||
                assemblyName.StartsWith("nunit", StringComparison.OrdinalIgnoreCase) ||
                assemblyName.StartsWith("JetBrains", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // If allow list is specified, check against it
            if (allowList != null && allowList.Count > 0)
            {
                for (int i = 0; i < allowList.Count; i++)
                {
                    if (string.Equals(assemblyName, allowList[i]?.Trim(), StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }

            return true;
        }
    }
}
