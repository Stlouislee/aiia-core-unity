param(
    [string]$ResultsPath = "$env:LOCALAPPDATA\Temp\opencode\aiia-dotnet-validation"
)

$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $false
$Root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$ResultsPath = [IO.Path]::GetFullPath($ResultsPath)
$Projects = [ordered]@{
    Emitter = "Editor/Tools/Tests~/LiveLink.ToolGeneration.Tests.csproj"
    Core = "Tests~/Core.Tests/Core.Tests.csproj"
    A2A = "Tests~/A2A.Tests/A2A.Tests.csproj"
    Security = "Tests~/Security.Tests/Security.Tests.csproj"
}

New-Item -ItemType Directory -Force -Path $ResultsPath | Out-Null
$summary = @()
$failures = [Collections.Generic.List[string]]::new()
foreach ($entry in $Projects.GetEnumerator()) {
    $name = $entry.Key
    $project = Join-Path $Root $entry.Value
    $resultFile = Join-Path $ResultsPath ($name + ".trx")
    Remove-Item -LiteralPath $resultFile -Force -ErrorAction SilentlyContinue
    try {
        & dotnet test $project -c Release --no-restore --verbosity minimal `
            --logger "trx;LogFileName=$name.trx" --results-directory $ResultsPath
        $exitCode = $LASTEXITCODE
        if (-not (Test-Path -LiteralPath $resultFile)) {
            throw "INFRA_FAILURE: dotnet test produced no fresh TRX for $project (exit $exitCode)"
        }
        [xml]$trx = Get-Content -LiteralPath $resultFile -Raw
        $namespace = New-Object Xml.XmlNamespaceManager($trx.NameTable)
        $namespace.AddNamespace("t", "http://microsoft.com/schemas/VisualStudio/TeamTest/2010")
        $counters = $trx.SelectSingleNode("/t:TestRun/t:ResultSummary/t:Counters", $namespace)
        if ($null -eq $counters) { throw "INFRA_FAILURE: TRX counters are missing for $project" }
        $total = [int]$counters.GetAttribute("total")
        $failed = [int]$counters.GetAttribute("failed")
        if ($total -le 0) { throw "INFRA_FAILURE: dotnet test discovered/executed zero tests for $project" }
        if ($exitCode -ne 0 -or $failed -ne 0) {
            throw "DOTNET_TESTS_FAILED: $project (exit=$exitCode, failed=$failed, total=$total). See $resultFile"
        }
        $summary += [pscustomobject]@{ project = $entry.Value; total = $total; failed = $failed; trx = $resultFile }
    }
    catch {
        $failures.Add($_.Exception.Message)
        [Console]::Error.WriteLine($_.Exception.Message)
    }
}

$summary | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $ResultsPath "summary.json") -Encoding UTF8
$summary | Format-Table -AutoSize
if ($failures.Count -ne 0) {
    throw "DOTNET_GATE_BLOCKED: " + ($failures -join " | ")
}
Write-Host "DOTNET_GATE_PASS: executed non-zero test suites for Core, A2A, Security, and the production emitter/Roslyn smoke project."
