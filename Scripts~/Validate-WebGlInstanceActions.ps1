# Builds a WebGL IL2CPP player and executes npc-a__say / npc-b__say in headless Chrome.
# This is not an Android, Quest, or device run. It never sets those validation flags true.
param(
    [string]$UnityPath = "C:\Program Files\Unity\Hub\Editor\6000.2.14f1\Editor\Unity.exe",
    [string]$ProjectPath = "$env:LOCALAPPDATA\Temp\opencode\aiia-unity-validation",
    [string]$ChromePath = "C:\Program Files\Google\Chrome\Application\chrome.exe"
)

$ErrorActionPreference = "Stop"
$ExpectedUnityVersion = "6000.2.14f1"
$UnityPath = [IO.Path]::GetFullPath($UnityPath)
$ProjectPath = [IO.Path]::GetFullPath($ProjectPath)
if (-not (Test-Path -LiteralPath $UnityPath)) { throw "INFRA_FAILURE: Unity executable not found: $UnityPath" }
if (-not (Test-Path -LiteralPath $ChromePath)) { throw "INFRA_FAILURE: Chrome executable not found: $ChromePath" }
if (-not (Test-Path -LiteralPath (Join-Path $ProjectPath "Packages\manifest.json"))) {
    throw "INFRA_FAILURE: Validation project is missing. Run Scripts~/Validate-Unity.ps1 first: $ProjectPath"
}

$editorDir = Join-Path $ProjectPath "Assets\Editor"
$scriptDir = Join-Path $ProjectPath "Assets\Scripts"
New-Item -ItemType Directory -Force -Path $editorDir, $scriptDir | Out-Null

@'
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Actions;
using UnityEngine;

public sealed class AIIAInstanceActionIl2cppSmoke : MonoBehaviour
{
    private IEnumerator Start()
    {
#if !ENABLE_IL2CPP
        Debug.LogError("AIIA_INSTANCE_ACTION_IL2CPP_FAIL: player is not IL2CPP.");
        yield break;
#else
        var catalog = new InstanceActionCatalog();
        var runtime = new ActionRuntime();
        catalog.Register(Say("npc-a", "alpha"));
        catalog.Register(Say("npc-b", "beta"));
        Task<ActionHandle> alphaCall;
        Task<ActionHandle> betaCall;
        try
        {
            alphaCall = catalog.InvokeAsync(runtime, "npc-a__say", "{}", CancellationToken.None);
            betaCall = catalog.InvokeAsync(runtime, "npc-b__say", "{}", CancellationToken.None);
        }
        catch (System.Exception exception)
        {
            Debug.LogError("AIIA_INSTANCE_ACTION_IL2CPP_FAIL: " + exception.GetType().Name + ": " + exception.Message);
            yield break;
        }

        float deadline = Time.realtimeSinceStartup + 5f;
        while (Time.realtimeSinceStartup < deadline && !(Succeeded(runtime, alphaCall) && Succeeded(runtime, betaCall)))
            yield return null;

        string alpha = ResultOf(runtime, alphaCall);
        string beta = ResultOf(runtime, betaCall);
        if (alpha != null && beta != null &&
            alpha.Contains("\"voice\":\"alpha\"") &&
            beta.Contains("\"voice\":\"beta\"") &&
            alpha.Contains("npc-a") &&
            beta.Contains("npc-b") &&
            alpha.IndexOf("beta") < 0 &&
            beta.IndexOf("alpha") < 0)
        {
            Debug.Log("AIIA_INSTANCE_ACTION_IL2CPP_PASS: npc-a__say=" + alpha + " npc-b__say=" + beta);
        }
        else
        {
            Debug.LogError("AIIA_INSTANCE_ACTION_IL2CPP_FAIL: npc-a=" + alpha + " npc-b=" + beta);
        }
#endif
    }

    private static bool Succeeded(ActionRuntime runtime, Task<ActionHandle> call)
    {
        if (call == null || !call.IsCompleted || call.IsFaulted || call.IsCanceled || call.Result == null)
            return false;
        if (call.Result.State == ActionState.Succeeded)
            return true;
        ActionHandle live;
        return runtime.TryGet(call.Result.ActionId, out live) && live.State == ActionState.Succeeded;
    }

    private static string ResultOf(ActionRuntime runtime, Task<ActionHandle> call)
    {
        if (call == null || !call.IsCompleted || call.IsFaulted || call.IsCanceled || call.Result == null)
            return null;
        ActionHandle live;
        if (runtime.TryGet(call.Result.ActionId, out live) && !string.IsNullOrEmpty(live.ResultJson))
            return live.ResultJson;
        return call.Result.ResultJson;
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
'@ | Set-Content -LiteralPath (Join-Path $scriptDir "AIIAInstanceActionIl2cppSmoke.cs") -Encoding UTF8

@'
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class AIIAWebGlInstanceActionBuild
{
    public static void Build()
    {
        if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.WebGL, BuildTarget.WebGL))
            throw new System.InvalidOperationException("WebGL build target is not supported by this Unity installation.");
        EditorUserBuildSettings.SwitchActiveBuildTarget(UnityEditor.Build.NamedBuildTarget.WebGL, BuildTarget.WebGL);
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.WebGL, ScriptingImplementation.IL2CPP);
        PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Gzip;
        PlayerSettings.WebGL.decompressionFallback = true;
        bool il2cpp = PlayerSettings.GetScriptingBackend(UnityEditor.Build.NamedBuildTarget.WebGL) == ScriptingImplementation.IL2CPP;
        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var host = new GameObject("AIIA WebGL Instance Action Smoke");
        host.AddComponent<AIIAInstanceActionIl2cppSmoke>();
        EditorSceneManager.SaveScene(scene, "Assets/AIIAWebGlInstanceActions.unity");
        BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { "Assets/AIIAWebGlInstanceActions.unity" },
            locationPathName = "Build/Validation/WebGLInstanceActions",
            target = BuildTarget.WebGL,
            options = BuildOptions.None
        });
        File.WriteAllText("build-webgl-instance-actions-status.json",
            "{\"status\":\"" + report.summary.result + "\",\"target\":\"WebGL\",\"backend\":\"IL2CPP\",\"il2cpp\":" +
            (il2cpp ? "true" : "false") +
            ",\"webglInstanceActionRuntimeValidated\":false,\"instanceActionRuntimeValidated\":false,\"deviceRunValidated\":false,\"questRunValidated\":false}");
        if (report.summary.result != BuildResult.Succeeded || !il2cpp)
            throw new System.InvalidOperationException("WebGL IL2CPP build failed: " + report.summary.result);
        Debug.Log("AIIA_VALIDATION: WebGL IL2CPP player build succeeded. Browser execution is a separate step. Not a Quest or Android device run.");
    }
}
'@ | Set-Content -LiteralPath (Join-Path $editorDir "AIIAWebGlInstanceActionBuild.cs") -Encoding UTF8

$buildLog = Join-Path $ProjectPath "build-webgl-instance-actions.log"
$buildStatus = Join-Path $ProjectPath "build-webgl-instance-actions-status.json"
$browserLog = Join-Path $ProjectPath "webgl-instance-actions-browser.log"
Remove-Item -LiteralPath $buildLog, $buildStatus, $browserLog -Force -ErrorAction SilentlyContinue

$startInfo = [Diagnostics.ProcessStartInfo]::new()
$startInfo.FileName = $UnityPath
$startInfo.UseShellExecute = $false
foreach ($argument in @(
    "-batchmode", "-nographics", "-quit", "-projectPath", $ProjectPath,
    "-executeMethod", "AIIAWebGlInstanceActionBuild.Build",
    "-logFile", $buildLog)) {
    $startInfo.ArgumentList.Add([string]$argument)
}
$process = [Diagnostics.Process]::Start($startInfo)
if ($null -eq $process) { throw "INFRA_FAILURE: Could not start Unity: $UnityPath" }
$process.WaitForExit()
$buildExit = $process.ExitCode
$process.Dispose()
if ($buildExit -ne 0 -or -not (Test-Path -LiteralPath $buildStatus)) {
    if (Test-Path -LiteralPath $buildLog) { Get-Content -LiteralPath $buildLog -Tail 80 | Out-Host }
    throw "WebGL IL2CPP build failed (exit=$buildExit). See $buildLog"
}
$built = Get-Content -LiteralPath $buildStatus -Raw | ConvertFrom-Json
if ($built.status -ne "Succeeded" -or $built.il2cpp -ne $true -or $built.deviceRunValidated -ne $false -or $built.questRunValidated -ne $false -or $built.instanceActionRuntimeValidated -ne $false) {
    throw "WebGL build status is invalid or overclaims a device run: $buildStatus"
}
$playerDir = Join-Path $ProjectPath "Build\Validation\WebGLInstanceActions"
$wasm = Get-ChildItem -LiteralPath (Join-Path $playerDir "Build") -Filter "*.wasm*" -File -ErrorAction SilentlyContinue
if ($null -eq $wasm) { throw "INFRA_FAILURE: WebGL build has no wasm payload: $playerDir" }

$python = @'
import functools
import http.server
from pathlib import Path
import threading
from playwright.sync_api import sync_playwright

class UnityHandler(http.server.SimpleHTTPRequestHandler):
    def guess_type(self, path):
        return super().guess_type(path.removesuffix(".gz"))
    def end_headers(self):
        if self.path.endswith(".gz"):
            self.send_header("Content-Encoding", "gzip")
        super().end_headers()
    def log_message(self, format, *args):
        print("HTTP", format % args)

root = Path(r"PLAYER_DIR")
chrome = r"CHROME_PATH"
with http.server.ThreadingHTTPServer(("127.0.0.1", 0), functools.partial(UnityHandler, directory=str(root))) as server:
    worker = threading.Thread(target=server.serve_forever, daemon=True)
    worker.start()
    try:
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(
                executable_path=chrome,
                args=["--use-gl=angle", "--use-angle=swiftshader", "--enable-unsafe-swiftshader"],
            )
            page = browser.new_page()
            page.on("pageerror", lambda error: print(f"PAGE_ERROR: {error}"))
            page.on("console", lambda message: print(f"CONSOLE {message.type}: {message.text}"))
            page.on("dialog", lambda dialog: dialog.dismiss())
            with page.expect_console_message(
                predicate=lambda entry: "AIIA_INSTANCE_ACTION_IL2CPP_" in entry.text,
                timeout=180_000,
            ) as outcome:
                page.goto(f"http://127.0.0.1:{server.server_port}/", wait_until="load")
            text = outcome.value.text
            print(text)
            if "AIIA_INSTANCE_ACTION_IL2CPP_PASS" not in text or "npc-a__say=" not in text or "npc-b__say=" not in text:
                raise SystemExit("WebGL instance-action smoke failed: " + text)
            if '"voice":"alpha"' not in text or '"voice":"beta"' not in text:
                raise SystemExit("WebGL instance-action smoke did not keep the two voices apart: " + text)
            print("WEBGL_INSTANCE_ACTION_IL2CPP_PASS")
            browser.close()
    finally:
        server.shutdown()
        worker.join()
'@
$python = $python.Replace("PLAYER_DIR", $playerDir).Replace("CHROME_PATH", $ChromePath)
$pythonPath = Join-Path $ProjectPath "webgl-instance-actions-smoke.py"
Set-Content -LiteralPath $pythonPath -Value $python -Encoding UTF8
python -u $pythonPath 2>&1 | Tee-Object -FilePath $browserLog
if ($LASTEXITCODE -ne 0) { throw "WebGL IL2CPP instance-action browser smoke failed. See $browserLog" }
$browserText = Get-Content -LiteralPath $browserLog -Raw
if ($browserText -notmatch "AIIA_INSTANCE_ACTION_IL2CPP_PASS" -or $browserText -notmatch "WEBGL_INSTANCE_ACTION_IL2CPP_PASS" -or $browserText -match "AIIA_INSTANCE_ACTION_IL2CPP_FAIL") {
    throw "Browser log does not prove the two IL2CPP instance-action calls. See $browserLog"
}
$runtimeStatus = Join-Path $ProjectPath "webgl-instance-actions-runtime-status.json"
Set-Content -LiteralPath $runtimeStatus -Encoding UTF8 -Value (@{
    status = "Executed"
    target = "WebGL"
    backend = "IL2CPP"
    il2cpp = $true
    webglInstanceActionRuntimeValidated = $true
    instanceActionRuntimeValidated = $false
    deviceRunValidated = $false
    questRunValidated = $false
} | ConvertTo-Json -Compress)
Write-Host "UNITY_GATE_PASS: WebGL IL2CPP executed npc-a__say and npc-b__say separately. Not an Android or Quest device run. $browserLog"
