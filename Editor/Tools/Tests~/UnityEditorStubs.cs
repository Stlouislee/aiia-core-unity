using System;
using System.Collections.Generic;
using UnityEditor.Build;

namespace UnityEngine
{
    public static class Debug
    {
        public static void Log(object message) { }
        public static void LogWarning(object message) { }
        public static void LogError(object message) { }
    }

    public static class Application
    {
        public static string unityVersion => "6000.2.14f1-test";
    }

    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { }
    }

    public enum RuntimeInitializeLoadType
    {
        BeforeSceneLoad,
        SubsystemRegistration
    }
}

namespace UnityEngine.Scripting
{
    public sealed class PreserveAttribute : Attribute { }
}

namespace UnityEditor
{
    public enum BuildTargetGroup { Standalone }
    public enum BuildTarget { StandaloneWindows64 }
    public enum ScriptingImplementation { Mono2x, IL2CPP }

    public static class EditorUserBuildSettings
    {
        public static BuildTarget activeBuildTarget => BuildTarget.StandaloneWindows64;
        public static BuildTargetGroup activeBuildTargetGroup => BuildTargetGroup.Standalone;
    }

    public static class BuildPipeline
    {
        public static BuildTargetGroup GetBuildTargetGroup(BuildTarget target) => BuildTargetGroup.Standalone;
    }

    public static class PlayerSettings
    {
        public static string GetScriptingDefineSymbols(NamedBuildTarget target) => string.Empty;
        public static ScriptingImplementation GetScriptingBackend(NamedBuildTarget target) => ScriptingImplementation.Mono2x;
    }

    public enum ImportAssetOptions { ForceSynchronousImport }

    public static class AssetDatabase
    {
        public static bool DeleteAsset(string path) => true;
        public static void Refresh(ImportAssetOptions options) { }
    }
}

namespace UnityEditor.Build
{
    public struct NamedBuildTarget
    {
        public static NamedBuildTarget FromBuildTargetGroup(BuildTargetGroup group) => new NamedBuildTarget();
    }
}

namespace UnityEditor.Compilation
{
    public enum AssembliesType { Player }

    public sealed class Assembly
    {
        public string name;
        public Assembly[] assemblyReferences = Array.Empty<Assembly>();
    }

    public static class CompilationPipeline
    {
        public static Assembly[] GetAssemblies(AssembliesType assembliesType)
        {
            return new[]
            {
                new Assembly
                {
                    name = "Assembly-CSharp",
                    assemblyReferences = new[] { new Assembly { name = "LiveLink.ToolGeneration.Tests" } }
                }
            };
        }
    }
}
