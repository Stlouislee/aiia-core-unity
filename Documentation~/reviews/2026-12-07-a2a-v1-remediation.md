# A2A v1.0 review remediation

## Scope and verdict

Follow-up to `2026-12-07-a2a-v1-conformance-review.md`. The core JSON-RPC protocol remains the supported subset. This pass repairs real model/error/continuation defects; it does **not** make the full 11-operation v1.0 API or all advertised transports available.

All listed changes remain in the **local uncommitted working tree** — not a release or a commit reviewed by another maintainer.

## Implemented and covered in this pass

- **Error model:** `ErrorInfo.reason/domain` emitted by the host; A2A codes replace generic `-32000`; unsupported push calls return `-32003` and other undeclared task methods report UnsupportedOperation. `A2AProtocolException` carries code, reason, domain and the RPC error, while retaining `InvalidOperationException` compatibility. HTTP 4xx bodies are decoded before generic HTTP failure. SSE errors are JSON-RPC envelopes rather than undocumented strings.
- **Version/card:** missing response headers are tolerated while incompatible values still fail. Card selection tries subsequent interfaces before rejecting. Authentication-enabled cards emit HTTP bearer `securitySchemes` and `securityRequirements`; HTTP 401 has a `WWW-Authenticate` bearer challenge. Non-loopback public endpoints require HTTPS; only an explicit loopback URL may use HTTP outside that rule. No userinfo inside public URLs.
- **Content model:** `Message.metadata/extensions/referenceTaskIds`, `Part.metadata`, `TaskArtifactUpdateEvent.index`, arbitrary JSON data, and exactly one part variant are supported. Legacy kebab-case task-state values are accepted for compatibility. A JSON-RPC string or number request id is accepted; old local `contextId` properties exist in C# but are not serialized as a nonstandard JSON-RPC envelope member.
- **Continuation:** nonterminal tasks accept principal-authorized followups with matching task/context. The task registry retains history and serializes turn execution per task. Legacy string handlers still work. A typed handler can return `A2ATurnResponse` with text, status and artifacts. Input/auth-required status is not coerced into Completed. Completed results can produce artifacts and indexed SSE artifact updates.
- **Embedded backend:** delegates through `A2ATurnResponse`, preserving task-backed session/principal binding and typed image/audio/other part input. JSON data and URL references remain visible, not silently discarded.
- **Tool wrapper:** ordinary completed results retain the text return contract. Pending `INPUT_REQUIRED`/`AUTH_REQUIRED` states return a structured application error/pending record with taskId/contextId and the question. The JSON Schema declares optional `taskId` and `contextId` for a later continuation. Streaming uses the same task outcome rules. No expert auth or hidden model fabrication takes place.
- **Transport guardrails retained:** bounded body/header intake, tracked connection ceiling and close, no automatic whole-message stream replay. Handrail `MaxReconnectAttempts` constants were removed rather than documenting a retry mechanism that does not exist. Undefined optional extension URIs are not rejected merely for being optional; required/version-specific extension registration and negotiation remain open.
- **Documentation:** clarified the old reconnection claim, body size limit, AAIF timing, JSON-RPC subset and incomplete method coverage. These notes do not present retention or full conformance as solved.

## Regression evidence

```text
A2A.Tests: 166 / 166 passed
Exact totals from all four .NET projects: Core 194 + A2A 166 + Security 21 + ToolGeneration 5 = 386
Official Unity EditMode: 32 / 32
Official Unity PlayMode: 16 / 16
```

The A2A suite contains a real host sequence where a first callback answers “Which experiment?” with `TASK_STATE_INPUT_REQUIRED`, then a second invocation on the same task returns “Acid-base titration” with `TASK_STATE_COMPLETED`. The test asserts the callback count, the retained task identity, two artifacts and two history messages. It is a software continuation test, not a hosted-model proof.

Push-method error payload and SSE JSON-RPC events have their own checks. New typed-model tests verify primitive/array `data`, file-variant exclusivity, numeric ids, indexed artifact events and legacy task-state input. Existing interop tests have been updated only where intentional behavior changes required the new semantics: no retry after dispatch, typed errors, continued interface selection, response-header tolerance and no nonstandard envelope context field.

## Still open

- **Method surface and transports:** `ListTasks`, `SubscribeToTask`, push configuration CRUD and `GetExtendedAgentCard` remain declared unimplemented. There is no gRPC or HTTP+JSON binding, and no official TCK pass in this repo yet. Honest errors do not substitute for feature support.
- **Default model behavior:** the embedded default continues a completed text result. A model that needs to enter INPUT/AUTH_REQUIRED still needs an explicit `A2ATurnResponse` handler or an agent integration that produces that input state. This is not a claim that a real commercial-model interruption happened in testing.
- **Retention:** `_tasks`, `_contextOwners`, rate-limit maps and history stores still need the documented TTL/eviction/capacity policy and corresponding concurrency tests. The earlier request/connection caps do not solve accumulation.
- **Server-side idempotency:** clients do not replay whole streams, but repeated message ids from independent transports still need a bounded, owner-scoped dedupe decision. Session/Query ordering and partial-network outcome recovery need actual coverage.
- **Completeness:** the current content path can carry image/audio/file-data input; true device perception, URL transfer policy and hosted-model multimodal behavior must be separately tested. Not all vendor media types, Card provider/documentationUrl/signatures or v0.3 client/wire behavior are implemented or promised.
- **Physical/release gates:** no Quest device turn, TCK certification, CI self-hosted Unity runner/Player matrix, or `v2.0.0` release tag. No issue or milestone is closed merely because the local 165-test A2A gate passes.

## Commands

```powershell
$env:DOTNET_ROLL_FORWARD='LatestMajor'
dotnet test Tests~/A2A.Tests/A2A.Tests.csproj
pwsh -NoProfile -File Scripts~/Validate-Unity.ps1 -RunEditModeTests -RunPlayModeTests
```

Use TRX from `%LOCALAPPDATA%\Temp\opencode\aiia-a2a-conformance` and Unity CSV/XML files from `%LOCALAPPDATA%\Temp\opencode\aiia-unity-validation` when treating this work as a subsequent review candidate.
