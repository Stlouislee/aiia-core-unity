# Embedded Agent Runtime — Technical Documentation

> **Package:** aiia-core-unity (LiveLink) 2.0
> **Audience:** Unity developers integrating AI agents into their applications

---

## Table of Contents

1. [Overview & Architecture](#1-overview--architecture)
2. [AgentRuntimeConfig Asset Reference](#2-agentruntimeconfig-asset-reference)
3. [Step-by-Step Setup Guide](#3-step-by-step-setup-guide)
4. [Downstream MCP Server Configuration](#4-downstream-mcp-server-configuration)
5. [Persistent Chat History System](#5-persistent-chat-history-system)
6. [UI Events Reference](#6-ui-events-reference)
7. [A2A (Agent-to-Agent) Protocol](#7-a2a-agent-to-agent-protocol)
8. [Security Considerations](#8-security-considerations)
9. [Known Limitations](#9-known-limitations)

---

## 1. Overview & Architecture

### What It Is

The **Embedded Agent Runtime** is a Unity component (`EmbeddedAgentRuntime`) that hosts a Microsoft Agent Framework AI agent directly inside a Unity application. It connects the agent to:

1. The **first-party Unity capability surface** (scene inspection, editing, assets and dynamic tools), called in process by default
2. Any number of **downstream MCP servers** (user-configured HTTP or Stdio endpoints)
3. Optional **remote A2A agents** exposed as delegation tools

The agent runs asynchronously, uses an OpenAI-compatible chat backend, and emits UnityEvents so UI code can observe responses, errors, status changes and tool activity without modifying package internals.

The default `InProcess` transport invokes `CapabilityRuntime` directly. It does not start a localhost MCP server, wait for `/health`, create an MCP client or maintain an MCP session. `LocalMcp` remains an explicit compatibility mode.

### Architecture Diagram

```
┌──────────────────────────────────────────────────────────────────┐
│                     Unity Application                            │
│                                                                  │
│  ┌─────────────────────────────────────────────────────────────┐ │
│  │              EmbeddedAgentRuntime (MonoBehaviour)            │ │
│  │                                                             │ │
│  │  AgentRuntimeConfig (ScriptableObject)                      │ │
│  │    ├── API endpoint / model / key resolution                │ │
│  │    ├── System instructions                                  │ │
│  │    ├── Local capability transport                           │ │
│  │    ├── Persistent chat history settings                     │ │
│  │    ├── Downstream MCP server list                           │ │
│  │    ├── Remote A2A agents                                    │ │
│  │    └── A2A host configuration                               │ │
│  │                                                             │ │
│  │  ┌──────────────────┐   ┌───────────────────────────────┐   │ │
│  │  │ Chat backend     │   │ Capability / MCP tool layer   │   │ │
│  │  │ (OpenAI-compat.) │   │                               │   │ │
│  │  └────────┬─────────┘   │  InProcess → CapabilityRuntime│   │ │
│  │           │             │  LocalMcp  → loopback MCP      │   │ │
│  │           │             │  External  → MCP HTTP/Stdio    │   │ │
│  │           │             │  A2A       → remote agents     │   │ │
│  │           │             └───────────────┬───────────────┘   │ │
│  │  ┌────────┴─────────────────────────────┴───────────────┐   │ │
│  │  │              Microsoft Agent Framework               │   │ │
│  │  │         AIAgent / AgentSession / AITool              │   │ │
│  │  └──────────────────────────────────────────────────────┘   │ │
│  │                                                             │ │
│  │  Events: response, delta, error, status, tool call/result,  │ │
│  │          turn end, connection lost/restored                 │ │
│  └─────────────────────────────────────────────────────────────┘ │
│                                                                  │
│  ┌───────────────────────────┐  ┌──────────────────────────────┐ │
│  │   LiveLinkManager         │  │  External MCP servers        │ │
│  │   CapabilityRuntime       │  │  (user-configured)           │ │
│  └───────────────────────────┘  └──────────────────────────────┘ │
└──────────────────────────────────────────────────────────────────┘
```

### Key Classes

| Class | Role |
|---|---|
| `EmbeddedAgentRuntime` | MonoBehaviour that owns the lifecycle: initialization, message dispatch, shutdown, event emission |
| `AgentRuntimeConfig` | ScriptableObject holding all configuration: backend, local transport, MCP servers, A2A, history |
| `CapabilityAIFunction` | Adapts a discovered capability to a Microsoft Agent Framework `AITool` without a localhost hop |
| `AgentLocalCapabilityTransport` | Selects `InProcess` (default) or `LocalMcp` for first-party capabilities |
| `AgentExternalMcpServerConfig` | Serializable DTO for a single downstream MCP server (HTTP or Stdio) |
| `A2AHostConfig` / `AgentA2ARemoteConfig` | Host-side and client-side A2A configuration |
| `AgentMcpClientFactory` | Creates `McpClient` instances for local compatibility and external servers |
| `AgentMcpConnectionTester` | Editor-safe wrapper for validating downstream MCP connections |
| `FileChatHistoryProvider` | `ChatHistoryProvider` implementation that persists/restores conversations to disk |
| `AgentToolNames` | Registry of first-party scene mutation tool names, used for policy gating |
| `AgentNamedValue` | Serializable key/value pair for headers and environment variables |

### Lifecycle Flow

```
Start()
  └─► InitializeAsync()
        ├── Resolve API key (runtime → credential provider → environment → asset)
        ├── Resolve LiveLinkManager reference (serialized or scene search)
        ├── Discover local Unity capabilities
        │     ├── InProcess: descriptors from CapabilityRuntime (no listener)
        │     └── LocalMcp: start/wait for the loopback MCP server, then connect
        ├── Connect each enabled downstream MCP server
        ├── Connect remote A2A agents (agent card discovery)
        ├── Discover & filter tools from all sources
        ├── Build system instructions
        ├── Create the OpenAI-compatible ChatClient → AIAgent
        ├── Create FileChatHistoryProvider (if persistence enabled)
        ├── Create AgentSession
        └── Set status: "Ready"

RunAsync(message)                                              ← Primary API
  ├── Auto-initialize if not already done
  ├── Acquire run lock (serialized execution)
  ├── Run agent → collect AgentResponse
  │     ├── Messages[] — all intermediate steps (tool calls, results, text)
  │     ├── Usage — token counts (input, output)
  │     └── FinishReason — Stop, ToolCalls, Length, etc.
  ├── Fire OnResponseReceived (text convenience)
  └── Release run lock

RunStreamingAsync(message)                                     ← Streaming API
  ├── Auto-initialize if not already done
  ├── Acquire run lock
  ├── Stream AgentResponseUpdate chunks
  │     ├── TextContent — text deltas
  │     ├── FunctionCallContent — tool calls (name, args, callId)
  │     └── FunctionResultContent — tool results
  ├── Fire OnResponseDelta / OnToolCall / OnToolResult
  ├── Fire OnResponseReceived when complete
  └── Release run lock

SendMessageAsync(message)                                      ← Convenience (backward compat)
  └── Calls RunAsync → returns response.Text

ShutdownAsync()
  ├── Cancel in-flight turns and wait up to the drain timeout
  ├── Dispose all MCP/A2A client connections
  ├── Clear agent and session references
  └── Set status: "Stopped"
```

---

## 2. AgentRuntimeConfig Asset Reference

Create a config asset from the Unity menu: **LiveLink > Create Agent Runtime Config**.

### Chat backend

| Field | Type | Default | Description |
|---|---|---|---|
| `Agent Name` | `string` | `"LiveLink Agent"` | Logical name used by the agent runtime. Visible in logs and self-identification. |
| `API Endpoint` | `string` | `""` | Empty uses the default OpenAI endpoint. Set a custom URL for Azure OpenAI, a local model server or another OpenAI-compatible API. |
| `Model` | `string` | `"gpt-4o-mini"` | Model identifier used for reasoning and tool selection (for example `gpt-4o-mini`, `deepseek-chat` or a local model name). |
| `Prefer Environment API Key` | `bool` | `true` | When enabled, the runtime reads the key from a credential provider, then the environment variable, before falling back to the asset value. **Keep enabled.** |
| `API Key Environment Variable` | `string` | `"OPENAI_API_KEY"` | Name of the environment variable to read. |
| `API Key` | `string` | `""` | Asset-stored fallback key. Used only when no runtime key, credential provider value or environment value is available. **Do not commit.** |

Key resolution order: `SetApiKey(...)` runtime key → `SetCredentialProvider(...)` → environment variable (when preferred) → asset value. `ResolveApiKey()` exposes the result without serializing it.

### Agent behavior and local capabilities

| Field | Type | Default | Description |
|---|---|---|---|
| `System Instructions` | `string` (TextArea) | Unity assistant prompt | Injected as the system message. The default asks the agent to inspect the scene before answering. |
| `Allow Scene Mutation Tools` | `bool` | `true` | Gates first-party write tools (`spawn_object`, `spawn_gltf`, `transform_object`, `delete_object`, `rename_object`, `set_parent`, `set_active`). Applied while the tool list is built; call `ReinitializeAsync` after changing it. |
| `Enable Local Unity Capabilities` | `bool` | `true` | Serialized property `_enableLocalLiveLinkMcp`, retained for compatibility. Exposes the first-party Unity capability surface to the agent. |
| `Local Capability Transport` | `AgentLocalCapabilityTransport` | `InProcess` | `InProcess` calls the capability runtime directly. `LocalMcp` uses the loopback MCP compatibility path. |
| `Auto Start Local MCP` | `bool` | `true` | Applies only to `LocalMcp`: start the local server if it is not running. |
| `HTTP Transport Mode` | `AgentMcpHttpTransportMode` | `StreamableHttp` | Applies only to `LocalMcp`. `Sse` is accepted in the asset but overridden to `StreamableHttp` with a warning because the legacy SSE path is fragile with the current MCP C# SDK in Unity. |
| `Connection Timeout (Seconds)` | `float` | `15` | `LocalMcp` handshake timeout. In the Editor it is clamped to 3–5 seconds for faster iteration. |
| `Readiness Timeout (Seconds)` | `float` | `10` (minimum 3) | `LocalMcp` health-check wait after auto-start. |

### Chat history persistence

| Field | Type | Default | Description |
|---|---|---|---|
| `Enable Persistent Chat History` | `bool` | `false` | Save history to local files and restore it across play sessions and restarts. |
| `Conversation ID` | `string` | `"default"` | Selects which history stream to resume. Use different IDs for separate users or contexts. |
| `Storage Subdirectory` | `string` | `"LiveLink/AgentHistory"` | Relative path under `Application.persistentDataPath`. |
| `Max Persisted Messages` | `int` | `200` (min 10) | Caps restored history; oldest entries are trimmed first. |
| `Max File Size (Bytes)` | `int` | `1048576` (min 16384) | Warning threshold for oversized history files. Trimming is by message count, not bytes. |

### Downstream MCP servers

| Field | Type | Description |
|---|---|---|
| `External MCP Servers` | `List<AgentExternalMcpServerConfig>` | Downstream MCP server configurations. Each entry is independently enabled. |

Each `AgentExternalMcpServerConfig` entry has:

| Field | Type | Default | Description |
|---|---|---|---|
| `Enabled` | `bool` | `true` | Toggle this server without removing the config. |
| `Display Name` | `string` | `"External MCP Server"` | Label shown in logs and the inspector. |
| `Transport Type` | `AgentMcpTransportType` | `Http` | `Http` or `Stdio`. |
| `Endpoint` | `string` | `""` | URL for HTTP MCP servers. |
| `HTTP Transport Mode` | `AgentMcpHttpTransportMode` | `AutoDetect` | `AutoDetect`, `StreamableHttp` or `Sse`. |
| `Connection Timeout (Seconds)` | `float` | `30` | Handshake timeout. |
| `Headers` | `List<AgentNamedValue>` | empty | HTTP headers, for example `Authorization: Bearer ...`. |
| `Command` | `string` | `""` | Executable path for Stdio servers. |
| `Arguments` | `List<string>` | empty | Command-line arguments for the Stdio process. |
| `Working Directory` | `string` | `""` | Process working directory for Stdio servers. |
| `Environment Variables` | `List<AgentNamedValue>` | empty | Environment entries for the Stdio process. |
| `Use Tool Allow List` | `bool` | `false` | Expose only the tools listed in `Allowed Tools`. |
| `Allowed Tools` | `List<string>` | empty | Case-insensitive tool names to expose when the allow list is enabled. |

### Remote A2A agents

| Field | Default | Description |
|---|---|---|
| `Enabled` | `true` | Toggle this peer. |
| `Display Name` | `"Remote Agent"` | Becomes the delegation tool name with the configured prefix. |
| `Endpoint` | `""` | Remote agent base URL. |
| `Auto-Discover via Agent Card` | `true` | Fetch `/.well-known/agent-card.json` on connect. |
| `Connection Timeout (Seconds)` | `30` | HTTP timeout. |
| `Headers` | empty | Custom headers such as `Authorization`. |
| `Enable Streaming` | `true` | Use SSE when the peer supports it. |
| `Tool Name Prefix` | `ask_` | Prefix for the generated delegation tool. |
| `Accept Self-Signed Certificates` | `false` | Development/enterprise-CA escape hatch. Do not enable for public endpoints. |

### A2A hosting

| Field | Default | Description |
|---|---|---|
| `Enable A2A Hosting` | `false` | Start the A2A host server. |
| `Port` | `8082` | Listen port (MCP uses `8081`). |
| `Agent Name` | `"Unity Agent"` | Name shown in the agent card. |
| `Description` | LiveLink description | Description shown in the agent card. |
| `Version` | `"1.0.0"` | Agent card version string. |
| `Enable Streaming` | `true` | Advertise and serve SSE streaming. |
| `Auth Token` | `""` | Built-in bearer auth. Required for non-loopback hosting unless a custom authenticator is injected. |
| `Allow External Mutation Tools` | `false` | Enables external A2A mutation only when combined with an authenticated principal, agent mutation permission and LiveLink host external-mutation permission |
| `Rate Limit Per Minute` | `0` | Per-IP request limit; `0` means unlimited. |
| `Skills` | empty | Skills exposed in the agent card. |

---

## 3. Step-by-Step Setup Guide

### Prerequisites

- Unity **6000.2.14f1** or newer in the currently validated line. Desktop/mobile/XR IL2CPP, WebGL and visionOS need their own build and runtime evidence; import/compile alone is not a support claim.
- An OpenAI API key
- A scene with a `LiveLinkManager` component (create via **LiveLink > Create Manager**)

### Step 1: Create the Config Asset

1. In the Unity menu, go to **LiveLink > Create Agent Runtime Config**.
2. Name the asset (default: `LiveLinkAgentRuntimeConfig.asset`) and save it in your project.
3. Select the asset in the Project window to configure it in the Inspector.

### Step 2: Configure API Access

1. Set your `OPENAI_API_KEY` environment variable (recommended), inject a credential provider, or paste the key into the `API Key` field.
2. Choose your model. `gpt-4o-mini` is the default and cost-effective; a stronger model may help with complex scene analysis.
3. Set `API Endpoint` only when using Azure OpenAI, a local server or another OpenAI-compatible backend.

### Step 3: Configure System Instructions

Edit the `System Instructions` field. The default prompt tells the agent to inspect the scene before answering. You can customize it to:

- Restrict the agent to specific scene areas
- Define personality or tone
- Add domain-specific knowledge

### Step 4: Create the Runtime GameObject

1. In the Unity menu, go to **LiveLink > Create Embedded Agent Runtime**.
2. This creates a GameObject named "LiveLink Embedded Agent" with the `EmbeddedAgentRuntime` component.
3. In the Inspector, assign your `AgentRuntimeConfig` asset to the `Config` field.
4. If you have a `LiveLinkManager` in the scene, assign it to the `LiveLinkManager` field. If left empty, the runtime will search for one automatically.

### Step 5: Configure Behavior Toggles

| Toggle | Default | When to enable |
|---|---|---|
| `Auto Initialize` | `true` | Agent starts automatically when Play Mode begins. Disable for manual control. |
| `Create Session On Initialize` | `true` | Agent session is created during initialization. Disable to create it later. |
| `Persist Across Scenes` | `true` | Runtime survives scene loads via `DontDestroyOnLoad`. |
| `Turn Timeout Seconds` | `120` | Abandons a `StartTurn` turn after this many seconds; `0` disables the timeout. |

### Step 6: Wire UI Events (Optional)

In the Inspector's Events section, bind listeners to:

- `OnResponseReceived` — final agent text
- `OnResponseDelta` — incremental text chunks during `StartTurn`
- `OnError` — error messages
- `OnStatusChanged` — status indicator updates
- `OnToolCall` / `OnToolResult` — tool activity
- `OnTurnEnded` — turn completion, cancellation or failure
- `OnConnectionLost` / `OnConnectionRestored` — downstream connection state

### Step 7: Enter Play Mode

If `Auto Initialize` is enabled, the agent will:

1. Discover local Unity capabilities (in process by default)
2. Connect to any enabled downstream MCP servers
3. Connect any enabled remote A2A agents
4. Discover available tools
5. Create the agent and session
6. Set status to "Ready"

You can also use the Inspector controls at runtime:

- **Initialize** — start the runtime
- **Reinitialize** — shut down and restart
- **Reset Session** — create a new agent session (clears in-memory context)
- **Run Suggested Test** — send a predefined prompt to verify the agent is working

---

## 4. Downstream MCP Server Configuration

Downstream MCP servers extend the agent's capabilities beyond scene tools. They are configured per-server in the `AgentRuntimeConfig` asset and are available **only to the embedded agent** — they are not re-exposed through the LiveLink MCP server.

### HTTP MCP Servers

For servers accessible over the network:

```
Display Name:    Docs MCP Server
Transport Type:  Http
Endpoint:        http://localhost:9000/mcp
HTTP Transport Mode: StreamableHttp
Connection Timeout:  30
Headers:
  - Name: Authorization
    Value: Bearer sk-xxxx
```

**Transport mode guidelines:**

| Mode | When to use |
|---|---|
| `StreamableHttp` | Modern MCP servers; recommended for new configurations. |
| `Sse` | Legacy servers that only support Server-Sent Events. |
| `AutoDetect` | The asset default; lets the MCP C# SDK negotiate. Set `StreamableHttp` explicitly for predictable production behavior. |

### Stdio MCP Servers

For local processes that communicate via stdin/stdout:

```
Display Name:    Filesystem MCP
Transport Type:  Stdio
Command:         npx
Arguments:       -y, @modelcontextprotocol/server-filesystem, /path/to/allowed/dir
Working Directory: (optional)
Environment Variables:
  - Name: NODE_ENV
    Value: production
```

**Platform support:**

| Platform | Status |
|---|---|
| Unity Editor | Implemented |
| Windows / macOS / Linux standalone | Implemented for desktop players; the current validation matrix only includes a Windows Mono Player smoke, not a stdio-server smoke |
| Android / iOS / WebGL / Consoles | Not supported; throws `PlatformNotSupportedException` because the process transport is unavailable |

Stdio entries execute local processes with the privileges of the Unity application. Only configure commands you trust.

### Tool Allow Lists

Each downstream server supports optional tool filtering:

1. Enable `Use Tool Allow List` on the server config.
2. Add tool names to the `Allowed Tools` list.
3. Only matching tools are exposed to the agent. All other tools from that server are silently dropped.

Matching is case-insensitive.

### Testing Connections in the Editor

1. Select your `AgentRuntimeConfig` asset.
2. Expand a downstream server entry.
3. Click **Test Connection**.
4. The editor will attempt to connect, list discovered tools, and display results in a dialog.

This does not require entering Play Mode.

---

## 5. Persistent Chat History System

### How It Works

When `Enable Persistent Chat History` is on, the agent uses a `FileChatHistoryProvider` to:

1. **Restore** history from disk when creating a session
2. **Store** new request/response message pairs after each agent invocation
3. **Trim** history to the configured maximum message count

### Storage Format

History files are stored as JSON under `Application.persistentDataPath`:

```
{persistentDataPath}/
  {StorageSubdirectory}/
    {sha256(conversationId)}.json
```

The file name is a SHA-256 hash of the conversation ID, preventing filesystem issues with special characters.

### Document Schema

```json
{
  "schemaVersion": 1,
  "conversationId": "default",
  "createdUtc": "2026-05-03T10:00:00Z",
  "updatedUtc": "2026-05-03T10:15:00Z",
  "messages": [
    {
      "role": "user",
      "text": "What objects are in the scene?",
      "authorName": null,
      "createdAt": "2026-05-03T10:00:01Z",
      "messageId": "msg_abc123",
      "rawMessageJson": "{\"role\":\"user\",\"text\":\"What objects are in the scene?\"}"
    }
  ]
}
```

Each message stores both a simplified representation (`role`, `text`) and a full `rawMessageJson` for lossless round-tripping. If deserialization of the raw JSON fails, the provider falls back to the simplified fields.

### Atomic Writes

The provider uses a write-to-temp-then-replace strategy:

1. Write to `{file}.tmp`
2. Replace original with `{file}.bak` as backup
3. Move `.tmp` to the final path
4. Clean up `.tmp` if it still exists

This prevents corruption from interrupted writes.

### Corrupt File Recovery

If a history file fails to parse, the provider:

1. Renames it to `{file}.corrupt-{timestamp}`
2. Creates a fresh empty history
3. Logs a warning

### Conversation ID Strategy

| Use case | Conversation ID |
|---|---|
| Single-user app | `"default"` |
| Multi-user app | `"user_{userId}"` |
| Per-feature isolation | `"scene_editor"`, `"qa_bot"` |
| Reset history | Change the ID (old file remains on disk) |

---

## 6. UI Events Reference

### 6.1 Play Mode Chat Window

A built-in editor window lets you chat with the agent interactively during Play Mode.

**Open via:** `LiveLink > Agent Chat` menu, or click **"Open Chat Window"** in the EmbeddedAgentRuntime Inspector.

**Features:**
- Scrollable message area with user/agent/tool-call/tool-result/error entries
- Streaming text display with real-time updates and spinner animation
- Collapsible tool call foldouts showing name, arguments, and call ID
- Collapsible tool result foldouts showing return values
- Per-response usage display: input/output tokens, duration, finish reason
- Enter to send, Shift+Enter for newline
- Stop button to cancel in-flight streaming
- Auto-scroll toggle, usage toggle, clear button

**How it works internally:**
The chat window uses `RunStreamingAsync` to get typed `AgentResponseUpdate` chunks. It inspects each update's `Contents` list for `FunctionCallContent` and `FunctionResultContent` to build the structured message timeline. `UsageContent` items provide token statistics.

### 6.2 Event Reference

All events are `public` fields on `EmbeddedAgentRuntime` and can be wired from the Inspector or subscribed to in code.

### OnResponseReceived

```csharp
public AgentTextEvent OnResponseReceived; // UnityEvent<string>
```

- **Payload:** Final text response from the agent.
- **Thread:** Always dispatched to the Unity main thread.
- **When:** After a turn completes successfully through `SendMessageAsync`, `RunAsync` or `StartTurn`.

**Example:**
```csharp
agentRuntime.OnResponseReceived.AddListener(response => {
    Debug.Log($"Agent says: {response}");
    uiText.text = response;
});
```

### OnError

```csharp
public AgentTextEvent OnError; // UnityEvent<string>
```

- **Payload:** Full exception string (includes stack trace).
- **Thread:** Always dispatched to the Unity main thread.
- **When:** On initialization failure or request failure. Also logged via `Debug.LogError`.

**Example:**
```csharp
agentRuntime.OnError.AddListener(error => {
    Debug.LogError($"Agent error: {error}");
    ShowErrorPanel(error);
});
```

### OnStatusChanged

```csharp
public AgentTextEvent OnStatusChanged; // UnityEvent<string>
```

- **Payload:** Status string describing the current phase.
- **Thread:** Always dispatched to the Unity main thread.
- **When:** On every internal state transition.

**Known status values:**

| Status | Meaning |
|---|---|
| `"Idle"` | Initial state before initialization |
| `"Initializing agent runtime..."` | Initialization started |
| `"Connecting to local LiveLink MCP..."` | Connecting to local MCP server |
| `"Local LiveLink MCP connected."` | Local connection established |
| `"Connecting external MCP: {name}..."` | Connecting to a downstream server |
| `"Connected external MCP: {name}"` | Downstream connection established |
| `"Preparing agent tools..."` | Building the tool list |
| `"Creating OpenAI chat client..."` | Instantiating the OpenAI client |
| `"Creating embedded agent..."` | Creating the Agent Framework agent |
| `"Creating agent session..."` | Creating the agent session |
| `"Ready. Connected N MCP server(s)."` | Initialization complete |
| `"Running agent..."` | Processing a user message |
| `"Response received."` | Message processing complete |
| `"Agent request failed."` | An error occurred during processing |
| `"Agent session reset."` | Session was reset |
| `"Stopped."` | Shutdown complete |

### OnToolCall

```csharp
public AgentToolCallEvent OnToolCall; // UnityEvent<string, string>
```

- **Parameter 1:** Tool name (e.g., `"read_scene_hierarchy"`).
- **Parameter 2:** Serialized JSON parameters (e.g., `{"depth":3}`).
- **Thread:** Always dispatched to the Unity main thread.
- **When:** Before each tool invocation, regardless of whether it comes from a capability, a downstream MCP server or an A2A peer.

**Example:**
```csharp
agentRuntime.OnToolCall.AddListener((toolName, jsonParams) => {
    Debug.Log($"Tool called: {toolName} with {jsonParams}");
    toolLog.Add($"{toolName}({jsonParams})");
});
```

### OnResponseDelta

```csharp
public AgentTextEvent OnResponseDelta; // UnityEvent<string>
```

- **Payload:** One incremental text chunk.
- **When:** During a `StartTurn` turn when the backend streams text. Not every tool cycle yields a delta.

### OnToolResult

```csharp
public AgentToolCallEvent OnToolResult; // UnityEvent<string, string>
```

- **Parameter 1:** Tool name.
- **Parameter 2:** Serialized result.
- **When:** A tool returns during a `StartTurn` turn.

### OnTurnEnded

```csharp
public AgentTextEvent OnTurnEnded; // UnityEvent<string>
```

- **Payload:** `completed`, `cancelled` or `failed` (the `TurnOutcome*` constants).
- **When:** Exactly once at the end of every `StartTurn` turn, whatever the outcome. On failure, details are also reported through `OnError`.

### OnConnectionLost / OnConnectionRestored

```csharp
public AgentTextEvent OnConnectionLost;      // UnityEvent<string>
public AgentTextEvent OnConnectionRestored;  // UnityEvent<string>
```

- **Payload:** Server name.
- **When:** An MCP connection is lost, or restored after a successful reconnect attempt.

### Subscribing in Code

```csharp
public class AgentUI : MonoBehaviour
{
    [SerializeField] private EmbeddedAgentRuntime _agentRuntime;

    private void OnEnable()
    {
        _agentRuntime.OnResponseReceived.AddListener(HandleResponse);
        _agentRuntime.OnResponseDelta.AddListener(HandleDelta);
        _agentRuntime.OnError.AddListener(HandleError);
        _agentRuntime.OnStatusChanged.AddListener(HandleStatus);
        _agentRuntime.OnToolCall.AddListener(HandleToolCall);
        _agentRuntime.OnToolResult.AddListener(HandleToolResult);
        _agentRuntime.OnTurnEnded.AddListener(HandleTurnEnded);
    }

    private void OnDisable()
    {
        _agentRuntime.OnResponseReceived.RemoveListener(HandleResponse);
        _agentRuntime.OnResponseDelta.RemoveListener(HandleDelta);
        _agentRuntime.OnError.RemoveListener(HandleError);
        _agentRuntime.OnStatusChanged.RemoveListener(HandleStatus);
        _agentRuntime.OnToolCall.RemoveListener(HandleToolCall);
        _agentRuntime.OnToolResult.RemoveListener(HandleToolResult);
        _agentRuntime.OnTurnEnded.RemoveListener(HandleTurnEnded);
    }

    private void HandleResponse(string text) { /* update UI */ }
    private void HandleError(string error) { /* show error */ }
    private void HandleStatus(string status) { /* update indicator */ }
    private void HandleToolCall(string name, string args) { /* log */ }
}
```

---

## 7. A2A (Agent-to-Agent) Protocol

### Overview

LiveLink implements a JSON-RPC subset of the [A2A v1.0 protocol](https://a2a-protocol.org). A2A originated at Google (April 2025), was donated to the Linux Foundation (June 2025), and became a Growth Stage project of the Linux Foundation-directed Agentic AI Foundation on 2026-08-27. A2A complements MCP (tool integration) by handling agent-to-agent delegation and discovery. This document does not claim the full 11-operation v1.0 method surface, gRPC/HTTP+JSON bindings, or full v0.3 compatibility.

The implementation has two sides:

| Component | Purpose |
|-----------|---------|
| **A2A Client** | Discover and delegate tasks to remote A2A agents |
| **A2A Host Server** | Expose the Unity agent as a discoverable A2A endpoint |

### 7.1 A2A Client — Remote Agent Delegation

#### Configuration

Add remote agents in `AgentRuntimeConfig > Remote A2A Agents`:

| Field | Description |
|-------|-------------|
| `Enabled` | Toggle this agent on/off |
| `Display Name` | Human-readable name (becomes tool name: `ask_{name}`) |
| `Endpoint` | Remote agent URL (e.g., `https://openclaw-host`) |
| `Auto-Discover via Agent Card` | Fetch `/.well-known/agent-card.json` on connect |
| `Connection Timeout` | HTTP timeout in seconds |
| `Headers` | Custom headers (e.g., `Authorization: Bearer ...`) |
| `Enable Streaming` | Use SSE streaming when the remote agent supports it |
| `Tool Name Prefix` | Custom tool name prefix (default: `ask_`) |
| `Accept Self-Signed Certificates` | Trust untrusted TLS certificates; development/enterprise CA only |

#### How It Works

1. On `InitializeAsync`, the runtime fetches each remote agent's card from `/.well-known/agent-card.json`
2. The agent card describes capabilities, skills, and endpoints
3. Each remote agent is wrapped as an `AIFunction` tool (e.g., `ask_openclaw`)
4. The embedded agent can invoke these tools to delegate questions/tasks
5. Remote agent skills are included in the system prompt

#### SSE Streaming & Reconnection

When streaming is enabled and the remote agent supports it, responses arrive as SSE events. Because a first dispatch may already have mutated the remote task, this client deliberately makes **one attempt** and does not replay the complete message. A dropped stream is an unknown outcome, not a successful retry. Task-level reconnection with SubscribeToTask is not implemented; heartbeats and device-only reconnect/standby behavior are not validated.

#### Platform Notes

| Platform | Status | Notes |
|----------|--------|-------|
| Unity 6000.2.14f1 Editor | Package compiled; see validation report | Loopback protocol smoke and .NET contracts have separate evidence |
| Android / Meta Quest / iOS | Device validation pending | IL2CPP build, stripping and device execution are release gates |
| WebGL | Browser integration pending | Native TCP listeners are unavailable; a browser/Gateway adapter is required |

### 7.2 A2A Host Server — Expose Unity Agent

#### Configuration

Configure in `AgentRuntimeConfig > A2A Hosting`:

| Field | Description |
|-------|-------------|
| `Enabled` | Start the A2A host server (default off) |
| `Port` | Listen port (default: 8082, MCP uses 8081) |
| `Agent Name` | Name shown in agent card |
| `Agent Description` | Description shown in agent card |
| `Agent Version` | Version string |
| `Enable Streaming` | Advertise and serve SSE streaming |
| `Auth Token` | Built-in Bearer authentication; required for non-loopback hosting unless an authenticator is injected |
| `Allow External Mutation Tools` | Off by default; mutation also requires an authenticated principal and the applicable agent/manager permissions |
| `Rate Limit Per Minute` | Per-IP rate limit (0 = unlimited) |
| `Task Retention Seconds` | Idle task/context TTL (default: 3600; 0 = no TTL) |
| `Max Tasks` | Retained task capacity (default: 256; new-task requests recycle idle terminal tasks first; 0 = unlimited) |
| `Max Contexts` | Separate-message context-owner capacity (default: 1024; 0 = unlimited) |
| `Max Task History` | Newest messages retained per task (default: 100; 0 = unlimited) |
| `Max Task Artifacts` | Newest artifacts retained per task (default: 100; 0 = unlimited) |
| `Skills` | List of skills exposed in agent card |

#### Endpoints

| Method | Path | Description |
|--------|------|-------------|
| `GET` | `/.well-known/agent-card.json` | Agent discovery (A2A v1.0) |
| `POST` | `/a2a` | JSON-RPC request; synchronous or SSE response |
| `GET` | `/health` | Health check |
| `OPTIONS` | `/a2a` | CORS preflight |

#### JSON-RPC methods

| Method | Purpose |
|---|---|
| `SendMessage` | Send a message and return a task or message |
| `SendStreamingMessage` | Stream task/message updates as SSE |
| `GetTask` | Read task state by task ID |
| `CancelTask` | Request cancellation of a task |

Requests must send `A2A-Version: 1.0`. Unsupported or missing versions return `-32009`. Task identity is scoped to the authenticated principal; a different principal cannot read or cancel another principal's task.

#### Security

- **Bearer Auth**: Set `Auth Token` in config. Incoming requests must include `Authorization: Bearer <token>`.
- **Non-loopback binding**: rejected at startup unless an authenticator is configured.
- **Rate Limiting**: Per-IP fixed one-minute window. Exceeding the configured limit returns 429; zero is unlimited.
- **Browser Origin**: unlisted origins receive 403 before dispatch. `A2AHostServer.AllowedOrigins` is empty by default.
- **Request size**: headers are capped at 32 KiB and request bodies at 1 MiB. Oversized JSON-RPC requests return 413 before allocation.
- **Retention**: task/intake and cache bounds are not merely connection caps. Idle tasks/context owners expire under the configured TTL; tasks with a running or accepted pending turn are not evicted. New-task admission can recycle idle terminal tasks at capacity, while active tasks cause an explicit capacity error. History/artifacts retain their newest configured items. Rate-limit windows older than one minute are removed and the IP table is bounded. Agent-session histories, restart persistence and general request idempotency are separate unimplemented work.
- **Concurrent continuation**: admission and history append are atomic per task. An accepted follow-up executes once, even if another accepted turn completes first; that intermediate task state remains Working while another turn is pending. Cancellation while waiting for the run lock returns the canceled task instead of an empty HTTP 500. A same-task/same-message-id pending duplicate receives a snapshot rather than another dispatch; this is in-memory pending dedupe, not persistent idempotency.
- **Public endpoints**: a non-loopback `PublicUrl` must use HTTPS. The bundled raw TcpListener is loopback-oriented; deploy it behind an HTTPS terminator instead of advertising plain HTTP publicly.
- **Scope**: JSON-RPC only; `ListTasks`, `SubscribeToTask`, task-push configuration methods and `GetExtendedAgentCard` are not implemented. Errors for undeclared/unsupported operations report an A2A error code and must not be misread as capability support.

### 7.3 Testing

Run A2A tests with:

```bash
dotnet test Tests~/A2A.Tests/A2A.Tests.csproj
```

Tests cover: protocol types (serialization round-trip), client HTTP behavior (mock), SSE streaming (single + multi-line data), tool wrapper (name sanitization, invocation), host server (routing, auth, streaming), agent card builder, and resilience patterns (retry, reconnection).

---

## 8. Security Considerations

### API Key Management

| Practice | Recommendation |
|---|---|
| Environment variable | **Preferred.** Keep `Prefer Environment API Key` enabled. Set `OPENAI_API_KEY` in the deployment environment. |
| Credential provider | **Preferred for players.** Call `SetCredentialProvider` with a platform credential store; the value takes priority over the environment and asset. |
| Runtime-injected key | Call `SetApiKey` from a login/secret flow. It has the highest priority and is never serialized. |
| Asset-stored key | Use only as a fallback for local development. Never commit to version control. Add the asset to `.gitignore`. The public `ApiKey` getter and `ResolveApiKey()` can expose it to any script holding the asset reference. |

### Mutation Tool Gating

The `Allow Scene Mutation Tools` flag on `AgentRuntimeConfig` controls whether first-party write tools are exposed to the agent:

**Blocked tools when disabled:**
- `spawn_object`
- `spawn_gltf`
- `transform_object`
- `delete_object`
- `rename_object`
- `set_parent`
- `set_active`

**Use cases:**
- **Read-only QA agents:** Disable mutation to prevent the agent from modifying the scene.
- **Level design assistants:** Enable mutation to allow the agent to spawn and arrange objects.
- **Downstream MCP servers:** This flag applies only to first-party Unity capabilities. External servers are controlled by their own tool allow lists.
- **A2A turns:** External callers are additionally read-only unless `A2AHostConfig.AllowExternalMutationTools` is enabled **and** the Unity host also allows external mutation. The A2A flag cannot widen host policy by itself.

Changing `Allow Scene Mutation Tools` takes effect after `ReinitializeAsync`, because the tool list is built during initialization.

### Downstream MCP Server Trust

- Downstream MCP servers run with the same privileges as the Unity application.
- Stdio servers execute local processes — only configure commands you trust.
- HTTP headers (including auth tokens) are stored in the config asset. Protect the asset accordingly.
- Embedded-agent identity comes from the trusted in-process context, not from `X-LiveLink-Consumer`; custom headers must never grant elevated capability permissions. `LocalMcp` remains only as an explicit legacy transport.

### Chat History on Disk

- History files are stored in `Application.persistentDataPath` as plain JSON.
- They may contain sensitive conversation data.
- On platforms where users can access the filesystem (desktop), consider encrypting the history directory or disabling persistence for sensitive applications.
- Corrupt files are renamed, not deleted, preserving data for debugging.

### Network Exposure

- The embedded agent makes outbound HTTPS connections to OpenAI and configured MCP endpoints.
- No inbound ports are opened by the agent runtime itself (the LiveLink MCP server opens its own ports separately).
- Ensure firewall rules permit outbound HTTPS to your configured endpoints.

---

## 9. Known Limitations

The previous design-issue and refactoring lists described pre-2.0 code. They have been removed rather than kept as a stale bug list. The observable limitations below are the ones that remain relevant to integrators.

### Local capability transport

- `InProcess` is the default and has no listener, health probe, MCP session or HTTP timeout. The legacy timeout settings do not apply to it.
- `LocalMcp` still depends on the loopback MCP server. `Auto Start Local MCP` and `Readiness Timeout` apply only to that mode.
- Selecting `Sse` for the local transport is overridden to `StreamableHttp` with a warning. Use the default instead of relying on legacy SSE.
- In the Unity Editor, the local MCP connection timeout is clamped to 3–5 seconds for iteration speed; players use the configured value.
- `Allow Scene Mutation Tools` and the local transport are applied while the tool list is built. Call `ReinitializeAsync` after changing them.

### A2A

- The built-in host supports a single bearer token or a custom authenticator. It is not a multi-tenant identity or authorization service.
- Hosting is loopback-only by default; non-loopback binding requires authentication and should sit behind TLS.
- Task state is in memory. Tasks do not survive domain reloads, scene teardown or process restart.
- Push-notification configuration methods are not implemented.
- HTTP headers are bounded, but the current request reader does not enforce a body-size limit. Put a request limit in a Gateway or reverse proxy.
- Remote-delegation reconnection is bounded. Do not assume seamless recovery from long device suspension without device validation.
- `Accept Self-Signed Certificates` disables normal certificate validation for that peer. Restrict it to development or a controlled enterprise CA.
- A2A turns are read-only for external principals by default. `A2AHostConfig.AllowExternalMutationTools` does not override the Unity host's external mutation policy.

### Platform and deployment

- Native inbound listeners are unavailable in WebGL. In-process capabilities work, but remote access needs a browser-compatible outbound adapter.
- Android/Quest, iOS, visionOS, Windows IL2CPP, macOS and Linux have not passed build-and-run validation in the current evidence set.
- Stdio downstream servers are intended for the Editor and desktop players; mobile/console process hosting is not validated.
- There is no bundled production Gateway, service discovery or load balancer.
- The official Unity EditMode suite passes 31/31 on the local Unity 6000.2.14f1 installation. IL2CPP and physical-device behavior remain separate gates.

### Data and history

- Persistent history is plain JSON under `Application.persistentDataPath`. It can contain sensitive conversation data; encrypt the directory or disable persistence where appropriate.
- `Conversation ID` selects a file stream. It is not an authenticated tenant boundary. Use explicit session IDs at the runtime API when callers must be isolated.
- The maximum file size is a warning threshold; trimming is by message count.
- Corrupt history files are renamed rather than deleted.

### Tools and trust

- Downstream MCP servers run with the privileges of the Unity application. Stdio entries execute local processes.
- Header and environment values in the config asset can contain secrets. Protect the asset and prefer runtime credential injection.
- Dynamic tools retain reflection and manifest paths alongside generated invokers. Only the generated path is AOT-oriented; passing .NET tests does not prove IL2CPP correctness.
- Unclassified downstream or delegation tools are denied to restricted A2A turns because they may have side effects.

---

## Appendix: File Inventory

| File | Purpose |
|---|---|
| `Runtime/Agent/EmbeddedAgentRuntime.cs` | Core runtime component and UnityEvents |
| `Runtime/Agent/AgentRuntimeConfig.cs` | Configuration ScriptableObject |
| `Runtime/Agent/AgentLocalCapabilityTransport.cs` | `InProcess` / `LocalMcp` selector |
| `Runtime/Agent/CapabilityAIFunction.cs` | Capability-to-`AITool` adapter |
| `Runtime/Agent/AgentExternalMcpServerConfig.cs` | Downstream MCP server DTO |
| `Runtime/Agent/A2A/AgentA2ARemoteConfig.cs` | Remote A2A peer configuration |
| `Runtime/Agent/A2A/A2AHostConfig.cs` | A2A host configuration |
| `Runtime/Agent/AgentMcpClientFactory.cs` | MCP client creation factory |
| `Runtime/Agent/AgentMcpConnectionTester.cs` | Editor connection test wrapper |
| `Runtime/Agent/AgentMcpConnectionTestResult.cs` | Connection test result DTO |
| `Runtime/Agent/FileChatHistoryProvider.cs` | Persistent chat history |
| `Runtime/Agent/AgentToolNames.cs` | Mutation tool name registry |
| `Runtime/Agent/AgentNamedValue.cs` | Serializable key/value pair |
| `Runtime/Agent/AgentMcpTransportType.cs` | Transport type enum |
| `Runtime/Agent/AgentMcpHttpTransportMode.cs` | HTTP transport mode enum |
| `Editor/Agent/EmbeddedAgentRuntimeEditor.cs` | Runtime component Inspector |
| `Editor/Agent/AgentRuntimeConfigEditor.cs` | Config asset Inspector |
