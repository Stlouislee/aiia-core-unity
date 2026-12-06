# Production dependency evidence

`Restore-And-Validate-Dependencies.ps1` locks the shipping assembly files and test-project NuGet closure. The script checks identity, versions and hashes; the separate review below covers upstream package evidence.

## Deliberate Unity TFM overrides

The following package assets were selected specifically for Unity's `.NET Standard 2.1` compilation rather than blindly taking NuGet's `netstandard2.0` asset:

| Assembly | Upstream package | Selected asset | Reason |
|---|---|---|---|
| `Microsoft.Bcl.AsyncInterfaces` | `Microsoft.Bcl.AsyncInterfaces 10.0.6` | `lib/netstandard2.1/Microsoft.Bcl.AsyncInterfaces.dll` | MAF-related production DLLs require assembly `10.0.0.6`; the `netstandard2.0` asset duplicates async interfaces already declared by Unity's `netstandard2.1` and produces CS0433. |
| `Microsoft.Bcl.Memory` | `Microsoft.Bcl.Memory 10.0.4` | `lib/netstandard2.1/Microsoft.Bcl.Memory.dll` | Same TFM as the previous DLL; updates the affected 10.0.3 package for [CVE-2026-26127](https://github.com/advisories/GHSA-73j8-2gch-69rq). |

Upstream NuGet archives: [Microsoft.Bcl.AsyncInterfaces 10.0.6](https://api.nuget.org/v3-flatcontainer/microsoft.bcl.asyncinterfaces/10.0.6/microsoft.bcl.asyncinterfaces.10.0.6.nupkg) and [Microsoft.Bcl.Memory 10.0.4](https://api.nuget.org/v3-flatcontainer/microsoft.bcl.memory/10.0.4/microsoft.bcl.memory.10.0.4.nupkg).

For `Microsoft.Extensions.VectorData.Abstractions`, the shipped binary matches package **9.7.0**. Its internal informational version (`1.60.0`) is not its NuGet package version.

The actual DLL identity, metadata, assembly references and hash are regenerated into `dependency-lock.json` and `sbom.cdx.json`. Do not overwrite the selected DLL with a `netstandard2.0` asset without running Unity compilation and Windows Player capability smoke.

## Review/update workflow

```powershell
./Scripts~/Restore-And-Validate-Dependencies.ps1 -Update
./Scripts~/Test-DotNet.ps1
./Scripts~/Validate-Unity.ps1 -BuildWindows
```

Default restore/check mode is read-only and validates the checked-in evidence. Any production dependency change should retain the upstream package version and selected TFM, with lock/SBOM differences and affected Player environments made explicit.

## Upstream review — 2026-12-06

- SHA-256 matched **41/41** shipping DLLs to `lib/` assets in the corresponding NuGet.org packages, including the VectorData package-version mapping above.
- The NuGet vulnerability feed (base 2026-12-03, update 2026-12-05) identified CVE-2026-26127 in `Microsoft.Bcl.Memory 10.0.3`. All 41 matched package versions had zero findings after replacing it with 10.0.4. The four .NET test projects also returned no findings in `dotnet list package --vulnerable --include-transitive`.
- Package metadata declares 38 MIT, 2 Apache-2.0, and 1 BSD-3-Clause licenses. The archive review found embedded notices in 23 of the 41 packages. For redistribution, collect the missing notices from the matching upstream source revisions and confirm the final notice bundle and obligations before publishing.
- Local evidence: `%LOCALAPPDATA%\Temp\opencode\aiia-deps\production-provenance.json` and `production-advisories.json`. This point-in-time result does not cover Unity, the operating system, external services, or later advisories.
