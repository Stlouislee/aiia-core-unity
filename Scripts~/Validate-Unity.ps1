param(
    [string]$UnityPath = "C:\Program Files\Unity\Hub\Editor\6000.2.14f1\Editor\Unity.exe",
    [string]$ProjectPath = "$env:LOCALAPPDATA\Temp\opencode\aiia-unity-validation",
    [switch]$RunEditModeTests,
    [switch]$BuildWindows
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

    $manifest = @{
        dependencies = @{
            "com.livelink.core" = "file:" + $PackagePath.Replace('\', '/')
            "com.unity.test-framework" = "1.4.5"
        }
        testables = @("com.livelink.core")
    } | ConvertTo-Json -Depth 5
    Set-Content -LiteralPath (Join-Path $ProjectPath "Packages\manifest.json") -Value $manifest -Encoding UTF8

    $entryPoint = @'
using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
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
}
'@
    Set-Content -LiteralPath (Join-Path $ProjectPath "Assets\Editor\AIIAValidationEntryPoint.cs") -Value $entryPoint -Encoding UTF8
    New-Item -ItemType Directory -Force -Path (Join-Path $ProjectPath "Assets\Scripts") | Out-Null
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
    $runtimeAssembly = @{
        name = "AIIAValidation.Runtime"
        rootNamespace = ""
        references = @("LiveLink", "AIIA.Core")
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
}
catch {
    [Console]::Error.WriteLine("UNITY_GATE_BLOCKED: $($_.Exception.Message)")
    throw
}
