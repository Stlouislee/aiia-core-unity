# LiveLink MCP Server — Protocol Reference

> **Package:** `aiia-core-unity` (Aroaro LiveLink for Unity) 2.0
> **MCP protocol versions:** `2025-11-25` (latest), `2025-06-18`, `2025-03-26` (legacy default)
> **Default port:** 8081, loopback-only

---

## Table of Contents

1. [Protocol Overview](#1-protocol-overview)
2. [Transport Modes](#2-transport-modes)
3. [Session Lifecycle & Error Codes](#3-session-lifecycle--error-codes)
4. [MCP Resources (unity:// URIs)](#4-mcp-resources-unity-uris)
5. [MCP Tools](#5-mcp-tools)
6. [MCP Prompts](#6-mcp-prompts)
7. [Dynamic Tool Bridge](#7-dynamic-tool-bridge)
8. [Known Limitations](#8-known-limitations)

---

## 1. Protocol Overview

LiveLink exposes a **Model Context Protocol (MCP)** server over HTTP. MCP is a JSON-RPC 2.0–based protocol that lets LLM agents and external tools interact with a Unity scene through a uniform surface of **Resources** (read-only data), **Tools** (state-mutating operations), and **Prompts** (reusable workflow templates).

### JSON-RPC 2.0 Baseline

Every request and response follows the JSON-RPC 2.0 wire format:

```jsonc
// Request
{
  "jsonrpc": "2.0",
  "id": 1,
  "method": "initialize",
  "params": { ... }
}

// Success response
{
  "jsonrpc": "2.0",
  "id": 1,
  "result": { ... }
}

// Error response
{
  "jsonrpc": "2.0",
  "id": 1,
  "error": { "code": -32601, "message": "Method not found: foo" }
}
```

Notifications (`notifications/initialized`) are JSON-RPC requests without an `id`; the server returns HTTP 202 Accepted with an empty body.

### Version negotiation

`initialize` answers with the requested version when it is `2025-11-25`, `2025-06-18` or `2025-03-26`; any other request is negotiated to `2025-11-25`. Clients then send `MCP-Protocol-Version` on later Streamable HTTP requests. If the header is omitted, the server uses the legacy `2025-03-26` default and requires it to match the version negotiated by `initialize`. A mismatch returns HTTP 400.

### Listener and authentication boundary

The native listener binds loopback only. A non-loopback `BindAddress` is rejected at startup; network deployments require a separately authenticated, TLS-terminating Gateway. MCP session IDs, protocol versions and the `X-LiveLink-Consumer` header are **not** authentication. Native MCP therefore relies on the loopback boundary plus host/network policy; do not expose it directly to an untrusted network.

### Server Capabilities (advertised at `initialize`)

| Capability | Supported | Notes |
|---|---|---|
| `resources` | ✅ | `subscribe: false` (no push updates) |
| `tools` | ✅ | `listChanged: false`; discovery is evaluated per request |
| `prompts` | ✅ | `listChanged: false` |
| `logging` | ✅ | Empty object; no specific log levels declared |

---

## 2. Transport Modes

The server supports two HTTP-based transport modes on the same port (default 8081). Both share the same JSON-RPC endpoint logic; they differ only in how the client establishes a connection and receives responses.

### 2.1 Streamable HTTP (Recommended)

| Aspect | Detail |
|---|---|
| **Endpoint** | `POST /mcp` |
| **Session header** | `MCP-Session-Id` returned by successful `initialize`; required on subsequent streamable requests |
| **Protocol version header** | Negotiated `MCP-Protocol-Version` is returned and checked on subsequent requests; if omitted, the legacy `2025-03-26` default applies and must match the negotiated version |
| **Identity** | Network callers are external by default; a self-declared consumer header grants no privileges. Legacy LocalMcp uses an unserialized per-process credential instead |
| **Limits** | 4 MiB request body and 32 KiB headers, checked before allocation |

**Flow:**

```text
Client                              Server
  │                                    │
  │──POST /mcp {initialize}──────────▶│
  │◀──200 {protocolVersion,capab.}────│
  │                                    │
  │──POST /mcp {notifications/init}──▶│
  │◀──202 Accepted (empty body)───────│
  │                                    │
  │──POST /mcp {tools/list}──────────▶│
  │◀──200 {tools:[...]}───────────────│
  │                                    │
  │──POST /mcp {tools/call, ...}─────▶│
  │◀──200 {content:[...]}─────────────│
```

Every `POST /mcp` is a standalone HTTP request–response pair, but calls form a logical negotiated session. `tools/list`, `tools/call`, resources and prompts require `MCP-Session-Id` and the negotiated version. `ping` is allowed before the initialized notification; other methods are rejected until handshake completion. Modern clients including the optional LocalMcp mode complete this handshake through the MCP SDK.

### 2.2 Legacy SSE (HTTP + Server-Sent Events)

| Aspect | Detail |
|---|---|
| **SSE endpoint** | `GET /sse` |
| **Request endpoint** | `POST /mcp?sessionId={sessionId}` (provided by server via SSE `endpoint` event); accepted messages receive HTTP 202; JSON-RPC responses arrive through SSE `message` events |
| **Heartbeat** | SSE comment every 30 seconds |
| **Session timeout** | 5 minutes of inactivity |

**Flow:**

```text
Client                              Server
  │                                    │
  │──GET /sse─────────────────────────▶│
  │◀──event: endpoint─────────────────│
  │   data: /mcp?sessionId=abc123     │
  │                                    │
  │──POST /mcp?sessionId=abc123──────▶│
  │   {initialize}                     │
  │◀──SSE message {protocolVersion,capab.}
  │◀──202 Accepted (empty POST body)─│
  │                                    │
  │──POST /mcp?sessionId=abc123──────▶│
  │   {notifications/initialized}      │
  │◀──202 Accepted (empty body)───────│
  │                                    │
  │  ... (keep SSE connection alive)   │
  │◀──: heartbeat (every 30s)─────────│
```

The SSE connection must remain open while the session is active. If it drops, establish a new `GET /sse` and renegotiate. Clients that previously read JSON-RPC results from the legacy POST body must read `message` events from the original SSE connection instead.

### 2.3 Health Endpoint

```text
GET /health  →  200 {"status":"ok","protocol":"MCP","version":"1.0","transport":"HTTP+SSE"}
GET /        →  (same response)
```

### 2.4 CORS

Browser origins are denied unless `MCPHttpServer.AllowedOrigins` explicitly contains the exact Origin. Denied requests return 403 before dispatch. The allow-list is empty by default; loopback and CORS are not authentication.

Successful browser responses echo only the allowed origin and include the permitted headers:

```text
Access-Control-Allow-Origin: https://explicitly-allowed.example
Access-Control-Allow-Methods: POST, GET, OPTIONS
Access-Control-Allow-Headers: Content-Type, Accept, Origin, MCP-Protocol-Version, MCP-Session-Id, Last-Event-ID, X-LiveLink-Consumer, X-LiveLink-Agent-Credential
```

Non-browser requests without an Origin are retained for native client compatibility. Allowed browser `OPTIONS` requests are answered without running tools.

---

## 3. Session Lifecycle & Error Codes

### Legacy SSE Session Lifecycle

| State | Trigger |
|---|---|
| **Created** | `GET /sse` establishes an SSE connection; server generates a `sessionId` (GUID) |
| **Initialized** | Client sends `initialize` request; server marks session as initialized and stores `clientInfo` |
| **Active** | Client sends normal MCP requests to `POST /mcp?sessionId=...` |
| **Expired** | 5 minutes of inactivity (no requests); cleaned up by a background sweep every 30 seconds |
| **Disconnected** | SSE connection drops; session is removed immediately |

Streamable HTTP creates a session on successful `initialize` and returns its ID through `MCP-Session-Id`. Send `notifications/initialized` before other methods. Subsequent calls use the header rather than the legacy `?sessionId=` query parameter. An invalid session returns 404; an incomplete handshake returns 403; a version mismatch returns 400.

### Error Codes

| Code | HTTP Status | Meaning | When |
|---|---|---|---|
| `-32700` | 400 | Parse error | Request body is not valid JSON-RPC |
| `-32600` | 400 | Invalid request | Missing method, conflicting session identifiers, or a session that is already initialized |
| `-32601` | 200 | Method not found | Unknown `method` value |
| `-32602` | 200/400 | Invalid params | Missing/invalid parameter, or a protocol-version mismatch during session validation |
| `-32603` | 200 | Internal error | Unhandled exception during request processing |
| `-32001` | 404 | Session not found | Client supplied an unknown or expired session ID |
| `-32002` | 403 | Not initialized | Request before `initialize`, or before `notifications/initialized` |
| `-32004` | 200 | Resource not found | `resources/read` for a non-existent URI or UUID |

**Note:** The server also returns HTTP 405 for unsupported methods on known paths (for example `POST /sse`). A missing session returns 404; an incomplete handshake returns 403; a version mismatch returns 400.

---

## 4. MCP Resources (unity:// URIs)

Resources are read-only views of Unity scene data. They are accessed via `resources/read` with a `unity://` URI.

### 4.1 Resource Templates (returned by `resources/list`)

| URI Template | Description |
|---|---|
| `unity://scene/active` | Active scene summary |
| `unity://scene/hierarchy?root=/&depth=2` | Hierarchy tree |
| `unity://go/{instanceId}` | GameObject metadata |
| `unity://go/{instanceId}/components` | Component list |
| `unity://component/{instanceId}/{componentType}` | Component field snapshot |
| `unity://selection` | Editor selection |
| `unity://events/recent?count=50` | Recent scene events |

### 4.2 `unity://scene/active`

Returns a `SceneInfoDTO` with the following fields:

| Field | Type | Description |
|---|---|---|
| `scene_name` | string | Active scene name |
| `scene_path` | string | Asset path |
| `is_loaded` | bool | Whether the scene is loaded |
| `is_dirty` | bool | Whether the scene has unsaved changes |
| `root_count` | int | Number of root GameObjects |
| `object_count` | int | Total object count (recursive) |
| `render_pipeline` | string | `"Built-in"`, `"URP"`, `"HDRP"`, or type name |
| `time_scale` | float | `Time.timeScale` |
| `game_time` | float | `Time.time` |
| `real_time` | float | `Time.realtimeSinceStartup` |
| `frame_count` | long | `Time.frameCount` |
| `quality_level` | int | Quality settings level index |
| `platform` | string | `Application.platform` |
| `unity_version` | string | `Application.unityVersion` |

**Example:**

```json
{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{"uri":"unity://scene/active"}}
```

### 4.3 `unity://scene/hierarchy`

Returns a recursive tree of `HierarchyNodeDTO` nodes.

**Query parameters:**

| Param | Type | Default | Description |
|---|---|---|---|
| `root` | string | `/` | Slash-separated path to a hierarchy root (e.g. `Player/Body`) |
| `depth` | int | `2` | Recursion depth (clamped 1–50) |

**Each node contains:**

| Field | Type |
|---|---|
| `instance_id` | int |
| `name` | string |
| `active` | bool |
| `layer` | int |
| `tag` | string |
| `is_static` | bool |
| `depth` | int |
| `child_count` | int |
| `children` | `HierarchyNodeDTO[]` (recursive) |

**Example:**

```json
{"jsonrpc":"2.0","id":2,"method":"resources/read","params":{"uri":"unity://scene/hierarchy?root=/&depth=3"}}
```

### 4.4 `unity://go/{instanceId}`

Returns `GameObjectMetadataDTO` for a single object.

| Field | Type | Description |
|---|---|---|
| `instance_id` | int | Unity instance ID |
| `name` | string | Object name |
| `active` | bool | `activeSelf` |
| `active_in_hierarchy` | bool | `activeInHierarchy` |
| `is_static` | bool | Static flag |
| `layer` | int | Layer index |
| `tag` | string | Tag |
| `scene` | string | Scene name |
| `transform` | object | Position, rotation, scale (world + local) as float arrays |
| `parent` | object \| null | `{instance_id, name}` |
| `children` | array | `[{instance_id, name, active}]` |
| `component_count` | int | Number of components |

**Example:**

```json
{"jsonrpc":"2.0","id":3,"method":"resources/read","params":{"uri":"unity://go/12345"}}
```

### 4.5 `unity://go/{instanceId}/components`

Returns `ComponentListDTO`.

| Field | Type |
|---|---|
| `instance_id` | int (the GameObject's instance ID) |
| `game_object_name` | string |
| `components` | `[{instance_id, type, short_type, enabled}]` |

The `enabled` field is resolved from `Behaviour.enabled`, `Renderer.enabled`, or `Collider.enabled` as appropriate.

### 4.6 `unity://component/{instanceId}/{componentType}`

Returns `ComponentSnapshotDTO` — a reflection-based snapshot of all public fields and properties.

| Field | Type |
|---|---|
| `instance_id` | int |
| `type` | string (full name) |
| `short_type` | string (short name) |
| `enabled` | bool |
| `fields` | `Dictionary<string, object>` |

**Field serialization rules:**

| Unity type | Serialized as |
|---|---|
| `Vector2/3/4` | `float[]` |
| `Quaternion` | `float[4]` (x,y,z,w) |
| `Color/Color32` | `{r,g,b,a}` |
| `Bounds` | `{center: float[3], size: float[3]}` |
| `Rect` | `{x,y,width,height}` |
| `UnityEngine.Object` | `{instance_id, name, type}` |
| `AnimationCurve`, `Gradient` | Placeholder string (e.g. `"<AnimationCurve>"`) |
| Arrays/Lists (>100 elements) | Truncated to `"<Array [N]>"` / `"<List [N]>"` |
| Everything else | `ToString()` |

**Skipped properties** (to avoid noise or side effects): `hideFlags`, `transform`, `gameObject`, `rigidbody`, `camera`, `light`, `renderer`, `audio`, `collider`, etc.

### 4.7 `unity://selection`

Returns `SelectionDTO` — currently selected objects in the Unity Editor. Only populated in Editor mode; returns `count: 0` in builds.

| Field | Type |
|---|---|
| `count` | int |
| `active_object` | `{instance_id, name, scene}` or null |
| `objects` | `[{instance_id, name, scene}]` |

### 4.8 `unity://events/recent`

Returns `RecentEventsDTO` from the `SceneEventTracker`.

**Query parameters:**

| Param | Type | Default | Description |
|---|---|---|---|
| `count` | int | `50` | Number of recent events (max 1000) |

**Event types tracked:**

| Event | Data fields |
|---|---|
| `ObjectCreated` | `instance_id, name, scene, position, parent_id` |
| `ObjectDestroyed` | `instance_id, name, scene, parent_id` |
| `ObjectParentChanged` | `instance_id, name, old_parent_id, new_parent_id, old_parent_name, new_parent_name` |
| `ObjectTransformChanged` | `instance_id, name, position, rotation, scale` |
| `ObjectActiveChanged` | `instance_id, name, old_active, new_active, active_in_hierarchy` |
| `ObjectNameChanged` | `instance_id, old_name, new_name` |
| `ComponentAdded` | `component_instance_id, component_type, game_object_instance_id, game_object_name` |
| `ComponentRemoved` | (same schema) |
| `ComponentEnabledChanged` | (same + `old_enabled, new_enabled`) |
| `SceneLoaded` | `scene_name, scene_path, build_index, is_loaded` |
| `SceneUnloaded` | `scene_name, scene_path, build_index` |

Each event also includes `event_id` (incrementing int as string), `timestamp` (Unix ms), and `game_time`.

---

## 5. MCP Tools

Tools are invoked via `tools/call`. They are divided into **mutation tools** (modify scene state) and **read tools** (return data without side effects).

### 5.1 Core Scene Management (Mutation)

#### `spawn_object`

Spawn a new object from a registered prefab.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `prefab_key` | string | ✅ | Name of the prefab (e.g. `"Cube"`, `"Sphere"`) |
| `position` | float[3] | — | World position `[x, y, z]` |
| `rotation` | float[4] | — | Quaternion `[x, y, z, w]` |
| `scale` | float[3] | — | Local scale `[x, y, z]` |
| `name` | string | — | Name for the spawned object |
| `parent_uuid` | string | — | UUID of the parent object |

```json
{
  "name": "spawn_object",
  "arguments": {
    "prefab_key": "Cube",
    "position": [0, 1, 0],
    "name": "MCP Cube"
  }
}
```

#### `spawn_gltf`

Spawn a glTF asset at runtime (requires `com.unity.cloud.gltfast`).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `url` | string | —* | URL or `file://` path to `.gltf`/`.glb` |
| `data_base64` | string | —* | Base64-encoded `.glb` bytes |
| `source_uri` | string | — | Original URI for resolving relative refs (with `data_base64`) |
| `id` | string | — | UUID to assign to the root |
| `name` | string | — | Name for the root object |
| `position` | float[3] | — | World position |
| `rotation` | float[4] | — | Quaternion rotation |
| `scale` | float[3] | — | Local scale |
| `parent_uuid` | string | — | UUID of the parent object |

\* One of `url` or `data_base64` is required.

```json
{
  "name": "spawn_gltf",
  "arguments": {
    "url": "https://example.com/model.glb",
    "position": [0, 1, 0],
    "name": "Imported Model"
  }
}
```

#### `transform_object`

Update position, rotation, or scale of an existing object.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `uuid` | string | ✅ | Object UUID |
| `position` | float[3] | — | New world position |
| `rotation` | float[4] | — | New quaternion rotation |
| `scale` | float[3] | — | New local scale |

```json
{
  "name": "transform_object",
  "arguments": {
    "uuid": "abc123",
    "position": [10, 0, 10]
  }
}
```

#### `delete_object`

| Parameter | Type | Required |
|---|---|---|
| `uuid` | string | ✅ |

#### `rename_object`

| Parameter | Type | Required |
|---|---|---|
| `uuid` | string | ✅ |
| `name` | string | ✅ |

#### `set_parent`

| Parameter | Type | Required | Description |
|---|---|---|---|
| `uuid` | string | ✅ | Object to move |
| `parent_uuid` | string | — | New parent (omit for root) |
| `world_position_stays` | bool | — | Keep world transform (default: true) |

#### `set_active`

| Parameter | Type | Required |
|---|---|---|
| `uuid` | string | ✅ |
| `active` | bool | ✅ |

#### `scene_dump`

| Parameter | Type | Required | Description |
|---|---|---|---|
| `include_inactive` | bool | — | Include inactive objects |

Returns a simplified hierarchy with `uuid`, `name`, `parent_uuid`, `active`, `children_count`, and `position` per object.

#### `list_spawnable_objects`

No parameters. Returns `{"prefabs": ["Cube","Sphere",...], "count": N}`.

#### `get_view_context`

Returns camera/player perspective for spatial reasoning.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `camera_tag` | string | — | Camera tag (default: `"MainCamera"`) |
| `include_visible_objects` | bool | — | List objects in camera frustum |
| `raycast_distance` | float | — | Raycast distance (default: 100) |

Returns camera position, orientation, forward/right/up vectors, FOV, raycast hit info, and optionally visible objects.

### 5.2 Read-Optimized Agent Tools

These tools mirror the `unity://` resources but are exposed as tools for embedded agents that prefer `tools/call` over `resources/read`.

| Tool | Parameters | Maps to Resource |
|---|---|---|
| `read_scene_info` | (none) | `unity://scene/active` |
| `read_scene_hierarchy` | `root` (string), `depth` (int) | `unity://scene/hierarchy?...` |
| `read_object` | `uuid` (string) or `instance_id` (int) | `unity://go/{id}` |
| `read_object_components` | `uuid` or `instance_id` | `unity://go/{id}/components` |
| `read_component_snapshot` | `uuid` or `instance_id`, `component_type` (required) | `unity://component/{id}/{type}` |
| `read_selection` | (none) | `unity://selection` |
| `read_recent_events` | `count` (int, default 50) | `unity://events/recent?count=N` |

**Example — read object by UUID:**

```json
{
  "name": "read_object",
  "arguments": { "uuid": "abc123def456" }
}
```

**Example — read component snapshot:**

```json
{
  "name": "read_component_snapshot",
  "arguments": {
    "instance_id": 12345,
    "component_type": "MeshRenderer"
  }
}
```

---

## 6. MCP Prompts

Prompts are reusable workflow templates that return structured `messages` arrays for LLM consumption. They are accessed via `prompts/list` and `prompts/get`.

### 6.1 `scene_analysis`

Analyze the scene, identify hotspots, and suggest concrete MCP tool actions.

| Argument | Required | Default |
|---|---|---|
| `analysis_goal` | No | `"Find structural, gameplay, and performance improvements."` |
| `include_inactive` | No | `false` |
| `focus_query` | No | (empty) |

**Example:**

```json
{
  "name": "prompts/get",
  "params": {
    "name": "scene_analysis",
    "arguments": {
      "analysis_goal": "Check for performance issues with too many draw calls",
      "focus_query": "MeshRenderer"
    }
  }
}
```

### 6.2 `spawn_from_intent`

Turn a natural-language level design intent into spawn/transform operations.

| Argument | Required | Default |
|---|---|---|
| `intent` | ✅ | — |
| `count` | No | `3` |
| `placement_strategy` | No | `"front_of_camera"` |

**Example:**

```json
{
  "name": "prompts/get",
  "params": {
    "name": "spawn_from_intent",
    "arguments": {
      "intent": "Create a small obstacle course in front of the player",
      "count": 5,
      "placement_strategy": "front_of_camera"
    }
  }
}
```

### 6.3 `object_repair`

Diagnose and repair transform/parenting issues for a target object.

| Argument | Required | Default |
|---|---|---|
| `uuid` | ✅ | — |
| `issue_description` | No | `"Object appears misplaced..."` |
| `preserve_world_pose` | No | `true` |

### 6.4 `scene_cleanup`

Produce (and optionally execute) a safe cleanup plan for redundant objects.

| Argument | Required | Default |
|---|---|---|
| `scope` | No | `"inactive_only"` (`all`, `inactive_only`, `name_pattern`) |
| `name_pattern` | No | (empty) |
| `dry_run` | No | `true` |

---

## 7. Dynamic Tool Bridge

LiveLink supports runtime tool discovery from annotated C# methods, so third-party code can expose MCP tools without modifying `MCPToolHandler`.

### Discovery Mechanism

1. Mark static methods with `[LiveLinkTool("tool_name")]`.
2. Optionally use `[LiveLinkToolParameter("arg_name")]` for parameter metadata.
3. LiveLink scans runtime assemblies and registers discovered tools.
4. `tools/list` appends dynamic tools after the built-in set.
5. `tools/call` routes to the dynamic registry first, then falls back to built-ins.

### Build-Time Cache

To avoid startup reflection costs:

1. Generate cache: **LiveLink > Rebuild Tool Cache** (Unity menu).
2. Assign the `LiveLinkToolCache` asset in `LiveLinkManager > Dynamic MCP Tools > Tool Cache Asset`.
3. At runtime, the cache is preferred; reflection is only used as a fallback.

### Zero-Intrusion Manifest Mode

For third-party packages that cannot depend on `LiveLink.Tools`:

1. Create `LiveLinkToolManifest` assets with `Assembly Name`, `Type Name`, and `Method Name`.
2. Add them to `LiveLinkManager > Dynamic MCP Tools > Tool Manifest Assets`.
3. LiveLink resolves and exposes methods without modifying third-party source.

### Consumer-Based Exposure Policy

The capability runtime distinguishes trusted in-process calls from external network calls:

| Consumer | Trusted origin | Use case |
|---|---|---|
| Embedded Agent | `LiveLinkManager.Capabilities` with an in-process context | In-app agent runtime |
| External | MCP HTTP or WebSocket adapter | Claude Desktop and external MCP clients |

Each consumer has independent allow/deny lists, category/tag filters, and mutation-tool toggles. `X-LiveLink-Consumer` is not an authorization mechanism and cannot make an external request an embedded-agent request. The embedded agent uses the same capability runtime directly by default and does not need this HTTP transport.

---

## 8. Known Limitations

### Deployment and authentication

- The native listener is loopback-only. It cannot be bound to a LAN or public interface; use an authenticated, TLS-terminating Gateway instead.
- There is no MCP-native OAuth, token validation or multi-tenant authorization. Protocol sessions and `MCP-Session-Id` are state, not identity.
- `X-LiveLink-Consumer` may appear in CORS headers for legacy clients but is never accepted as an authorization grant.
- Loopback is a network boundary, not protection against a browser already running on the same machine; the exact Origin allow list matters.

### Protocol surface

- `resources.subscribe` is not implemented. Clients must poll `resources/read` or `unity://events/recent`.
- `resources/templates/list` is not a separate method; `resources/list` returns the server's template entries. Clients that require strict template separation need an adapter.
- `tools`, `resources` and `prompts` listing do not implement cursor pagination. The current sets are returned in one response.
- Prompt and tool sets can change with the host's dynamic-tool policy, but `listChanged` is `false`; reconnect or re-list to observe changes.
- Tool execution failures use the MCP tool-level `result.isError` envelope. Unknown tool names and invalid arguments can also surface as JSON-RPC errors; clients should handle both.

### Identity and scene data

- Unity instance IDs are ephemeral across domain reloads. Prefer the `uuid` accepted by `read_object` and the WebSocket sync model when identity must survive a reload.
- `scene_dump` and `unity://scene/hierarchy` intentionally have different shapes: a flat command result versus a recursive tree. Use `read_scene_hierarchy` for agent-style traversal.
- Scene revisions and incarnations are exposed through the WebSocket sync packets and capability results, not through a dedicated MCP resource.

### Legacy transports

- The legacy SSE transport is compatibility-only. The embedded agent's `LocalMcp` mode overrides a selected `Sse` transport to `StreamableHttp` with a warning.
- SSE sessions expire after 5 minutes of inactivity, and dropping the SSE connection removes the session.
- The WebSocket legacy command surface is also compatibility; new integrations should use capabilities or MCP.

### Evidence

- The 2025 contract tests and an official MCP C# SDK Streamable HTTP loopback smoke passed. There is no MCP 2026 or third-party product certification.
- A successful MCP session does not validate a Player, IL2CPP target, device or deployed Gateway. See [Validation](validation.md).
