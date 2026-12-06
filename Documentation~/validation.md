# 2.0 Validation Report

## Executed checks

| Check | Evidence |
|---|---|
| .NET tests | **318 passed** and 0 failed: emitter/Roslyn 5, Core 139, A2A 153, Security 21. `Scripts~/Test-DotNet.ps1` produced four non-empty TRX files. Net8.0 test targets ran on a local .NET 8.0.34 runtime; the CI job installs the .NET 8 SDK. |
| Dependency lock and review | Locked restore passed for four projects, with 41 shipped DLLs and 20 test packages checked. All 41 DLLs matched official NuGet assets. The point-in-time NuGet advisory scan found `CVE-2026-26127`; upgrading `Microsoft.Bcl.Memory` to 10.0.4 cleared it. Distribution/license review remains open. See [dependency evidence](../DependencyLock/README.md). |
| Unity consumer import | Unity **6000.2.14f1** imported and compiled the package in a clean project without glTFast. A prior optional-consumer smoke also compiled with glTFast 6.1.0; it did not import a model at runtime. |
| Dynamic tool generation | Both built-in examples generated direct invokers and compiled. The manifest and the generated `livelink_echo` direct invoker were checked by the Windows build and smoke. |
| IL2CPP negative build | A WebGL validation project intentionally defined a `ref` tool. Tool-cache/direct-invoker coverage mismatch raised `BuildFailedException`; Unity recorded build failure and no Player was emitted. |
| Official Unity EditMode Test Runner | **31 passed, 0 failed** on Unity 6000.2.14f1. The fresh NUnit XML was produced by `Scripts~/Validate-Unity.ps1 -RunEditModeTests`; the earlier license failure is resolved. |
| Custom Unity Editor behavior smoke | **31 passed**, 0 failed. This is a separate custom harness, not the official Test Runner suite. |
| Windows x64 Mono Player | Built and ran a generated `livelink_echo` invocation inside the Player with exit 0 and no native crash markers. The gate requires a generated invoker, the invocation success record, and a clean process exit. |

`Scripts~/Restore-And-Validate-Dependencies.ps1`, `Scripts~/Test-DotNet.ps1` and `Scripts~/Validate-Unity.ps1 -BuildWindows -RunEditModeTests` are the repeatable gates. The official EditMode run produced a fresh non-empty XML report on this machine; the earlier license failure is resolved. The validation projects and runtime logs were created under `%LOCALAPPDATA%\Temp\opencode`; they are not package assets.

## Support and release matrix

The package minimum is Unity **6000.2.14f1**. An Editor import checks package compatibility for that Editor version; backend and platform support require their own evidence.

| Target | Status |
|---|---|
| Windows x64 Mono / Unity 6000.2.14f1 | Local build and narrow Player smoke passed. |
| Windows IL2CPP | Not built; the installed Windows playback module only contains Mono variants. |
| macOS and Linux Players | No build or runtime validation. |
| Android / Quest | Unity rejected the Android ARM64 IL2CPP build after preprocessing with `build target was unsupported`. No APK or attached device; IL2CPP runtime behavior, stripping and lifecycle are unverified. |
| iOS / visionOS | No build or physical-device execution. |
| WebGL | Unity 6000.2.14f1 produced an IL2CPP WebGL build. Local headless Chrome loaded the build and executed the generated `livelink_echo` capability. There is no end-to-end browser/Gateway deployment evidence; native listeners are unavailable in the Player. |
| MCP | 2025 contract tests and official C# SDK Streamable HTTP loopback smoke passed; old SSE response delivery is covered by a separate wire test. No MCP 2026 or third-party product certification. |
| A2A | Official Python SDK `a2a-sdk==1.0.3` passed Agent Card resolution, `SendMessage`, SSE `SendStreamingMessage`, `GetTask`, and `CancelTask` over loopback. The .NET fixture used the production `A2AHostServer` and an echo callback; no hosted model or full Unity A2A turn was exercised. |
| Remote Gateway | Core HTTP and discovery fixtures passed. No deployed Gateway, browser runtime or multi-device reconnect/soak evidence. |

Production sign-off remains gated on real runtime tests for each platform claimed, deployed Gateway validation, redistribution/license review, and a load/soak run with target scene and hardware. See [Production Plan](../PRODUCTION_PLAN.md) for acceptance criteria.

### Short load sample

The official Python SDK sent 1,024 blocking echo requests from 16 concurrent workers to the loopback .NET A2A host. All replies matched; 22.47 s elapsed with p50/p95/p99 of 317.4/481.0/540.5 ms. This is a single local transport sample. It does not measure Unity frame time, model latency, memory stability or target-device soak.

### Local evidence files

Relative to `%LOCALAPPDATA%\Temp\opencode`: `aiia-dotnet-validation/*.trx`, `aiia-unity-validation/editmode-results.xml`, `aiia-unity-validation/editmode.log`, `aiia-unity-validation/production-smoke-final.log`, `aiia-production-final-9/player-smoke.log`, `aiia-production-final-7/negative-aot-webgl.log`, `aiia-production-final-6/webgl-browser-final.log`, and `aiia-a2a-peer/peer-results.log`. The Windows Player's staged `Microsoft.Bcl.Memory.dll` hash matched the patched package DLL.
