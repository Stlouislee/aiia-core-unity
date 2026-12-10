# Starts the Unity LiveLink MCP listener and calls it with the Python sample.
# The listener is the Editor batchmode MCPHttpServer on 127.0.0.1:8081.
# This is not a Player, Quest, or device run, and it does not create a release tag.
param(
    [string]$UnityPath = "C:\Program Files\Unity\Hub\Editor\6000.2.14f1\Editor\Unity.exe",
    [string]$ProjectPath = "$env:LOCALAPPDATA\Temp\opencode\aiia-unity-validation"
)

$ErrorActionPreference = "Stop"
$UnityPath = [IO.Path]::GetFullPath($UnityPath)
$ProjectPath = [IO.Path]::GetFullPath($ProjectPath)
$PackagePath = [IO.Path]::GetFullPath("$PSScriptRoot\..")
if (-not (Test-Path -LiteralPath $UnityPath)) { throw "INFRA_FAILURE: Unity executable not found: $UnityPath" }
if (-not (Test-Path -LiteralPath (Join-Path $ProjectPath "Packages\manifest.json"))) {
    throw "INFRA_FAILURE: Validation project is missing. Run Scripts~/Validate-Unity.ps1 first: $ProjectPath"
}

python -c "import aiohttp, websockets"
if ($LASTEXITCODE -ne 0) { throw "INFRA_FAILURE: Python sample dependencies aiohttp and websockets are not installed." }

$probe = New-Object System.Net.Sockets.TcpClient
try {
    $probe.Connect("127.0.0.1", 8081)
    throw "Port 8081 is already accepting connections. Refusing to call an unknown listener."
}
catch [System.Management.Automation.MethodInvocationException] {
    if ($_.Exception.InnerException -isnot [System.Net.Sockets.SocketException]) { throw }
}
finally {
    $probe.Dispose()
}

$editorDir = Join-Path $ProjectPath "Assets\Editor"
New-Item -ItemType Directory -Force -Path $editorDir | Out-Null
@'
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using UnityEditor;
using UnityEngine;

public static class AIIAMcpE2EHost
{
    public static void Serve()
    {
        string donePath = Path.Combine(Directory.GetCurrentDirectory(), "mcp-e2e-done.txt");
        string readyPath = Path.Combine(Directory.GetCurrentDirectory(), "mcp-e2e-ready.txt");
        LiveLink.LiveLinkManager manager = null;
        try
        {
            if (File.Exists(donePath)) File.Delete(donePath);
            if (File.Exists(readyPath)) File.Delete(readyPath);
            var host = new GameObject("AIIA MCP E2E");
            host.SetActive(false);
            manager = host.AddComponent<LiveLink.LiveLinkManager>();
            SetPrivate(manager, "_autoStart", false);
            SetPrivate(manager, "_enableMCPServer", true);
            SetPrivate(manager, "_mcpPort", 8081);
            host.SetActive(true);
            manager.EnsureInitialized();
            manager.StartMCPServer();
            if (manager.LocalMCPEndpoint != "http://127.0.0.1:8081/mcp")
                throw new InvalidOperationException("MCP endpoint was not http://127.0.0.1:8081/mcp: " + manager.LocalMCPEndpoint);
            File.WriteAllText(readyPath, "ready " + manager.LocalMCPEndpoint);
            Debug.Log("AIIA_MCP_E2E_READY: " + manager.LocalMCPEndpoint);
            DateTime deadline = DateTime.UtcNow.AddMinutes(3);
            while (DateTime.UtcNow < deadline && !File.Exists(donePath))
            {
                PumpMainThread();
                Thread.Sleep(20);
            }
            Debug.Log(File.Exists(donePath)
                ? "AIIA_MCP_E2E_STOPPED: client finished"
                : "AIIA_MCP_E2E_STOPPED: timed out waiting for the client");
        }
        finally
        {
            if (manager != null) manager.StopMCPServer();
            EditorApplication.Exit(0);
        }
    }

    private static void PumpMainThread()
    {
        PropertyInfo property = typeof(LiveLink.MainThreadDispatcher).GetProperty(
            "WorkQueue", BindingFlags.NonPublic | BindingFlags.Static);
        object queue = property != null ? property.GetValue(null) : null;
        MethodInfo pump = queue != null ? queue.GetType().GetMethod("TryStartNext") : null;
        if (pump == null) return;
        for (int i = 0; i < 8; i++)
        {
            if (!(bool)pump.Invoke(queue, null)) break;
        }
    }

    private static void SetPrivate(object target, string fieldName, object value)
    {
        FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        if (field == null) throw new MissingFieldException(target.GetType().FullName, fieldName);
        field.SetValue(target, value);
    }
}
'@ | Set-Content -LiteralPath (Join-Path $editorDir "AIIAMcpE2EHost.cs") -Encoding UTF8

$ready = Join-Path $ProjectPath "mcp-e2e-ready.txt"
$done = Join-Path $ProjectPath "mcp-e2e-done.txt"
$log = Join-Path $ProjectPath "mcp-e2e.log"
$clientLog = Join-Path $ProjectPath "mcp-e2e-client.log"
Remove-Item -LiteralPath $ready, $done, $log, $clientLog -Force -ErrorAction SilentlyContinue

$startInfo = [Diagnostics.ProcessStartInfo]::new()
$startInfo.FileName = $UnityPath
$startInfo.UseShellExecute = $false
foreach ($argument in @(
    "-batchmode", "-nographics", "-projectPath", $ProjectPath,
    "-executeMethod", "AIIAMcpE2EHost.Serve",
    "-logFile", $log)) {
    $startInfo.ArgumentList.Add([string]$argument)
}
$unity = [Diagnostics.Process]::Start($startInfo)
if ($null -eq $unity) { throw "INFRA_FAILURE: Could not start Unity: $UnityPath" }

try {
    $deadline = [DateTime]::UtcNow.AddMinutes(6)
    while (-not (Test-Path -LiteralPath $ready) -and [DateTime]::UtcNow -lt $deadline) {
        if ($unity.HasExited) { throw "Unity exited before the MCP listener was ready (exit=$($unity.ExitCode)). See $log" }
        Start-Sleep -Milliseconds 500
    }
    if (-not (Test-Path -LiteralPath $ready)) {
        throw "INFRA_FAILURE: MCP listener did not become ready. See $log"
    }

    $caller = Join-Path $ProjectPath "mcp-e2e-client.py"
    @'
import asyncio
import json
import sys

sys.path.insert(0, r"SAMPLE_DIR")
from livelink_mcp_client import LiveLinkMCPClient

async def main():
    client = LiveLinkMCPClient(transport="http", host="127.0.0.1", port=8081)
    connected = await client.connect()
    print("CONNECT", connected)
    print("ENDPOINT", client.mcp_endpoint)
    print("SESSION", client.session_id)
    print("SERVER", json.dumps(client.server_info))
    if not connected or not client.session_id:
        return 1
    if client.mcp_endpoint != "http://127.0.0.1:8081/mcp":
        print("FAIL unexpected endpoint")
        return 1
    listed = await client._send_request("tools/list")
    print("TOOLS_LIST", json.dumps(listed))
    if "result" not in listed:
        return 1
    await client.disconnect()
    print("MCP_SAMPLE_POST_MCP_PASS")
    return 0

raise SystemExit(asyncio.run(main()))
'@ | Set-Content -LiteralPath $caller -Encoding UTF8
    $sampleDir = Join-Path $PackagePath "Samples~\PythonClient"
    (Get-Content -LiteralPath $caller -Raw).Replace("SAMPLE_DIR", $sampleDir) | Set-Content -LiteralPath $caller -Encoding UTF8
    python -B -u $caller 2>&1 | Tee-Object -FilePath $clientLog
    if ($LASTEXITCODE -ne 0) { throw "Python sample POST /mcp call failed. See $clientLog" }
    $clientText = Get-Content -LiteralPath $clientLog -Raw
    if ($clientText -notmatch "MCP_SAMPLE_POST_MCP_PASS" -or $clientText -notmatch "http://127.0.0.1:8081/mcp" -or $clientText -match "GET /sse") {
        throw "Client log does not prove a Streamable HTTP POST /mcp call. See $clientLog"
    }
    Set-Content -LiteralPath $done -Value "client-finished" -Encoding ASCII
    if (-not $unity.WaitForExit(30000)) {
        $unity.Kill()
        throw "INFRA_FAILURE: Unity MCP host did not exit after the client finished. See $log"
    }
    Write-Host "UNITY_GATE_PASS: Python sample called the running Unity MCP listener with POST http://127.0.0.1:8081/mcp. Editor batchmode only. Not a Player, Quest, or device run. $clientLog"
}
finally {
    if (-not $unity.HasExited) {
        if (-not (Test-Path -LiteralPath $done)) { Set-Content -LiteralPath $done -Value "cleanup" -Encoding ASCII }
        if (-not $unity.WaitForExit(15000)) { $unity.Kill() }
    }
    $unity.Dispose()
}
