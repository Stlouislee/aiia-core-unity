# Build the scripted Android ARM64 IL2CPP agent probe, or build and run it on a selected Quest.
param(
    [string]$UnityPath = $(if ($env:UNITY_EDITOR) { $env:UNITY_EDITOR } else {
        "C:\Program Files\Unity\Hub\Editor\6000.2.14f1\Editor\Unity.exe"
    }),
    [string]$ProjectPath = "$env:LOCALAPPDATA\Temp\opencode\aiia-unity-validation",
    [string]$AdbPath,
    [string]$DeviceSerial,
    [switch]$BuildOnly
)

$ErrorActionPreference = "Stop"
$ProjectPath = [IO.Path]::GetFullPath($ProjectPath)
$UnityPath = [IO.Path]::GetFullPath($UnityPath)
$package = "com.livelink.aiia.validation"

function Invoke-QuestAdb {
    $lines = & $AdbPath -s $DeviceSerial @args
    if ($LASTEXITCODE -ne 0) {
        throw "ADB command failed ($LASTEXITCODE): $($args -join ' ')`n$($lines -join "`n")"
    }
    return $lines
}

if (-not $BuildOnly) {
    if (-not $AdbPath) {
        $embeddedAdb = Join-Path (Split-Path -Parent $UnityPath) "Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe"
        $AdbPath = if (Test-Path -LiteralPath $embeddedAdb) { $embeddedAdb } else {
            (Get-Command adb -CommandType Application -ErrorAction SilentlyContinue).Source
        }
    }
    if (-not $AdbPath) { throw "ADB was not found. Install Unity's Android SDK or specify -AdbPath." }

    $devices = & $AdbPath devices -l
    if ($LASTEXITCODE -ne 0) { throw "Could not list ADB devices." }
    $connected = @($devices | Where-Object { $_ -match '^\S+\s+device(?:\s|$)' })
    if ($connected.Count -eq 0) {
        throw "No authorized Quest is connected. Enable Developer Mode, connect the headset and accept USB debugging.`n$($devices -join "`n")"
    }
    if (-not $DeviceSerial -or $DeviceSerial -cnotin @($connected | ForEach-Object { ($_ -split '\s+')[0] })) {
        throw "Select an authorized headset with -DeviceSerial.`n$($devices -join "`n")"
    }

    $manufacturer = (Invoke-QuestAdb shell getprop ro.product.manufacturer | Out-String).Trim()
    $model = (Invoke-QuestAdb shell getprop ro.product.model | Out-String).Trim()
    if ($manufacturer -notmatch '^(Meta|Oculus)(\s.*)?$' -or $model -notmatch '\bQuest\b') {
        throw "Selected device is not identified as a Meta Quest: manufacturer='$manufacturer', model='$model'."
    }
}

& pwsh -NoProfile -File (Join-Path $PSScriptRoot "Validate-Unity.ps1") `
    -UnityPath $UnityPath -ProjectPath $ProjectPath -BuildAndroidIl2cpp
if ($LASTEXITCODE -ne 0) { throw "Android ARM64 IL2CPP agent smoke build failed." }
if ($BuildOnly) { return }

$apk = Join-Path $ProjectPath "Build\Validation\AndroidIl2cpp\AIIAValidation.apk"
$hash = (Get-FileHash -LiteralPath $apk -Algorithm SHA256).Hash
$runId = [guid]::NewGuid().ToString("N")
$deviceLog = Join-Path $ProjectPath "quest-agent-turn-$runId.log"
$deviceStatus = Join-Path $ProjectPath "quest-agent-turn-$runId-status.json"

Invoke-QuestAdb install -r $apk | Out-Host
$activity = @(Invoke-QuestAdb shell cmd package resolve-activity --brief `
    -a android.intent.action.MAIN -c android.intent.category.LAUNCHER $package |
    Where-Object { $_ -match '^com\.livelink\.aiia\.validation/[\w.]+$' } | Select-Object -Last 1)
if ($activity.Count -ne 1) { throw "Could not resolve the validation APK launch activity." }
Invoke-QuestAdb shell am force-stop $package
$launch = Invoke-QuestAdb shell am start -W -n $activity[0] --es aiia_smoke_run_id $runId
if ($launch -notcontains "Status: ok") { throw "Unity player launch failed:`n$($launch -join "`n")" }

$pass = "AIIA_ANDROID_AGENT_TURN_PASS: run=$runId"
$fail = "AIIA_ANDROID_AGENT_TURN_FAIL: run=$runId"
$deadline = [Diagnostics.Stopwatch]::StartNew()
do {
    $log = @(Invoke-QuestAdb logcat -d -v threadtime -s Unity |
        Where-Object { $_ -clike "*run=$runId*" })
    Set-Content -LiteralPath $deviceLog -Value $log
    if ($log -cmatch ([regex]::Escape($fail) + '(?:\s|$)')) {
        throw "The scripted agent turn failed. See $deviceLog"
    }
    if ($log -cmatch ([regex]::Escape($pass) + '$')) {
        @{
            status = "Executed"
            target = "Android"
            backend = "IL2CPP"
            manufacturer = $manufacturer
            model = $model
            apkSha256 = $hash
            runId = $runId
            deviceRunValidated = $true
            questRunValidated = $true
            instanceActionRuntimeValidated = $false
            log = $deviceLog
        } | ConvertTo-Json | Set-Content -LiteralPath $deviceStatus
        Write-Host "UNITY_GATE_PASS: $model completed the scripted IL2CPP agent turn. $deviceStatus"
        return
    }
    Start-Sleep -Seconds 1
} while ($deadline.Elapsed.TotalSeconds -lt 90)

throw "No agent-turn success for run $runId was found on the Quest. See $deviceLog"
