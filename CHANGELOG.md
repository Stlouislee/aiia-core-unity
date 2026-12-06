# Changelog

All notable changes to Unity LiveLink will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [2.0.0] - 2026-12-06

### Production hardening and compatibility changes

- **Breaking:** version is 2.0.0; the minimum validated Unity line is Unity 6000.2.14f1. The old Unity 2020.3 declaration has been withdrawn because the async contracts and the actual dependency closure exceed it. This is a measured support-line change, not universal Player support.
- Legacy WebSocket commands now use the same Capability Runtime as MCP and in-process calls. External mutation/external effects are denied by default; legacy explicit opt-in and authenticated Origin/Bearer paths are required.
- A2A adds `GetTask`/`CancelTask`, JSONRPC card selection, `A2A-Version`, correct message/task stream shapes, authenticated principal-scoped sessions/history, task mismatch rejection and cancellation. External tools are limited by principal and are read-only by default.
- MCP 2025 adds negotiated `MCP-Session-Id`, initialize-first, HTTP 202 for notifications, protocol-version checks, browser Origin protection, correct unknown-tool `-32602`, resource deadlines and `listChanged=false`. Legacy SSE posts are acknowledged with HTTP 202 and receive JSON-RPC replies on the original event stream. Native MCP hosting is loopback-only; the process-local credential preserves embedded visibility, and LocalMcp carries the current A2A turn's restricted permissions.
- Scene recovery uses `(device, logical_scene, incarnation, revision)`, ordered changes and snapshot/delta joins. Mutation results can return committed revision; older `objects`/`removed_object_ids` projections remain available for compatible consumers. Unknown scene incarnation/history gaps request a new snapshot instead of applying partial state.
- Capability timeout includes explicit outcome-unknown, optional idempotency key, a no-default-retry policy, and a disabled-by-default principal-isolated bounded result cache for explicit idempotent read-only success results.
- Dynamic tool generation writes an ABI/target/hash manifest and rejects IL2CPP builds with missing/incompatible direct invokers. Unity uses `Microsoft.Bcl.AsyncInterfaces 10.0.6` from `netstandard2.1` to avoid duplicate async definitions. Updated the `Microsoft.Bcl.Memory` DLL to 10.0.4 for CVE-2026-26127 and regenerated the lock/SBOM.
- Main-thread work uses tracked running/queued lifetimes, explicit running caps, linked cancellation, full disposal and subsystem resets. One millisecond remains a soft scheduling budget, not a per-tool SLA.
- Desktop class `System.Net` restrictions, browser inbound listener refusal and glTF optional extension assemblies remain in place. This release does not certify mobile/XR/WebGL/visionOS players.
- Windows Mono and WebGL IL2CPP build and generated-invocation smoke passed. Official MCP C# and A2A Python SDK loopback checks passed. The official Unity EditMode suite passed 31/31; the earlier local license block is resolved. Gateway and device support have separate release gates.

### Previous unreleased changes (now included in 2.0.0)

### Added

- Engine-independent `AIIA.Core` capability, execution, agent, platform, remote-connectivity and scene-revision contracts, plus 77 portable contract tests.
- `CapabilityRuntime` for local/remote discovery, invocation, policy enforcement, timeouts and cancellation, including `aiia://device/capability` addressing and cached remote providers.
- Direct in-process `AITool` adapters; HTTP and WebSocket MCP now adapt through the same capability execution path.
- `AgentLocalCapabilityTransport` with `InProcess` and legacy `LocalMcp` options.
- AIIA-owned `IAgentRuntime` and session-scoped A2A request routing with isolated persistent-history namespaces.
- Bounded/cancellable main-thread scheduler with per-frame time budgeting and shutdown completion semantics.
- Scene revision journal, delta recovery requests, removal tombstones and snapshot-required recovery signals.
- Optional `LiveLink.Gltf` asset extension; glTFast is no longer a mandatory core dependency.
- Unity consumer-project import validation script and manual self-hosted Unity CI workflow.

### Fixed

- Local Embedded Agent no longer depends on a loopback MCP listener, `/health` polling, local MCP sessions or HTTP tool serialization.
- Delta observation now includes scale, name, parent and active changes, plus removed-object recovery; UUID registration collisions and stale cleanup races are handled explicitly.
- `_queued` lost-wakeup race in `MainThreadDispatcher`; pending awaitable operations now cancel rather than hanging during queue destruction.
- WebSocket and MCP payload sizes are validated before allocating caller-controlled buffers.
- Client-provided `X-LiveLink-Consumer` is no longer treated as an authorization grant.
- The `EmbeddedAgentRuntime` inspector now exposes the turn timeout and the delta/tool-result/turn-end/connection events that were already public runtime fields. The A2A host inspector exposes the external-mutation toggle with an explicit warning about the additional required permissions.

### Changed

- **`InProcess` is now the default local Embedded Agent transport.** Existing scenes that specifically require the previous localhost connection behavior must select `LocalMcp` in `AgentRuntimeConfig`.
- Built-in scene mutation permissions and dynamic-tool exposure policies are checked on both capability discovery and direct invocation.
- `AIIA.Core` has `noEngineReferences: true`; Unity SDK and Microsoft Agent Framework integration remain adapters over portable contracts.

### Added (existing tool-system improvements)

- MCP tool `annotations` (`readOnlyHint` / `destructiveHint`) in `tools/list`, derived from
  `LiveLinkToolAttribute.IsMutation` for dynamic tools and hand-classified for the built-in
  scene tools, so models can reason about which tools change state.
- `MainThreadDispatcher.LogSafe` / `LogWarningSafe` / `LogErrorSafe` — log helpers that write
  directly when already on the main thread and marshal through the dispatcher otherwise.
  Background-thread `Debug.Log` can crash IL2CPP players (Android/Quest).
- `LiveLinkManager.DebugLogging` — public accessor for the existing `Debug Logging` toggle.
  Setting it propagates to the running MCP HTTP server.
- `MCPHttpServer.DebugLogging` — gates per-request payload logging (default `false`).
- `LiveLinkToolParameterRules` (in `LiveLinkToolContracts.cs`) — the single shared definition of
  the required-parameter convention, now used by the registry, the manifest resolver and the
  build-time cache builder.

### Fixed

- **`EmbeddedAgentRuntime.RunStreamingAsync` swallowed every failure.** The method had a
  `try`/`finally` with no `catch`, so an authentication rejection, a rate limit, an unknown model
  name or a tool exception mid-stream produced no `OnError`, no `LastError` and no log entry —
  the caller's spinner simply stopped. Failures are now recorded in `LastError`, logged, reported
  through `OnError` and rethrown. `OperationCanceledException` is still rethrown untouched so
  `RunTurnAsync` can keep telling a user cancellation apart from a turn timeout.
- **Synchronous tool failures reached the model as "Exception has been thrown by the target of an
  invocation."** `LiveLinkToolInvoker` now unwraps `TargetInvocationException` via
  `ExceptionDispatchInfo` so the original exception (and its stack trace) propagates, and
  `MCPToolHandler` logs the full exception instead of discarding it. The tool result sent to the
  model now includes the exception type as well as its message.
- **`RequiresMainThread` was not honoured across `await`.** The invoker used
  `ConfigureAwait(false)` on the main-thread path, so an `async` tool declaring
  `RequiresMainThread = true` resumed on the thread pool and crashed on the first Unity API call
  after an `await`. The Unity synchronization context is now preserved for the whole invocation.
  A tool that calls `ConfigureAwait(false)` in its own body still opts out — documented in
  `Documentation~/dynamic-tools.md`.
- **Ask-mode tool denial was invisible to the model.** A tool hidden by the exposure policy
  returned JSON-RPC `-32601`, which the MCP SDK converts into a generic `McpException` whose
  detail Microsoft.Extensions.AI strips before the model sees it, so the model retried blindly
  until the turn died. It now returns an `isError: true` tool result explaining that the tool is
  unavailable in the current mode.
- **Required string parameters were silently optional.** The back-fill rule treated every
  reference type as nullable, so `void Foo(string name)` was omitted from the schema's `required[]`
  and bound to `null`, producing an `NullReferenceException` inside the tool. Reference types are
  now required unless they declare a default value. The rule was duplicated verbatim in
  `LiveLinkToolRegistry`, `LiveLinkToolManifestResolver` and `LiveLinkToolCacheBuilder`; all three
  now call `LiveLinkToolParameterRules`.
- **Full MCP request and response bodies were logged unconditionally**, from a background thread,
  in player builds, on every call — a performance cost, log noise, and a data-exposure risk, since
  tool arguments and results can contain user data. Both are now gated behind the manager's
  `Debug Logging` toggle.
- Background-thread `Debug.Log` calls in `MCPHttpServer` and `LiveLinkServer.AcceptConnectionsAsync`
  now go through the dispatcher (IL2CPP crash risk on Quest).
- **EditMode deletion emitted a Unity error.** `LiveLinkManager.HandleDelete` called `Destroy` in edit mode, which Unity reports as an error and defers. It now uses `DestroyImmediate` outside Play Mode and `Destroy` in Play Mode, so the official EditMode suite completes cleanly.

### Changed

- **Breaking (tool authors):** a reference-typed dynamic-tool parameter without a default value is
  now advertised as required and rejected with `Missing required argument` when absent. Add an
  explicit default (`string tag = null`) to keep such a parameter optional. Rebuild the tool cache
  (`LiveLink > Rebuild Tool Cache`) so cached schemas pick up the new rule — the cache is
  invalidated automatically because the LiveLink assembly hash changes.

## [1.3.0] - 2026-05-05

### Added

- Build-time dynamic tool cache pipeline:
  - New `LiveLinkToolCacheAsset` to store pre-computed attribute-discovered MCP tools.
  - New `LiveLinkToolCacheBuilder` editor/build hook (`LiveLink > Rebuild Tool Cache`, plus pre-build refresh).
- `LiveLinkManager` now supports assigning a tool cache asset for dynamic MCP discovery.

#### A2A (Agent-to-Agent) Protocol Support

- **A2A Client** (`Runtime/Agent/A2A/`): delegate tasks to remote A2A-compliant agents (OpenClaw, Hermes, etc.)
  - `A2AClient` — lightweight HTTP+JSON client (IL2CPP-compatible, no external deps)
  - `A2AAgentToolWrapper` — wraps remote A2A agents as callable `AIFunction` tools
  - `AgentA2ARemoteConfig` — serializable Inspector config for remote agents
  - Agent card discovery via `/.well-known/agent-card.json`
  - SSE streaming with automatic reconnection (exponential backoff)
- **A2A Host Server** (`Runtime/Agent/A2A/A2AHostServer.cs`): expose Unity agent as discoverable A2A endpoint
  - `GET /.well-known/agent-card.json` — agent discovery
  - `POST /a2a` — receive messages, return agent responses (sync + SSE streaming)
  - `GET /health` — health check
  - Bearer token authentication, IP rate limiting, CORS support
  - Configurable via `A2AHostConfig` in `AgentRuntimeConfig` Inspector
- **Android/Quest platform compatibility**:
  - Thread-safe logging (`[Conditional("UNITY_EDITOR")]` prevents background-thread crashes on IL2CPP)
  - `link.xml` preserves `System.Text.Json` types from IL2CPP stripping
  - Self-signed certificate support via `AcceptSelfSignedCertificates` config toggle
- 48 unit tests for A2A types, client, host server, and tool wrapper

### Fixed

- **MCP client resilience** (Issue #46):
  - Initialization now retries with exponential backoff (3 attempts)
  - MCP connection heartbeat (30s) with automatic reconnection on failure
  - `OnConnectionLost` / `OnConnectionRestored` events for UI integration
  - `HttpWebRequest` replaced with cross-platform `HttpClient` for health probes
  - `_isInitialized` / `_isBusy` fields now `volatile` for thread safety
  - SSE transport override in Inspector now shows clear warning with fix instructions
- HttpClient socket exhaustion in `GetAgentCardAsync` (now accepts optional handler)
- SSE multi-line `data:` lines now joined with `\n` per SSE spec
- `CancellationToken` now properly interrupts `ReadLineAsync` in SSE streaming
- `_delegateToolPrefix` config now correctly wired to `A2AAgentToolWrapper`
- Agent card interface selection now prefers `HTTP+JSON` protocol binding

### Changed

- Dynamic tool registry now uses pre-computed cache first and falls back to runtime reflection scanning when cache is missing or stale.
- `LiveLinkManager` inspector now includes dynamic-tool cache controls and manifest convenience actions (create/ping).

## [1.2.2-beta.1] - 2026-03-21

### Changed

- enhance MCP connection messages

## [1.2.1] - 2026-02-14

### Fixed

- Fixed `ObjectDisposedException` error in `MCPHttpServer` when exiting Play Mode (disposed `HttpListener` now caught gracefully during shutdown)

## [1.2.0] - 2026-02-14

### Added

- **New `unity://` Resource URI Scheme**: Complete redesign of MCP resources with 7 new endpoints
  - `unity://scene/active` — Scene overview (name, path, root count, render pipeline, time, quality, platform, Unity version)
  - `unity://scene/hierarchy?root=/&depth=2` — Configurable hierarchy tree with depth control
  - `unity://go/{instanceId}` — Full GameObject metadata (name, tag, layer, active, parent, children, transform)
  - `unity://go/{instanceId}/components` — Component list with types, instance IDs, and enabled states
  - `unity://component/{instanceId}/{componentType}` — Component field snapshot with all public fields and properties
  - `unity://selection` — Current editor selection (Editor mode only)
  - `unity://events/recent?count=50` — Recent scene events for incremental understanding
- **Scene Event Tracker** (`SceneEventTracker`): MonoBehaviour that records scene mutations
  - Tracks object creation, destruction, reparenting, transform changes, active state changes, name changes
  - Tracks component additions, removals, and enabled state changes
  - Tracks scene load/unload events
  - Ring buffer with configurable max events (default 1000)
- **Resource Provider** (`MCPResourceProvider`): Central resource routing and data extraction
  - URI parsing with query parameter support
  - Reflection-based component field serialization with Unity type handling
  - Handles Vector2/3/4, Quaternion, Color, Bounds, Rect, LayerMask, UnityEngine.Object references
- **Resource DTOs** (`ResourceDTOs.cs`): Type-safe data transfer objects for all resource responses
- Legacy `mcp://unity/` URIs remain supported for backward compatibility

### Changed

- `MCPToolHandler.HandleListResources()` now returns resource URI templates instead of per-object listings
- `MCPToolHandler.HandleReadResource()` routes `unity://` URIs to `MCPResourceProvider`, falls back to legacy handler
- `MCPResourceMapper` now supports both `unity://` and legacy `mcp://unity` URI schemes
- `LiveLinkManager` now initializes `SceneEventTracker` and `MCPResourceProvider`
- All command handlers (spawn, delete, transform, rename, set_parent, set_active) now record events
- MCP prompts updated to reference new `unity://` resource URIs in their workflows

## [1.1.0] - 2026-02-14

### Added

- **MCP Prompts Support**: Full implementation of `prompts/list` and `prompts/get` endpoints
  - `scene_analysis` - Analyze scene hierarchy and propose tool-based fixes
  - `spawn_from_intent` - Natural-language level design to spawn operations
  - `object_repair` - Diagnose and repair transform/parenting issues
  - `scene_cleanup` - Safe scene cleanup workflow planning
- **Session Management**: Complete HTTP+SSE session lifecycle implementation
  - Session creation on SSE connection with unique `sessionId`
  - Session validation for all MCP method calls
  - Session initialization state tracking (`initialize` required before other methods)
  - Automatic session expiration after 5 minutes of inactivity
  - Background cleanup task for expired sessions
  - Session-aware error codes: `-32001` (session required), `-32002` (not initialized)
- **Editor Enhancements**: MCP session status display in LiveLink Manager inspector
- **Client Examples**: Updated Python HTTP client with proper session workflow

### Changed

- MCP HTTP endpoint now requires `?sessionId=...` query parameter for all requests except health check
- `initialize` method now marks session as initialized and stores client info
- SSE broadcast now uses session dictionary instead of raw connection list

### Fixed

- Session state now properly tracked across MCP request lifecycle
- SSE connections cleaned up immediately on disconnect
- Concurrent session access protected with proper locking

## [1.0.0] - 2025-12-10

### Added

- Initial release of Unity LiveLink
- WebSocket server for bidirectional communication
- Scene hierarchy serialization and synchronization
- Delta sync for efficient updates
- Command handling for spawn, transform, delete, rename, set_parent, set_active
- Custom editor inspector with status display and controls
- MainThreadDispatcher for thread-safe Unity API access
- Support for configurable sync scope (WholeScene / TargetObjectOnly)
- Spawnable prefabs registry
- Python and Node.js client examples in documentation
