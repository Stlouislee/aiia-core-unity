# AIIA Architecture

## 1. Scope

AIIA is a portable capability and agent runtime with a Unity SDK. MCP, A2A and WebSocket are adapters over capabilities; they do not define what a local capability is. Unity is the first device/environment implementation, not the boundary of the portable contracts.

This document describes the current 2.0 implementation. A transport-neutral API or a passing .NET test is not evidence that every Player, IL2CPP target or device has been validated. See [Validation](validation.md) for the executed evidence and open gates.

## 2. Assembly boundaries

| Assembly | Responsibility | UnityEngine dependency |
|---|---|---|
| `AIIA.Core` | Capability, execution, agent, platform, connectivity and scene contracts | None (`noEngineReferences: true`) |
| `LiveLink` | Unity scene operations, capability provider, composition root and protocol adapters | Yes |
| `LiveLink.AgentRuntime` | Microsoft Agent Framework backend, remote MCP/A2A and the Unity component facade | Yes; portable contracts remain in Core |
| `LiveLink.Gltf` | Optional `spawn_gltf` asset provider | Yes; compiled only when glTFast is installed |
| `LiveLink.Editor`, `LiveLink.AgentRuntime.Editor` | Inspectors, tool discovery and build-time registration | Editor only |

`LiveLinkManager` remains the Unity composition root. Existing MonoBehaviour fields and public helpers are retained while execution moves behind `Capabilities`.

The portable core deliberately has no HTTP listener, Unity API or protocol DTO dependency. `RemoteCapabilityProvider` depends on `IRemoteCapabilityConnection`, not on a concrete gateway.

## 3. Execution paths

```mermaid
flowchart LR
    subgraph Embedded["Embedded Agent"]
        MAF["Microsoft Agent Framework"]
        AIF["CapabilityAIFunction"]
        MAF --> AIF
    end

    MCP["MCP HTTP / legacy SSE"] --> MCPAdapter["LiveLinkMcpProtocolAdapter"]
    WS["Legacy WebSocket commands"] --> WSAdapter["Command -> capability mapping"]
    A2A["A2A host"] --> A2AAdapter["A2A turn adapter"]
    AIF --> CR["CapabilityRuntime"]
    MCPAdapter --> CR
    WSAdapter --> CR
    A2AAdapter --> CR

    CR --> Policy["Effect + dynamic exposure policies"]
    Policy --> Provider["LiveLinkCapabilityProvider"]
    Provider --> Scheduler["IExecutionScheduler"]
    Scheduler --> Kernel["Unity execution kernel"]
    Kernel --> Scene["Scene / resources / assets / dynamic tools"]

    Remote["RemoteCapabilityProvider"] --> Outbound["Injected IRemoteCapabilityConnection"]
    CR --> Remote
```

### Embedded agent

The `InProcess` path has no `McpClient`, listener, localhost serialization, health probe, MCP session or HTTP reconnect requirement. It discovers descriptors through `CapabilityRuntime.ListCapabilities`, creates `CapabilityAIFunction` adapters and invokes the same policy pipeline as every other caller.

`AgentLocalCapabilityTransport.LocalMcp` is an explicit compatibility mode. It starts or waits for the loopback MCP server and uses the existing Streamable HTTP client path. Auto-start, readiness and transport timeout settings apply only to that mode.

### External protocols

- **MCP** remains a JSON-RPC 2.0 server with Streamable HTTP and legacy SSE transports. `tools/list` and `tools/call` adapt through capability discovery and policy. Resource, prompt and dynamic-tool IDs are preserved.
- **WebSocket** keeps the legacy `CommandPacket`/`ResponsePacket` wire shape. Commands are translated to capability calls so they no longer bypass authorization.
- **A2A** hosts JSON-RPC methods over HTTP, with an agent card, task state and optional SSE streaming. Each turn carries an authenticated principal and an explicit mutation decision into the agent runtime.

### Migration note

`LiveLinkMcpProtocolAdapter` preserves legacy tool IDs and the MCP tool response envelope. In-process commands, resource reads, dynamic invocation and optional glTF loading return protocol-neutral data. Read [Capability Runtime & Migration](capability-runtime.md) for 2.0 policy, session, timeout and routing changes.

## 4. Capability contracts

`CapabilityDescriptor` contains:

- stable `Id` and `Version`;
- description and JSON input/output schemas;
- `ExecutionAffinity` (`MainThread`, `Background`, `Any`, `Remote`);
- `CapabilityEffect` (`ReadOnly`, `StateMutation`, `ExternalSideEffect`);
- device/provider location added by the runtime registration.

`CapabilityRequest` carries the device `Target`, JSON arguments, timeout, optional request/idempotency keys and a trusted `CapabilityCallContext`. `CapabilityRuntime` performs discovery, routing, policy checks on both listing and invocation, timeout, cancellation and error normalization.

A policy-hidden capability cannot be invoked by guessing its name: `InvokeAsync` finds the descriptor and evaluates policies again. The default effect policy is independent of transport. Dynamic tools additionally retain visibility, allow/deny, category/tag and consumer mutation policy.

### Device addresses

```text
aiia://local/spawn_object
aiia://quest-01/scene/spawn
aiia://desktop-01/camera/capture
```

A multi-segment URI path maps to a dot-separated capability ID. A plain `Target` selects a device and preserves `Id`. `RemoteCapabilityProvider` accepts an injected `IRemoteCapabilityConnection`; HTTP/WebSocket gateway orchestration is intentionally not hardcoded into Core.

### Outcomes and retries

`CapabilityResult.Outcome` distinguishes:

- `Succeeded` — the operation completed;
- `Failed` — a definite failure;
- `Unknown` — dispatch may have occurred but no final outcome was observed.

A timeout after dispatch, a transport failure after sending, or a corrupt 2xx response is `Unknown`. A pre-dispatch cancellation or validation failure is a definite error. Automatic retry is opt-in through `ICapabilityRetryPolicy`; mutations and external side effects are not retried without an idempotency key.

## 5. Identity and authorization

Trusted identity is created by the host or adapter, not by a serialized argument or a self-declared request header. The legacy `X-LiveLink-Consumer` header is not an authorization mechanism.

- In-process agent calls use an authenticated host context.
- Network MCP/WebSocket callers use external contexts and still pass through the same effect/dynamic policies.
- The optional `LocalMcp` compatibility path uses a random, unserialized per-process credential shared by the manager and client. It preserves legacy embedded visibility without trusting a caller-declared role string.
- A2A turns bind the authenticated principal, context, task and session. A turn can mutate the scene only when the principal is authenticated and the agent, A2A host and Unity host all grant mutation.
- Unclassified downstream MCP or delegation tools are treated as potentially effectful and are denied to restricted A2A turns.

WebSocket and A2A listeners default to loopback and require authentication for non-loopback clients. Native MCP listens only on loopback. Browser requests with unlisted origins are rejected before dispatch.

Inbound WebSocket payloads default to a 1 MiB limit and MCP bodies to 4 MiB; limits are checked before allocation. Production deployments should use a credential provider rather than serializing production API keys into ScriptableObjects or players.

## 6. Scheduler

`IExecutionScheduler` is engine-independent. `DirectExecutionScheduler` serves plain .NET hosts; `UnityMainThreadScheduler` forwards to `MainThreadDispatcher`.

The Unity queue provides:

- a bounded pending-operation count (default 1024);
- `Task<T>` dispatch with cancellation and exception completion;
- cancellation of queued waiters during clear, and cancellation of queued/running work on shutdown or subsystem reset;
- an independent bound on started asynchronous operations;
- no separate `_queued` flag, eliminating the check/set lost-wakeup race;
- both a per-frame operation cap and a best-effort time budget (default 1 ms);
- continued Unity synchronization-context capture for async main-thread tools.

The time budget cannot preempt a running Unity API operation. Large scans and imports must cooperate with the scheduler; cancellation signals running operations that support it.

## 7. Scene observation and recovery

`SceneScanner` is the authoritative Unity scene observation service. UUIDs identify entities within an incarnation. Scene dump and sync packets carry `device_id`, `logical_scene_id`, `scene_incarnation_id` and `revision`, with `scene_id` retained for older clients.

Delta detection compares:

- world position and rotation;
- local scale;
- name;
- parent UUID;
- active state;
- object creation and removal.

`SyncPacket.changes` preserves the order of updates and tombstones. The older object lists remain for compatibility. `SceneRevisionLog` has bounded history and `GetChangesSince(afterRevision)` returns later changes or requests a replacement snapshot. Each device remains authoritative for its own scene.

Scene mutation results may include `committed_revision`, allowing an agent or client to join a command result with the subsequent delta stream without a race.

## 8. Agent backend and sessions

`AIIA.Core.Agent.IAgentRuntime` exposes AIIA-owned request/result/event contracts. Microsoft Agent Framework remains the embedded backend; the existing `RunAsync(string)` API remains for compatibility.

Explicit session identifiers isolate external A2A/web callers from the local UI conversation instead of treating the MonoBehaviour instance as an implicit global conversation. Persistent history uses the same session namespace; a transport never shares one history file merely because it shares a process.

Turn permissions (`AllowA2AMutation`, principal authentication, context/task identity) are propagated through `CapabilityCallContext` on both local transports. A delegated A2A tool does not inherit more permission than the turn that invoked it.

## 9. Platform services

`UnityPlatformServices` centralizes scheduler, connection capabilities, storage and credentials. WebGL reports no native inbound hosting and `LiveLinkManager` refuses to create native MCP/WebSocket listeners there. In-process scene capabilities remain available; remote access requires a browser-compatible outbound connection implementation.

```text
Desktop/mobile/XR: local capabilities + optional native hosting + outbound clients
WebGL:             local capabilities + browser adapter + no native listener
```

This is a capability matrix, not a tested-device support list. Minimum Unity/IL2CPP/SDK/platform combinations require the validation matrix.

## 10. Optional glTF

Core does not depend on `com.unity.cloud.gltfast`. `LiveLink.Gltf` uses a version define and registers `spawn_gltf` only when glTFast 6.1 or later is present. Without it the tool remains discoverable for compatibility and returns an actionable optional-dependency error.

## 11. Dynamic tools and AOT

Attribute, cache and manifest discovery remain available. Runtime reflection is a development and controlled compatibility path. Build-time generated registration and typed invocation is the AOT-oriented path; methods that cannot be generated safely are reported rather than silently assumed safe.

The build preprocessor compares the generated registration with the tools visible to the target build and fails an **IL2CPP** Player build when coverage is incomplete. `link.xml` can reduce stripping incidents but does not prove IL2CPP/AOT correctness.

## 12. Gateway boundary

The repository provides the outbound contract and an HTTP JSON implementation, not a production Gateway deployment. A Gateway is responsible for:

- authenticating and authorizing devices and callers;
- TLS termination;
- capability discovery aggregation and generation/TTL semantics;
- request/idempotency propagation and outcome reconciliation;
- multi-device routing and observability.

`HttpRemoteCapabilityConnection` uses an API root: `GET capabilities` and `POST devices/{deviceId}/capabilities/{capabilityId}/invoke` below that root. HTTPS is required except for explicit loopback development endpoints.

## 13. Validation layers

| Layer | Current source/command |
|---|---|
| Portable Core | `Tests~/Core.Tests` |
| A2A and protocol regressions | `Tests~/A2A.Tests` |
| Security/authorization regressions | `Tests~/Security.Tests` |
| Emitter/generator | `Editor/Tools/Tests~` |
| Unity import/compile | `Scripts~/Validate-Unity.ps1` against a separate consumer project |
| Unity scene/dispatcher | Official Unity EditMode suite (31/31) plus the custom Editor smoke |
| Player/IL2CPP/device | Separate build and device matrix; never inferred from .NET tests |

The manual Unity CI workflow requires a self-hosted runner with a valid license. Android/Quest, iOS, WebGL, visionOS, disconnect/reconnect and multi-device claims remain unverified until their actual build/device jobs run.

## 14. Known architectural limits

- There is no bundled production Gateway, service discovery or multi-tenant identity provider.
- Native listeners are unavailable in WebGL; no browser WebSocket adapter is shipped.
- The legacy WebSocket command surface is compatibility, not the preferred API for new integrations.
- Dynamic tool reflection remains available and is not equivalent to generated AOT coverage.
- Scene recovery is revision-based observation, not full event sourcing or durable persistence.
- IL2CPP Players and physical devices remain release gates outside the current evidence set; the official EditMode suite passes locally.
