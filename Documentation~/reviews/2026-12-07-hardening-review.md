# Review follow-up: resource, permission and streaming hardening

## Scope

Reviewed the supplied audit against the current uncommitted worktree, including code originally committed in `b5abb31` and `68a04cc`. The findings below were implemented after that audit; line numbers were re-read before editing and should not be copied from older snapshots.

This record is **not a merged commit or a release certification**. All changes are still local.

## Verified remediations

- **A2A resource intake:** 1 MiB request-body ceiling before allocation, bounded header wait, 64 tracked connections, stop-triggered socket close and 503 on connection saturation. A raw TCP request advertising 500,000,000 bytes now gets HTTP 413, not a 500 MB allocation.
- **A2A streaming/idempotency:** `SendMessageStreamingAsync` makes one dispatch attempt. It does not resend the complete turn after a stream error. `SelectJsonRpcEndpoint` rejects cross-origin targets rather than relaying credentials to an agent-card-selected host. A normal same-origin call retains expected behavior.
- **Local MCP trust:** the origin header distinguishes embedded `InProcess` from `A2A`. Explicit metadata transfers principal, session, AgentId, RoleId and external-side-effect permission. Optional missing AgentId/RoleId metadata no longer causes an encoding exception.
- **Remote discovery:** an absent scope is stale. The first invocation can refresh instead of returning a permanent not-found. The shared provider-level stale flag is gone; context-specific scope determines missing/stale state.
- **Trigger admission:** queue admission and queue draining are serialized. Completion callbacks drain queued work, propagate no exception through the event publisher and use task observation for failure. Queue and coalesced paths no longer silently discard wakeups.
- **Budgets:** counters are locked and use `long`; negative token counts throw, and embedded lazy tracker creation is locked. Budget scope tracks disposed parents, so a late inner-scope dispose does not resurrect disposed state.
- **Capability profiles:** per-session profile checks run before actual model tool invocation. Nonempty unknown agent IDs are rejected by the interceptor. Local transport preserves agent identity rather than losing profile binding.
- **Approvals/actions:** approval is `Task.WhenAny` deadline guarded even when a provider ignores its token. Detached failures are observed. Actions re-check cancellation before starting work, and late progress cannot move a completed action back to Running.
- **Streaming/content:** removed double text deltas, double context assembly and caller-request mutation on streaming. Framework-neutral content is built once; actual model messages use typed `ChatMessage` for payload and a single text rendering. Hosted-model bytes still need a configured live request test. Generative failure events are not sent as normal agent responses.
- **Reference samples:** execution-bearing controllers now compile under `Runtime/Samples`; `Samples~` remains the documentation entry point. `Validate-Unity.ps1` no longer copies them by file path with hardcoded hidden-package dependencies. Scene undo records the actual created Unity instance id, not a globally named object. Multi-agent root objects/subscriptions are owned and disposed on teardown.
- **Protocol/type boundaries:** no silent mutation retry on unknown outcomes based only on an idempotency key. Unknown state is preserved in dynamic tools and WebSocket. Remote invocation and reference gateway preserve Unknown after dispatch. HTTP response bodies are limited to 1 MiB. Invalid remote affinity/effect/outcome data is rejected.
- **Sizing/cleanup:** bounded recursive JSON parsing, complete control-character and Unicode escape handling, non-nullable structured-value rejection for null, malformed-number failure, per-manager chat unregistration/re-registration and single chat panel subscription. Linked voice-token sources are disposed at task completion. Synchronous scene-dump requests no longer mutate later scanner behavior. Action ids are parsed as JSON and declared in schemas.

## Executed validation

```text
DOTNET_GATE_PASS: Core 194, A2A 155, Security 21, emitter/Roslyn 5 = 375 total.
UNITY_GATE_PASS: 32 EditMode tests, 0 failures.
UNITY_GATE_PASS: 16 PlayMode tests, 0 failures.
```

Commands:

```powershell
$env:DOTNET_ROLL_FORWARD='LatestMajor'
./Scripts~/Test-DotNet.ps1 -ResultsPath "$env:LOCALAPPDATA/Temp/opencode/aiia-code-review-hardening"
./Scripts~/Validate-Unity.ps1 -RunEditModeTests -RunPlayModeTests
```

The .NET tests include actual raw TCP, remote invocation, atomic-budget, approval-timeout, malformed-codec, nested-json, first-discovery and idempotency cases. Unity includes actual scene creation/undo, three-agent registration, typed unknown-profile denial, direct streaming, chat-route reset and session read-only mutation denial. Changing a failing old retry test's expected success to Unknown was an intentional safety change, not simply updating it to hide an implementation failure.

The public API baseline was reconstructed with the repository's own `PublicApiBaselineTests.DumpPublicSurface`; the temporary third-argument public `AgentTurnComposer.Build` overload is not retained. Existing two-argument behavior is preserved.

## Findings not closed by this work

- No connected authorized Quest. `questRunValidated`, `deviceRunValidated` remain false; there is no real-device agent-turn log.
- No `v2.0.0` tag, commit, PR, or release push. GitHub issue/state closure should receive the validated commit, not this uncommitted worktree.
- No hosted-model request demonstrating authorization, actual image delivery and tool behavior jointly. A Unity compile of the vendored `ChatMessage` overload is not a hosted-model assertion.
- A2A server `_tasks`, `_contextOwners`, rate-limit entries and agent-session histories still need a documented retention/TTL policy with a capacity test. The new intake/socket cap does not itself bound long-lived session storage.
- `AgentRunPolicy.MaxToolCalls`, `MaxTokens`, `MaxWallTimeMilliseconds` are still not all exercised as per-run model-call budgets. The independent `ExecutionBudgetTracker` count/time implementation should not be mistaken for complete request-level policy enforcement.
- Full quest/player/XR lifecycle, offline/multiple physical devices, CI on a self-hosted runner, iOS/visionOS and packaged runtime prefab/production soak were not tested by this pass.
- Several low-priority findings (unbounded trigger history, full nested scene undo against external callbacks, callback exception policy, migrated legacy/default deletion approvals, generated-code cross-assembly completeness and more exhaustive escaped json coverage) still require their own review and regressions. Treat their presence in the original audit as still open unless separately verified.
- `Samples~/HelloAgent/LiveLink.HelloAgent.Sample.asmdef` was encountered as an additional working-tree file and was not removed as “generated by agent.” Do not delete unfamiliar user work during review cleanup.

## Verified follow-up on 2026-12-09

- A2A admission/history recording is atomic per task. Two independently accepted follow-ups execute once and retain all three artifacts; cancellation while waiting for the run lock returns `TASK_STATE_CANCELED`. Pending dedupe is scoped to taskId + messageId and does not suppress distinct follow-ups.
- Numeric JSON-RPC IDs retain their number wire type on ordinary success, errors and SSE envelopes.
- A2A task/context TTL, completed-task capacity, history/artifact limits and rate-limit-window cleanup have targeted tests. Active/pending tasks are not evicted. `ActionRuntime` separately retains bounded completed handles (default capacity 1024, TTL 30 minutes) without evicting running actions. Agent-session history retention and persistent/restart idempotency remain open.
- Unity 6000.2.14f1 now executes 32/32 EditMode and 19/19 PlayMode. New execution covers main-thread tool discovery/invocation marshalling, profile entity deny/allow, unknown-profile rejection, and two consecutive per-request token budgets preserving text/JSON/usage. The four Release .NET suites pass 395 tests (Core 196, A2A 173, Security 21, ToolGeneration 5).
- The nullable `AllowExternalSideEffects` change and the new `ActionRuntime` retention constructor/pruning method were intentional public-baseline updates, regenerated through the opt-in `AIIA_UPDATE_PUBLIC_API_BASELINE=1` test path and rechecked normally.
- Per-request token policy is now honored by the scripted turn path and MAF result packaging without deleting the model response. Cost/session/agent-wide budget semantics, actual hosted-model wall-time termination, full replay behavior, session-history retention, desktop MAF adapter probing, official TCK and authorized Quest execution remain open. No issue was closed, no change was committed, and no tag was created.

## Acceptance

**The supplied high-priority correctness and resource flaws have targeted fixes and executable regressions.** This is a substantial local hardening pass, not evidence that #71–#100 are all accepted, #93 is device-validated, or #101 can be closed/released.
