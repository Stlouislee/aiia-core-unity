param(
    # Regenerates evidence only after a normal restore. CI/default runs are read-only and locked.
    [switch]$Update
)

$ErrorActionPreference = "Stop"
$Root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$LockDirectory = Join-Path $Root "DependencyLock"
$DependencyLockPath = Join-Path $LockDirectory "dependency-lock.json"
$SbomPath = Join-Path $LockDirectory "sbom.cdx.json"
$Projects = @(
    "Editor/Tools/Tests~/LiveLink.ToolGeneration.Tests.csproj",
    "Tests~/Core.Tests/Core.Tests.csproj",
    "Tests~/A2A.Tests/A2A.Tests.csproj",
    "Tests~/Security.Tests/Security.Tests.csproj"
)

function Invoke-DotNetRestore([string]$Project) {
    $arguments = @("restore", $Project, "--verbosity", "minimal")
    if (-not $Update) { $arguments += "--locked-mode" }
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "INFRA_FAILURE: dotnet restore failed for $Project (exit $LASTEXITCODE)" }
}

function Get-NuGetLockHash([string]$Path) {
    $text = [IO.File]::ReadAllText($Path).Replace("`r`n", "`n")
    $hash = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($text))
    return [Convert]::ToHexString($hash).ToLowerInvariant()
}

function To-UnixPath([string]$Path) { return $Path.Replace('\', '/') }

function Get-RelativePath([string]$Path) {
    return To-UnixPath([IO.Path]::GetRelativePath($Root, $Path))
}

function Get-PublicKeyToken([Reflection.AssemblyName]$Name) {
    $token = $Name.GetPublicKeyToken()
    if ($null -eq $token -or $token.Length -eq 0) { return "" }
    return (($token | ForEach-Object { $_.ToString("x2") }) -join "")
}

function Get-AssemblyReferences([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
        $reader = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $references = @(foreach ($handle in $reader.AssemblyReferences) {
            $reference = $reader.GetAssemblyReference($handle)
            [ordered]@{ name = $reader.GetString($reference.Name); version = $reference.Version.ToString() }
        })
        $pe.Dispose()
        return @($references | Sort-Object name)
    }
    finally { $stream.Dispose() }
}

function Get-DependencyEvidence {
    $pluginRoot = Join-Path $Root "Runtime/Plugins/AgentFramework"
    $assemblies = @(Get-ChildItem -LiteralPath $pluginRoot -Filter "*.dll" -File | Sort-Object Name | ForEach-Object {
        $file = $_
        $assemblyName = [Reflection.AssemblyName]::GetAssemblyName($file.FullName)
        $fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($file.FullName)
        $packageVersion = ([string]$fileVersion.ProductVersion).Split('+')[0]
        if ($assemblyName.Name -eq "Microsoft.Extensions.VectorData.Abstractions" -and $packageVersion -eq "1.60.0") {
            # This official package embeds an independent informational build version.
            $packageVersion = "9.7.0"
        }
        [ordered]@{
            path = Get-RelativePath $file.FullName
            fileName = $file.Name
            assemblyName = $assemblyName.Name
            assemblyVersion = $assemblyName.Version.ToString()
            culture = if ([string]::IsNullOrEmpty($assemblyName.CultureName)) { "neutral" } else { $assemblyName.CultureName }
            publicKeyToken = Get-PublicKeyToken $assemblyName
            fileVersion = $fileVersion.FileVersion
            informationalVersion = $fileVersion.ProductVersion
            nugetPackageVersion = $packageVersion
            assemblyReferences = @(Get-AssemblyReferences $file.FullName)
            byteLength = $file.Length
            sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    })
    if ($assemblies.Count -eq 0) { throw "INFRA_FAILURE: No production assemblies found under $pluginRoot" }

    $localVersions = @{}
    foreach ($assembly in $assemblies) { $localVersions[$assembly.assemblyName] = [Version]$assembly.assemblyVersion }
    $closureRisks = @()
    foreach ($assembly in $assemblies) {
        foreach ($reference in $assembly.assemblyReferences) {
            if ($localVersions.ContainsKey($reference.name) -and $localVersions[$reference.name] -lt [Version]$reference.version) {
                $closureRisks += [ordered]@{
                    dependent = $assembly.path
                    referencedAssembly = $reference.name
                    requiredAssemblyVersion = $reference.version
                    repositoryAssemblyVersion = $localVersions[$reference.name].ToString()
                    status = "unresolved-lower-repository-assembly-version"
                    implication = "Unexercised references can still fail at runtime; obtain a compatible production dependency and verify Unity Player/device execution."
                }
            }
        }
    }

    $projectEvidence = @()
    $packages = @{}
    foreach ($project in $Projects) {
        $projectPath = Join-Path $Root $project
        $projectDirectory = Split-Path -Parent $projectPath
        $packagesLockPath = Join-Path $projectDirectory "packages.lock.json"
        if (-not (Test-Path -LiteralPath $packagesLockPath)) {
            throw "INFRA_FAILURE: Required NuGet packages.lock.json is missing for $project"
        }
        $lock = Get-Content -LiteralPath $packagesLockPath -Raw | ConvertFrom-Json
        if ($lock.version -ne 1 -or $null -eq $lock.dependencies) {
            throw "INFRA_FAILURE: Unsupported or empty NuGet lock document: $packagesLockPath"
        }
        $projectEvidence += [ordered]@{
            project = $project
            packagesLock = Get-RelativePath $packagesLockPath
            packagesLockSha256 = Get-NuGetLockHash $packagesLockPath
        }
        foreach ($framework in $lock.dependencies.PSObject.Properties) {
            foreach ($package in $framework.Value.PSObject.Properties) {
                $resolved = [string]$package.Value.resolved
                if ([string]::IsNullOrWhiteSpace($resolved) -or [string]::IsNullOrWhiteSpace([string]$package.Value.contentHash)) {
                    throw "INFRA_FAILURE: Package lock entry lacks resolved version/contentHash: $($package.Name) in $packagesLockPath"
                }
                $key = $package.Name + "/" + $resolved
                $contentHash = [string]$package.Value.contentHash
                if ($packages.ContainsKey($key) -and $packages[$key].contentHash -ne $contentHash) {
                    throw "INFRA_FAILURE: Conflicting hashes for NuGet package $key"
                }
                if (-not $packages.ContainsKey($key)) {
                    $packages[$key] = [ordered]@{
                        id = $package.Name
                        version = $resolved
                        contentHash = $contentHash
                    }
                }
            }
        }
    }

    $packageJson = Get-Content -LiteralPath (Join-Path $Root "package.json") -Raw | ConvertFrom-Json
    $dependencies = [ordered]@{
        schema = "livelink.dependency-lock/v1"
        package = [ordered]@{ name = $packageJson.name; version = $packageJson.version; unity = $packageJson.unity; unityRelease = $packageJson.unityRelease }
        hashAlgorithm = "SHA-256"
        productionAssemblies = $assemblies
        productionClosureRisks = $closureRisks
        directProductionReferencePolicy = [ordered]@{
            assembly = "Microsoft.Extensions.AI.Abstractions"
            testProject = "Tests~/A2A.Tests/A2A.Tests.csproj"
            path = "Runtime/Plugins/AgentFramework/Microsoft.Extensions.AI.Abstractions.dll"
            crossMajorPackageReplacement = "forbidden"
        }
        testProjects = $projectEvidence
        nugetPackages = @($packages.GetEnumerator() | Sort-Object Key | ForEach-Object { $_.Value })
    }

    $components = @($assemblies | ForEach-Object {
        $informational = [string]$_.informationalVersion
        $releaseVersion = [string]$_.nugetPackageVersion
        if ([string]::IsNullOrWhiteSpace($releaseVersion)) { $releaseVersion = [string]$_.assemblyVersion }
        [ordered]@{
            type = "library"
            "bom-ref" = "file:" + $_.path
            name = $_.assemblyName
            version = $releaseVersion
            purl = "pkg:nuget/" + $_.assemblyName + "@" + $releaseVersion
            hashes = @([ordered]@{ alg = "SHA-256"; content = $_.sha256 })
            properties = @(
                [ordered]@{ name = "livelink.path"; value = $_.path },
                [ordered]@{ name = "livelink.fileName"; value = $_.fileName },
                [ordered]@{ name = "assembly.version"; value = $_.assemblyVersion },
                [ordered]@{ name = "assembly.publicKeyToken"; value = $_.publicKeyToken },
                [ordered]@{ name = "file.version"; value = [string]$_.fileVersion },
                [ordered]@{ name = "assembly.informationalVersion"; value = $informational },
                [ordered]@{ name = "file.byteLength"; value = [string]$_.byteLength }
            )
        }
    })
    $components += @($packages.GetEnumerator() | Sort-Object Key | ForEach-Object {
        $package = $_.Value
        $hashBytes = [Convert]::FromBase64String($package.contentHash)
        $algorithm = if ($hashBytes.Length -eq 64) { "SHA-512" } elseif ($hashBytes.Length -eq 32) { "SHA-256" } else { $null }
        $hashes = @()
        if ($null -ne $algorithm) {
            $hashes += [ordered]@{ alg = $algorithm; content = (($hashBytes | ForEach-Object { $_.ToString("x2") }) -join "") }
        }
        [ordered]@{
            type = "library"
            "bom-ref" = "nuget:" + $_.Key
            name = $package.id
            version = $package.version
            purl = "pkg:nuget/" + $package.id + "@" + $package.version
            hashes = $hashes
            properties = @([ordered]@{ name = "nuget.contentHash.base64"; value = $package.contentHash })
        }
    })
    $sbom = [ordered]@{
        bomFormat = "CycloneDX"
        specVersion = "1.6"
        version = 1
        metadata = [ordered]@{
            component = [ordered]@{
                type = "application"
                "bom-ref" = "pkg:unity/" + $packageJson.name + "@" + $packageJson.version
                name = $packageJson.name
                version = $packageJson.version
            }
            tools = @([ordered]@{ vendor = "LiveLink"; name = "Restore-And-Validate-Dependencies.ps1"; version = "1" })
            properties = @(
                [ordered]@{ name = "livelink.audit.cve"; value = "not-performed" },
                [ordered]@{ name = "livelink.audit.license"; value = "not-performed" },
                [ordered]@{ name = "livelink.productionClosure.unresolvedRiskCount"; value = [string]$closureRisks.Count },
                [ordered]@{ name = "livelink.productionClosure.risksDocument"; value = "DependencyLock/dependency-lock.json#/productionClosureRisks" },
                [ordered]@{ name = "livelink.scope.production"; value = "Runtime/Plugins/AgentFramework file-backed assemblies" },
                [ordered]@{ name = "livelink.scope.test"; value = "NuGet packages.lock.json closure for Core/A2A/Security/emitter projects" }
            )
        }
        components = $components
    }
    return @{ DependencyLock = $dependencies; Sbom = $sbom }
}

function Assert-ProductionAssemblies($Lock) {
    $expected = @{}
    foreach ($assembly in $Lock.productionAssemblies) { $expected[$assembly.path] = $assembly }
    $actualPaths = @(Get-ChildItem -LiteralPath (Join-Path $Root "Runtime/Plugins/AgentFramework") -Filter "*.dll" -File |
        ForEach-Object { Get-RelativePath $_.FullName })
    if (@($expected.Keys).Count -ne $actualPaths.Count) {
        throw "INFRA_FAILURE: Production DLL count differs from DependencyLock. Regenerate deliberately with -Update."
    }
    foreach ($path in $actualPaths) {
        if (-not $expected.ContainsKey($path)) { throw "INFRA_FAILURE: Unlocked production DLL: $path" }
        $fullPath = Join-Path $Root $path
        $actualHash = (Get-FileHash -LiteralPath $fullPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actualHash -ne $expected[$path].sha256) { throw "INFRA_FAILURE: Production DLL SHA-256 mismatch: $path" }
        $name = [Reflection.AssemblyName]::GetAssemblyName($fullPath)
        if ($name.Version.ToString() -ne $expected[$path].assemblyVersion) {
            throw "INFRA_FAILURE: Production assembly version metadata mismatch: $path"
        }
    }
    foreach ($project in $Lock.testProjects) {
        $lockPath = Join-Path $Root $project.packagesLock
        if (-not (Test-Path -LiteralPath $lockPath)) { throw "INFRA_FAILURE: Missing locked NuGet file: $lockPath" }
        $actualHash = Get-NuGetLockHash $lockPath
        if ($actualHash -ne $project.packagesLockSha256) { throw "INFRA_FAILURE: packages.lock.json hash mismatch: $lockPath" }
    }
}

try {
    foreach ($project in $Projects) { Invoke-DotNetRestore $project }
    $evidence = Get-DependencyEvidence
    New-Item -ItemType Directory -Force -Path $LockDirectory | Out-Null
    $lockJson = ($evidence.DependencyLock | ConvertTo-Json -Depth 40) + "`n"
    $sbomJson = ($evidence.Sbom | ConvertTo-Json -Depth 40) + "`n"
    if ($Update) {
        [IO.File]::WriteAllText($DependencyLockPath, $lockJson, [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText($SbomPath, $sbomJson, [Text.UTF8Encoding]::new($false))
        Write-Host "DEPENDENCY_EVIDENCE_UPDATED: $DependencyLockPath; $SbomPath"
    }
    else {
        if (-not (Test-Path -LiteralPath $DependencyLockPath) -or -not (Test-Path -LiteralPath $SbomPath)) {
            throw "INFRA_FAILURE: DependencyLock/SBOM is missing. Run Scripts~/Restore-And-Validate-Dependencies.ps1 -Update after a reviewed dependency change."
        }
        $actualLock = [IO.File]::ReadAllText($DependencyLockPath).Replace("`r`n", "`n")
        $actualSbom = [IO.File]::ReadAllText($SbomPath).Replace("`r`n", "`n")
        if ($actualLock -cne $lockJson.Replace("`r`n", "`n") -or $actualSbom -cne $sbomJson.Replace("`r`n", "`n")) {
            throw "INFRA_FAILURE: DependencyLock/SBOM metadata or hashes are stale. Dependencies refuse silent substitution."
        }
    }
    Assert-ProductionAssemblies $evidence.DependencyLock
    if ($evidence.DependencyLock.productionClosureRisks.Count -gt 0) {
        Write-Warning "PRODUCTION_CLOSURE_RISK: $($evidence.DependencyLock.productionClosureRisks.Count) lower repository assembly-version references remain; see productionClosureRisks. Hash validation is not runtime closure proof."
    }
    Write-Host "DEPENDENCY_GATE_PASS: locked restore, $($evidence.DependencyLock.productionAssemblies.Count) production DLL hashes, and $($evidence.DependencyLock.nugetPackages.Count) NuGet packages validated. No CVE/license audit is claimed."
}
catch {
    [Console]::Error.WriteLine("DEPENDENCY_GATE_BLOCKED: $($_.Exception.Message)")
    throw
}
