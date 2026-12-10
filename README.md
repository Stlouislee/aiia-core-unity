# AIIA for Unity

AIIA is a Unity SDK for **agent-enabled interactive applications**. An agent is a runtime participant: the application declares context, events, entities and actions, and the agent perceives, decides and acts inside those boundaries.

Unity is the current host. Games, XR, education, training, digital twins and visualization are the applications. MCP, A2A and WebSocket remain adapters over the same capability runtime; they are not the product.

## What you can build

- **Context-aware assistant.** Ask about the object in front of the user, with selection and application state attached to the turn. Start with [Hello Agent](Samples~/HelloAgent/README.md).
- **Adaptive tutor.** A wrong step publishes an application event. A trigger, not every event, starts a run and returns structured feedback. Follow the [Tutor Lite tutorial](Documentation~/tutorials/tutor-lite.md).
- **Scene copilot.** The agent proposes a plan. The application approves it, then an action handle reports progress and can be cancelled. Follow the [Scene Design Copilot tutorial](Documentation~/tutorials/scene-design-copilot.md).
- **Multi-agent simulation.** Teacher, student and robot agents keep separate identities, tool profiles and sessions. Follow the [multi-agent tutorial](Documentation~/tutorials/multi-agent.md).

The package name remains `com.livelink.core`. `AIIA.Core` has no `UnityEngine` reference. Android, Quest, iOS and visionOS are not supported until a build-and-run is recorded in [Validation](Documentation~/validation.md).

LiveLink remains the capability runtime underneath: scene, asset and application operations are portable capabilities, reached by an embedded agent, MCP clients, A2A peers and WebSocket clients through one authorization path.

Version **2.0.0** keeps the existing Unity components, tool IDs and wire formats while moving execution behind `AIIA.Core.Capabilities`. The old localhost MCP hop is no longer required for the embedded agent: the default `InProcess` transport calls the capability runtime directly.

> **Status:** the package targets Unity **6000.2.14f1**. The portable .NET suites, Unity import/compile, Unity EditMode (32/32) and PlayMode (16/16), a Windows Mono Player smoke and a local WebGL IL2CPP browser smoke have passed. Android device/Quest runs, iOS/visionOS, Windows IL2CPP, deployed Gateway topologies and production soak are **not** validated. An Android IL2CPP APK build is not a device or XR claim. See [Validation](Documentation~/validation.md).

> **Upgrading from 1.x?** External mutation and external side effects now require explicit host opt-in; the embedded agent defaults to `InProcess`; native MCP is loopback-only; non-loopback WebSocket hosting requires a bearer validator; and scene clients should store the incarnation ID and revision. See the [migration guide](Documentation~/capability-runtime.md#7-20-migration).

## Why LiveLink

- **One capability surface.** A scene operation is implemented once and exposed to in-process code, the embedded agent, MCP, A2A and WebSocket without copying business logic into each protocol adapter.
- **No mandatory localhost server.** The embedded agent discovers and invokes Unity capabilities in process. `LocalMcp` remains available as an explicit compatibility mode.
- **Transport-neutral authorization.** Every transport supplies a trusted `CapabilityCallContext`; callers cannot grant themselves permissions with a header or JSON argument.
- **Effect-aware defaults.** Read-only capabilities work by default. State mutation and external side effects are denied unless the host enables them for that transport.
- **Portable core.** `AIIA.Core` has no `UnityEngine` reference, so contracts, scheduling and remote routing can be reused by non-Unity hosts.

## Architecture

```mermaid
flowchart LR
    subgraph Clients["Callers"]
        Agent["Embedded Agent<br/>Microsoft Agent Framework"]
        McpClient["MCP Client"]
        A2AClient["A2A Peer"]
        WsClient["WebSocket Client"]
        AppCode["Unity App Code"]
    end

    subgraph Adapters["Protocol Adapters"]
        InProc["CapabilityAIFunction<br/>(InProcess)"]
        McpAdapter["MCP adapter<br/>/mcp, /sse"]
        A2AAdapter["A2A host<br/>/a2a"]
        WsAdapter["Legacy WS commands"]
    end

    subgraph Core["AIIA.Core"]
        Runtime["CapabilityRuntime"]
        Policy["Effect + exposure policies"]
        Scheduler["IExecutionScheduler"]
        Remote["RemoteCapabilityProvider"]
    end

    subgraph Unity["Unity Runtime"]
        Provider["LiveLinkCapabilityProvider"]
        Scene["SceneScanner / scene services"]
        Tools["Built-in + dynamic tools"]
        Gltf["Optional glTF provider"]
    end

    Agent --> InProc
    McpClient --> McpAdapter
    A2AClient --> A2AAdapter
    WsClient --> WsAdapter
    AppCode --> Runtime
    InProc --> Runtime
    McpAdapter --> Runtime
    A2AAdapter --> Runtime
    WsAdapter --> Runtime
    Runtime --> Policy --> Provider
    Runtime --> Scheduler
    Runtime --> Remote
    Provider --> Scene
    Provider --> Tools
    Provider --> Gltf
```

The runtime performs discovery, policy checks on both listing and invocation, timeout/cancellation handling and error normalization. A capability hidden from `tools/list` cannot be invoked by guessing its ID.

### Execution paths

| Caller | Entry point | Local execution |
|---|---|---|
| Unity script | `LiveLinkManager.Capabilities` | Direct provider call; main-thread work is scheduled |
| Embedded agent, `InProcess` | `CapabilityAIFunction` | Direct provider call; no listener, HTTP client, health probe or MCP session |
| Embedded agent, `LocalMcp` | Loopback MCP client | Compatibility path through `POST /mcp` |
| MCP client | `POST /mcp` (Streamable HTTP) or legacy `GET /sse` | Same `CapabilityRuntime` and policies |
| A2A client | `POST /a2a` | Same runtime, with the authenticated A2A principal and turn permissions |
| WebSocket client | `ws://host:port/` | Legacy command packets are translated to capability calls |
| Remote device | `RemoteCapabilityProvider` | Injected `IRemoteCapabilityConnection`; the runtime invokes the connection whose descriptors it authorized |

## Feature highlights

- **Capability Runtime** — descriptors, device addressing, JSON schemas, effects, timeouts, cancellation, retries and an optional read-only result cache.
- **Embedded agent** — Microsoft Agent Framework backend with in-process Unity tools, downstream MCP servers and remote A2A delegation.
- **MCP 2025** — Streamable HTTP and legacy SSE transports, initialization/session validation, resources, tools and prompts.
- **A2A v1.0** — agent card discovery, `SendMessage`, `SendStreamingMessage`, `GetTask`, `CancelTask`, task isolation and authenticated hosting.
- **WebSocket bridge** — full scene dump, delta/revision sync, commands and responses with the 1.x wire shape preserved.
- **Scene recovery** — `(device, logical scene, incarnation, revision)` identity with ordered changes and snapshot fallback.
- **Dynamic tools** — attribute, manifest and build-time cache discovery plus generated direct invokers for AOT-oriented builds.
- **Platform services** — scheduler, connection capabilities, storage and credential abstractions; WebGL reports no native inbound listener.

## Installation

### Unity Package Manager (Git URL)

1. Open **Window > Package Manager**.
2. Click **+** and choose **Add package from git URL...**.
3. Enter:

   ```text
   https://github.com/Stlouislee/aiia-core-unity.git
   ```

4. Wait for the package and its Newtonsoft.Json dependency to import.

### Manual installation

Copy this repository into `Packages/com.livelink.core/`. The Microsoft Agent Framework and MCP client assemblies are vendored under `Runtime/Plugins/AgentFramework`; no NuGet tooling is required in Unity.

## Quick start

### 1. Add the scene bridge

- Use **LiveLink > Create Manager**, or add `LiveLinkManager` to a GameObject.
- Keep **Auto Start** enabled to start the WebSocket and MCP listeners on Play.
- Defaults: WebSocket port `8080`, MCP port `8081`, both bound to loopback.

Minimal inspector configuration:

| Field | Default | Purpose |
|---|---|---|
| `Port` | `8080` | WebSocket listener port |
| `MCP Port` | `8081` | MCP HTTP listener port |
| `Enable MCP Server` | `true` | Start the MCP listener |
| `Auto Start` | `true` | Start listeners on Play |
| `Scope` | `WholeScene` | Scan the full hierarchy or a target root |
| `Sync Frequency` | `10` | Scene sync rate; `0` means manual |
| `Delta Sync` | `true` | Send only changed objects |
| `Allow External State Mutations` | `false` | Permit external scene writes |
| `Allow External Side Effects` | `false` | Permit external side-effecting capabilities |

### 2. Call a capability from Unity code

```csharp
using AIIA.Core.Capabilities;

CapabilityResult result = await manager.Capabilities.InvokeAsync(
    new CapabilityRequest
    {
        Id = "scene_dump",
        Target = "local",
        ArgumentsJson = "{}",
        Context = CapabilityCallContext.CreateInProcess(
            principalId: "local-game-code",
            allowStateMutation: false,
            allowExternalSideEffects: false)
    },
    cancellationToken);
```

`OutputJson` is protocol-neutral JSON. MCP envelope fields such as `content` and `isError` are created only by the MCP adapter.

### 3. Add the embedded agent

1. Create a config asset with **LiveLink > Create Agent Runtime Config**.
2. Add `EmbeddedAgentRuntime` to a GameObject and assign the config plus a `LiveLinkManager`.
3. Set `AgentRuntimeConfig.Model` and either an API key environment variable or `SetApiKey`/`SetCredentialProvider` at runtime.
4. Enter Play Mode. With the default `LocalCapabilityTransport.InProcess`, the agent discovers Unity capabilities without starting a local MCP server.

```csharp
AgentResponse response = await agentRuntime.RunAsync("Describe the objects in front of the camera.");
Debug.Log(response.Text);
```

Key config fields:

| Field | Default | Notes |
|---|---|---|
| `AgentName` | `LiveLink Agent` | Logical agent name |
| `ApiEndpoint` | empty | Empty uses the default OpenAI endpoint; set a custom OpenAI-compatible URL otherwise |
| `Model` | `gpt-4o-mini` | Model identifier |
| `PreferEnvironmentApiKey` | `true` | Read the key from the configured environment variable first |
| `ApiKeyEnvironmentVariable` | `OPENAI_API_KEY` | Environment variable name |
| `EnableLocalLiveLinkMcp` | `true` | Serialized compatibility name for "expose first-party Unity capabilities" |
| `LocalCapabilityTransport` | `InProcess` | `LocalMcp` is the compatibility alternative |
| `AllowSceneMutationTools` | `true` | Applied when the agent builds its tool list; reinitialize after changing |
| `EnablePersistentChatHistory` | `false` | Persist history under `Application.persistentDataPath` |
| `ExternalMcpServers` | empty | Additional HTTP or stdio MCP servers |
| `RemoteA2AAgents` | empty | Remote A2A peers exposed as delegation tools |
| `A2AHostConfig` | disabled | Host this agent as an A2A endpoint |

See [Embedded Agent](Documentation~/embedded-agent.md) and the [API reference](Documentation~/EmbeddedAgentRuntime-API.md) for lifecycle, streaming, history and security details.

### 4. Connect an MCP client

The native MCP listener is loopback-only:

```text
http://127.0.0.1:8081/mcp
```

Start with `initialize`, send `notifications/initialized`, then call `tools/list` or `tools/call`. Supported protocol versions are `2025-11-25` (latest), `2025-06-18` and `2025-03-26` (legacy default). An unsupported version in `initialize` is negotiated down to `2025-11-25`; a later request whose header disagrees with the negotiated version is rejected. A legacy SSE endpoint is available at `GET /sse`.

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"my-client","version":"1.0.0"}}}
```

`MCP-Session-Id` is returned by Streamable HTTP initialization and must be sent on later requests. Session identifiers are protocol state, not authentication. See [MCP Protocol](Documentation~/mcp-protocol.md).

### 5. Expose or call A2A agents

Enable **A2A Hosting** in the config asset to serve:

- `GET /.well-known/agent-card.json`
- `POST /a2a` (JSON-RPC 2.0)
- `GET /health`

The host binds loopback by default. Non-loopback binding requires an auth token or a custom authenticator; unauthenticated hosting is rejected. JSON-RPC requests must include `A2A-Version: 1.0`. External A2A callers get read-only turns unless `AllowExternalMutationTools` is enabled, the caller is authenticated, the embedded agent allows scene mutation, and the Unity host allows external mutation. Browser origins must be added to `A2AHostServer.AllowedOrigins`; the default list is empty.

Remote A2A peers configured in `RemoteA2AAgents` are wrapped as callable tools (for example `ask_openclaw`) for the embedded agent.

### 6. Route to a remote device

```csharp
// The host owns the HttpClient. https://gateway.example/v1/ is the production shape.
// Loopback tests use https://127.0.0.1/v1/ and ReferenceCapabilityGateway, not a deployed Gateway.
var codec = new AIIA.Core.Connectivity.JsonCapabilityWireCodec();
Func<CancellationToken, Task<string>> credentialProvider = _ => Task.FromResult("dev-token");
var connection = new HttpRemoteCapabilityConnection(
    new Uri("https://127.0.0.1/v1/"),
    httpClient,
    codec,
    credentialProvider);
var provider = new RemoteCapabilityProvider(connection);
runtime.RegisterProvider(provider, "device-a");
runtime.RegisterProvider(provider, "device-b");
await provider.RefreshAsync(CancellationToken.None);
CapabilityResult fromA = await runtime.InvokeAsync(new CapabilityRequest
{
    Id = "echo",
    Target = "device-a",
    ArgumentsJson = "{\"text\":\"a\"}"
}, CancellationToken.None);
```

`HttpRemoteCapabilityConnection` requires HTTPS except for explicit loopback development endpoints. Discovery is cached per connection, principal, origin and authentication state. A timeout or broken response **after dispatch** returns `Outcome = Unknown`; do not replay a mutation until the authoritative system is reconciled.

## Core concepts

### Capabilities

A `CapabilityDescriptor` declares:

- stable `Id` and `Version`;
- JSON `InputSchema` and `OutputSchema`;
- `ExecutionAffinity` — `Any`, `MainThread`, `Background` or `Remote`;
- `CapabilityEffect` — `ReadOnly`, `StateMutation` or `ExternalSideEffect`;
- the device/provider location added at registration.

A `CapabilityRequest` carries the target, JSON arguments, timeout, optional request/idempotency keys and a trusted `CapabilityCallContext`.

### Device addressing

```text
aiia://local/spawn_object
aiia://quest-01/scene/spawn
aiia://desktop-01/camera/capture
```

A multi-segment URI path maps to a dot-separated capability ID. A plain `Target` selects a device and keeps `Id` separate.

### Trusted identity and policy

`CapabilityCallContext` is created by the host or transport adapter, never by the caller's JSON. It records the origin, principal, session, authentication state and effect permissions. `DefaultCapabilityExecutionPolicy` enforces:

1. non-read-only capabilities require `AllowStateMutation`;
2. `ExternalSideEffect` capabilities additionally require `AllowExternalSideEffects`.

Dynamic tools also pass their existing visibility, allow/deny, category/tag and consumer mutation policy. In-process agent calls use an authenticated host context; network callers use external contexts. `X-LiveLink-Consumer` is not accepted as proof of identity.

### Deterministic outcomes

- Caller cancellation before dispatch is surfaced as cancellation, not `Outcome = Unknown`.
- Timeout after dispatch, a transport failure after sending, or a corrupt 2xx response is `Outcome = Unknown`.
- Automatic retries are opt-in. A mutation or external side effect is never retried without an idempotency key.
- The optional result cache stores successful read-only results only when a non-empty idempotency key is present, scoped to registration, device, capability/version, context, key and arguments.

## Transports

| Transport | Endpoint | Authentication | Notes |
|---|---|---|---|
| In-process | `LiveLinkManager.Capabilities` | Trusted host context | Default embedded-agent path; no server |
| MCP Streamable HTTP | `POST /mcp` | Loopback-only native listener; protocol session is not auth | `MCP-Protocol-Version`, `MCP-Session-Id`, 202 accepted responses |
| MCP legacy SSE | `GET /sse` then `POST /mcp?sessionId=...` | Same | Compatibility only |
| A2A | `POST /a2a` | Bearer token/authenticator required off loopback | Agent card, SSE streaming, task methods |
| WebSocket | `ws://host:port/` | Bearer validator required off loopback | Legacy scene dump, sync and command packets |
| Remote Gateway | Injected `IRemoteCapabilityConnection` | Deployment-specific; HTTPS required except loopback | Not a bundled gateway implementation |

### WebSocket security

- Loopback binding is the default. A non-loopback bind without `WebSocketCredentialValidator` fails at startup.
- `Authorization: Bearer <credential>` is validated by the host; LiveLink stores no credential.
- Browser `Origin` must exactly match an entry configured with `SetWebSocketAllowedOrigins(...)` (or the inspector list); an empty list rejects every supplied origin. Omitting `Origin` is normal for native clients and does not bypass bearer authentication.
- Defaults: 1 MiB message limit, 256 KiB frame limit, 32 connections, 16 fragments per message, 120 s idle timeout.
- `AllowUnauthenticatedLoopbackWebSocket` defaults to `true` for local development only.

### MCP and A2A browser boundaries

- MCP and A2A origins are exact-match allow lists; empty means no browser origin is allowed.
- MCP bodies are limited to 4 MiB and headers to 32 KiB before allocation.
- Native MCP cannot bind off loopback; use an authenticated, TLS-terminating Gateway for network access.
- A2A hosting with a single bearer token is a deployment convenience, not a multi-tenant identity system.

## Scene synchronization and recovery

`SceneScanner` is the authoritative observation service. Scene dump and sync packets carry:

```text
device_id, logical_scene_id, scene_incarnation_id, revision
```

`scene_id` remains for older clients. `SyncPacket.changes` preserves ordered upserts and tombstones; the legacy object lists remain for compatibility.

A client resumes with `GetChangesSince(afterRevision)` semantics:

- changes after the cursor are replayed in order;
- a gap or expired history returns `snapshot_required` so the client can take a full dump;
- entity IDs are incarnation-local; persisting an ID does not make it stable across scene reloads;
- each device is authoritative for its own scene.

## Dynamic tools and AOT

Annotated static methods, manifest assets and a build-time cache are all supported:

```csharp
[LiveLinkTool("my_gameplay_ping", Description = "Diagnostics", IsMutation = false)]
public static object Ping([LiveLinkToolParameter("text", Required = true)] string text)
    => new { echoed = text };
```

- **Editor cache:** **LiveLink > Rebuild Tool Cache** avoids startup reflection scans.
- **Manifest mode:** expose third-party methods without a `LiveLink.Tools` reference.
- **Generated direct invokers:** the build preprocessor emits typed registration and fails an **IL2CPP** Player build when generated coverage is incomplete. This is the AOT-oriented path; reflection remains a controlled fallback for Editor/Mono.
- **Exposure policy:** separate controls for embedded agent and external clients, with mutation gating and allow/deny/category/tag filters.

`link.xml` reduces stripping risk but does not prove IL2CPP correctness. See [Dynamic Tools](Documentation~/dynamic-tools.md).

## Platform support

| Target | Status |
|---|---|
| Unity 6000.2.14f1 Editor import/compile | Passed in a clean consumer project |
| Windows x64 Mono Player | Built; generated `livelink_echo` invocation and clean exit passed |
| WebGL IL2CPP | Built; local headless Chrome executed the generated capability, then `npc-a__say` and `npc-b__say`. Not an Android or Quest run. |
| Windows IL2CPP | Not built (installed playback module has Mono only) |
| Android ARM64 IL2CPP | APK built; no device run. Not XR support. |
| Meta Quest | No device agent turn. Not supported. |
| iOS / visionOS | No build or physical-device run |
| macOS / Linux Players | No build or runtime validation |
| Deployed Gateway / multi-device soak | No production topology or long-running load evidence |

Native inbound listeners are unavailable in WebGL. In-process scene capabilities still work there; remote access requires a browser-compatible outbound adapter.

## Documentation

| Document | Contents |
|---|---|
| [Agentic application](Documentation~/agentic-application.md) | Context, events, actions, entities, approval and samples |
| [Architecture](Documentation~/architecture.md) | Assembly boundaries, execution paths, identity, scheduler, scene recovery, platform services |
| [Capability Runtime & Migration](Documentation~/capability-runtime.md) | Runtime API, remote providers, caching, 2.0 migration and security notes |
| [Embedded Agent](Documentation~/embedded-agent.md) | Configuration, lifecycle, MCP/A2A integration, history, security |
| [EmbeddedAgentRuntime API](Documentation~/EmbeddedAgentRuntime-API.md) | Public methods, properties, events and streaming |
| [MCP Protocol](Documentation~/mcp-protocol.md) | Transport, sessions, resources, tools, prompts, errors |
| [WebSocket API](Documentation~/websocket-api.md) | Wire schemas, sync/recovery, commands, clients |
| [Dynamic Tools](Documentation~/dynamic-tools.md) | Attributes, manifests, cache, generated invokers, exposure policy |
| [Validation](Documentation~/validation.md) | Executed checks, evidence and support matrix |
| [Production Plan](PRODUCTION_PLAN.md) | Release criteria and remaining blockers |
| [Changelog](CHANGELOG.md) | 2.0 behavior changes |
| [Dependency evidence](DependencyLock/README.md) | Locked DLLs, SBOM, CVE and license review status |

## Requirements

- Unity **6000.2.14f1** or newer for the validated feature set.
- `com.unity.nuget.newtonsoft-json` 3.0.2 (declared dependency).
- Optional: Unity glTFast 6.1+ for `spawn_gltf`; the core package does not depend on it.
- .NET 8 SDK only for the repository's standalone test projects, not for consuming the Unity package.

## Validation and known gaps

Executed on the current tree:

- 318 .NET tests passed: emitter/Roslyn 5, Core 139, A2A 153, Security 21.
- 41 shipped DLLs matched official NuGet assets; the `Microsoft.Bcl.Memory` advisory was cleared by upgrading to 10.0.4.
- Unity 6000.2.14f1 imported and compiled the package in a clean consumer project.
- The official Unity suites passed **32/32 EditMode** and **16/16 PlayMode** with fresh XML results.
- The custom Editor behavior smoke also passed 31/31, covering revision recovery, authorization and a real MCP C# SDK request.
- Windows Mono Player and WebGL IL2CPP build/browser smokes passed as described above.
- Official Python `a2a-sdk` 1.0.3 exercised agent-card discovery, `SendMessage`, streaming, `GetTask` and `CancelTask` against the production host over loopback.

Still open:

- Android/Quest, iOS, visionOS, Windows IL2CPP and real-device lifecycle/stripping behavior.
- A deployed Gateway, browser-to-Gateway path, multi-device reconnect and load/soak testing.
- Redistribution license and notice review for all bundled dependencies.
- Full A2A/Unity turn coverage with a hosted model (the peer fixture used an echo callback).

Do not treat a .NET test, Editor import or local browser smoke as evidence for a platform that was not built and run. See [Validation](Documentation~/validation.md) and [Production Plan](PRODUCTION_PLAN.md) for the exact gates.

## License

MIT License — see [LICENSE](LICENSE).

## Contributing

Issues and pull requests are welcome. Keep protocol compatibility, security defaults and the validation matrix honest when changing behavior.
