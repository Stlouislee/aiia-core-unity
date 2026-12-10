# 2.0 Validation Report

## Executed checks

| Check | Evidence |
|---|---|
| .NET tests | `Scripts~/Test-DotNet.ps1` executed the four Release suites on 2026-12-09: Core 196 + A2A 173 + Security 21 + ToolGeneration 5 = **395 passed, 0 failed**. This includes the explicit public-baseline update, concurrent follow-up/cancellation regressions, numeric JSON-RPC IDs, bounded A2A retention and bounded completed-action handles. TRX files: `%LOCALAPPDATA%\Temp\opencode\aiia-dotnet-validation`. |
| Dependency lock and review | Locked restore passed for four projects, with 41 shipped DLLs and 20 test packages checked. All 41 DLLs matched official NuGet assets. The point-in-time NuGet advisory scan found `CVE-2026-26127`; upgrading `Microsoft.Bcl.Memory` to 10.0.4 cleared it. Distribution/license review remains open. See [dependency evidence](../DependencyLock/README.md). |
| Unity consumer import | Unity **6000.2.14f1** imported and compiled the current tree, including the agentic-application additions, on 2026-12-06. Log: `%LOCALAPPDATA%\Temp\opencode\aiia-unity-validation\import.log`. The script printed `UNITY_GATE_PASS` for import/compile only. This is not a Player, IL2CPP, or device claim. |
| Dynamic tool generation | Both built-in examples generated direct invokers and compiled. The manifest and the generated `livelink_echo` direct invoker were checked by the Windows build and smoke. |
| IL2CPP negative build | A WebGL validation project intentionally defined a `ref` tool. Tool-cache/direct-invoker coverage mismatch raised `BuildFailedException`; Unity recorded build failure and no Player was emitted. |
| Official Unity EditMode Test Runner | `Scripts~/Validate-Unity.ps1 -RunEditModeTests -RunPlayModeTests` printed `UNITY_GATE_PASS: 32 EditMode tests, 0 failures`. This includes the delete/tombstone regression with explicit approval. Latest XML: `%LOCALAPPDATA%\Temp\opencode\aiia-hosting-validation-dec09-retention\editmode-results.xml`. |
| Official Unity PlayMode Test Runner | The latest 2026-12-09 run printed `UNITY_GATE_PASS: 19 PlayMode tests, 0 failures`. It includes lifecycle and reference-app checks plus thread-pool tool discovery/invocation returning to the Unity main thread, production entity-target deny/allow, unknown-profile denial, and per-request token budgets preserving the English reply/JSON/usage on both consecutive turns. XML: `%LOCALAPPDATA%\Temp\opencode\aiia-hosting-validation-dec09-retention\playmode-results.xml`. These are Editor PlayMode results, not Player or Quest coverage. |
| Hello Agent sample import then Play | `Scripts~/Validate-Unity.ps1 -RunHelloAgentSamplePlay` printed `UNITY_GATE_PASS: imported Hello Agent PlayMode, 1 tests, 0 failures`. Package Manager imported the sample to `Assets/Samples/AIIA for Unity/2.0.0/Hello Agent`. `HelloAgentSamplePlayTests.ImportedSample_PlayReturnsScriptedSceneDescription` passed. XML: `%LOCALAPPDATA%\Temp\opencode\aiia-unity-validation\hello-agent-play-results.xml`. Editor PlayMode only, not a Player. |
| Custom Unity Editor behavior smoke | **31 passed**, 0 failed. This is a separate custom harness, not the official Test Runner suite. |
| Windows x64 Mono Player | Built and ran a generated `livelink_echo` invocation inside the Player with exit 0 and no native crash markers. The gate requires a generated invoker, the invocation success record, and a clean process exit. |

`Scripts~/Restore-And-Validate-Dependencies.ps1`, `Scripts~/Test-DotNet.ps1` and `Scripts~/Validate-Unity.ps1 -BuildWindows -RunEditModeTests` are the repeatable gates. The official EditMode run produced a fresh non-empty XML report on this machine; the earlier license failure is resolved. The validation projects and runtime logs were created under `%LOCALAPPDATA%\Temp\opencode`; they are not package assets.

## Support claims

A platform is supported only when this file records both a build and a run. Every other row is a non-claim.

| Supported | Build+run evidence |
|---|---|
| Windows x64 Mono / Unity 6000.2.14f1 | Player build and `AIIA_PLAYER_SMOKE_PASS` for `livelink_echo`. Not IL2CPP. |
| WebGL IL2CPP capability smoke | Build plus local headless Chrome `WEBGL_GENERATED_CAPABILITY_PASS`. A later player also executed `npc-a__say` and `npc-b__say`. Not a deployed Gateway, Android device, or Quest run. |

Not supported: Windows IL2CPP, Android device, Quest, iOS, visionOS, macOS, and Linux. `deviceRunValidated` and `questRunValidated` are false. Do not read the APK as XR support.

## Evidence, including non-claims

The package minimum is Unity **6000.2.14f1**. An Editor import checks package compatibility for that Editor version. It is not a platform support claim.

| Target | Status |
|---|---|
| Windows x64 Mono / Unity 6000.2.14f1 | Rebuilt and smoked on 2026-12-06. `Scripts~/Validate-Unity.ps1 -BuildWindows` printed `UNITY_GATE_PASS` for the Mono Player build and for `AIIA_PLAYER_SMOKE_PASS` (`livelink_echo`). This is not an IL2CPP claim. |
| Windows IL2CPP | Not available. The installed Windows playback module contains only Mono variations. |
| Android ARM64 IL2CPP APK | 2026-12-07 `Scripts~/Validate-QuestGate.ps1 -BuildOnly` produced the APK. `build-android-il2cpp-status.json` reports `Succeeded`, `il2cpp: true`, `agentTurnSmokeIncluded: true`, `instanceActionCodeIncluded: true`, `instanceActionRuntimeValidated: false`, `deviceRunValidated: false`, and `questRunValidated: false`. APK inspection found `lib/arm64-v8a/libil2cpp.so`, the launcher `com.unity3d.player.UnityPlayerGameActivity`, and `AIIA_ANDROID_AGENT_TURN_PASS`, `aiia_smoke_run_id`, `npc-a__say`, and `npc-b__say` in `global-metadata.dat`. APK: `%LOCALAPPDATA%\Temp\opencode\aiia-unity-validation\Build\Validation\AndroidIl2cpp\AIIAValidation.apk`. |
| macOS and Linux Players | No build or runtime validation. |
| Android / Quest | Android ARM64 IL2CPP APK build succeeded on this machine. Quest/device execution did not. `Scripts~/Validate-QuestGate.ps1` still fails closed without a connected device and an agent-turn log. Do not read the APK as XR support. |
| iOS / visionOS | No build or physical-device execution. |
| WebGL | Unity 6000.2.14f1 produced an IL2CPP WebGL build. Local headless Chrome loaded the build and executed the generated `livelink_echo` capability. `Scripts~/Validate-WebGlInstanceActions.ps1` later printed `UNITY_GATE_PASS` and `WEBGL_INSTANCE_ACTION_IL2CPP_PASS`. The browser log contains `AIIA_INSTANCE_ACTION_IL2CPP_PASS: npc-a__say={"speaker":"npc-a","voice":"alpha"} npc-b__say={"speaker":"npc-b","voice":"beta"}`. Runtime status keeps `instanceActionRuntimeValidated: false`, `deviceRunValidated: false`, and `questRunValidated: false`. This is WebGL IL2CPP execution, not an Android or Quest device run. There is no end-to-end browser/Gateway deployment evidence; native listeners are unavailable in the Player. |
| MCP | 2025 contract tests and the official C# SDK Streamable HTTP loopback smoke passed; legacy SSE has a separate wire test. On 2026-12-07 `Scripts~/Validate-McpSampleCall.ps1` printed `UNITY_GATE_PASS`: the Python sample called a running Unity Editor listener with `POST http://127.0.0.1:8081/mcp`. `initialize` returned `Unity LiveLink MCP Server`, `tools/list` included `livelink_echo`, and the run did not recreate `__pycache__`. |
| A2A | 173 tests passed, including INPUT_REQUIRED continuation, two concurrent follow-ups executing exactly once without losing their artifacts, cancellation while waiting for the task lock, and numeric JSON-RPC IDs on success/error/SSE. Idle/task capacity plus history/artifact/context/rate-limit retention have explicit tests; completed `ActionRuntime` handles have a separate capacity/TTL policy. Agent-session history retention, replay/idempotency across restarts, and hosted-model multimodal continuation remain unimplemented or unvalidated. This is a JSON-RPC subset, not the full 11-operation v1.0 API. Earlier official Python SDK `a2a-sdk==1.0.3` loopback checks still cover card resolution, Send, Stream, GetTask and CancelTask. No official TCK or device run. |
| Remote Gateway | Core HTTP and discovery fixtures passed. No deployed Gateway, browser runtime or multi-device reconnect/soak evidence. |

Production sign-off remains gated on real runtime tests for each platform claimed, deployed Gateway validation, redistribution/license review, and a load/soak run with target scene and hardware. See [Production Plan](../PRODUCTION_PLAN.md) for acceptance criteria.

### Quest scripted agent turn (#93)

```powershell
pwsh -NoProfile -File "Scripts~/Validate-QuestGate.ps1" -BuildOnly
pwsh -NoProfile -File "Scripts~/Validate-QuestGate.ps1" -DeviceSerial "<authorized Quest serial>"
```

The build-only command builds an Android ARM64 IL2CPP APK with an `EmbeddedAgentRuntime` and a keyless `ScriptedAgentTurnClient` in its smoke scene. To run it, connect a Quest in Developer Mode and accept USB debugging. The gate selects the headset by ADB serial, installs the freshly built validation APK, and launches it with a unique run ID. It writes a device result only after Unity logs `AIIA_ANDROID_AGENT_TURN_PASS` for that run ID. The JSON records the headset model, APK SHA-256, and matching log. This exercises the scripted agent turn on the headset; it does not cover OpenXR input or rendering, real sensors, or a hosted model.

### Short load sample

The official Python SDK sent 1,024 blocking echo requests from 16 concurrent workers to the loopback .NET A2A host. All replies matched; 22.47 s elapsed with p50/p95/p99 of 317.4/481.0/540.5 ms. This is a single local transport sample. It does not measure Unity frame time, model latency, memory stability or target-device soak.

### Local evidence files

Relative to `%LOCALAPPDATA%\Temp\opencode`: `aiia-dotnet-validation/*.trx`, `aiia-unity-validation/editmode-results.xml`, `aiia-unity-validation/editmode.log`, `aiia-unity-validation/production-smoke-final.log`, `aiia-production-final-9/player-smoke.log`, `aiia-production-final-7/negative-aot-webgl.log`, `aiia-production-final-6/webgl-browser-final.log`, and `aiia-a2a-peer/peer-results.log`. The Windows Player's staged `Microsoft.Bcl.Memory.dll` hash matched the patched package DLL.
