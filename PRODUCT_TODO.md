# AIIA Agentic Application SDK — Product TODO

> 来源：`reports/AIIA 产品定位差距审计.md`
> 总 tracker：[#101](https://github.com/Stlouislee/aiia-core-unity/issues/101)
> 创建日期：2026-12-06
> 状态：Core、Editor 与部分 Player 验证已执行；平台证据以 `Documentation~/validation.md` 为准。Quest 真机与 `v2.0.0` 仍待验收。

## 目标

把 AIIA 从“Unity capability runtime”推进为 **Agentic Application SDK**：

> 应用可以声明自己的世界、事件、实体和动作；Agent 在开发者定义的治理边界内参与应用运行。

判断标准不是 API 数量，而是三个 Reference App 能否主要靠 SDK 机制 + 少量业务代码实现，并且不需要每个应用重写 context 管道、事件总线、action 状态机和审批队列。

## 工作原则

- 保留 `CapabilityRuntime` 作为 **Action substrate**，不重写、不继续拆 assembly。
- 新增 `Agent`、`Context`、`Event`、`Entity` 契约，而不是把一切塞进 capability。
- 每个阶段以可运行 Reference App 收尾，不以“API 已合并”收尾。
- 每个 issue 必须有 acceptance criteria 和确定性测试路径。
- 旧 `RunAsync(string)` 行为默认保持兼容；破坏性变更必须单独标注。
- P0–P2 未证明前，不新增协议、Gateway、多设备平台。

## 阶段总览

| 阶段 | Milestone | Issues | 目标 | 退出标准 |
|---|---|---|---|---|
| P0.0 | Foundations | #71–#75 | 建立 Agent 契约、Host、拦截器、可测试性和最小 runtime UI | 两个 Agent 可并存；fake model 可驱动 CI |
| P0.1 | Context & Events | #76–#80 | 让 Agent 理解应用语义、被应用事件唤醒、返回结构化决策 | Tutor-lite 事件→context→反馈可跑 |
| P0.2 | Actions & Approval | #81–#85 | 让 Agent 执行可观察、可取消、可审批的实体动作 | Scene Design Copilot plan→approve→apply 可跑 |
| P1 | Embodiment & Multi-Agent | #86–#89 | Agent 身份、作用域、会话隔离、预算与多 Agent | Teacher/Student/Robot 隔离可验证 |
| P2 | Perception, Voice & XR | #90–#93 | 图像、selection/gaze/hand、语音、移动/XR 生命周期 | Quest build + 一次完整 agent turn |
| P3 | Multi-Device & Remote | #94–#96 | 默认 remote codec、设备命名空间、A2A 部署 | 2–3 台设备真实链路 |
| DevEx | Documentation | #97–#100 | 定位、教程、样本、打包、API baseline | 10 分钟 HelloAgent；文档与证据一致 |

## P0.0 — Foundations（2–3 周）

- [x] #71 Agent Contract v2：`AgentRequest`/`AgentResult`/`AgentEvent` 增加 content、context、schema、run metadata。`AgentApplicationTests` 覆盖。
- [x] #72 `AgentHost`、显式 `SetLiveLinkManager`、`AgentChatRouter`。双 agent 注册有 Core 测试。PlayMode 未跑。
- [x] #73 `ICapabilityInterceptor` + `CapabilityRuntime.AddInterceptor`。参数级拒绝和审批有测试。
- [x] #74 `ScriptedAgentRuntime` 与 `IAgentTurnClient`/`ScriptedAgentTurnClient`。不调用 OpenAI。Unity PlayMode 已跑通一次无 API key 的脚本回合。
- [ ] #75 `AgentChatPanel`、`Samples~/HelloAgent`、`LiveLink/Samples/Create Hello Agent` 已存在。review 确认 runtime/tool trace 与约定的 uGUI/UI Toolkit prefab 资产及 Player 打包运行验收未完成。见 `Documentation~/reviews/2026-12-07-implementation-review.md`。

**退出标准**

- [x] 两个 Agent 有不同 AgentId/session/tool profile，可并存。`TwoAgents_RunTogetherWithSeparateProfiles` 于 2026-12-06 通过：teacher 与 student 同时注册并各自运行，session key 和 delete 权限不同。不是 PlayMode。
- [x] `ScriptedChatClient` 能在 CI 重放 tool call / structured output / cancel。`ScriptedChatClient_ReplaysToolCallStructuredOutputAndCancel` 于 2026-12-06 通过：回放 `livelink_echo` tool call、可反序列化的 structured output，以及 `FinishReason=cancelled`。已取消的 token 不会消耗下一条脚本。不是模型调用。
- [x] 新项目 import package → import HelloAgent → Play → 对话成功。2026-12-06 `Scripts~/Validate-Unity.ps1 -RunHelloAgentSamplePlay` 用 Package Manager 导入 Hello Agent，PlayMode `ImportedSample_PlayReturnsScriptedSceneDescription` 通过。这是编辑器 PlayMode，不是 Player。
- [x] 旧 `RunAsync(string)` 测试全部通过。仓库里没有另一套旧测试。2026-12-06 PlayMode `RunAsyncString_StillReturnsTheScriptedResponse` 通过：有 turn client 时字符串重载仍返回 `AgentResponse` 文本。没有 turn client 时仍走 Microsoft 后端，这条路径未跑。

## P0.1 — Context & Events（3–4 周）

- [x] #76 `IContextProvider` + `ContextAssembler`，按 priority/budget 裁剪。
- [x] #77 `InMemoryApplicationEventBus`，有界、可订阅。不做持久化 event sourcing。
- [x] #78 `AgentRunCoordinator` cooldown/window/busy。`ActivateAsync` 已接到 embedded runtime。
- [x] #79 `StructuredOutput` required-property 校验。不是完整 JSON Schema 引擎。
- [x] #80 `ReferenceScenarios.RunTutorWrongStepAsync` 有测试；`Samples~/TutorLite` 是薄封装。

**退出标准**

- [x] 应用事件通过 `AgentTriggerBinding` 启动 Agent。1000 个错误步骤事件只产生不超过窗口上限的运行，测试已通过。应用代码只 `Publish`。
- [x] Context 按 priority/token budget 注入；化学实验示例可复现。`ChemistryContext_InjectsTaskStateAndDropsSpatialDump` 于 2026-12-06 通过：priority 100 的滴定任务进入注入文本，`SPATIAL_ONLY` 空间转储被丢掉，估算 token 不超过预算。估算是 4 字符/token，不是模型 tokenizer。Unity PlayMode 未跑这条路径。
- [x] Structured output 可直接反序列化，不要求 submit tool。`StructuredOutput_DeserializesModelTextWithoutASubmitTool` 于 2026-12-06 通过：围栏 JSON 文本反序列化出 `assessment`、`请先关闭电源`、`highlight_objects` 和 `next_activity`，tool call 数为 0。缺字段会被拒绝。不是完整 JSON Schema 引擎，Unity PlayMode 未跑这条路径。
- [x] 1000 个事件不会产生 1000 次 LLM 调用。`EventBinding_StartsTheAgentWithoutTheAppCallingRunAsync` 于 2026-12-06 重跑通过，1000 次发布后运行数不超过窗口上限。
- [x] Tutor-lite 集成代码 < 500 行。`Samples~/TutorLite/TutorLiteController.cs` 为 73 行。

## P0.2 — Actions & Approval（3–4 周）

- [x] #81 `EntityRef` 进入 `CapabilityCallContext`。
- [x] #82 `InstanceActionCatalog` 用 delegate 注册，capability id 为 `{instanceId}__{actionId}`。静态反射路径仍拒绝实例方法，并指向该 API。WebGL IL2CPP 上的两次调用见本阶段退出标准。Android/Quest 未跑。
- [x] #83 `ActionRuntime` 进度与取消有测试。Unity 侧提供 `get_action_status` / `cancel_action`。
- [x] #84 审批无 provider 或拒绝时不执行。审计 sink 异常不掩盖结果。
- [x] #85 `RunScenePlanAsync` 拒绝审批时不 apply。Sample README 已加。

**退出标准**

- [x] 两个 NPC 的同名实例方法可分别调用；IL2CPP 运行通过。`InstanceActions_InvokeSameNameOnTwoNpcsSeparately` 于 2026-12-06 通过：`npc-a__say` 返回 alpha，`npc-b__say` 返回 beta。同日 `Scripts~/Validate-WebGlInstanceActions.ps1` 打印 `UNITY_GATE_PASS`。WebGL IL2CPP 浏览器日志含 `AIIA_INSTANCE_ACTION_IL2CPP_PASS: npc-a__say={"speaker":"npc-a","voice":"alpha"} npc-b__say={"speaker":"npc-b","voice":"beta"}`。这不是 Android 设备运行。Android 状态仍是 `instanceActionRuntimeValidated: false`，`deviceRunValidated` 和 `questRunValidated` 仍是 false。
- [x] 10 秒导航可显示进度、可取消、timeout 后可查状态。`NavigationAction.DefaultTimeout` 是 10 秒。`Navigation_ShowsProgressAndCanBeCancelled` 在该默认超时下看到进度并取消。`Navigation_TimeoutLeavesQueryableStatus` 用 40 毫秒超时证明超时后状态仍可查，为 `Unknown`。没有真的等待 10 秒，也不是设备运行。
- [x] delete 等高风险 mutation 默认需要审批；拒绝后无副作用。`Delete_RequiresApprovalAndDenialHasNoSideEffect` 于 2026-12-06 通过：没有 provider 或拒绝时 `delete_object` 都不会调用 provider。
- [x] Scene Design Copilot plan→approve→apply→undo 可跑。`ScenePlan_UndoRemovesTheAppliedObject` 于 2026-12-06 通过。这是计划日志：`spawn_table` 撤销为 `delete_table`，不是 Unity Undo 栈。
- [x] 旧 #27（TargetInstance dead code）结论是 Option B：保留字段，不删除。反射 invoker 仍使用它；attribute/manifest/cache/generated 发现路径保持 null，实例方法改走 `InstanceActionCatalog`。`ReflectedDiscovery_RejectsInstanceMethodsAndLeavesTargetInstanceNull` 于 2026-12-06 通过。见 `Documentation~/decisions/27-target-instance.md`。不是 IL2CPP 运行证据。

## P1 — Embodiment & Multi-Agent（4–6 周）

- [x] #86 `AgentDefinition` / `AgentBindingScope` / `AgentHost`。
- [x] #87 `AgentCapabilityProfile` + `AgentProfileInterceptor`。非默认 AgentId 的 history 文件带 agent 前缀。
- [ ] #88 `ExecutionBudgetTracker` 已接到 `RunMicrosoftAsync`、streaming turn 和 scripted turn。工具调用走 `AgentRunBudget.TryConsumeToolCall`。2026-12-09 的 PlayMode 已证明连续两个 `AgentRunPolicy.MaxTokens` 请求各自重置，超限仍保留英文回复、JSON 与 usage 并返回 `budget_exhausted`。但 cost、session/agent 全维度、hosted-model 实际停止语义及完整 trace/metrics 验收仍未完成，不能据此关闭 issue。
- [x] #89 `InMemoryAgentMessageBus` + `AgentMessageBusBehaviour`。定向消息不会发给其他 Agent。

**退出标准**

- [x] Teacher/Student/Robot 身份、profile 和定向消息有 Core 测试。PlayMode 场景未跑。
- [x] Student profile 拒绝未授权 capability 和实体，有 Core 测试。
- [x] 定向消息不会投递给其他 Agent。
- [x] 非默认 AgentId 的 history 路径带 agent 前缀。
- [x] `CancelTurn` 可中断 `StartTurn`；审批拒绝无副作用。Unity 中断 UI 未在 Player 里跑。

## P2 — Perception, Voice & XR（6–8 周）

- [x] #90 `IPerceptionSource`、`CameraCapturePerception`、不可用传感器不会假装成功。没有真机截图测试。
- [x] #91 `SelectionPerception` 使用运行时 raycast，不读 `UnityEditor.Selection`。Gaze/Hand 默认可选且不可用时失败。
- [x] #92 `IVoiceInput`/`IVoiceOutput` 与 push-to-talk 适配器。没有自研 STT/TTS。
- [ ] #93 `AgentPlatformLifecycle` 已写。2026-12-07 Editor PlayMode 的 `Lifecycle_PauseCancelsTheActiveTurnAndResumeDoesNotRestartIt` 通过：暂停取消 `StartTurn`，恢复不重跑，手动发起的新回合可完成。`Scripts~/Validate-QuestGate.ps1` 可在指定的 Quest 上核对同一次启动的脚本回合。Unity 随附的 `adb devices -l` 没有列出设备，设备门禁退出 1；`deviceRunValidated` 和 `questRunValidated` 都是 false。

**退出标准**

- [x] Camera/screen capture 以 image content 注入，不是 base64 tool result。`Perception_InjectsCameraAndScreenAsImageContentNotBase64ToolResult` 于 2026-12-06 通过：`camera.capture` 与 `screen.capture` 的原始字节进入 `AgentRequest.Content`，回合文本不含 base64，`OutputJson` 为空。超预算帧不会注入。没有真机截图，也没有把字节送进 Microsoft 多模态调用。
- [x] Quest controller point 解析到正确 EntityRef。`ControllerPoint_ResolvesThePointedEntityRef` 于 2026-12-06 通过：控制器射线命中 `beaker-03`，偏向开关时命中 `power-switch`，未命中不伪造 EntityRef。这是应用空间里的射线，不是 Quest 设备姿态。
- [x] 语音 push-to-talk → transcript → agent → TTS 可跑。`VoiceTurn_PushToTalkTranscriptReachesAgentThenTts` 于 2026-12-06 通过：推入的 transcript 进入 Agent，回复交给 callback TTS。没有麦克风、语音模型或设备。
- [ ] Quest IL2CPP build + 一次完整 agent turn 通过。2026-12-07 `Scripts~/Validate-QuestGate.ps1 -BuildOnly` 生成含脚本回合的 Android ARM64 IL2CPP APK；构建状态为 `Succeeded`、`agentTurnSmokeIncluded: true`，仍缺 Quest 上与启动 run ID 匹配的 `AIIA_ANDROID_AGENT_TURN_PASS`。
- [x] `validation.md` 只写有 build+run 证据的平台。`ValidationReport_DoesNotClaimUnsupportedPlatforms` 于 2026-12-06 通过。支持项只有 Windows Mono Player smoke 和 WebGL `WEBGL_GENERATED_CAPABILITY_PASS`。Quest/设备运行仍是 false。

## P3 — Multi-Device & Remote（按需）

- [x] #94 `JsonCapabilityWireCodec` + `ReferenceCapabilityGateway`。这是 loopback fixture，不是生产 Gateway。
- [x] #95 stale remote binding 会刷新一次，仍失败则返回 `capability_unavailable` 而不是 `capability_not_found`。非 local 工具名带 device 前缀。
- [x] #96 `A2AHostConfig.PublicUrl`；非 loopback 且无 public URL 拒绝启动。`SetA2AAuthenticator` 已接入。

**退出标准**

- [x] README remote 示例可编译/运行。`ReadmeRemoteExample_CallsTheSameCapabilityOnTwoLoopbackDevices` 于 2026-12-06 通过。用的是 `ReferenceCapabilityGateway` 和 `https://127.0.0.1/v1/`，不是已部署的 Gateway。
- [x] 两台设备同名 capability 都可调用。同一测试里 `device-a` 与 `device-b` 的 `echo` 分别返回自己的设备名。这是 loopback，不是两台物理设备。
- [x] A2A public agent card 可达；custom authenticator 生效。`PublicAgentCard_IsReachableAndCustomAuthenticatorIsEnforced` 于 2026-12-06 通过：loopback 上带 token 能读到 `https://agents.example/a2a`，无 token 的 card 和 `SendMessage` 都是 401，通过后 principal 是 `custom-user`。不是公网可达，也不是 Quest。
- [ ] 不在 P0–P2 完成前启动多设备工作。

## DevEx & Documentation（贯穿）

- [x] #97 README 与 `package.json` 改为 Agentic Application SDK。包名仍是 `com.livelink.core`。
- [ ] #98 `Documentation~/agentic-application.md`、三个教程及新增 Unity 样本源码已存在。19 个文档文件的 40 条相对链接目标均存在。完整 API index 与专门 troubleshooting 章节仍待补齐、审阅。
- [ ] #99 样本和配置已更新到 Streamable HTTP；`Scripts~/Validate-McpSampleCall.ps1` 对运行中的 Unity Editor MCP 服务器执行 `POST http://127.0.0.1:8081/mcp`，初始化取得 session，`tools/list` 返回 `livelink_echo`。2026-12-07 清理 Python bytecode 缓存后复跑通过，未生成 `__pycache__`，四个 `package.json` 样本路径均存在。剩余：从通过验收的提交打出并推送 `v2.0.0`，再把 README 安装地址固定到该版本。
- [x] #100 Core public API baseline 和确定性 Editor PlayMode 套件已落地；Unity workflow 已接入 `-RunPlayModeTests`。本机 `Scripts~/Validate-Unity.ps1 -RunEditModeTests -RunPlayModeTests` 最新通过 32 项 EditMode 和 19 项 PlayMode；GitHub API 返回该仓库的 self-hosted runner 数为 0，workflow 尚未在 GitHub 执行。Editor 结果不代表 Player 覆盖。2026-12-09 显式 baseline 更新包含 `AllowExternalSideEffects` 的 nullable 语义和 `ActionRuntime` retention API，Release Core 196 项通过。

**退出标准**

- [x] README 首屏回答“我能构建什么”，不是“协议栈有什么”。首屏是四个可构建应用，并链到教程。
- [x] HelloAgent 10 分钟路径可复现。同一 PlayMode 结果证明导入样本后的无 key 脚本对话。没有计时人工走查。
- [x] 三个 Reference App 各有教程。`Documentation~/tutorials/tutor-lite.md`、`scene-design-copilot.md`、`multi-agent.md`。
- [x] 无过时 Python sample / mcp-config。样本不再连接 `GET /sse` 或端口 3001。`mcp-config.example.json` 使用 `streamable-http` 和 `http://127.0.0.1:8081/mcp`。2026-12-06 样本对运行中的编辑器 MCP 监听器做了 `POST /mcp`，见 #99。不是 Quest，也没有打 tag。
- [ ] `v2.0.0` tag 从验证过的 commit 打出。

## 依赖顺序

```text
#71 Agent Contract v2
 ├─ #72 AgentHost
 ├─ #73 async interceptor
 ├─ #74 IChatClient + fake harness
 ├─ #76 Context Provider
 ├─ #77 Event Bus
 └─ #79 Structured Output

#76 + #77 → #78 AgentTrigger → #80 Tutor-lite

#71 + #73 → #81 EntityRef → #82 Instance actions
           → #83 ActionRuntime → #84 Approval/audit
           → #85 Scene Design Copilot

#71 + #72 + #81 → #86 Identity/binding
                → #87 Profiles/session isolation
                → #88 Budgets/trace
                → #89 Multi-agent sample

#71 → #90 Perception source/camera
     → #91 Selection/gaze/hand
     → #92 Voice
     → #93 Mobile/XR gate

#94 → #95 Remote refresh/device namespace
#96 A2A public URL/auth

#97 → #98 docs
#99 samples/tag
#74 + #100 API/scenario regression
```

## 程序级 Definition of Done

- [x] 新开发者 < 10 分钟跑通 HelloAgent。2026-12-06 `Scripts~/Validate-Unity.ps1 -RunHelloAgentSamplePlay` 打印 `elapsed 229s (under 600s)`。路径是导入包、Package Manager 导入 Hello Agent、PlayMode 脚本对话。没有人工计时，也不是 Quest。
- [x] Tutor-lite / Scene Design Copilot / Multi-agent 三个样本，主要靠 SDK 配置 + < 500 行集成代码。`ReferenceSamples_StayThinAndUseSdkPipelines` 于 2026-12-06 通过。Tutor Lite 的 C# 少于 500 行；另外两个样本没有自己的 C#。
- [x] 三个样本都不自己实现 context 管道、事件总线、action 状态机、审批队列。同一测试确认它们没有声明这些 SDK 类型。Tutor Lite 使用 `InMemoryApplicationEventBus`、`AgentTriggerBinding` 和 `IContextProvider`。
- [x] Context、Trigger、Structured Output、Approval、Multi-agent isolation 有确定性 PlayMode 测试。Unity Editor Test Runner 的 `LiveLink.PlayMode.Tests` 通过 16/16，含五个 SDK 场景、两个 Hello Agent、生命周期、真实样本、未知 profile 与只读权限检查、以及 streaming 测试。
- [x] Public API baseline 通过；breaking change 必须显式更新。`PublicApiBaselineTests` 于 2026-12-06 通过，对照 `Tests~/Core.Tests/PublicApiBaseline.txt`。删改公开成员而不更新该文件会失败。这不是 Unity Player API 基线。
- [ ] Quest build + 一次完整 agent turn 通过后，才允许 XR 支持声明。
- [x] README/package metadata 与定位一致。`PackageMetadata_MatchesAgenticSdkPositioning` 于 2026-12-06 通过。包名仍是 `com.livelink.core`，显示名是 “AIIA for Unity”，描述是 Agentic Application SDK。没有 Quest/XR 支持声明。
- [ ] `v2.0.0` 从验证过的 commit 打出。

## 明确不做

- 新增 MCP/A2A/WebSocket 协议版本。
- 生产 Gateway、设备联邦、fleet 管理。
- 重写 `CapabilityRuntime` 或重新拆 assembly。
- 通用 goal/workflow engine、policy DSL、RAG/vector memory、语音模型。
- 完整 NPC 框架或商业 AI 管理平台。

## 更新规则

1. 每完成一个 issue，勾选本文件对应项，并在 issue 中勾选 acceptance criteria。
2. 每个 PR 只对应一个 issue；PR 描述写 `Closes #N`。
3. 改变阶段顺序或 scope 时，先更新 `#101` tracker 和本文件，再改代码。
4. 任何“已支持”声明必须有 `Documentation~/validation.md` 证据，不能只凭 Editor import。
