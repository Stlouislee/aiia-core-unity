# #71–#100 implementation review

## Verdict

**不接受整包发布验收，也不建议直接关闭 #71–#100。** 这轮 review 找到并修复了实现问题，验证已覆盖这些修复；Quest 真机、GitHub runner、发布 tag 和部分验收子项仍未完成。下面的“已修”指当前未提交工作树中的代码，不表示已经合并或发布。

## Reproduced and fixed defects

| Severity | Finding | Change and evidence |
|---|---|---|
| High | Read-only activity's capability policy was dropped before tool invocation. | `EmbeddedAgentRuntime` now propagates `AgentRunPolicy` into per-session capability scopes for unary and streaming Microsoft paths. `EmbeddedSessionScope_ReadOnlyDeniesUnityMutationWithNoObject` uses the real Unity tool adapter and verifies `permission_denied`, with no new GameObject. |
| High | A required approval could bypass a later deny interceptor; ordering changed authorization. | Sync/async interceptor evaluation now evaluates all guards before approval, so denies take precedence. `Interceptor_ApprovalDoesNotSkipAFollowingDenial` verifies zero provider invocations. |
| High | Structured output could revive a failed turn; required keys could match nested JSON; malformed JSON could be reported successful. | `StructuredOutput` preserves prior failures, validates object syntax and checks required properties at the top level. `StructuredOutput_DoesNotRescueAnAlreadyFailedTurn`, `StructuredOutput_RejectsRequiredKeyMissingAtTopLevel` reproduced the defects and now pass. |
| High | The Microsoft backend attached text descriptions of images instead of the image/audio bytes. | `EmbeddedAgentRuntime` builds typed `ChatMessage` plus `DataContent` for unary and streaming input. Unity compiles the real vendored MAF overload. There is no hosted-model wire assertion in this environment. |
| High | `IAgentRuntime.RunStreamingAsync` bypassed a configured custom turn client. | Both framework-neutral streaming and old string streaming now branch to that client. `CustomTurnClient_SupportsUnattendedStringStreaming` passes without API keys or configuration. |
| High | A failed Scene Design Copilot request was misreported as merely unapproved. | `ReferenceScenarios.RunScenePlanAsync` returns before approval/application when `AgentResult.Success` is false. `ScenePlan_ReturnsTheFailedPlanWhenTheClientFails` passes. |
| High | The two reference application folders were README-only, not runnable Unity integration code. | Added actual `SceneDesignCopilotController` and `MultiAgentController`, with imported assemblies, not a bespoke context/event/action framework. `SceneDesignCopilot_RejectsWithoutChangeAndApprovedApplyCanBeUndone` and `MultiAgent_RegistersThreeAgentsAndOnlyTheRobotReceivesDirectMessage` pass as PlayMode tests. |
| Medium-high | Chat handlers were process-global, leaked runtimes, crossed managers and were lost if registered before listener start. | Chat router is per-`LiveLinkManager`, unregister-aware and buffered by the manager for later server startup. `ChatRouter_UnregisterRemovesHandlerButNotTheOtherManagers` verifies cleanup/isolation. |
| Medium-high | Deferred `Progress<T>` could move a final action back to Running. | Action progress is synchronous and ignores updates after a terminal state. `ActionRuntime_ProgressReportedAfterCompletionCannotRevertState` passes. |
| Medium | Busy Queue/Coalesce admitted immediately or stored an activation without a later activation. | Queue has FIFO semantics, coalescing retains the latest item and trigger binding drains pending work without relying on event-per-event invocation. `TriggerBinding_QueuesActivationUntilBusyTurnCompletes` passes. |
| Medium-high | Camera availability could touch Unity APIs from a worker continuation. | Capture dispatches before camera resolution; background availability reads make no Unity API call. Asynchronous availability is not reported as known until a main-thread refresh. |

## Executed gates, after fixes

```text
UNITY_GATE_PASS: Unity 6000.2.14f1 import/compile only (not Player/IL2CPP/device).
UNITY_GATE_PASS: 32 EditMode tests, 0 failures.
UNITY_GATE_PASS: 15 PlayMode tests, 0 failures.
DOTNET_GATE_PASS: executed non-zero test suites for Core, A2A, Security, and the production emitter/Roslyn smoke project.
```

The executable .NET suites total **364 tests**: Core 184, A2A 154, Security 21, emitter/Roslyn 5. TRX: `%LOCALAPPDATA%\Temp\opencode\aiia-code-review`. Unity XML: `%LOCALAPPDATA%\Temp\opencode\aiia-unity-validation/editmode-results.xml` and `playmode-results.xml`.

Earlier tests included **3 intentionally failing regression assertions** for structured-output/plan defects, followed by fixes and green runs. This is why the older passing count alone was not treated as acceptance.

## Acceptance still blocked or incomplete

| Area | Remaining work |
|---|---|
| #75 runtime chat onboarding | There is a Player-safe IMGUI panel and scripted HelloAgent support, but the promised uGUI or UI Toolkit prefab/scene/configuration is not present as a single asset. A full runtime tool transcript UI and a real packaged-Player chat turn are not demonstrated. |
| #78/#88 policy limits | Per-turn state-mutation/external-side-effect restrictions are wired; `AgentRunPolicy.MaxToolCalls`, `MaxTokens`, `MaxWallTimeMilliseconds` still need execution-path tests. The separate `ExecutionBudgetTracker` exists and has its own tests. |
| #85/#89 sample depth | New actual Unity controllers now execute in PlayMode, but they are small reference integrations, not a packaged scene template or a long-running production application. The Unity tutorial text should refer to those controllers instead of promising only README-level samples. |
| #90/#91 real cameras/XR selection | Device camera/audio and Quest pose are not tested. Byte-level capture exists in the model call construction, but no hosted-model request was exercised due lack of configuration/key. |
| #93 Quest gate | APK build/run scripts are present, but no authorized headset is connected. `deviceRunValidated` and `questRunValidated` remain false. Bundled `adb devices -l` lists no device. Do not call XR or Quest supported. |
| #98 troubleshooting/reference guide | New sample code requires refreshed instructions, API index and dedicated troubleshooting content; do not equate concept/tutorial presence with all acceptance subitems. |
| #100 CI and Player/Editor differences | Workflow invokes PlayMode but the repository has no self-hosted Unity runner. GitHub execution has not occurred. Local Editor tests are not Player evidence. |
| #99/#101 release | `#99` sample work is implemented; the release commit, immutable README version and `v2.0.0` tag were not created. #101 and all work issues remain open. There is no PR/commit for the large local diff. |

## Scope of the verdict

`CapabilityRuntime` remains the action substrate. The implementation has meaningful mechanisms behind most issue titles, but it is **not** complete enough to mark every acceptance criterion or publish as validated. Before closing each GitHub issue, map its own scope and acceptance items to this report and make the corresponding evidence commit/review link; especially do not close #93 as device-tested or #99 as released.
