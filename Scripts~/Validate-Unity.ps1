param(
    [string]$UnityPath = "C:\Program Files\Unity\Hub\Editor\6000.2.14f1\Editor\Unity.exe",
    [string]$ProjectPath = "$env:LOCALAPPDATA\Temp\opencode\aiia-unity-validation",
    # Optional validation-only recovery of an official UPM package outside a corrupt project cache.
    [string]$NewtonsoftPackagePath = "",
    [switch]$RunEditModeTests,
    [switch]$BuildWindows,
    [switch]$BuildAndroidIl2cpp,
    [switch]$RunPlayModeTests,
    [switch]$RunHelloAgentSamplePlay
)

$ErrorActionPreference = "Stop"
$ExpectedUnityVersion = "6000.2.14f1"
$UnityPath = [IO.Path]::GetFullPath($UnityPath)
$ProjectPath = [IO.Path]::GetFullPath($ProjectPath)
$PackagePath = [IO.Path]::GetFullPath("$PSScriptRoot\..")
$LogPath = Join-Path $ProjectPath "import.log"
$GenerateLogPath = Join-Path $ProjectPath "generate.log"
$TestLogPath = Join-Path $ProjectPath "editmode.log"
$BuildLogPath = Join-Path $ProjectPath "build-windows-mono.log"
$PlayerSmokeLog = Join-Path $ProjectPath "player-smoke.log"
$TestResults = Join-Path $ProjectPath "editmode-results.xml"
$ImportStatus = Join-Path $ProjectPath "import-status.json"
$BuildStatus = Join-Path $ProjectPath "build-windows-mono-status.json"
$AllLogs = @($LogPath, $GenerateLogPath, $TestLogPath, $BuildLogPath, $PlayerSmokeLog)

function Assert-LicenseUsable {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $text = Get-Content -LiteralPath $Path -Raw -ErrorAction SilentlyContinue
    $licenseFailures = @(
        "No valid Unity.*license", "No Unity license", "Failed to activate", "License activation failed",
        "LICENSE SYSTEM .*?(failed|error)", "Couldn.t verify.*license", "license.*expired",
        "LICENSE SYSTEM .*?cannot", "Unity licensing client.*?(failed|error)"
    )
    foreach ($pattern in $licenseFailures) {
        if ($text -match $pattern) { throw "INFRA_FAILURE: Unity license/activation failure detected in $Path (pattern: $pattern)" }
    }
}

function Start-UnityProcess {
    param([string]$Log, [string[]]$Arguments)
    Assert-LicenseUsable -Path $Log
    $startInfo = [Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $UnityPath
    $startInfo.UseShellExecute = $false
    foreach ($argument in @($Arguments) + @("-logFile", $Log)) {
        $startInfo.ArgumentList.Add([string]$argument)
    }
    $process = [Diagnostics.Process]::Start($startInfo)
    if ($null -eq $process) { throw "INFRA_FAILURE: Could not start Unity: $UnityPath" }
    try { $process.WaitForExit(); $exitCode = $process.ExitCode }
    finally { $process.Dispose() }
    Assert-LicenseUsable -Path $Log
    if (Test-Path -LiteralPath $Log) { Get-Content -LiteralPath $Log -Tail 120 | Out-Host }
    return $exitCode
}

function Invoke-Unity {
    param(
        [string]$Log,
        [string[]]$Arguments,
        [string]$FailureLabel
    )
    $exitCode = Start-UnityProcess -Log $Log -Arguments $Arguments
    if ($exitCode -ne 0) { throw "$FailureLabel failed with exit code $exitCode. See $Log" }
}

try {
    if (-not (Test-Path -LiteralPath $UnityPath)) {
        throw "INFRA_FAILURE: Unity executable not found: $UnityPath"
    }
    $unityDirectory = Split-Path -Parent (Split-Path -Parent $UnityPath)
    $actualEditorVersion = Split-Path -Leaf $unityDirectory
    if ($actualEditorVersion -ne $ExpectedUnityVersion) {
        throw "INFRA_FAILURE: This evidence gate requires Unity $ExpectedUnityVersion, but path selects ${actualEditorVersion}: $UnityPath"
    }

    New-Item -ItemType Directory -Force -Path (Join-Path $ProjectPath "Packages") | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $ProjectPath "ProjectSettings") | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $ProjectPath "Assets\Editor") | Out-Null
    @($TestResults, $ImportStatus, $BuildStatus) + $AllLogs | ForEach-Object {
        Remove-Item -LiteralPath $_ -Force -ErrorAction SilentlyContinue
    }
    Set-Content -LiteralPath (Join-Path $ProjectPath "ProjectSettings\ProjectVersion.txt") -NoNewline -Encoding ASCII `
        -Value "m_EditorVersion: $ExpectedUnityVersion`n"

    $dependencies = @{
        "com.livelink.core" = "file:" + $PackagePath.Replace('\', '/')
        "com.unity.test-framework" = "1.4.5"
        "com.unity.modules.androidjni" = "1.0.0"
    }
    if (-not [string]::IsNullOrWhiteSpace($NewtonsoftPackagePath)) {
        $NewtonsoftPackagePath = [IO.Path]::GetFullPath($NewtonsoftPackagePath)
        $newtonsoftManifestPath = Join-Path $NewtonsoftPackagePath "package.json"
        $newtonsoftAssemblyPath = Join-Path $NewtonsoftPackagePath "Runtime\Newtonsoft.Json.dll"
        if (-not (Test-Path -LiteralPath $newtonsoftManifestPath) -or -not (Test-Path -LiteralPath $newtonsoftAssemblyPath)) {
            throw "INFRA_FAILURE: Validation-only Newtonsoft package has no package.json or runtime DLL: $NewtonsoftPackagePath"
        }
        $newtonsoftPackage = Get-Content -LiteralPath $newtonsoftManifestPath -Raw | ConvertFrom-Json
        if ($newtonsoftPackage.name -ne "com.unity.nuget.newtonsoft-json" -or $newtonsoftPackage.version -ne "3.2.1") {
            throw "Validation-only dependency must be the selected official com.unity.nuget.newtonsoft-json 3.2.1 package."
        }
        $dependencies["com.unity.nuget.newtonsoft-json"] = "file:" + $NewtonsoftPackagePath.Replace('\', '/')
    }
    $manifest = @{
        dependencies = $dependencies
        testables = @("com.livelink.core")
    } | ConvertTo-Json -Depth 5
    Set-Content -LiteralPath (Join-Path $ProjectPath "Packages\manifest.json") -Value $manifest -Encoding UTF8

    $entryPoint = @'
using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.PackageManager.UI;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class AIIAValidationEntryPoint
{
    public static void CompileSmoke()
    {
        if (Application.unityVersion != "6000.2.14f1")
            throw new InvalidOperationException("Unexpected Unity runtime version: " + Application.unityVersion);
        File.WriteAllText("import-status.json", "{\"status\":\"IMPORT_COMPILE_ONLY\",\"unityVersion\":\"" +
            Application.unityVersion + "\",\"playerBuildValidated\":false,\"il2cppValidated\":false,\"deviceRunValidated\":false}");
        Debug.Log("AIIA_VALIDATION: Unity 6000.2.14f1 package import and C# compilation succeeded; this is not a Player/IL2CPP claim.");
    }

    public static void GenerateSmoke()
    {
        LiveLink.Editor.Tools.LiveLinkToolCacheBuilder.RebuildCache();
        string source = "Assets/LiveLink/Generated/LiveLinkGeneratedTools.g.cs";
        string manifest = "Assets/LiveLink/Generated/LiveLinkGeneratedTools.manifest.json";
        if (!File.Exists(source) || !File.Exists(manifest))
            throw new InvalidOperationException("Generated source or manifest is absent after RebuildCache.");
        Debug.Log("AIIA_VALIDATION: generated source and manifest were written; Unity compilation follows on the next domain reload.");
    }

    public static void BuildWindowsMono()
    {
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var capabilityHost = new GameObject("AIIA Player Capability Smoke");
        capabilityHost.AddComponent<LiveLink.LiveLinkManager>();
        capabilityHost.AddComponent<AIIAPlayerCapabilitySmoke>();
        EditorSceneManager.SaveScene(scene, "Assets/AIIAValidation.unity");
        BuildPlayerOptions options = new BuildPlayerOptions
        {
            scenes = new[] { "Assets/AIIAValidation.unity" },
            locationPathName = "Build/Validation/WindowsMono/AIIAValidation.exe",
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        };
        BuildReport report = BuildPipeline.BuildPlayer(options);
        if (report.summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException("Windows Mono Player build failed: " + report.summary.result);
        File.WriteAllText("build-windows-mono-status.json", "{\"status\":\"PLAYER_BUILD_ONLY\",\"target\":\"StandaloneWindows64\",\"backend\":\"Mono2x\",\"result\":\"" +
            report.summary.result + "\",\"il2cppValidated\":false,\"deviceRunValidated\":false}");
        Debug.Log("AIIA_VALIDATION: Windows Mono Player build succeeded; IL2CPP and device execution were not validated.");
    }

    public static void BuildAndroidIl2cpp()
    {
        if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android))
            throw new InvalidOperationException("Android build target is not supported by this Unity installation.");
        EditorUserBuildSettings.SwitchActiveBuildTarget(NamedBuildTarget.Android, BuildTarget.Android);
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        EditorUserBuildSettings.buildAppBundle = false;
        PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "com.livelink.aiia.validation");
        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var capabilityHost = new GameObject("AIIA Android IL2CPP Smoke");
        capabilityHost.AddComponent<LiveLink.LiveLinkManager>();
        capabilityHost.AddComponent<AIIAInstanceActionIl2cppInclude>();
        capabilityHost.AddComponent<AIIAAndroidAgentTurnSmoke>();
        EditorSceneManager.SaveScene(scene, "Assets/AIIAValidationAndroid.unity");
        BuildPlayerOptions options = new BuildPlayerOptions
        {
            scenes = new[] { "Assets/AIIAValidationAndroid.unity" },
            locationPathName = "Build/Validation/AndroidIl2cpp/AIIAValidation.apk",
            target = BuildTarget.Android,
            options = BuildOptions.None
        };
        BuildReport report = BuildPipeline.BuildPlayer(options);
        bool il2cpp = PlayerSettings.GetScriptingBackend(NamedBuildTarget.Android) == ScriptingImplementation.IL2CPP;
        File.WriteAllText("build-android-il2cpp-status.json",
            "{\"status\":\"" + report.summary.result + "\",\"target\":\"Android\",\"backend\":\"IL2CPP\",\"il2cpp\":" +
            (il2cpp ? "true" : "false") + ",\"agentTurnSmokeIncluded\":true,\"instanceActionCodeIncluded\":true,\"instanceActionRuntimeValidated\":false,\"deviceRunValidated\":false,\"questRunValidated\":false}");
        if (report.summary.result != BuildResult.Succeeded || !il2cpp)
            throw new InvalidOperationException("Android IL2CPP build failed: " + report.summary.result);
        Debug.Log("AIIA_VALIDATION: Android ARM64 IL2CPP APK build succeeded. Instance-action code was included. No device or Quest run was performed.");
    }

    public static void ImportHelloAgentSample()
    {
        string importPath = null;
        bool found = false;
        foreach (Sample sample in Sample.FindByPackage("com.livelink.core", "2.0.0"))
        {
            if (sample.displayName != "Hello Agent") continue;
            found = true;
            bool imported = sample.Import(Sample.ImportOptions.OverridePreviousImports);
            if (!imported && !sample.isImported)
                throw new InvalidOperationException("Package Manager did not import the Hello Agent sample.");
            importPath = sample.importPath;
            break;
        }
        if (!found || string.IsNullOrEmpty(importPath))
            throw new InvalidOperationException("Hello Agent sample was not found on com.livelink.core 2.0.0.");
        AssetDatabase.Refresh();
        string script = Path.Combine(importPath, "HelloAgentBootstrap.cs");
        if (!File.Exists(script))
            throw new InvalidOperationException("Imported Hello Agent is missing HelloAgentBootstrap.cs: " + script);
        File.WriteAllText("hello-agent-import-status.json",
            "{\"status\":\"IMPORTED\",\"displayName\":\"Hello Agent\",\"importPath\":\"" +
            importPath.Replace("\\", "/") + "\",\"played\":false}");
        Debug.Log("AIIA_VALIDATION: Package Manager imported Hello Agent to " + importPath);
    }
}
'@
    Set-Content -LiteralPath (Join-Path $ProjectPath "Assets\Editor\AIIAValidationEntryPoint.cs") -Value $entryPoint -Encoding UTF8
    New-Item -ItemType Directory -Force -Path (Join-Path $ProjectPath "Assets\Scripts") | Out-Null
    foreach ($sampleName in @("SceneDesignCopilot", "MultiAgent")) {
        # These were copied by earlier revisions of this validation script. They are now
        # package runtime assemblies; remove only files this script generated itself.
        foreach ($fileName in @($sampleName + "Controller.cs", "LiveLink." + $sampleName + ".asmdef")) {
            Remove-Item -LiteralPath (Join-Path $ProjectPath ("Assets\Samples\" + $sampleName + "\" + $fileName)) -Force -ErrorAction SilentlyContinue
        }
    }
    $playerSmoke = @'
using System.Collections;
using System.Linq;
using AIIA.Core.Capabilities;
using LiveLink;
using LiveLink.Tools;
using UnityEngine;

public sealed class AIIAPlayerCapabilitySmoke : MonoBehaviour
{
    private IEnumerator Start()
    {
        var manager = GetComponent<LiveLinkManager>();
        manager.EnsureInitialized();
        if (!LiveLinkGeneratedToolRegistration.GetRegisteredTools().Any(
            tool => tool.Name == "livelink_echo" && tool.DirectInvoker != null))
        {
            Debug.LogError("AIIA_PLAYER_SMOKE_FAIL: livelink_echo has no generated direct invoker.");
            Application.Quit(2);
            yield break;
        }
        var task = manager.Capabilities.InvokeAsync(new CapabilityRequest
        {
            Id = "livelink_echo",
            ArgumentsJson = "{\"text\":\"player\",\"uppercase\":true}",
            Context = CapabilityCallContext.CreateInProcess(allowStateMutation: false, allowExternalSideEffects: false)
        }, default);
        while (!task.IsCompleted) yield return null;
        if (!task.Result.Success || !task.Result.OutputJson.Contains("PLAYER"))
        {
            Debug.LogError("AIIA_PLAYER_SMOKE_FAIL: " + task.Result.ErrorMessage + " / " + task.Result.OutputJson);
            Application.Quit(2);
            yield break;
        }
        Debug.Log("AIIA_PLAYER_SMOKE_PASS: generated capability invocation executed within the Windows Mono Player.");
        Application.Quit(0);
    }
}
'@
    Set-Content -LiteralPath (Join-Path $ProjectPath "Assets\Scripts\AIIAPlayerCapabilitySmoke.cs") -Value $playerSmoke -Encoding UTF8
    $instanceActionInclude = @'
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Actions;
using UnityEngine;

public sealed class AIIAInstanceActionIl2cppInclude : MonoBehaviour
{
    private void Awake()
    {
        var catalog = new InstanceActionCatalog();
        var runtime = new ActionRuntime();
        catalog.Register(Say("npc-a", "alpha"));
        catalog.Register(Say("npc-b", "beta"));
        _ = catalog.InvokeAsync(runtime, "npc-a__say", "{}", CancellationToken.None);
        _ = catalog.InvokeAsync(runtime, "npc-b__say", "{}", CancellationToken.None);
        Debug.Log("AIIA_INSTANCE_ACTION_IL2CPP_INCLUDED: npc-a__say npc-b__say");
    }

    private static InstanceActionRegistration Say(string instanceId, string voice)
    {
        return new InstanceActionRegistration
        {
            InstanceId = instanceId,
            ActionId = "say",
            Invoke = _ => Task.FromResult("{\"speaker\":\"" + instanceId + "\",\"voice\":\"" + voice + "\"}"),
            IsAlive = () => true
        };
    }
}
'@
    Set-Content -LiteralPath (Join-Path $ProjectPath "Assets\Scripts\AIIAInstanceActionIl2cppInclude.cs") -Value $instanceActionInclude -Encoding UTF8
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "AIIAAndroidAgentTurnSmoke.cs") -Destination (Join-Path $ProjectPath "Assets\Scripts")
    $runtimeAssembly = @{
        name = "AIIAValidation.Runtime"
        rootNamespace = ""
        references = @("LiveLink", "LiveLink.AgentRuntime", "AIIA.Core")
        includePlatforms = @()
        excludePlatforms = @()
        allowUnsafeCode = $false
        overrideReferences = $false
        precompiledReferences = @()
        autoReferenced = $true
        defineConstraints = @()
        versionDefines = @()
        noEngineReferences = $false
    } | ConvertTo-Json -Depth 5
    Set-Content -LiteralPath (Join-Path $ProjectPath "Assets\Scripts\AIIAValidation.Runtime.asmdef") -Value $runtimeAssembly -Encoding UTF8
    $validationAssembly = @{
        name = "AIIAValidation.Editor"
        rootNamespace = ""
        references = @("LiveLink", "AIIAValidation.Runtime", "LiveLink.Editor")
        includePlatforms = @("Editor")
        excludePlatforms = @()
        allowUnsafeCode = $false
        overrideReferences = $false
        precompiledReferences = @()
        autoReferenced = $false
        defineConstraints = @()
        versionDefines = @()
        noEngineReferences = $false
    } | ConvertTo-Json -Depth 5
    Set-Content -LiteralPath (Join-Path $ProjectPath "Assets\Editor\AIIAValidation.Editor.asmdef") -Value $validationAssembly -Encoding UTF8

    Invoke-Unity -Log $LogPath -FailureLabel "Unity import/compile" -Arguments @(
        "-batchmode", "-nographics", "-quit", "-buildTarget", "Win64", "-projectPath", $ProjectPath,
        "-executeMethod", "AIIAValidationEntryPoint.CompileSmoke")
    if (-not (Test-Path -LiteralPath $ImportStatus)) {
        throw "INFRA_FAILURE: Unity returned success without a fresh import status file: $ImportStatus"
    }
    $import = Get-Content -LiteralPath $ImportStatus -Raw | ConvertFrom-Json
    if ($import.status -ne "IMPORT_COMPILE_ONLY" -or $import.unityVersion -ne $ExpectedUnityVersion -or
        $import.playerBuildValidated -ne $false -or $import.il2cppValidated -ne $false) {
        throw "Import status is invalid or overclaims validation scope: $ImportStatus"
    }
    Write-Host "UNITY_GATE_PASS: Unity $ExpectedUnityVersion import/compile only (not Player/IL2CPP/device). $LogPath"

    if ($RunEditModeTests -or $BuildWindows) {
        Invoke-Unity -Log $GenerateLogPath -FailureLabel "Unity dynamic tool generation" -Arguments @(
            "-batchmode", "-nographics", "-quit", "-projectPath", $ProjectPath,
            "-executeMethod", "AIIAValidationEntryPoint.GenerateSmoke")
        $generateText = Get-Content -LiteralPath $GenerateLogPath -Raw
        if ($generateText -match "CACHE_FALLBACK_ONLY|Failed to generate direct|Failed to rebuild tool cache") {
            throw "Unity generation fell back or failed instead of validating generated artifacts. See $GenerateLogPath"
        }
        $generatedManifest = Join-Path $ProjectPath "Assets\LiveLink\Generated\LiveLinkGeneratedTools.manifest.json"
        if (-not (Test-Path -LiteralPath $generatedManifest)) {
            throw "INFRA_FAILURE: Generation produced no fresh manifest: $generatedManifest"
        }
        $generated = Get-Content -LiteralPath $generatedManifest -Raw | ConvertFrom-Json
        if ($generated.schema -ne "livelink.tool-generation-manifest/v1" -or [int]$generated.abiVersion -ne 1 -or
            @($generated.expected).Count -le 0 -or @($generated.generated).Count -ne @($generated.expected).Count) {
            throw "Generated manifest is invalid, incomplete, or contains no expected tools: $generatedManifest"
        }
    }

    if ($RunEditModeTests) {
        # No -quit during runTests: test-runner owns process termination and result flushing.
        $testExitCode = Start-UnityProcess -Log $TestLogPath -Arguments @(
            "-batchmode", "-nographics", "-projectPath", $ProjectPath,
            "-runTests", "-testPlatform", "EditMode", "-testResults", $TestResults)
        if (-not (Test-Path -LiteralPath $TestResults)) {
            throw "INFRA_FAILURE: Required fresh EditMode result XML is missing after exit ${testExitCode}: $TestResults"
        }
        [xml]$document = Get-Content -LiteralPath $TestResults -Raw
        $run = $document.SelectSingleNode("/test-run")
        if ($null -eq $run) { throw "INFRA_FAILURE: NUnit result XML has no /test-run root: $TestResults" }
        $total = [int]$run.GetAttribute("total")
        $failed = [int]$run.GetAttribute("failed")
        if ($total -le 0) { throw "INFRA_FAILURE: Unity discovered/executed zero EditMode tests: $TestResults" }
        if ($testExitCode -ne 0 -or $failed -ne 0) {
            throw "Unity EditMode tests failed (exit=$testExitCode, failed=$failed, total=$total): $TestResults"
        }
        Write-Host "UNITY_GATE_PASS: $total EditMode tests, $failed failures. $TestResults"
    }

    if ($RunPlayModeTests) {
        $playLog = Join-Path $ProjectPath "playmode.log"
        $playResults = Join-Path $ProjectPath "playmode-results.xml"
        Remove-Item -LiteralPath $playLog, $playResults -Force -ErrorAction SilentlyContinue
        $playExit = Start-UnityProcess -Log $playLog -Arguments @(
            "-batchmode", "-nographics", "-projectPath", $ProjectPath,
            "-runTests", "-testPlatform", "PlayMode", "-testResults", $playResults,
            "-testFilter", "LiveLink.PlayMode.Tests")
        if (-not (Test-Path -LiteralPath $playResults)) {
            throw "INFRA_FAILURE: PlayMode result XML is missing after exit ${playExit}: $playResults"
        }
        [xml]$playDocument = Get-Content -LiteralPath $playResults -Raw
        $playRun = $playDocument.SelectSingleNode("/test-run")
        if ($null -eq $playRun) { throw "INFRA_FAILURE: PlayMode XML has no /test-run root: $playResults" }
        $playTotal = [int]$playRun.GetAttribute("total")
        $playPassed = [int]$playRun.GetAttribute("passed")
        $playFailed = [int]$playRun.GetAttribute("failed")
        if ($playTotal -le 0) { throw "INFRA_FAILURE: Unity discovered zero PlayMode tests: $playResults" }
        if ($playExit -ne 0 -or $playFailed -ne 0 -or $playPassed -ne $playTotal -or $playRun.GetAttribute("result") -ne "Passed") {
            throw "Unity PlayMode tests did not all pass (exit=$playExit, passed=$playPassed, failed=$playFailed, total=$playTotal): $playResults"
        }
        Write-Host "UNITY_GATE_PASS: $playTotal PlayMode tests, $playFailed failures. $playResults"
    }

    if ($RunHelloAgentSamplePlay) {
        $helloAgentClock = [Diagnostics.Stopwatch]::StartNew()
        $sampleImportLog = Join-Path $ProjectPath "hello-agent-import.log"
        $sampleImportStatus = Join-Path $ProjectPath "hello-agent-import-status.json"
        Remove-Item -LiteralPath $sampleImportLog, $sampleImportStatus -Force -ErrorAction SilentlyContinue
        Invoke-Unity -Log $sampleImportLog -FailureLabel "Hello Agent sample import" -Arguments @(
            "-batchmode", "-nographics", "-quit", "-projectPath", $ProjectPath,
            "-executeMethod", "AIIAValidationEntryPoint.ImportHelloAgentSample")
        if (-not (Test-Path -LiteralPath $sampleImportStatus)) {
            throw "INFRA_FAILURE: Hello Agent import returned without a status file: $sampleImportStatus"
        }
        $sampleImport = Get-Content -LiteralPath $sampleImportStatus -Raw | ConvertFrom-Json
        if ($sampleImport.status -ne "IMPORTED" -or $sampleImport.played -ne $false) {
            throw "Hello Agent import status is invalid: $sampleImportStatus"
        }
        $importPath = [string]$sampleImport.importPath
        if (-not [IO.Path]::IsPathRooted($importPath)) {
            $importPath = Join-Path $ProjectPath ($importPath -replace '/', '\')
        }
        $importedBootstrap = Join-Path $importPath "HelloAgentBootstrap.cs"
        if (-not (Test-Path -LiteralPath $importedBootstrap)) {
            throw "INFRA_FAILURE: Package Manager import path has no HelloAgentBootstrap.cs: $importedBootstrap"
        }
        $samplePlayDir = Join-Path $ProjectPath "Assets\HelloAgentPlayTests"
        New-Item -ItemType Directory -Force -Path $samplePlayDir | Out-Null
        @'
{
  "name": "AIIAValidation.HelloAgentPlayTests",
  "references": [
    "LiveLink",
    "LiveLink.AgentRuntime",
    "AIIA.Core",
    "LiveLink.HelloAgent.Sample",
    "UnityEngine.TestRunner",
    "UnityEditor.TestRunner"
  ],
  "includePlatforms": [],
  "excludePlatforms": [],
  "allowUnsafeCode": false,
  "overrideReferences": false,
  "precompiledReferences": [],
  "autoReferenced": false,
  "defineConstraints": [ "UNITY_INCLUDE_TESTS" ],
  "versionDefines": [],
  "noEngineReferences": false
}
'@ | Set-Content -LiteralPath (Join-Path $samplePlayDir "AIIAValidation.HelloAgentPlayTests.asmdef") -Encoding UTF8
        @'
using System.Collections;
using System.Threading;
using AIIA.Core.Agent;
using LiveLink.Agent;
using LiveLink.Samples;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

public sealed class HelloAgentSamplePlayTests
{
    [UnityTest]
    public IEnumerator ImportedSample_PlayReturnsScriptedSceneDescription()
    {
        var host = new GameObject("Hello Agent");
        host.SetActive(false);
        host.AddComponent<LiveLink.LiveLinkManager>();
        var runtime = host.AddComponent<EmbeddedAgentRuntime>();
        host.AddComponent<AgentChatPanel>();
        host.AddComponent<HelloAgentBootstrap>();
        host.SetActive(true);

        IAgentRuntime agent = runtime;
        var task = agent.RunAsync(new AgentRequest
        {
            Message = "describe the scene"
        }, CancellationToken.None);
        float deadline = Time.realtimeSinceStartup + 5f;
        while (!task.IsCompleted && Time.realtimeSinceStartup < deadline)
            yield return null;

        Assert.IsTrue(task.IsCompleted, "Imported Hello Agent turn did not finish.");
        Assert.IsNull(task.Exception);
        Assert.IsTrue(task.Result.Success, task.Result.Error);
        Assert.AreEqual("The scene has a ground plane and a camera.", task.Result.Text);
        Object.Destroy(host);
    }
}
'@ | Set-Content -LiteralPath (Join-Path $samplePlayDir "HelloAgentSamplePlayTests.cs") -Encoding UTF8
        $samplePlayLog = Join-Path $ProjectPath "hello-agent-play.log"
        $samplePlayResults = Join-Path $ProjectPath "hello-agent-play-results.xml"
        Remove-Item -LiteralPath $samplePlayLog, $samplePlayResults -Force -ErrorAction SilentlyContinue
        $samplePlayExit = Start-UnityProcess -Log $samplePlayLog -Arguments @(
            "-batchmode", "-nographics", "-projectPath", $ProjectPath,
            "-runTests", "-testPlatform", "PlayMode", "-testResults", $samplePlayResults,
            "-testFilter", "HelloAgentSamplePlayTests")
        if (-not (Test-Path -LiteralPath $samplePlayResults)) {
            throw "INFRA_FAILURE: Hello Agent PlayMode XML is missing after exit ${samplePlayExit}: $samplePlayResults"
        }
        [xml]$samplePlayDocument = Get-Content -LiteralPath $samplePlayResults -Raw
        $samplePlayRun = $samplePlayDocument.SelectSingleNode("/test-run")
        if ($null -eq $samplePlayRun) { throw "INFRA_FAILURE: Hello Agent PlayMode XML has no /test-run root: $samplePlayResults" }
        $samplePlayTotal = [int]$samplePlayRun.GetAttribute("total")
        $samplePlayFailed = [int]$samplePlayRun.GetAttribute("failed")
        if ($samplePlayTotal -le 0) { throw "INFRA_FAILURE: Unity discovered zero imported Hello Agent PlayMode tests: $samplePlayResults" }
        if ($samplePlayExit -ne 0 -or $samplePlayFailed -ne 0) {
            throw "Imported Hello Agent PlayMode failed (exit=$samplePlayExit, failed=$samplePlayFailed, total=$samplePlayTotal): $samplePlayResults"
        }
        $helloAgentClock.Stop()
        $helloAgentSeconds = [int]$helloAgentClock.Elapsed.TotalSeconds
        if ($helloAgentSeconds -ge 600) {
            throw "HelloAgent path exceeded 10 minutes: $helloAgentSeconds seconds. $samplePlayResults"
        }
        Write-Host "UNITY_GATE_PASS: imported Hello Agent PlayMode, $samplePlayTotal tests, $samplePlayFailed failures, elapsed ${helloAgentSeconds}s (under 600s). $samplePlayResults"
    }

    if ($BuildWindows) {
        Invoke-Unity -Log $BuildLogPath -FailureLabel "Windows Mono Player build" -Arguments @(
            "-batchmode", "-nographics", "-quit", "-projectPath", $ProjectPath,
            "-executeMethod", "AIIAValidationEntryPoint.BuildWindowsMono")
        if (-not (Test-Path -LiteralPath $BuildStatus)) {
            throw "INFRA_FAILURE: Unity returned success without a fresh Player status file: $BuildStatus"
        }
        $build = Get-Content -LiteralPath $BuildStatus -Raw | ConvertFrom-Json
        if ($build.result -ne "Succeeded" -or $build.backend -ne "Mono2x" -or $build.il2cppValidated -ne $false) {
            throw "Player build report is invalid or overclaims validation scope: $BuildStatus"
        }
        Write-Host "UNITY_GATE_PASS: Windows Mono Player build succeeded; IL2CPP and device execution remain external. $BuildStatus"

        $playerExe = Join-Path $ProjectPath "Build/Validation/WindowsMono/AIIAValidation.exe"
        if (-not (Test-Path -LiteralPath $playerExe)) {
            throw "INFRA_FAILURE: Built Player executable is missing for the runtime smoke: $playerExe"
        }
        $playerStart = [Diagnostics.ProcessStartInfo]::new()
        $playerStart.FileName = $playerExe
        $playerStart.WorkingDirectory = Split-Path -Parent $playerExe
        $playerStart.UseShellExecute = $false
        foreach ($argument in @("-batchmode", "-nographics", "-logFile", $PlayerSmokeLog)) {
            $playerStart.ArgumentList.Add([string]$argument)
        }
        $player = [Diagnostics.Process]::Start($playerStart)
        if (-not $player.WaitForExit(120000)) {
            $player.Kill()
            $player.Dispose()
            throw "INFRA_FAILURE: Windows Mono Player smoke timed out. See $PlayerSmokeLog"
        }
        $playerExitCode = $player.ExitCode
        $player.Dispose()
        if (-not (Test-Path -LiteralPath $PlayerSmokeLog)) {
            throw "INFRA_FAILURE: Windows Mono Player produced no runtime log: $PlayerSmokeLog"
        }
        $playerText = Get-Content -LiteralPath $PlayerSmokeLog -Raw
        if ($playerExitCode -ne 0 -or $playerText -notmatch "AIIA_PLAYER_SMOKE_PASS" -or
            $playerText -match "AIIA_PLAYER_SMOKE_FAIL|Native Crash Reporting|Unhandled Exception") {
            Get-Content -LiteralPath $PlayerSmokeLog -Tail 120 | Out-Host
            throw "Windows Mono Player smoke failed (exit=$playerExitCode). See $PlayerSmokeLog"
        }
        Write-Host "UNITY_GATE_PASS: Windows Mono Player startup and real livelink_echo capability invocation passed. $PlayerSmokeLog"
    }

    if ($BuildAndroidIl2cpp) {
        $androidLog = Join-Path $ProjectPath "build-android-il2cpp.log"
        $androidStatus = Join-Path $ProjectPath "build-android-il2cpp-status.json"
        Remove-Item -LiteralPath $androidLog, $androidStatus -Force -ErrorAction SilentlyContinue
        Invoke-Unity -Log $androidLog -FailureLabel "Android IL2CPP build" -Arguments @(
            "-batchmode", "-nographics", "-quit", "-projectPath", $ProjectPath,
            "-executeMethod", "AIIAValidationEntryPoint.BuildAndroidIl2cpp")
        if (-not (Test-Path -LiteralPath $androidStatus)) {
            throw "INFRA_FAILURE: Android IL2CPP build returned without a status file: $androidStatus"
        }
        $android = Get-Content -LiteralPath $androidStatus -Raw | ConvertFrom-Json
        if ($android.status -ne "Succeeded" -or $android.il2cpp -ne $true -or $android.agentTurnSmokeIncluded -ne $true -or
            $android.deviceRunValidated -ne $false -or $android.questRunValidated -ne $false -or $android.instanceActionRuntimeValidated -ne $false) {
            throw "Android IL2CPP status is invalid or overclaims a device run: $androidStatus"
        }
        Write-Host "UNITY_GATE_PASS: Android ARM64 IL2CPP APK build succeeded. No Quest/device run. $androidStatus"
    }
}
catch {
    [Console]::Error.WriteLine("UNITY_GATE_BLOCKED: $($_.Exception.Message)")
    throw
}
