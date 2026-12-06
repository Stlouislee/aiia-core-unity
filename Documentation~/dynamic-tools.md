# LiveLink Dynamic Tool System

> **Package:** `aiia-core-unity` (LiveLink)
> **Namespace:** `LiveLink.Tools`

## Table of Contents

1. [Overview](#overview)
2. [Attribute-Based Discovery](#attribute-based-discovery)
3. [Manifest-Based Discovery (Zero-Intrusion)](#manifest-based-discovery-zero-intrusion)
4. [Build-Time Discovery Cache](#build-time-discovery-cache)
5. [Tool Exposure Policy](#tool-exposure-policy)
6. [Creating Custom Tools: Step-by-Step](#creating-custom-tools-step-by-step)
7. [Tool Metadata Reference](#tool-metadata-reference)
8. [AOT and Current Limitations](#aot-and-current-limitations)

---

## Overview

The Dynamic Tool System allows Unity developers to expose C# methods as MCP (Model Context Protocol) tools that agents and external clients can discover and invoke at runtime — without maintaining hand-written switch tables.

**Three discovery paths:**

| Path | When to Use | Intrusion Level |
|------|-------------|-----------------|
| **Attribute-based** | Your own code, you can add attributes | Low — add `[LiveLinkTool]` to static methods |
| **Manifest-based** | Third-party / plugin code you cannot modify | Zero — configure via ScriptableObject asset |
| **Build-time cache** | Performance optimization | None at runtime — pre-computed at edit-time |

All three paths feed into a single `LiveLinkToolRegistry`. At runtime, `tools/list` and `tools/call` route through the registry first, then fall back to legacy built-in handlers.

**Key classes:**

| Class | Role |
|-------|------|
| `LiveLinkToolRegistry` | Central registry; rebuilds from cache, reflection, or manifest assets |
| `LiveLinkToolInvoker` | Invokes a tool descriptor, handling main-thread dispatch and async returns |
| `LiveLinkToolExposurePolicy` | Per-consumer allow/deny/mutation/visibility filtering |
| `LiveLinkMcpRequestContext` | `AsyncLocal`-based consumer context (embedded agent vs. external) |
| `LiveLinkToolCacheAsset` | ScriptableObject holding pre-computed tool descriptors |
| `LiveLinkToolManifestAsset` | ScriptableObject mapping assembly/type/method → tool descriptor |

---

## Attribute-Based Discovery

Mark any **public static** method with `[LiveLinkTool]` to register it as an MCP tool.

### `LiveLinkToolAttribute`

```csharp
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class LiveLinkToolAttribute : Attribute
```

**Constructor parameter:**
- `name` (string, required) — The MCP tool name exposed to clients.

**Named properties:**

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `Description` | `string` | `""` | Human-readable description shown in `tools/list` |
| `Category` | `string` | `""` | Logical grouping (e.g. `"scene"`, `"utility"`) |
| `Tags` | `string[]` | `[]` | Freeform tags for policy filtering |
| `Visibility` | `LiveLinkToolVisibility` | `Both` | Which consumers can see this tool |
| `RequiresMainThread` | `bool` | `false` | If `true`, invocation is marshalled to the Unity main thread |
| `IsMutation` | `bool` | `false` | If `true`, subject to per-consumer mutation toggles |

### `LiveLinkToolParameterAttribute`

```csharp
[AttributeUsage(AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class LiveLinkToolParameterAttribute : Attribute
```

**Constructor parameter:**
- `name` (string, required) — The exposed parameter name in the MCP schema.

**Named properties:**

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `Description` | `string` | `""` | Parameter description in the tool's input schema |
| `Required` | `bool` | `false` | Whether the parameter is mandatory |

> **Note:** If `[LiveLinkToolParameter]` is omitted, the C# parameter name is used as-is and the description is empty.

**Required-by-convention rule** — `LiveLinkToolParameterRules.IsRequiredByConvention`, shared by all three discovery paths:

A parameter is listed in the schema's `required[]` unless it declares a default value or is an explicitly nullable value type (`T?`). `Required = true` on the attribute forces the flag on; `Required = false` simply defers to the convention.

This means reference-typed parameters — `string`, arrays, `List<T>`, POCOs — **are required**. To make one optional, give it a default value:

```csharp
[LiveLinkTool("find_object")]
public static string FindObject(
    string name,                // required
    string tag = null,          // optional (has a default)
    int? maxResults = null)     // optional (nullable value type)
```

> **Changed in 2.0.0:** reference types used to be treated as optional and were silently bound to `null` when the model omitted them, producing a `NullReferenceException` inside the tool instead of an argument error the model could correct. Tools that relied on the old behaviour must declare explicit defaults. Rebuild the tool cache (`LiveLink > Rebuild Tool Cache`) so cached schemas pick up the new rule.

### Visibility enum

```csharp
public enum LiveLinkToolVisibility
{
    Both = 0,          // Visible to all consumers
    AgentOnly = 1,     // Only visible to the embedded agent
    ExternalOnly = 2   // Only visible to external MCP clients
}
```

---

## Manifest-Based Discovery (Zero-Intrusion)

For third-party packages where you **cannot or should not** add a `LiveLink.Tools` dependency, use manifest assets.

### How It Works

1. Create a `LiveLinkToolManifest` asset (**LiveLink > Tool Manifest** in the project window).
2. For each tool, fill in `Assembly Name`, `Type Name`, and `Method Name`.
3. Add the manifest asset to `LiveLinkManager > Dynamic MCP Tools > Tool Manifest Assets`.
4. At startup, `LiveLinkToolManifestResolver` resolves each entry via reflection and produces `LiveLinkToolDescriptor` instances.

### `LiveLinkToolManifestAsset`

A `ScriptableObject` containing a list of `LiveLinkToolManifestEntry` objects.

**`LiveLinkToolManifestEntry` fields:**

| Field | Type | Description |
|-------|------|-------------|
| `ToolName` | `string` | MCP tool name (required) |
| `Description` | `string` | Tool description |
| `AssemblyName` | `string` | Short assembly name (e.g. `"MyPlugin.Runtime"`) |
| `TypeName` | `string` | Fully-qualified type name (e.g. `"MyPlugin.Tools.MathHelpers"`) |
| `MethodName` | `string` | Static method name |
| `ExpectedParameterCount` | `int` | Disambiguation hint for overloads (`-1` = any) |
| `Visibility` | `LiveLinkToolVisibility` | Consumer visibility |
| `RequiresMainThread` | `bool` | Main-thread requirement |
| `IsMutation` | `bool` | Mutation flag |
| `Category` | `string` | Category string |
| `Tags` | `List<string>` | Tag list |
| `ParameterOverrides` | `List<LiveLinkToolManifestParameterOverride>` | Per-parameter name/description/required overrides |

### Parameter Overrides

`LiveLinkToolManifestParameterOverride` lets you rename, describe, or force-required parameters without touching the source method:

| Field | Description |
|-------|-------------|
| `MethodParameterName` | The actual C# parameter name to match (case-insensitive) |
| `ExposedParameterName` | Override name exposed in the MCP schema |
| `Description` | Parameter description |
| `OverrideRequired` | If `true`, the `Required` field overrides auto-detection |
| `Required` | The forced required value |

### Combining with Attribute Mode

Manifest and attribute tools coexist in the same registry. If two tools share the same name, the first one registered wins and a duplicate warning is logged.

---

## Build-Time Discovery Cache

Runtime reflection scanning (`Assembly.GetTypes()` → `GetMethods()` → `GetCustomAttribute()`) can cause startup freezes, especially in large projects. The cache system pre-computes tool descriptors at edit-time.

### Generating the Cache

1. **Menu:** `LiveLink > Rebuild Tool Cache`
2. **Automatic:** On editor load if no cache exists or it is stale.
3. **Pre-build:** Automatically runs before player builds (`IPreprocessBuildWithReport`).

### How It Works

1. `LiveLinkToolCacheBuilder` scans all loaded assemblies for `[LiveLinkTool]` methods.
2. For each discovered tool, it creates a `LiveLinkToolCacheEntry` containing the tool metadata, assembly/type/method names, pre-computed `inputSchema` JSON, and parameter cache entries.
3. It computes file-timestamp hashes for each scanned assembly to detect staleness.
4. The result is written to `Assets/LiveLink/Resources/LiveLinkToolCache.asset`.

### Build-time direct invocation (AOT path)

`LiveLink > Rebuild Tool Cache` also emits `Assets/LiveLink/Generated/LiveLinkGeneratedTools.g.cs` with explicit typed invocations and metadata. Generated bootstraps register before the first scene load, and the registry consumes them before considering cache or Reflection fallback.

- Public static accessible methods can be generated with schema and JSON parameter binding, including synchronous, `Task`, `Task<T>`, `ValueTask`, `ValueTask<T>` and `void` returns.
- Private/internal, instance, open-generic, `ref`/`out`, inaccessible parameter types and unsupported return methods produce explicit warnings. Editor/non-IL2CPP uses the controlled cache/Reflection fallback; IL2CPP uses generated direct invocations for attribute-discovered tools.
- Before building, switch the Editor to the Player target (for batch installs use `-buildTarget`, for example `-buildTarget WebGL`). The build gate rejects a mismatched Editor target because discovery otherwise inspects assemblies compiled with the wrong platform defines.
- Generated registrations reset at Unity subsystem registration and bootstrap again before scene load. A Mono Player with generated tools can fill gaps from its cache; unrestricted runtime assembly scans are reserved for the fallback without generated registrations.
- The generated `Assembly-CSharp` code must reference the declaring tool assembly. Custom JSON argument DTOs may still need `[Preserve]` or linker metadata.
- Rebuild generated source after changing tool signatures or generated-code assembly dependencies. The build preprocessor invokes the same generator.

### Staleness Detection

`LiveLinkToolCacheAsset.IsStale` compares the current assembly file timestamps against the stored hashes. If any assembly has been recompiled, the cache is considered stale and the registry falls back to runtime reflection.

### Runtime Flow

```
LiveLinkToolRegistry.Rebuild()
  ├─ LoadGeneratedRegistrations() → typed direct invocations (preferred)
  ├─ Editor / non-IL2CPP only:
  │    ├─ cacheAsset valid → load fallback descriptors and resolve MethodInfos
  │    └─ otherwise → full reflection scan for unsupported/unregistered methods
  └─ always: merge manifest-based tools (controlled reflection fallback)
```

### Cache Asset Structure

**`LiveLinkToolCacheAsset`:**

| Field | Description |
|-------|-------------|
| `BuildTimestamp` | `DateTime.UtcNow.Ticks` at build time |
| `AssemblyHashes` | List of `(AssemblyName, Hash)` for staleness detection |
| `Tools` | List of `LiveLinkToolCacheEntry` |

**`LiveLinkToolCacheEntry`:**

| Field | Description |
|-------|-------------|
| `ToolName` | MCP tool name |
| `Description`, `Category`, `Tags`, `Visibility`, `RequiresMainThread`, `IsMutation` | Tool metadata |
| `AssemblyName`, `TypeName`, `MethodName` | Method reference for runtime resolution |
| `InputSchemaJson` | Pre-computed JSON Schema string |
| `Parameters` | List of `LiveLinkToolParameterCache` |

**`LiveLinkToolParameterCache`:**

| Field | Description |
|-------|-------------|
| `Name`, `Description` | Exposed name and description |
| `ParameterTypeName` | Assembly-qualified type name for runtime resolution |
| `Required`, `HasDefaultValue`, `DefaultValueJson`, `Position` | Parameter constraints |

---

## Tool Exposure Policy

The `LiveLinkToolExposurePolicy` class filters which tools are visible to which consumers. The policy is applied per-request via `IsToolVisible(descriptor, consumer)`.

### Consumer Detection

```csharp
public enum LiveLinkToolConsumer
{
    External = 0,       // External MCP client
    EmbeddedAgent = 1   // In-app embedded agent
}
```

The embedded agent now invokes `LiveLinkManager.Capabilities` in-process with a trusted host-created context; no local HTTP server or `McpClient` is required. Network MCP/WebSocket callers are treated as external unless they present the optional LocalMcp compatibility path's random, unserialized per-process credential. `X-LiveLink-Consumer` is retained only as a transport-compatibility marker and is never accepted as proof of embedded-agent identity. The same dynamic exposure policy is evaluated by Capability Runtime during listing and again during invocation.

### Policy Fields

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `EnableDynamicTools` | `bool` | `true` | Master kill-switch for all dynamic tools |
| `ExposeToExternal` | `bool` | `true` | Allow any dynamic tools for external clients |
| `ExposeToEmbeddedAgent` | `bool` | `true` | Allow any dynamic tools for the embedded agent |
| `AllowExternalMutationTools` | `bool` | `false` | Allow mutation tools for external clients |
| `AllowEmbeddedAgentMutationTools` | `bool` | `true` | Allow mutation tools for the embedded agent |
| `ExternalAllowList` | `HashSet<string>` | empty | Whitelist for external consumers (case-insensitive) |
| `ExternalDenyList` | `HashSet<string>` | empty | Blacklist for external consumers |
| `AgentAllowList` | `HashSet<string>` | empty | Whitelist for embedded agent |
| `AgentDenyList` | `HashSet<string>` | empty | Blacklist for embedded agent |
| `AllowedCategories` | `HashSet<string>` | empty | If non-empty, only these categories are allowed |
| `AllowedTags` | `HashSet<string>` | empty | If non-empty, tools must have at least one matching tag |

### Evaluation Order

`IsToolVisible` evaluates filters in this order (short-circuit on first `false`):

1. **Master toggle** — `EnableDynamicTools` must be `true`
2. **Visibility match** — tool's `Visibility` enum must match the consumer
3. **Consumer toggle** — `ExposeToExternal` or `ExposeToEmbeddedAgent`
4. **Mutation rule** — if `IsMutation`, the consumer-specific mutation toggle must be `true`
5. **Allow/deny lists** — deny-list takes precedence; if allow-list is non-empty, tool must be in it
6. **Category filter** — if `AllowedCategories` is non-empty, tool's category must match
7. **Tag filter** — if `AllowedTags` is non-empty, tool must have at least one matching tag

---

## Creating Custom Tools: Step-by-Step

### Example 1: Simple Read-Only Tool

```csharp
using LiveLink.Tools;

public static class MyGameplayTools
{
    [LiveLinkTool(
        "get_player_score",
        Description = "Returns the current player score.",
        Visibility = LiveLinkToolVisibility.Both,
        RequiresMainThread = false,
        IsMutation = false,
        Category = "gameplay",
        Tags = new[] { "read", "score" })]
    public static object GetPlayerScore()
    {
        return new { score = GameManager.Instance.Score };
    }
}
```

### Example 2: Tool with Parameters

```csharp
[LiveLinkTool(
    "set_time_scale",
    Description = "Sets the Unity Time.timeScale.",
    Visibility = LiveLinkToolVisibility.AgentOnly,
    RequiresMainThread = true,
    IsMutation = true,
    Category = "scene",
    Tags = new[] { "mutation", "time" })]
public static object SetTimeScale(
    [LiveLinkToolParameter("scale", Description = "New time scale (0.0 to 10.0)", Required = true)] float scale)
{
    UnityEngine.Time.timeScale = Mathf.Clamp(scale, 0f, 10f);
    return new { timeScale = UnityEngine.Time.timeScale };
}
```

### Example 3: Async Tool (Returns `Task<T>`)

```csharp
[LiveLinkTool(
    "fetch_remote_config",
        Description = "Fetches a remote configuration JSON.",
        Visibility = LiveLinkToolVisibility.Both,
        RequiresMainThread = false,
        IsMutation = false,
        Category = "network")]
public static async Task<object> FetchRemoteConfig(
    [LiveLinkToolParameter("url", Required = true)] string url)
{
    using var client = new System.Net.Http.HttpClient();
    string json = await client.GetStringAsync(url);
    return new { raw = json };
}
```

### Example 4: Manifest Mode (Third-Party Code)

Suppose you have a third-party assembly `ThirdParty.Utils.dll` with a static method:

```csharp
// In ThirdParty.Utils (you cannot modify this)
namespace ThirdParty.MathHelpers
{
    public static class Geometry
    {
        public static float Distance(float x1, float y1, float x2, float y2)
        {
            return (float)System.Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
        }
    }
}
```

Create a `LiveLinkToolManifest` asset and configure:

| Field | Value |
|-------|-------|
| Tool Name | `geometry_distance` |
| Description | "Euclidean distance between two 2D points" |
| Assembly Name | `ThirdParty.Utils` |
| Type Name | `ThirdParty.MathHelpers.Geometry` |
| Method Name | `Distance` |
| Category | `math` |
| Parameter Overrides | `x1` → name: `x1`, required: true; `y1` → name: `y1`, required: true; (etc.) |

Then add the manifest asset to `LiveLinkManager > Dynamic MCP Tools > Tool Manifest Assets`.

### Example 5: Built-in Examples

The package ships with `LiveLinkAnnotatedToolExamples` demonstrating both patterns:

```csharp
// Read-only diagnostic tool — available to all consumers
[LiveLinkTool("livelink_echo",
    Description = "Echoes input text and returns basic runtime context.",
    Visibility = LiveLinkToolVisibility.Both,
    RequiresMainThread = false,
    IsMutation = false,
    Category = "utility",
    Tags = new[] { "utility", "diagnostic" })]
public static object Echo(
    [LiveLinkToolParameter("text", Description = "Text to echo back", Required = true)] string text,
    [LiveLinkToolParameter("uppercase", Description = "Return text uppercased")] bool uppercase = false)
{
    string safeText = text ?? string.Empty;
    return new {
        echoed = uppercase ? safeText.ToUpperInvariant() : safeText,
        utc = DateTime.UtcNow.ToString("O"),
        frame = Time.frameCount
    };
}

// Mutation tool — agent-only, requires main thread
[LiveLinkTool("livelink_create_empty_object",
    Description = "Creates an empty GameObject at world origin for quick runtime debugging.",
    Visibility = LiveLinkToolVisibility.AgentOnly,
    RequiresMainThread = true,
    IsMutation = true,
    Category = "scene",
    Tags = new[] { "mutation", "debug" })]
public static object CreateEmpty(
    [LiveLinkToolParameter("name", Description = "Name of the object to create")] string name = "LiveLinkEmpty")
{
    string safeName = string.IsNullOrWhiteSpace(name) ? "LiveLinkEmpty" : name.Trim();
    GameObject go = new GameObject(safeName);
    return new { name = go.name, instance_id = go.GetInstanceID() };
}
```

---

## Tool Metadata Reference

### Categories

Categories are freeform strings used for policy filtering. Suggested conventions:

| Category | Purpose |
|----------|---------|
| `scene` | GameObject manipulation (spawn, transform, delete) |
| `utility` | General-purpose helpers (echo, ping, diagnostics) |
| `gameplay` | Game logic tools (score, inventory, quests) |
| `network` | Remote data fetching |
| `math` | Mathematical computations |
| `debug` | Debugging and development tools |

### Tags

Tags are freeform strings. Unlike categories (one per tool), a tool can have multiple tags. The exposure policy's `AllowedTags` filter matches if the tool has **any** tag in the allowed set (OR logic).

Common tags: `read`, `mutation`, `diagnostic`, `debug`, `time`, `score`.

### Visibility

Controls which consumer type can discover the tool:

- `Both` — all consumers
- `AgentOnly` — embedded agent only
- `ExternalOnly` — external MCP clients only

### RequiresMainThread

When `true`, the invoker marshals execution to the Unity main thread via `MainThreadDispatcher.Enqueue()`. Required for any tool that touches `UnityEngine` APIs (GameObjects, Transform, Time, etc.).

When `false`, the tool runs on the calling thread (typically a background thread from the MCP HTTP server).

**Async tools.** The guarantee covers the whole invocation, not just its first statement: the tool is entered on the main thread and the invoker resumes its own continuations on the Unity synchronization context, so an `async` tool may keep touching the Unity API after an `await`. The single case the package cannot cover is a tool that calls `ConfigureAwait(false)` in its own body — that is an explicit opt-out of the context, and the rest of that tool runs on the thread pool:

```csharp
[LiveLinkTool("count_children", RequiresMainThread = true)]
public static async Task<int> CountChildrenAsync(string name)
{
    await Task.Delay(10);                      // OK — resumes on the main thread
    // await Task.Delay(10).ConfigureAwait(false);  // NOT OK — opts out of the context
    return GameObject.Find(name).transform.childCount;
}
```

### IsMutation

When `true`, the tool is subject to per-consumer mutation toggles:
- `AllowEmbeddedAgentMutationTools` (default: `true`)
- `AllowExternalMutationTools` (default: `false`)

This allows fine-grained control: the embedded agent can mutate the scene by default, while external clients cannot.

`IsMutation` is also surfaced to the model in `tools/list` as MCP tool [annotations](https://modelcontextprotocol.io/specification/server/tools#tool-annotations):

| `IsMutation` | `readOnlyHint` | `destructiveHint` |
|--------------|----------------|-------------------|
| `false`      | `true`         | `false`           |
| `true`       | `false`        | `true`            |

The hints are advisory. `destructiveHint` is conservative for dynamic tools because the package cannot tell an additive tool from an overwriting one; `idempotentHint` is not emitted because it is not derivable from the metadata.

### When a tool is hidden from the caller

If the exposure policy hides a tool but the model calls it anyway (for example from a listing captured before a host switched to a read-only mode), the call returns an MCP tool result with `isError: true` and a readable explanation rather than a JSON-RPC error. Protocol errors are collapsed into a generic `McpException` and their detail is stripped before the model sees it, which leaves the model retrying blindly until the turn dies.

---

## AOT and current limitations

### Discovery precedence

1. **Generated registrations** are loaded first and win on name conflicts.
2. **Cache** supplements generated tools in the Editor and non-IL2CPP players.
3. **Reflection** supplements those paths in the Editor and non-IL2CPP players.
4. **Manifest tools** are merged last; a manifest entry still resolves a `MethodInfo`, including in an IL2CPP player, so it is not automatically AOT-safe.

The IL2CPP build path relies on generated direct invocations. The preprocessor fails the build when generated coverage does not match the tools discovered for the target; it does not silently assume reflection will work.

### Cache and generation constraints

- The cache staleness check uses assembly file timestamps, not content hashes. A rebuild that preserves timestamps can leave a stale cache; use **LiveLink > Rebuild Tool Cache** after changing tools.
- The generated source must be rebuilt after changing a tool signature or a generated-code assembly reference.
- Private/internal, instance, open-generic, `ref`/`out`, inaccessible parameter types and unsupported return types are reported instead of generated. They may still work through the fallback on Mono/Editor, but they are not covered by the AOT path.
- Before a Player build, switch the Editor to the target platform (or pass `-buildTarget`). The gate rejects a mismatch because discovery would otherwise inspect assemblies compiled with the wrong defines.
- Generated code must reference the assembly that declares the tool. Custom argument DTOs may still need `[Preserve]` or linker metadata.
- `link.xml` reduces stripping risk but does not prove IL2CPP correctness.

### Manifest and reflection

- Manifest mode is zero-intrusion for source code, not zero-reflection at runtime. Keep the referenced assembly and method alive for the target.
- Reflection discovery is a development and controlled compatibility path. A Player that relies on it without generated coverage is not AOT-validated.
- Runtime assembly scanning is skipped in a Player that already has generated tools unless an assembly allow list is configured.
- Duplicate tool names across discovery paths are surfaced as skipped/duplicate entries; generated names take precedence.

### Policy and exposure

- Hidden tools are denied at invocation as well as omitted from listing. A caller that captured an earlier listing cannot bypass the current policy by name.
- `IsMutation` controls the consumer mutation toggles and is surfaced as advisory MCP annotations (`readOnlyHint`, `destructiveHint`). The hints are not authorization.
- Dynamic tools are classification-based. A tool marked read-only that performs side effects defeats the policy; classify carefully.
- Exposure to external clients is broader than exposure to the embedded agent by default only in the sense that external mutation is denied. Review both allow/deny lists for production.

### Platform evidence

- The generator, cache, manifest and Android/Quest/iOS IL2CPP behavior are not proven by .NET tests alone.
- WebGL IL2CPP generated-tool execution passed a local browser smoke. Android ARM64 IL2CPP was rejected by the local Unity installation; no APK or device run exists.
