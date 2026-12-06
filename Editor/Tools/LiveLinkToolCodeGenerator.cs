using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using LiveLink.Tools;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using CompilationAssembly = UnityEditor.Compilation.Assembly;
using CompilationPipeline = UnityEditor.Compilation.CompilationPipeline;

namespace LiveLink.Editor.Tools
{
    /// <summary>
    /// Emits AOT-friendly direct invocation stubs without depending on Roslyn.
    /// Reflection is used only in the Editor to discover methods and format source.
    /// </summary>
    internal static class LiveLinkToolCodeGenerator
    {
        internal const string GeneratedAssetPath = "Assets/LiveLink/Generated/LiveLinkGeneratedTools.g.cs";
        internal const string ManifestAssetPath = "Assets/LiveLink/Generated/LiveLinkGeneratedTools.manifest.json";
        private const string RegistrationKey = "LiveLink.Tools.LiveLinkGeneratedTools";
        private const string GeneratedClassName = "LiveLinkGeneratedTools";

        private sealed class GeneratedTool
        {
            internal Type DeclaringType;
            internal MethodInfo Method;
            internal LiveLinkToolAttribute Attribute;
            internal List<ParameterInfo> Parameters;
            internal List<string> ParameterNames;
            internal List<string> DefaultValueExpressions;
        }

        internal static LiveLinkToolGenerationResult Generate()
        {
            return Generate(CaptureCurrentTarget());
        }

        internal static LiveLinkToolGenerationResult Generate(LiveLinkToolGenerationTarget target)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            NormalizeTarget(target);
            var generatedTools = new List<GeneratedTool>();
            var manifest = new LiveLinkToolGenerationManifest
            {
                Target = target,
                SourcePath = GeneratedAssetPath
            };
            HashSet<string> referenceableAssemblies = GetReferenceableAssemblies();
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies()
                .Where(assembly => IsAssemblyAllowed(assembly))
                .OrderBy(assembly => assembly.GetName().Name, StringComparer.Ordinal)
                .ToArray();

            for (int assemblyIndex = 0; assemblyIndex < assemblies.Length; assemblyIndex++)
            {
                Assembly assembly = assemblies[assemblyIndex];
                manifest.Assemblies.Add(CreateAssemblyRecord(assembly));
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException exception)
                {
                    types = exception.Types;
                    manifest.Skipped.Add(CreateInspectionSkip(assembly.GetName().Name, exception));
                }
                catch (Exception exception)
                {
                    manifest.Skipped.Add(CreateInspectionSkip(assembly.GetName().Name, exception));
                    continue;
                }

                if (types == null)
                {
                    manifest.Skipped.Add(CreateInspectionSkip(assembly.GetName().Name,
                        new InvalidOperationException("Assembly.GetTypes returned null.")));
                    continue;
                }

                foreach (Type type in types.Where(type => type != null)
                    .OrderBy(type => type.FullName, StringComparer.Ordinal))
                {
                    MethodInfo[] methods;
                    try
                    {
                        methods = type.GetMethods(
                            BindingFlags.Public | BindingFlags.NonPublic |
                            BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                    }
                    catch (Exception exception)
                    {
                        string typeId = assembly.GetName().Name + ":" + type.FullName;
                        manifest.Skipped.Add(new LiveLinkToolManifestSkip
                        {
                            Id = typeId, Kind = "discovery-error",
                            Reason = "Could not inspect type: " + exception.Message
                        });
                        continue;
                    }

                    foreach (MethodInfo method in methods.OrderBy(method => method.MetadataToken))
                    {
                        LiveLinkToolAttribute attribute;
                        try
                        {
                            attribute = method.GetCustomAttribute<LiveLinkToolAttribute>(false);
                        }
                        catch (Exception exception)
                        {
                            string methodId = GetMethodId(method);
                            manifest.Skipped.Add(new LiveLinkToolManifestSkip
                            {
                                Id = methodId, Kind = "discovery-error",
                                Reason = "Could not read LiveLinkTool metadata: " + exception.Message
                            });
                            continue;
                        }

                        if (attribute == null) continue;
                        LiveLinkToolManifestMethod record = CreateMethodRecord(method, attribute);
                        manifest.Discovered.Add(record);
                        string unsupportedReason;
                        GeneratedTool generatedTool;
                        if (!TryCreateGeneratedTool(method, attribute, referenceableAssemblies,
                            out generatedTool, out unsupportedReason))
                        {
                            manifest.Skipped.Add(new LiveLinkToolManifestSkip
                            {
                                Id = record.Id, ToolName = record.ToolName,
                                Kind = "unsupported", Reason = unsupportedReason
                            });
                            WarnSkipped(method, unsupportedReason);
                            continue;
                        }

                        generatedTools.Add(generatedTool);
                        manifest.Expected.Add(record);
                        manifest.Generated.Add(record);
                    }
                }
            }

            generatedTools.Sort(CompareGeneratedTools);
            manifest.Discovered = manifest.Discovered.OrderBy(item => item.Id, StringComparer.Ordinal).ToList();
            manifest.Expected = manifest.Expected.OrderBy(item => item.Id, StringComparer.Ordinal).ToList();
            manifest.Generated = manifest.Expected.ToList();
            manifest.Skipped = manifest.Skipped.OrderBy(item => item.Id, StringComparer.Ordinal)
                .ThenBy(item => item.Kind, StringComparer.Ordinal).ToList();
            manifest.Assemblies = manifest.Assemblies.OrderBy(item => item.Name, StringComparer.Ordinal).ToList();

            // IDs determine indices, not metadata-token or AppDomain enumeration order.
            var toolsById = generatedTools.ToDictionary(CreateMethodId, StringComparer.Ordinal);
            generatedTools = manifest.Expected.Select(item => toolsById[item.Id]).ToList();
            manifest.ContentSha256 = manifest.ComputeContentHash();
            string source = EmitSource(generatedTools, manifest.ContentSha256);
            manifest.SourceSha256 = LiveLinkToolGenerationManifest.ComputeSha256(source);
            manifest.SourceByteCount = new UTF8Encoding(false).GetByteCount(source.Replace("\r\n", "\n"));
            LiveLinkToolGenerationManifest.Validate(source, manifest.ToJson(), target, GeneratedAssetPath, false);
            return new LiveLinkToolGenerationResult
            {
                GeneratedCount = generatedTools.Count,
                Source = source.Replace("\r\n", "\n"),
                ManifestJson = manifest.ToJson(),
                Manifest = manifest
            };
        }

        internal static void WriteAndValidate(LiveLinkToolGenerationResult result, bool requireNoSkippedTools)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            LiveLinkToolGenerationManifest.Validate(result.Source, result.ManifestJson,
                result.Manifest.Target, GeneratedAssetPath, requireNoSkippedTools);
            LiveLinkToolGenerationIO.WriteArtifacts(GeneratedAssetPath, result.Source,
                ManifestAssetPath, result.ManifestJson);

            // Read back exactly what a subsequent Player compilation will consume. A stale timestamp
            // or an in-memory generation result can never substitute for this on-disk verification.
            string source = File.ReadAllText(GeneratedAssetPath);
            string manifest = File.ReadAllText(ManifestAssetPath);
            LiveLinkToolGenerationManifest.Validate(source, manifest,
                result.Manifest.Target, GeneratedAssetPath, requireNoSkippedTools);
        }

        internal static void ValidateOnDisk(bool requireNoSkippedTools, LiveLinkToolGenerationTarget target)
        {
            if (!File.Exists(GeneratedAssetPath) || !File.Exists(ManifestAssetPath))
            {
                throw new InvalidOperationException("[LiveLink] Generated direct tool source or manifest is missing.");
            }
            LiveLinkToolGenerationManifest.Validate(File.ReadAllText(GeneratedAssetPath),
                File.ReadAllText(ManifestAssetPath), target, GeneratedAssetPath, requireNoSkippedTools);
        }

        internal static void InvalidateGeneratedArtifacts()
        {
            // Non-IL2CPP fallback is valid only when stale generated descriptors cannot shadow it.
            // Delete the complete generated pair (including an interrupted write) and their imports.
            AssetDatabase.DeleteAsset(GeneratedAssetPath);
            AssetDatabase.DeleteAsset(ManifestAssetPath);
            foreach (string path in new[] { GeneratedAssetPath, ManifestAssetPath })
            {
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(path + ".meta")) File.Delete(path + ".meta");
            }
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }

        private static LiveLinkToolGenerationTarget CaptureCurrentTarget()
        {
            BuildTarget platform = EditorUserBuildSettings.activeBuildTarget;
            return CaptureTarget(platform, NamedBuildTarget.FromBuildTargetGroup(BuildPipeline.GetBuildTargetGroup(platform)));
        }

        internal static LiveLinkToolGenerationTarget CaptureTarget(BuildTarget platform, NamedBuildTarget namedTarget)
        {
            string defineText = PlayerSettings.GetScriptingDefineSymbols(namedTarget);
            return new LiveLinkToolGenerationTarget
            {
                UnityVersion = Application.unityVersion,
                BuildTarget = platform.ToString(),
                BuildTargetGroup = BuildPipeline.GetBuildTargetGroup(platform).ToString(),
                ScriptingBackend = PlayerSettings.GetScriptingBackend(namedTarget).ToString(),
                Defines = (defineText ?? string.Empty).Split(';')
                    .Where(define => !string.IsNullOrWhiteSpace(define))
                    .Select(define => define.Trim()).Distinct(StringComparer.Ordinal)
                    .OrderBy(define => define, StringComparer.Ordinal).ToList()
            };
        }

        private static void NormalizeTarget(LiveLinkToolGenerationTarget target)
        {
            target.Defines = (target.Defines ?? new List<string>())
                .Where(define => !string.IsNullOrWhiteSpace(define))
                .Select(define => define.Trim()).Distinct(StringComparer.Ordinal)
                .OrderBy(define => define, StringComparer.Ordinal).ToList();
        }

        private static LiveLinkToolManifestAssembly CreateAssemblyRecord(Assembly assembly)
        {
            AssemblyName name = assembly.GetName();
            string location = assembly.Location;
            if (string.IsNullOrEmpty(location) || !File.Exists(location))
            {
                throw new InvalidOperationException("[LiveLink] Cannot hash discovered assembly '" + name.Name +
                    "' because its on-disk content is unavailable: " + location);
            }
            return new LiveLinkToolManifestAssembly
            {
                Name = name.Name,
                Version = name.Version != null ? name.Version.ToString() : string.Empty,
                Mvid = assembly.ManifestModule.ModuleVersionId.ToString("D"),
                Sha256 = LiveLinkToolGenerationManifest.ComputeFileSha256(location)
            };
        }

        private static LiveLinkToolManifestSkip CreateInspectionSkip(string assemblyName, Exception exception)
        {
            string detail = exception is ReflectionTypeLoadException
                ? string.Join("; ", ((ReflectionTypeLoadException)exception).LoaderExceptions
                    .Where(error => error != null).Select(error => error.Message).Distinct(StringComparer.Ordinal).ToArray())
                : exception.Message;
            return new LiveLinkToolManifestSkip
            {
                Id = "assembly:" + assemblyName,
                Kind = "discovery-error",
                Reason = "Assembly inspection was incomplete: " + detail
            };
        }

        private static LiveLinkToolManifestMethod CreateMethodRecord(MethodInfo method, LiveLinkToolAttribute attribute)
        {
            return new LiveLinkToolManifestMethod
            {
                Id = GetMethodId(method),
                ToolName = attribute.Name != null ? attribute.Name.Trim() : string.Empty,
                AssemblyName = method.DeclaringType.Assembly.GetName().Name,
                TypeName = method.DeclaringType.FullName,
                MethodName = method.Name,
                Signature = GetMethodSignature(method)
            };
        }

        private static string CreateMethodId(GeneratedTool tool)
        {
            return GetMethodId(tool.Method);
        }

        private static string GetMethodId(MethodInfo method)
        {
            return method.DeclaringType.Assembly.GetName().Name + ":" + GetMethodSignature(method);
        }

        private static string GetMethodSignature(MethodInfo method)
        {
            return method.DeclaringType.FullName + "." + method.Name + "(" +
                string.Join(",", method.GetParameters().Select(parameter => GetTypeReference(parameter.ParameterType)).ToArray()) +
                "):" + GetTypeReference(method.ReturnType);
        }

        private static bool TryCreateGeneratedTool(
            MethodInfo method,
            LiveLinkToolAttribute attribute,
            HashSet<string> referenceableAssemblies,
            out GeneratedTool generatedTool,
            out string unsupportedReason)
        {
            generatedTool = null;
            unsupportedReason = null;

            string toolName = attribute.Name != null ? attribute.Name.Trim() : string.Empty;
            if (string.IsNullOrEmpty(toolName))
            {
                unsupportedReason = "the tool name is empty";
                return false;
            }

            if (!method.IsStatic)
            {
                unsupportedReason = "instance methods are not supported; dynamic tools must be static";
                return false;
            }

            if (!method.IsPublic)
            {
                unsupportedReason = "the method is not public; generated source cannot call private/internal methods";
                return false;
            }

            if (method.IsGenericMethodDefinition || method.ContainsGenericParameters)
            {
                unsupportedReason = "open or generic methods are not supported";
                return false;
            }

            Type declaringType = method.DeclaringType;
            if (declaringType == null || declaringType.ContainsGenericParameters ||
                !IsPubliclyAccessible(declaringType))
            {
                unsupportedReason = "the declaring type (or one of its containing types) is not publicly accessible";
                return false;
            }

            string assemblyName = declaringType.Assembly.GetName().Name;
            if (referenceableAssemblies == null || !referenceableAssemblies.Contains(assemblyName))
            {
                unsupportedReason = "assembly '" + assemblyName +
                    "' is not referenced by the generated Assembly-CSharp source; add an assembly reference or use the controlled fallback";
                return false;
            }

            if (!IsSupportedExposedType(method.ReturnType, allowVoid: true))
            {
                unsupportedReason = "the return type is inaccessible, open-generic, by-ref, pointer, or byref-like";
                return false;
            }

            Type returnType = method.ReturnType;
            if (typeof(Task).IsAssignableFrom(returnType) && returnType != typeof(Task) &&
                (!returnType.IsGenericType || returnType.GetGenericTypeDefinition() != typeof(Task<>)))
            {
                unsupportedReason = "custom Task-derived return types are not supported; use Task or Task<T>";
                return false;
            }

            ParameterInfo[] reflectionParameters = method.GetParameters();
            var generatedParameters = new List<ParameterInfo>();
            var parameterNames = new List<string>();
            var defaultExpressions = new List<string>();
            var uniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int parameterIndex = 0; parameterIndex < reflectionParameters.Length; parameterIndex++)
            {
                ParameterInfo parameter = reflectionParameters[parameterIndex];
                if (parameter.ParameterType.IsByRef || parameter.IsOut)
                {
                    unsupportedReason = "ref/out parameter '" + parameter.Name + "' is not supported";
                    return false;
                }

                if (!IsSupportedExposedType(parameter.ParameterType, allowVoid: false))
                {
                    unsupportedReason = "parameter '" + parameter.Name +
                        "' has an inaccessible, open-generic, pointer, or byref-like type";
                    return false;
                }

                LiveLinkToolParameterAttribute parameterAttribute =
                    parameter.GetCustomAttribute<LiveLinkToolParameterAttribute>(false);
                string parameterName = parameterAttribute != null &&
                    !string.IsNullOrWhiteSpace(parameterAttribute.Name)
                    ? parameterAttribute.Name.Trim()
                    : parameter.Name;
                if (string.IsNullOrWhiteSpace(parameterName))
                {
                    unsupportedReason = "parameter at position " + parameterIndex + " has an empty exposed name";
                    return false;
                }

                if (!uniqueNames.Add(parameterName))
                {
                    unsupportedReason = "duplicate exposed parameter name '" + parameterName + "'";
                    return false;
                }

                string defaultExpression;
                if (!TryGetDefaultValueExpression(parameter, out defaultExpression))
                {
                    unsupportedReason = "the default value for parameter '" + parameter.Name +
                        "' cannot be represented faithfully in generated C#";
                    return false;
                }

                generatedParameters.Add(parameter);
                parameterNames.Add(parameterName);
                defaultExpressions.Add(defaultExpression);
            }

            generatedTool = new GeneratedTool
            {
                DeclaringType = declaringType,
                Method = method,
                Attribute = attribute,
                Parameters = generatedParameters,
                ParameterNames = parameterNames,
                DefaultValueExpressions = defaultExpressions
            };
            return true;
        }

        private static bool IsSupportedExposedType(Type type, bool allowVoid)
        {
            if (type == typeof(void))
            {
                return allowVoid;
            }

            if (type == null || type.IsByRef || type.IsPointer || type.IsByRefLike ||
                type.ContainsGenericParameters || type == typeof(TypedReference) ||
                type == typeof(ArgIterator) || type == typeof(RuntimeArgumentHandle))
            {
                return false;
            }

            return IsPubliclyAccessible(type);
        }

        private static bool IsPubliclyAccessible(Type type)
        {
            if (type == null)
            {
                return false;
            }

            if (type.IsArray || type.HasElementType)
            {
                return IsPubliclyAccessible(type.GetElementType());
            }

            if (type.IsGenericType && !type.IsGenericTypeDefinition)
            {
                Type definition = type.GetGenericTypeDefinition();
                if (!IsPubliclyAccessible(definition))
                {
                    return false;
                }

                Type[] arguments = type.GetGenericArguments();
                for (int i = 0; i < arguments.Length; i++)
                {
                    if (!IsPubliclyAccessible(arguments[i]))
                    {
                        return false;
                    }
                }

                return true;
            }

            if (type.IsNested)
            {
                return type.IsNestedPublic && IsPubliclyAccessible(type.DeclaringType);
            }

            return type.IsPublic;
        }

        private static HashSet<string> GetReferenceableAssemblies()
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            result.Add("Assembly-CSharp");
            result.Add("LiveLink");

            try
            {
                CompilationAssembly[] compilationAssemblies =
                    CompilationPipeline.GetAssemblies(UnityEditor.Compilation.AssembliesType.Player);
                CompilationAssembly target = null;
                for (int i = 0; i < compilationAssemblies.Length; i++)
                {
                    if (string.Equals(compilationAssemblies[i].name, "Assembly-CSharp", StringComparison.Ordinal))
                    {
                        target = compilationAssemblies[i];
                        break;
                    }
                }

                if (target == null)
                {
                    Debug.LogWarning("[LiveLink] Could not resolve Assembly-CSharp compilation references. " +
                        "Direct generation is conservatively limited to Assembly-CSharp and LiveLink.");
                    return result;
                }

                result.Add(target.name);
                CompilationAssembly[] references = target.assemblyReferences;
                if (references != null)
                {
                    for (int i = 0; i < references.Length; i++)
                    {
                        string referenceName = references[i] != null ? references[i].name : null;
                        if (!string.IsNullOrEmpty(referenceName))
                        {
                            result.Add(referenceName);
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[LiveLink] Could not resolve generated-code assembly references: " +
                    exception.Message + ". Direct generation is conservatively limited to Assembly-CSharp and LiveLink.");
            }

            return result;
        }

        private static string EmitSource(List<GeneratedTool> tools, string contentHash)
        {
            var source = new StringBuilder();
            source.AppendLine("// <auto-generated />");
            source.AppendLine("// Generated by LiveLinkToolCodeGenerator. Do not edit; rebuild the tool cache instead.");
            source.AppendLine("using System;");
            source.AppendLine("using System.Collections.Generic;");
            source.AppendLine("using System.Threading;");
            source.AppendLine("using System.Threading.Tasks;");
            source.AppendLine("using Newtonsoft.Json.Linq;");
            source.AppendLine("using UnityEngine;");
            source.AppendLine("using UnityEngine.Scripting;");
            source.AppendLine();
            source.AppendLine("namespace LiveLink.Tools");
            source.AppendLine("{");
            source.AppendLine("    [Preserve]");
            source.Append("    public static class ").AppendLine(GeneratedClassName);
            source.AppendLine("    {");
            source.Append("        private const string GenerationContentSha256 = \"")
                .Append(contentHash).AppendLine("\";");
            source.Append("        private const int ExpectedToolCount = ")
                .Append(tools.Count.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
            source.AppendLine("        [Preserve]");
            source.AppendLine("        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]");
            source.AppendLine("        private static void RegisterGeneratedTools()");
            source.AppendLine("        {");
            source.AppendLine("            // Construct every descriptor before the single registration swap. A descriptor");
            source.AppendLine("            // failure leaves the previous registration untouched instead of exposing a partial set.");
            source.AppendLine("            List<LiveLinkToolDescriptor> descriptors = CreateDescriptors();");
            source.AppendLine("            if (descriptors.Count != ExpectedToolCount || GenerationContentSha256.Length != 64)");
            source.AppendLine("                throw new InvalidOperationException(\"Generated tool registration ABI/content validation failed.\");");
            source.Append("            LiveLinkGeneratedToolRegistration.Register(\"")
                .Append(RegistrationKey).AppendLine("\", descriptors);");
            source.AppendLine("        }");
            source.AppendLine();
            source.AppendLine("        private static List<LiveLinkToolDescriptor> CreateDescriptors()");
            source.AppendLine("        {");
            source.AppendLine("            return new List<LiveLinkToolDescriptor>");
            source.AppendLine("            {");
            for (int i = 0; i < tools.Count; i++)
            {
                source.Append("                CreateDescriptor_").Append(i.ToString("D4", CultureInfo.InvariantCulture));
                source.AppendLine(i == tools.Count - 1 ? "()" : "(),");
            }
            source.AppendLine("            };");
            source.AppendLine("        }");

            for (int i = 0; i < tools.Count; i++)
            {
                source.AppendLine();
                EmitDescriptor(source, tools[i], i);
                source.AppendLine();
                EmitDirectInvoker(source, tools[i], i);
            }

            source.AppendLine("    }");
            source.AppendLine("}");
            return source.ToString();
        }

        private static void EmitDescriptor(StringBuilder source, GeneratedTool tool, int index)
        {
            string suffix = index.ToString("D4", CultureInfo.InvariantCulture);
            LiveLinkToolAttribute attribute = tool.Attribute;
            source.Append("        private static LiveLinkToolDescriptor CreateDescriptor_")
                .Append(suffix).AppendLine("()");
            source.AppendLine("        {");
            source.AppendLine("            return new LiveLinkToolDescriptor");
            source.AppendLine("            {");
            source.Append("                Name = \"").Append(EscapeString(attribute.Name.Trim())).AppendLine("\",");
            source.Append("                Description = \"").Append(EscapeString(attribute.Description ?? string.Empty)).AppendLine("\",");
            source.Append("                Category = \"").Append(EscapeString(attribute.Category ?? string.Empty)).AppendLine("\",");
            source.Append("                Tags = ").Append(EmitStringList(attribute.Tags)).AppendLine(",");
            source.Append("                Visibility = (global::LiveLink.Tools.LiveLinkToolVisibility)")
                .Append(((int)attribute.Visibility).ToString(CultureInfo.InvariantCulture)).AppendLine(",");
            source.Append("                RequiresMainThread = ").Append(attribute.RequiresMainThread ? "true" : "false").AppendLine(",");
            source.Append("                IsMutation = ").Append(attribute.IsMutation ? "true" : "false").AppendLine(",");
            source.Append("                DeclaringType = typeof(").Append(GetTypeReference(tool.DeclaringType)).AppendLine("),");
            source.Append("                MethodName = \"").Append(EscapeString(tool.Method.Name)).AppendLine("\",");
            source.AppendLine("                Method = null,");
            source.AppendLine("                TargetInstance = null,");
            source.Append("                DirectInvoker = InvokeTool_").Append(suffix).AppendLine(",");
            source.Append("                InputSchema = JObject.Parse(\"")
                .Append(EscapeString(BuildInputSchema(tool).ToString(Newtonsoft.Json.Formatting.None)))
                .AppendLine("\"),");
            source.AppendLine("                Parameters = new List<LiveLinkToolParameterDescriptor>");
            source.AppendLine("                {");

            for (int parameterIndex = 0; parameterIndex < tool.Parameters.Count; parameterIndex++)
            {
                ParameterInfo parameter = tool.Parameters[parameterIndex];
                LiveLinkToolParameterAttribute parameterAttribute =
                    parameter.GetCustomAttribute<LiveLinkToolParameterAttribute>(false);
                bool required = LiveLinkToolParameterRules.ResolveRequired(
                    parameter, parameterAttribute != null && parameterAttribute.Required);
                string comma = parameterIndex == tool.Parameters.Count - 1 ? string.Empty : ",";
                source.AppendLine("                    new LiveLinkToolParameterDescriptor");
                source.AppendLine("                    {");
                source.Append("                        Name = \"").Append(EscapeString(tool.ParameterNames[parameterIndex])).AppendLine("\",");
                source.Append("                        Description = \"")
                    .Append(EscapeString(parameterAttribute != null ? parameterAttribute.Description ?? string.Empty : string.Empty))
                    .AppendLine("\",");
                source.Append("                        ParameterType = typeof(")
                    .Append(GetTypeReference(parameter.ParameterType)).AppendLine("),");
                source.Append("                        Required = ").Append(required ? "true" : "false").AppendLine(",");
                source.Append("                        HasDefaultValue = ").Append(parameter.HasDefaultValue ? "true" : "false").AppendLine(",");
                source.Append("                        DefaultValue = ");
                source.Append(parameter.HasDefaultValue
                    ? "(object)" + tool.DefaultValueExpressions[parameterIndex]
                    : "null").AppendLine(",");
                source.Append("                        Position = ")
                    .Append(parameterIndex.ToString(CultureInfo.InvariantCulture)).AppendLine();
                source.Append("                    }").AppendLine(comma);
            }

            source.AppendLine("                }");
            source.AppendLine("            };");
            source.AppendLine("        }");
        }

        private static void EmitDirectInvoker(StringBuilder source, GeneratedTool tool, int index)
        {
            string suffix = index.ToString("D4", CultureInfo.InvariantCulture);
            Type returnType = tool.Method.ReturnType;
            bool isTask = returnType == typeof(Task);
            bool isGenericTask = returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>);
            bool isValueTask = returnType == typeof(System.Threading.Tasks.ValueTask);
            bool isGenericValueTask = returnType.IsGenericType &&
                returnType.GetGenericTypeDefinition() == typeof(System.Threading.Tasks.ValueTask<>);
            bool isAsync = isTask || isGenericTask || isValueTask || isGenericValueTask;

            source.Append("        private static ");
            source.Append(isAsync ? "async " : string.Empty);
            source.Append("Task<object> InvokeTool_").Append(suffix)
                .AppendLine("(JObject arguments, CancellationToken cancellationToken)");
            source.AppendLine("        {");
            source.AppendLine("            cancellationToken.ThrowIfCancellationRequested();");

            for (int parameterIndex = 0; parameterIndex < tool.Parameters.Count; parameterIndex++)
            {
                ParameterInfo parameter = tool.Parameters[parameterIndex];
                LiveLinkToolParameterAttribute parameterAttribute =
                    parameter.GetCustomAttribute<LiveLinkToolParameterAttribute>(false);
                bool required = LiveLinkToolParameterRules.ResolveRequired(
                    parameter, parameterAttribute != null && parameterAttribute.Required);
                source.Append("            ").Append(GetTypeReference(parameter.ParameterType));
                source.Append(" argument").Append(parameterIndex.ToString(CultureInfo.InvariantCulture));
                source.Append(" = LiveLinkGeneratedToolRuntime.BindArgument<")
                    .Append(GetTypeReference(parameter.ParameterType)).AppendLine(">(");
                source.Append("                arguments, \"")
                    .Append(EscapeString(tool.ParameterNames[parameterIndex])).AppendLine("\",");
                source.Append("                ").Append(required ? "true" : "false").AppendLine(",");
                source.Append("                ").Append(parameter.HasDefaultValue ? "true" : "false").AppendLine(",");
                source.Append("                ").AppendLine(tool.DefaultValueExpressions[parameterIndex] + ");");
            }

            source.AppendLine("            cancellationToken.ThrowIfCancellationRequested();");
            var call = new StringBuilder();
            call.Append(GetTypeReference(tool.DeclaringType)).Append('.').Append(EscapeIdentifier(tool.Method.Name)).Append('(');
            for (int parameterIndex = 0; parameterIndex < tool.Parameters.Count; parameterIndex++)
            {
                if (parameterIndex > 0)
                {
                    call.Append(", ");
                }
                call.Append("argument").Append(parameterIndex.ToString(CultureInfo.InvariantCulture));
            }
            call.Append(')');

            if (isGenericTask || isGenericValueTask)
            {
                source.Append("            object result = await ").Append(call).AppendLine(".ConfigureAwait(true);");
                source.AppendLine("            cancellationToken.ThrowIfCancellationRequested();");
                source.AppendLine("            return result;");
            }
            else if (isTask || isValueTask)
            {
                source.Append("            await ").Append(call).AppendLine(".ConfigureAwait(true);");
                source.AppendLine("            cancellationToken.ThrowIfCancellationRequested();");
                source.AppendLine("            return null;");
            }
            else if (returnType == typeof(void))
            {
                source.Append("            ").Append(call).AppendLine(";");
                source.AppendLine("            cancellationToken.ThrowIfCancellationRequested();");
                source.AppendLine("            return Task.FromResult<object>(null);");
            }
            else
            {
                source.Append("            object result = (object)").Append(call).AppendLine(";");
                source.AppendLine("            cancellationToken.ThrowIfCancellationRequested();");
                source.AppendLine("            return Task.FromResult(result);");
            }

            source.AppendLine("        }");
        }

        private static JObject BuildInputSchema(GeneratedTool tool)
        {
            var properties = new JObject();
            var required = new JArray();
            for (int i = 0; i < tool.Parameters.Count; i++)
            {
                ParameterInfo parameter = tool.Parameters[i];
                LiveLinkToolParameterAttribute parameterAttribute =
                    parameter.GetCustomAttribute<LiveLinkToolParameterAttribute>(false);
                JObject schema = BuildTypeSchema(parameter.ParameterType);
                string description = parameterAttribute != null ? parameterAttribute.Description : null;
                if (!string.IsNullOrWhiteSpace(description))
                {
                    schema["description"] = description;
                }

                properties[tool.ParameterNames[i]] = schema;
                if (LiveLinkToolParameterRules.ResolveRequired(
                    parameter, parameterAttribute != null && parameterAttribute.Required))
                {
                    required.Add(tool.ParameterNames[i]);
                }
            }

            var result = new JObject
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

        private static JObject BuildTypeSchema(Type type)
        {
            Type nonNullable = Nullable.GetUnderlyingType(type) ?? type;
            if (nonNullable == typeof(string))
            {
                return new JObject { ["type"] = "string" };
            }
            if (nonNullable == typeof(int) || nonNullable == typeof(long) ||
                nonNullable == typeof(short) || nonNullable == typeof(byte))
            {
                return new JObject { ["type"] = "integer" };
            }
            if (nonNullable == typeof(float) || nonNullable == typeof(double) || nonNullable == typeof(decimal))
            {
                return new JObject { ["type"] = "number" };
            }
            if (nonNullable == typeof(bool))
            {
                return new JObject { ["type"] = "boolean" };
            }
            if (nonNullable.IsArray || (nonNullable.IsGenericType &&
                nonNullable.GetGenericTypeDefinition() == typeof(List<>)))
            {
                Type itemType = nonNullable.IsArray
                    ? nonNullable.GetElementType()
                    : nonNullable.GetGenericArguments()[0];
                return new JObject
                {
                    ["type"] = "array",
                    ["items"] = BuildTypeSchema(itemType)
                };
            }

            return new JObject { ["type"] = "object" };
        }

        private static bool TryGetDefaultValueExpression(ParameterInfo parameter, out string expression)
        {
            string parameterType = GetTypeReference(parameter.ParameterType);
            if (!parameter.HasDefaultValue)
            {
                expression = "default(" + parameterType + ")";
                return true;
            }

            object value = parameter.DefaultValue;
            if (value == null)
            {
                expression = "default(" + parameterType + ")";
                return true;
            }

            if (value == DBNull.Value || value == Missing.Value)
            {
                expression = null;
                return false;
            }

            if (parameter.ParameterType.IsEnum)
            {
                try
                {
                    Type underlyingType = Enum.GetUnderlyingType(parameter.ParameterType);
                    object underlyingValue = Convert.ChangeType(value, underlyingType, CultureInfo.InvariantCulture);
                    string numericExpression;
                    if (!TryGetPrimitiveLiteral(underlyingValue, out numericExpression))
                    {
                        expression = null;
                        return false;
                    }

                    expression = "(" + parameterType + ")(" + numericExpression + ")";
                    return true;
                }
                catch
                {
                    expression = null;
                    return false;
                }
            }

            if (value is DateTime)
            {
                DateTime dateTime = (DateTime)value;
                expression = "new global::System.DateTime(" +
                    dateTime.Ticks.ToString(CultureInfo.InvariantCulture) + "L, (global::System.DateTimeKind)" +
                    ((int)dateTime.Kind).ToString(CultureInfo.InvariantCulture) + ")";
                return true;
            }

            expression = null;
            return TryGetPrimitiveLiteral(value, out expression);
        }

        private static bool TryGetPrimitiveLiteral(object value, out string expression)
        {
            if (value is string)
            {
                expression = "\"" + EscapeString((string)value) + "\"";
                return true;
            }
            if (value is char)
            {
                expression = "'" + EscapeChar((char)value) + "'";
                return true;
            }
            if (value is bool)
            {
                expression = (bool)value ? "true" : "false";
                return true;
            }
            if (value is float)
            {
                float number = (float)value;
                if (float.IsNaN(number)) expression = "float.NaN";
                else if (float.IsPositiveInfinity(number)) expression = "float.PositiveInfinity";
                else if (float.IsNegativeInfinity(number)) expression = "float.NegativeInfinity";
                else expression = number.ToString("R", CultureInfo.InvariantCulture) + "f";
                return true;
            }
            if (value is double)
            {
                double number = (double)value;
                if (double.IsNaN(number)) expression = "double.NaN";
                else if (double.IsPositiveInfinity(number)) expression = "double.PositiveInfinity";
                else if (double.IsNegativeInfinity(number)) expression = "double.NegativeInfinity";
                else expression = number.ToString("R", CultureInfo.InvariantCulture) + "d";
                return true;
            }
            if (value is decimal)
            {
                expression = ((decimal)value).ToString(CultureInfo.InvariantCulture) + "m";
                return true;
            }
            if (value is long)
            {
                expression = ((long)value).ToString(CultureInfo.InvariantCulture) + "L";
                return true;
            }
            if (value is ulong)
            {
                expression = ((ulong)value).ToString(CultureInfo.InvariantCulture) + "UL";
                return true;
            }
            if (value is uint)
            {
                expression = ((uint)value).ToString(CultureInfo.InvariantCulture) + "U";
                return true;
            }
            if (value is byte || value is sbyte || value is short || value is ushort || value is int)
            {
                expression = Convert.ToString(value, CultureInfo.InvariantCulture);
                return true;
            }

            expression = null;
            return false;
        }

        private static string GetTypeReference(Type type)
        {
            if (type.IsArray)
            {
                string rank = new string(',', type.GetArrayRank() - 1);
                return GetTypeReference(type.GetElementType()) + "[" + rank + "]";
            }

            if (type.IsByRef || type.IsPointer)
            {
                return GetTypeReference(type.GetElementType()) + (type.IsPointer ? "*" : string.Empty);
            }

            if (type.IsGenericParameter)
            {
                return EscapeIdentifier(type.Name);
            }

            var segments = new List<Type>();
            Type current = type;
            while (current != null)
            {
                segments.Add(current);
                current = current.DeclaringType;
            }
            segments.Reverse();

            Type[] genericArguments = type.IsGenericType ? type.GetGenericArguments() : Type.EmptyTypes;
            int consumedArguments = 0;
            var result = new StringBuilder("global::");
            string namespaceName = segments[0].Namespace;
            if (!string.IsNullOrEmpty(namespaceName))
            {
                string[] namespaceParts = namespaceName.Split('.');
                for (int i = 0; i < namespaceParts.Length; i++)
                {
                    if (i > 0)
                    {
                        result.Append('.');
                    }
                    result.Append(EscapeIdentifier(namespaceParts[i]));
                }
                result.Append('.');
            }

            for (int segmentIndex = 0; segmentIndex < segments.Count; segmentIndex++)
            {
                if (segmentIndex > 0)
                {
                    result.Append('.');
                }

                string segmentName = segments[segmentIndex].Name;
                int arity = 0;
                int arityMarker = segmentName.IndexOf('`');
                if (arityMarker >= 0)
                {
                    int.TryParse(segmentName.Substring(arityMarker + 1), NumberStyles.None,
                        CultureInfo.InvariantCulture, out arity);
                    segmentName = segmentName.Substring(0, arityMarker);
                }

                result.Append(EscapeIdentifier(segmentName));
                if (arity > 0)
                {
                    result.Append('<');
                    for (int argumentIndex = 0; argumentIndex < arity; argumentIndex++)
                    {
                        if (argumentIndex > 0)
                        {
                            result.Append(", ");
                        }
                        result.Append(GetTypeReference(genericArguments[consumedArguments]));
                        consumedArguments++;
                    }
                    result.Append('>');
                }
            }

            return result.ToString();
        }

        private static string EscapeIdentifier(string identifier)
        {
            switch (identifier)
            {
                case "abstract": case "as": case "base": case "bool": case "break":
                case "byte": case "case": case "catch": case "char": case "checked":
                case "class": case "const": case "continue": case "decimal": case "default":
                case "delegate": case "do": case "double": case "else": case "enum":
                case "event": case "explicit": case "extern": case "false": case "finally":
                case "fixed": case "float": case "for": case "foreach": case "goto":
                case "if": case "implicit": case "in": case "int": case "interface":
                case "internal": case "is": case "lock": case "long": case "namespace":
                case "new": case "null": case "object": case "operator": case "out":
                case "override": case "params": case "private": case "protected": case "public":
                case "readonly": case "ref": case "return": case "sbyte": case "sealed":
                case "short": case "sizeof": case "stackalloc": case "static": case "string":
                case "struct": case "switch": case "this": case "throw": case "true":
                case "try": case "typeof": case "uint": case "ulong": case "unchecked":
                case "unsafe": case "ushort": case "using": case "virtual": case "void":
                case "volatile": case "while":
                    return "@" + identifier;
                default:
                    return identifier;
            }
        }

        private static string EmitStringList(string[] values)
        {
            if (values == null || values.Length == 0)
            {
                return "new List<string>()";
            }

            var result = new StringBuilder("new List<string> { ");
            bool wroteValue = false;
            for (int i = 0; i < values.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(values[i]))
                {
                    continue;
                }

                if (wroteValue)
                {
                    result.Append(", ");
                }
                result.Append('"').Append(EscapeString(values[i].Trim())).Append('"');
                wroteValue = true;
            }
            result.Append(" }");
            return result.ToString();
        }

        private static string EscapeString(string value)
        {
            if (value == null)
            {
                return string.Empty;
            }

            var escaped = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char character = value[i];
                switch (character)
                {
                    case '\\': escaped.Append("\\\\"); break;
                    case '"': escaped.Append("\\\""); break;
                    case '\r': escaped.Append("\\r"); break;
                    case '\n': escaped.Append("\\n"); break;
                    case '\t': escaped.Append("\\t"); break;
                    case '\0': escaped.Append("\\0"); break;
                    default:
                        if (character < 32 || character > 126)
                        {
                            escaped.Append("\\u").Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            escaped.Append(character);
                        }
                        break;
                }
            }
            return escaped.ToString();
        }

        private static string EscapeChar(char value)
        {
            switch (value)
            {
                case '\\': return "\\\\";
                case '\'': return "\\'";
                case '\r': return "\\r";
                case '\n': return "\\n";
                case '\t': return "\\t";
                case '\0': return "\\0";
                default:
                    return value < 32 || value > 126
                        ? "\\u" + ((int)value).ToString("X4", CultureInfo.InvariantCulture)
                        : value.ToString();
            }
        }

        private static int CompareGeneratedTools(GeneratedTool left, GeneratedTool right)
        {
            return string.CompareOrdinal(GetMethodId(left.Method), GetMethodId(right.Method));
        }

        private static bool IsAssemblyAllowed(Assembly assembly)
        {
            // Only file-backed compiled Player inputs participate. Reflection-only/memory test
            // assemblies cannot be emitted as Unity Player source dependencies.
            if (assembly == null || assembly.IsDynamic || string.IsNullOrEmpty(assembly.Location))
            {
                return false;
            }

            string assemblyName = assembly.GetName().Name;
            if (string.IsNullOrEmpty(assemblyName))
            {
                return false;
            }

            return !assemblyName.StartsWith("System", StringComparison.OrdinalIgnoreCase) &&
                !assemblyName.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) &&
                !assemblyName.StartsWith("mscorlib", StringComparison.OrdinalIgnoreCase) &&
                !assemblyName.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase) &&
                !assemblyName.StartsWith("Unity", StringComparison.OrdinalIgnoreCase) &&
                !assemblyName.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase) &&
                !assemblyName.StartsWith("UnityEditor", StringComparison.OrdinalIgnoreCase) &&
                !assemblyName.StartsWith("nunit", StringComparison.OrdinalIgnoreCase) &&
                !assemblyName.StartsWith("JetBrains", StringComparison.OrdinalIgnoreCase);
        }

        private static void WarnSkipped(MethodInfo method, string reason)
        {
            Debug.LogWarning("[LiveLink] Direct invocation generation skipped '" +
                GetMethodDisplayName(method) + "': " + reason +
                ". The established cache/reflection rules remain the controlled fallback in Editor/non-IL2CPP players; generated-only IL2CPP invocation cannot include this method.");
        }

        private static string GetMethodDisplayName(MethodInfo method)
        {
            return method.DeclaringType != null
                ? method.DeclaringType.FullName + "." + method.Name
                : method.Name;
        }
    }
}
