# EmbeddedAgentRuntime API Reference

## Overview

`EmbeddedAgentRuntime` hosts a Microsoft Agent Framework `AIAgent` inside Unity. It combines:

- an OpenAI-compatible chat backend;
- first-party Unity capabilities, called in process by default;
- an optional loopback MCP compatibility transport;
- downstream MCP servers;
- remote A2A delegates;
- persistent chat history;
- UnityEvents for UI integration.

The Microsoft Agent Framework response types remain available. AIIA-owned `AgentRequest`/`AgentResult`/`AgentEvent` contracts are available when callers should not depend on framework types.

---

## Quick Start

```csharp
[SerializeField] private EmbeddedAgentRuntime _agentRuntime;

// Structured response
AgentResponse response = await _agentRuntime.RunAsync("Move the chair to the left");

string answer = response.Text;

foreach (ChatMessage msg in response.Messages)
{
    foreach (AIContent content in msg.Contents)
    {
        switch (content)
        {
            case TextContent text:
                Debug.Log($"Text: {text.Text}");
                break;
            case FunctionCallContent call:
                Debug.Log($"Tool call: {call.Name}({call.Arguments})");
                break;
            case FunctionResultContent result:
                Debug.Log($"Tool result: {result.Result}");
                break;
        }
    }
}

if (response.Usage != null)
{
    Debug.Log($"Tokens: {response.Usage.InputTokenCount} in / {response.Usage.OutputTokenCount} out");
}

Debug.Log($"Finish reason: {response.FinishReason}");
```

`RunAsync(string)` uses the `"default"` local session. Use `RunAsync(AgentRequest)` with an explicit `SessionId` when a web/A2A caller must not share the local UI conversation.

---

## Core Methods

### `RunAsync(string message, CancellationToken) → Task<AgentResponse>`

Primary Microsoft Agent Framework API. Returns:

| Property | Type | Description |
|---|---|---|
| `Text` | `string` | Aggregated text |
| `Messages` | `IList<ChatMessage>` | All messages, including tool calls and results |
| `Usage` | `UsageDetails` | Input/output/total token counts |
| `FinishReason` | `ChatFinishReason?` | `Stop`, `ToolCalls`, `Length`, `ContentFilter`, etc. |
| `AdditionalProperties` | dictionary | Provider-specific metadata |

`ChatMessage.Contents` can contain `TextContent`, `FunctionCallContent`, `FunctionResultContent` and `DataContent`.

Errors are recorded in `LastError`, logged, reported through `OnError` and rethrown. `OperationCanceledException` is rethrown untouched so callers can distinguish cancellation from timeout.

### `RunAsync(AgentRequest request, CancellationToken) → Task<AgentResult>`

Framework-neutral overload. `AgentRequest.SessionId` selects an isolated conversation. Returns `AgentResult` with `Success`, `SessionId`, `Text` and error fields.

### `RunStreamingAsync(string message, CancellationToken) → IAsyncEnumerable<AgentResponseUpdate>`

Streams framework updates:

```csharp
await foreach (AgentResponseUpdate update in _agentRuntime.RunStreamingAsync("Tell me a story"))
{
    if (update.Text != null)
        uiText.text += update.Text;

    foreach (AIContent content in update.Contents)
    {
        if (content is FunctionCallContent call)
            ShowToolCallUI(call.Name, call.Arguments);
    }
}
```

Each update exposes `Text`, `Contents`, `Role` and `FinishReason`.

### `RunStreamingAsync(AgentRequest request, CancellationToken) → IAsyncEnumerable<AgentEvent>`

Framework-neutral streaming. Yields AIIA `AgentEvent` values (`delta`, tool activity, completion or failure) tagged with the session ID. Use this when a transport should not reference Microsoft Agent Framework types.

### `SendMessageAsync(string message, CancellationToken) → Task<string>`

Convenience wrapper returning only `response.Text`. Retained for backward compatibility.

### `SubmitMessage(string)` / `SendMessage(string)`

Fire-and-forget variants. `SendMessage` shadows `MonoBehaviour.SendMessage`; prefer `SubmitMessage` in new code. Observe results through `OnResponseReceived`, `OnError` and `OnTurnEnded`.

### `StartTurn(string)` / `CancelTurn()`

Event-driven turn API for UI:

- `StartTurn` streams through `OnResponseDelta`, `OnToolCall`, `OnToolResult`, `OnResponseReceived` and always ends with `OnTurnEnded`.
- Only one turn runs at a time. Calling `StartTurn` while `IsStreaming` is true is ignored; cancel first.
- `StartTurn` honors the component's `Turn Timeout Seconds` (default 120; `0` disables).
- `CancelTurn` is safe when idle.

---

## Properties

| Property | Type | Description |
|---|---|---|
| `Config` | `AgentRuntimeConfig` | Configuration asset |
| `LiveLinkManager` | `LiveLinkManager` | Associated manager and capability runtime |
| `IsInitialized` | `bool` | Initialization completed |
| `IsBusy` | `bool` | At least one run is active |
| `IsStreaming` | `bool` | A `StartTurn` turn is active |
| `Status` | `string` | Current status text |
| `LastResponse` | `string` | Text of the most recent response |
| `LastAgentResponse` | `AgentResponse` | Full most recent response |
| `LastError` | `string` | Most recent error |
| `ConnectedServerCount` | `int` | Connected downstream MCP servers |
| `AvailableToolNames` | `IReadOnlyList<string>` | Tool names currently exposed |

---

## Events (Unity Inspector)

All events are public `UnityEvent` fields, assignable from the Inspector and raised on the Unity main thread.

| Event | Signature | When |
|---|---|---|
| `OnResponseReceived` | `UnityEvent<string>` | A turn completed and produced final text |
| `OnResponseDelta` | `UnityEvent<string>` | Incremental text chunk during `StartTurn` |
| `OnError` | `UnityEvent<string>` | Initialization or request failure |
| `OnStatusChanged` | `UnityEvent<string>` | Status text changed |
| `OnToolCall` | `UnityEvent<string, string>` | Tool invoked (name, arguments JSON) |
| `OnToolResult` | `UnityEvent<string, string>` | Tool returned during `StartTurn` (name, result) |
| `OnTurnEnded` | `UnityEvent<string>` | End of every `StartTurn`: `completed`, `cancelled` or `failed` |
| `OnConnectionLost` | `UnityEvent<string>` | MCP server disconnected (server name) |
| `OnConnectionRestored` | `UnityEvent<string>` | MCP server reconnected (server name) |

Callers of `RunAsync` / `RunStreamingAsync` get the same information from the return value; events are primarily for Inspector-wired UI.

---

## Lifecycle

```csharp
// Optional: initialize explicitly. RunAsync auto-initializes when needed.
await _agentRuntime.InitializeAsync();

AgentResponse first = await _agentRuntime.RunAsync("What do you see?");

// Rebuild the agent, connections and tool list (required after some config changes).
await _agentRuntime.ReinitializeAsync();

// Reset only the local conversation.
await _agentRuntime.ResetSessionAsync();

// Reset a specific isolated session.
await _agentRuntime.ResetSessionAsync("a2a:task-123");

// Cancel a StartTurn turn.
_agentRuntime.CancelTurn();

// Release MCP/A2A connections and session state.
await _agentRuntime.ShutdownAsync();
```

`ResetSessionAsync` waits for the named session's current turn. `ShutdownAsync` cancels in-flight turns, disposes client connections and clears session state; it is also invoked from `OnDestroy` as a best-effort teardown.

### Initialization behavior

- `Auto Initialize` calls `InitializeAsync` from `Start`.
- Initialization is serialized; concurrent calls do not create duplicate clients.
- `Allow Scene Mutation Tools` and the local transport are applied while the tool list is built. Reinitialize after changing them.
- Downstream MCP connection failures are reported without preventing the local capability surface from starting, where the runtime can continue safely.
- A2A hosting starts only when `A2AHostConfig.Enabled` is true.

### Persistent history

When `Enable Persistent Chat History` is on, each session maps to a history file under `Application.persistentDataPath/<StorageSubdirectory>`. `Conversation ID` selects the local/default stream. Explicit session IDs are namespaced separately so an A2A caller cannot resume the local UI conversation.

---

## Play Mode Chat Window

**Open:** `LiveLink > Agent Chat`, or **Open Chat Window** in the Inspector.

Features:

- streaming text display;
- collapsible tool call/result sections;
- per-response token usage, duration and finish reason;
- stop button using `CancelTurn`;
- Enter to send, Shift+Enter for newline;
- auto-scroll, usage and clear controls.

The window uses `StartTurn`/streaming internals and demonstrates the event-driven integration pattern.

---

## Alignment with Microsoft Agent Framework

| Microsoft Agent Framework | EmbeddedAgentRuntime |
|---|---|
| `AIAgent.RunAsync()` → `AgentResponse` | `RunAsync(string)` → `AgentResponse` |
| `AIAgent.RunStreamingAsync()` → `IAsyncEnumerable<AgentResponseUpdate>` | `RunStreamingAsync(string)` → same |
| `AgentResponse.Messages` | Same; all intermediate steps visible |
| `AgentResponse.Usage` | Same |
| `AgentResponse.FinishReason` | Same |
| `FunctionCallContent` / `FunctionResultContent` | Same, plus Unity tool events |

The component adds Unity-specific concerns:

- main-thread event dispatch and Unity API safety;
- in-process capability tools with no localhost dependency;
- MCP/A2A connection lifecycle;
- Inspector-assignable events;
- explicit session isolation;
- persisted conversation history.

---

## Error and cancellation semantics

- Invalid input and provider failures are reported through `LastError`, `OnError` and the returned result/exception.
- `OperationCanceledException` from the caller's token is not converted into a generic failure.
- A `StartTurn` timeout cancels the turn and ends with `cancelled` or `failed` as appropriate.
- A tool failure is visible in the response messages and tool events; the model may receive the error text as a tool result.
- A post-dispatch capability timeout is reported as an unknown outcome, not a safe-to-retry failure.
