# Capability Runtime and Migration Guide

`CapabilityRuntime` is the single execution path behind Unity scripts, the embedded agent, MCP, A2A, WebSocket compatibility commands and remote devices. A protocol adapter supplies a trusted call context; the runtime discovers the descriptor, evaluates policies, schedules the call and normalizes the result.

## 1. Calling capabilities from Unity

```csharp
using AIIA.Core.Capabilities;

var result = await manager.Capabilities.InvokeAsync(
    new CapabilityRequest
    {
        Id = "scene_dump",
        Target = "local",
        ArgumentsJson = "{}",
        TimeoutMilliseconds = 30000,
        Context = CapabilityCallContext.CreateInProcess(
            principalId: "local-game-code",
            allowStateMutation: false,
            allowExternalSideEffects: false)
    },
    cancellationToken);

if (result.Success)
{
    Debug.Log(result.OutputJson);
}
else
{
    Debug.LogError($"{result.ErrorCode}: {result.ErrorMessage} (outcome={result.Outcome})");
}
```

Existing tool IDs are stable. Capability output is protocol-neutral JSON: command/resource/dynamic results use fields such as `message`, `data`, `uri`, `uuid` and `instance_id`. Exceptions become structured error codes rather than protocol envelopes. The MCP adapter alone creates `content` and `isError`.

## 2. Contracts

| Type | Purpose |
|---|---|
| `CapabilityDescriptor` | ID, version, description, JSON schemas, affinity, effect and location |
| `CapabilityRequest` | Target, arguments, timeout, trusted context, request/idempotency keys |
| `CapabilityResult` | Success, neutral output JSON, error code/message, explicit outcome |
| `CapabilityCallContext` | Trusted origin, principal, session, authentication and effect permissions |
| `ICapabilityProvider` | Discovery plus invocation for one device |
| `ICapabilityContextAwareProvider` | Caller-specific discovery |
| `ICapabilityExecutionPolicy` | One policy stage evaluated on listing and invocation |
| `ICapabilityRetryPolicy` | Explicit opt-in retry decisions |

### Affinity

`ExecutionAffinity` is `Any`, `MainThread`, `Background` or `Remote`. The Unity provider schedules main-thread work through `IExecutionScheduler`; a provider must not assume it is already on the Unity thread.

### Effects

`CapabilityEffect` is `ReadOnly`, `StateMutation` or `ExternalSideEffect`. `DefaultCapabilityExecutionPolicy` denies:

- every non-read-only capability when `AllowStateMutation` is false;
- every external side effect when `AllowExternalSideEffects` is false.

Dynamic tools then pass their visibility, allow/deny, category/tag and consumer mutation policy. Both listing and invocation evaluate policy, so a hidden capability cannot be called by ID.

### Outcomes

`CapabilityOutcome` is `Succeeded`, `Failed` or `Unknown`.

| Situation | Outcome |
|---|---|
| Validation/authorization failure before dispatch | `Failed` |
| Provider returns a definite error | `Failed` |
| Caller cancels before dispatch | Cancellation exception / definite stop |
| Timeout after dispatch | `Unknown` |
| Transport failure after the request was sent | `Unknown` |
| Corrupt or unreadable 2xx response | `Unknown` |

`Outcome` is nullable for backward compatibility with providers that construct `CapabilityResult` directly. New providers should use `CapabilityResult.Ok`, `Error` or `Unknown`.

## 3. Runtime API

```csharp
CapabilityRuntime runtime = manager.Capabilities;

runtime.RegisterProvider(provider, deviceId: "quest-01");
runtime.UnregisterProvider("quest-01");

IReadOnlyList<CapabilityDescriptor> visible =
    runtime.ListCapabilities(CapabilityCallContext.CreateInProcess());

CapabilityResult result = await runtime.InvokeAsync(request, cancellationToken);
```

Constructor parameters allow replacing the policy list, retry policy and result cache in portable hosts. `AIIA.Core` itself has no Unity reference.

### Device addresses

```text
aiia://local/spawn_object
aiia://quest-01/scene/spawn
aiia://desktop-01/camera/capture
```

- `Target = "local"` plus `Id = "spawn_object"` is equivalent to `aiia://local/spawn_object`.
- A multi-segment URI path maps to a dot-separated capability ID.
- A plain `Target` selects a device; `Id` remains the capability.
- `RequestId` is caller correlation only. The runtime neither generates nor requires one.

### Timeouts and cancellation

`CapabilityRequest.TimeoutMilliseconds` defaults to 30 seconds. A positive value bounds the wait; `0` or less waits for the provider. On timeout the runtime requests cancellation, stops waiting and returns `Unknown` because the provider may still be running. Caller cancellation is propagated; a caller-cancelled invocation is not presented as a capability failure.

### Retries

There is no implicit retry. An injected `ICapabilityRetryPolicy` can request another attempt, but the runtime refuses to retry `StateMutation` or `ExternalSideEffect` capabilities unless the request has an `IdempotencyKey`. A read-only retry is allowed when the policy returns a delay. The same request object and keys are retained across attempts.

### Result cache

The optional `CapabilityResultCache` stores successful read-only results only, and only when the request has a non-empty `IdempotencyKey`:

- default capacity 512, default TTL 30 seconds;
- scoped to provider registration, device, capability ID/version, trusted context, idempotency key and arguments;
- disabled for context-aware providers, because their descriptor set may differ per caller;
- never used to make a failed mutation look successful.

## 4. Embedded agent transports

`AgentRuntimeConfig.LocalCapabilityTransport` controls the same-process connection:

- **`InProcess` (default):** discovers descriptors and creates direct `CapabilityAIFunction` adapters. It does not call `StartMCPServer`, wait for `/health`, create an MCP client or run a local MCP heartbeat.
- **`LocalMcp`:** uses the existing loopback MCP client and Streamable HTTP compatibility path. Auto-start, readiness and transport timeout settings apply only here.

Legacy embedded visibility is preserved with a random, unserialized per-process credential shared by the manager and client rather than the untrusted consumer role header.

The `LiveLinkManager` MCP server can still be enabled independently for external clients.

A2A turns keep their principal, session and effect permissions on either local transport. A turn can mutate the scene only when the principal is authenticated and the agent, A2A host and Unity host all grant mutation. Unclassified downstream MCP/delegation tools are treated as potentially effectful and are denied to restricted A2A turns.

## 5. Remote capabilities

`RemoteCapabilityProvider` wraps an injected `IRemoteCapabilityConnection`.

```csharp
var connection = new HttpRemoteCapabilityConnection(
    new Uri("https://gateway.example/v1/"),
    httpClient,                 // caller-owned
    gatewayCodec,               // IRemoteCapabilityWireCodec
    credentialProvider,         // Func<CancellationToken, Task<string>>
    requestTimeout: TimeSpan.FromSeconds(30));

var provider = new RemoteCapabilityProvider(
    connection,
    discoveryTimeToLive: TimeSpan.FromSeconds(60));

manager.Capabilities.RegisterProvider(provider, deviceId: "quest-01");
```

### Discovery behavior

- Discovery is explicitly refreshed; listing does not perform synchronous network I/O.
- `RefreshAsync` / `RefreshIfStaleAsync` have context-aware overloads.
- Snapshots are scoped by connection instance, principal, execution origin and authentication state.
- Up to 64 discovery scopes are retained; the oldest is evicted.
- A late response cannot overwrite a newer generation in the same scope.
- `LastRefreshSucceeded` and `IsDiscoveryStale` expose the current state. Stale descriptors may remain listable while refresh recovers, but invocation revalidates and invokes the same connection whose descriptor was authorized.
- A context-aware resolver requires the runtime to bind discovery and invocation to one connection; a stale snapshot cannot authorize a call on a different connection.

### HTTP connection contract

`HttpRemoteCapabilityConnection` is a protocol shell, not a bundled Gateway:

- the Gateway base address is an API root;
- discovery is `GET {root}/capabilities`;
- invocation is `POST {root}/devices/{deviceId}/capabilities/{capabilityId}/invoke`;
- HTTPS is required except for explicit loopback HTTP development endpoints;
- the host supplies `IRemoteCapabilityWireCodec` to serialize requests and decode discovery/invocation responses;
- `RequestId` and `IdempotencyKey` are forwarded;
- non-success HTTP responses are decoded so a structured Gateway error can be preserved;
- a transport failure after dispatch returns `Unknown`.

Do not replay a mutation with an unknown outcome until the authoritative system has been reconciled. Only retry writes when the downstream provider deduplicates on the idempotency key.

### Gateway boundary

A production Gateway must add authentication, TLS termination, discovery aggregation, routing, request/idempotency propagation, outcome reconciliation and observability. None of those are claimed by this repository. See [Architecture](architecture.md#12-gateway-boundary).

## 6. Implementing a provider

```csharp
public sealed class MyProvider : ICapabilityProvider
{
    public IReadOnlyList<CapabilityDescriptor> GetCapabilities() => new[]
    {
        new CapabilityDescriptor
        {
            Id = "my_tool",
            Description = "Example read-only capability",
            InputSchema = "{\"type\":\"object\",\"properties\":{}}",
            Effect = CapabilityEffect.ReadOnly,
            Affinity = ExecutionAffinity.Any
        }
    };

    public Task<CapabilityResult> InvokeAsync(
        CapabilityRequest request,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(CapabilityResult.Ok("{\"ok\":true}"));
    }
}
```

Rules for providers:

- parse and validate `ArgumentsJson`; do not trust untyped input;
- honor cancellation where the underlying operation supports it;
- return `Unknown` if an operation may have completed but the final state cannot be observed;
- keep output JSON protocol-neutral;
- do not create protocol envelopes or authorization decisions in the provider.

## 7. 2.0 migration

### Behavior changes to review

| Area | 2.0 behavior |
|---|---|
| External mutation | Denied by default, including built-in scene commands |
| External side effects | Denied by default |
| WebSocket | Non-loopback binding requires a credential validator; browser origins must be allow-listed |
| MCP | Native listener is loopback-only; use an authenticated Gateway for network access |
| A2A | Non-loopback hosting requires authentication; external turns are read-only by default |
| Agent local transport | `InProcess` is the default; `LocalMcp` is opt-in |
| Scene sync | Adds `device_id`, `logical_scene_id`, `scene_incarnation_id`, `revision` and ordered `changes` |
| Timeouts | Post-dispatch timeout is `Outcome = Unknown` |
| Retries | No automatic mutation retry without an idempotency key |

### Compatibility retained

- Existing built-in and dynamic tool IDs.
- MCP `tools/list` / `tools/call` schemas and the tool-level `isError` envelope.
- Legacy WebSocket command names, response shape and initial scene dump.
- `LiveLinkManager` inspector fields and public helpers.
- `EmbeddedAgentRuntime.RunAsync(string)` and `SendMessageAsync(string)`.

### Checklist for an upgrade

1. Decide which callers may mutate or cause external side effects, then enable those permissions explicitly per transport.
2. Replace any public `BindAddress` deployment with a loopback listener plus an authenticated Gateway, or supply a credential validator.
3. Configure exact browser origins for MCP, A2A and WebSocket.
4. Review code that treated a timeout as a definite failure; reconcile `Unknown` outcomes instead.
5. Update scene clients to store the incarnation ID and revision, and to handle `snapshot_required`.
6. Move production API keys out of ScriptableObjects into `ICredentialProvider` or a runtime-injected key.
7. Rebuild the dynamic tool cache and generated invokers for the target build.

## 8. Security notes

- Do not trust custom headers to grant embedded-agent permissions.
- Read-only listing and direct execution have separate checks; hidden capabilities cannot bypass policy by ID.
- Mutation permission is effect-based, then dynamic exposure policy is applied where relevant.
- Loopback is the default listener binding, not authentication.
- MCP/A2A/WebSocket session or task identifiers are protocol state, not identities.
- Serialize no production credentials into player assets; inject `ICredentialProvider` at runtime.
- A2A single-token auth is a deployment convenience, not multi-tenant authorization.

## 9. Current limits

- The provider executes built-in commands, resources, dynamic tools and optional glTF directly while preserving their IDs and MCP wire behavior.
- Browser/gateway implementations and further extraction of older command handlers remain future work.
- There is no bundled Gateway, service discovery or multi-tenant identity provider.
- Platform support must not be inferred from Core tests. See [Validation](validation.md).
