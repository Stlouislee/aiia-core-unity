# AIIA 产品定位差距审计

> 审计日期：2026-12-06  
> 范围：`com.livelink.core` 2.0.0 当前工作树  
> 方法：7 路并行代码审计（只读），以源码为准、文档为辅  
> 关联报告：`reports/AIIA 架构行业评估.md`（生产/架构基线）。本文只回答一个问题：**离“Agentic Application SDK”这个定位还有多远。**

---

## 0. 结论

**定位判断成立，但现状的重心仍然偏了。**

AIIA 当前实际上是一个质量不错的 **Unity capability runtime + 单聊天 Agent + 场景桥**。它擅长“外部 Agent 通过工具读写 Unity 场景”；但它还不是“Agent 作为交互式应用运行时参与者”的 SDK。

八维成熟度（0 = 缺失，3 = 可直接支撑参考应用）：

| 维度 | 评分 | 一句话结论 |
|---|---:|---|
| Connectivity | **2.5** | 单机/同进程很强，远程与多设备被高估 |
| Action | **1.5** | 能发 RPC，不能执行“有生命周期的动作” |
| Perception | **1.0** | 能读场景图，不能看/听/感知用户 |
| Interaction | **1.0** | 只有文本 chat，没有 situated / multimodal interaction |
| Governance | **0.75** | 只有全局开关，没有应用语义治理 |
| Embodiment | **0.5** | 可以放多个 Agent 组件，但没有 Agent 身份与作用域 |
| Agency | **0.5** | 只有 on-demand，没有事件驱动的主动参与 |
| Context | **0.25** | 最大的产品缺口：没有 Context Provider，也没有 per-run 注入 |

**最关键的判断：这不是“再补 5 个 P0 功能”的问题。**

你的 P0 列表方向是对的，但它建立在五个当前不存在的公共契约上：

1. **Agent 契约**：`AgentRequest` 只有 `Message + SessionId`，不是 Agent 运行时契约。
2. **Context 契约**：没有 Context Provider，应用语义只能拼进 prompt 或做成 tool。
3. **Event 契约**：`SceneEventTracker` 是场景日志，不是应用事件总线。
4. **Action 契约**：Capability 是一次性 RPC，不是带实例、前置条件、进度、审批、取消的动作。
5. **Host/Binding 契约**：组合根是全局 `LiveLinkManager`，不是多 Agent 应用宿主。

如果直接做五个 P0，而不先补这五个契约，最后会得到一组 demo 级补丁：每个参考应用仍要自己写 context 管道、事件桥、action 状态机和权限检查。

---

## 1. 评估口径

- **FULL / ✅**：SDK 已有一等支持，开发者可以直接使用。
- **PARTIAL / 🟡**：有零件，但需要大量业务侧 glue，或只覆盖单一路径。
- **MISSING / ❌**：没有一等 SDK 支持。
- **EDITOR / 🧪**：只有 Editor/demo 能力，不能进 Player。
- **DOC ONLY / 📄**：只在文档或 URI 示例中出现，代码未实现。

本文严格区分“源码事实”和“工程推断”。行号来自当前工作树，后续改动可能漂移。

---

## 2. 八维总表

| 维度 | 你的判断 | 审计结论 | 评分 | 关键证据 |
|---|---|---|---:|---|
| Perception | Scene/Spatial 已有，Visual/Multimodal 缺失 | 场景图、相机位姿、revision 可用；图像/音频/gaze/hand/运行时 selection 全部缺失 | 1.0 | `SceneScanner.cs`、`LiveLinkManager.cs:1226-1333`、`MCPResourceProvider.cs:642-676` |
| Context | Scene/Chat 部分，Application/Task/User 缺失 | 只有静态 system prompt + 聊天历史 + Agent 主动调 tool；无 provider、无 per-run 注入 | 0.25 | `AgentContracts.cs:8-12`、`AgentRuntimeConfig.cs:45-50`、`EmbeddedAgentRuntime.cs:586-587` |
| Action | Scene Ops/Custom Tools 已有，Instance/Lifecycle 缺失 | 引擎动作（spawn/transform/delete/rename/parent/active）+ static/async/manifest 工具；实例、生命周期、前置条件、审批全部缺失 | 1.5 | `LiveLinkCapabilityProvider.cs:309-355`、`LiveLinkToolRegistry.cs:324,420-426`、`CapabilityContracts.cs:237-242` |
| Interaction | Text/Streaming 已有，Voice/Gesture/Structured 缺失 | 文本与流式可用；无多模态输入、无结构化输出、运行时 UI 只有 Editor 窗口 | 1.0 | `EmbeddedAgentRuntime.cs:515-518,636-641`、`Editor/Agent/EmbeddedAgentChatWindow.cs` |
| Agency | On-demand 已有，事件/目标驱动缺失 | 只有消息驱动；`SceneEventTracker` 无订阅，不能唤醒 Agent | 0.5 | `SceneEventTracker.cs:390-408`、`EmbeddedAgentRuntime.cs:1127-1149` |
| Embodiment | Embedded/A2A 部分，Entity/Role 缺失 | 可放多个 runtime，但共享全局 manager/provider/scene；无 AgentId、scope、binding | 0.5 | `CapabilityContracts.cs:58-80`、`EmbeddedAgentRuntime.cs:1683-1690` |
| Governance | Tool Filtering/Mutation 部分，Approval/Policy 缺失 | effect + dynamic tool 过滤可用；policy 看不到参数/实体，无审批/预算/审计 | 0.75 | `CapabilityContracts.cs:237-242`、`LiveLinkCapabilityProvider.cs:58-78` |
| Connectivity | MCP/WS/A2A 已有，Cross-platform/Device 缺失 | 协议层强；remote/hybrid/multi-device 不完整；XR 未验证 | 2.5 | `Documentation~/architecture.md`、`Documentation~/validation.md` |

**结论：Connectivity 是唯一接近“产品级”的维度；Context、Agency、Embodiment 还处在“零件”阶段。**

---

## 3. 逐维结论

### 3.1 Perception — 能读场景，不能看/听/感知用户

**已有：**

- `SceneScanner` 提供 active scene 的层级、Transform、active/parent/name、UUID、full snapshot、revision delta、tombstone、`snapshot_required`（`SceneScanner.cs:243-342`）。这是 Perception 中最成熟的部分。
- `get_view_context` 提供相机 position/rotation/forward/FOV、中心 raycast `looking_at`、可选 frustum 列表（`LiveLinkManager.cs:1226-1333`）。
- `read_object_components` / `read_component_snapshot` 可读组件类型、enabled、public fields/properties（`MCPResourceProvider.cs:409-538`）。
- `SceneRevisionLog` + `SceneEventTracker` 提供窄的 temporal history。

**缺失：**

- **Visual**：全库没有 `ScreenCapture`、`RenderTexture`、`WebCamTexture`。`aiia://desktop-01/camera/capture` 只是地址格式示例，不是已实现 capability。
- **Auditory**：没有 `Microphone`、`AudioSource`、STT/TTS、音频事件。
- **Behavioral**：没有 Input System / EventSystem / XR 输入；`read_selection` 是 `UnityEditor.Selection`，Player 中直接返回 0（`MCPResourceProvider.cs:642-676`）。
- **Gaze/Hand**：没有 XRNode、eye tracking、hand tracking。
- **Multimodal sampling/subscription**：没有 media content type，没有 availability 模型，MCP `resources/subscribe=false`。
- **Spatial query**：没有距离/cone/radius/最近对象查询；`visible_objects` 依赖 scanner 已注册对象，首次调用可能为空。

**产品后果：**

“用户指着设备问怎么操作”这个场景，当前只能由应用自己做 raycast，把对象名、位置、相机 pose 拼成字符串。Agent 并没有“看见”用户所指的对象，更没有图像理解。Context-aware Assistant 会在第一个 demo 就露馅。

**注意一个历史事实：** 1.x README 的 Roadmap 里确实列过 `get_snapshot`（相机截图）、WebRTC 视频流和 **Custom event system**；2.0 的 README 重写把这些删掉了。所以视觉感知与事件系统不是“已有方向的自然延续”，而是在协议化过程中被丢掉的路线。当前 README 并没有把 camera snapshot / WebRTC 列为计划。

**建议：**

- P0：定义 `IPerceptionSource` / `PerceptionFrame` / `PerceptionModality`，声明 availability、采样成本、最大速率、字节预算；默认 on-demand。
- P0：实现一次性 camera/screen capture，走 `AgentRequest` 的 content part，而不是 `CapabilityResult.OutputJson` 的 base64。
- P0：运行时 selection / pointer raycast，替换 Editor-only 的 `read_selection`。
- P1：gaze/hand/audio 作为可选适配器（独立 asmdef / version define），不要塞进 Core。

---

### 3.2 Context — 最大的产品缺口

**已有：**

- 静态 `SystemInstructions`（`AgentRuntimeConfig.cs:45-50`），只在 Agent 初始化时构建一次（`EmbeddedAgentRuntime.cs:343,1542-1655`）。
- 聊天历史，可选 JSON 文件持久化。
- 应用可以通过 static `[LiveLinkTool]` 暴露语义状态，让 Agent 主动调用。

**缺失：**

- 没有 `IContextProvider` / `AgentContext` / `ContextType`。
- 没有 per-run context assembly：`AgentRequest` 只有 `Message + SessionId`，`RunMicrosoftAsync` 直接传 string（`EmbeddedAgentRuntime.cs:586-587`）。
- 没有 Application/User/Spatial/Interaction/Task/Agent 六类 context 的注册、选择、优先级、freshness、token budget、redaction。
- `SceneStateContracts` 只是 revision/identity/journal，不是应用业务状态。不能把 `SceneStateContracts` 当 Context 基础，否则会做错抽象。
- 三套身份无法直接 join：`scene.read` 用 UUID，MCP hierarchy/components 用 `instance_id`，`SceneEventTracker` 用 `instance_id`。

**产品后果：**

虚拟化学实验里，Agent 能读到：

```json
{"object":"Beaker_03","position":[1.2,0.8,3.1],"active":true}
```

但它不知道：

```json
{"current_activity":"Acid-base titration","current_step":"Add indicator",
 "learner_progress":0.4,"selected_equipment":"Beaker_03",
 "completed_steps":["Prepare solution"],
 "active_constraints":["Do not mix unapproved chemicals"]}
```

这些信息只能由应用自己拼进 prompt。每个应用都会重新实现同一套 context 管道，而这正是 SDK 应该消除的成本。

**建议：**

- P0：`AgentContext` / `ContextItem` / `ContextType` + `IContextProvider.CollectAsync(ContextRequest)`。
- P0：在 `RunMicrosoftAsync` 前做 per-run assembly，按 priority 排序、token/char budget、redaction，作为独立 system/developer message 注入。
- P0：内置 `SceneContextProvider` 只输出摘要（对象数、相机 pose、selection、最近变更、关键对象），不要默认全量 `scene.read`。
- P1：User/Task provider、freshness/health、consent/redaction、跨 session 恢复。

---

### 3.3 Action — 能发 RPC，不能执行“动作”

**已有：**

- 引擎动作：`spawn_object`、`transform_object`、`delete_object`、`rename_object`、`set_parent`、`set_active`（`LiveLinkCapabilityProvider.cs:309-355`）。
- static / async / manifest / generated 四条 dynamic tool 路径。
- effect policy：`ReadOnly` / `StateMutation` / `ExternalSideEffect`，以及 mutation 无 idempotency key 不自动重试。
- 30 秒 capability timeout、cancellation、`Outcome=Unknown`。

**缺失：**

- **Instance-bound Action**：`LiveLinkToolRegistry`、manifest、cache、generator 四条路径全部只接受 static；`LiveLinkToolDescriptor.TargetInstance` 字段存在，但永远为 null（`LiveLinkToolContracts.cs:147`）。Invoker 本身支持 instance 调用，缺的是 discovery/registry/target 来源。
- **Long-running Action**：`CapabilityResult` 只有终态；没有 `ActionId`、`ActionState`、`Progress`、`ActionHandle`。10 秒导航只能一直 await，超过 30 秒会返回 `Unknown`，但 provider 可能仍在执行。
- **Preconditions**：`ICapabilityExecutionPolicy.Evaluate(descriptor, context)` 看不到 `CapabilityRequest` / arguments，无法检查“目标对象是否存在/active/在 root 下/expected revision”。
- **Action Feedback**：只有最终 `OnToolResult`，没有进度、实际状态、postcondition。
- **Cancellation**：`CancelTurn` 只能取消整个 turn；`LiveLinkToolInvoker` 只在调用前后检查 token；`MCPToolHandler` 外部动态工具路径传 `CancellationToken.None`。
- **Human Approval**：`OnToolCall` 是 fire-and-forget，不能阻止执行；policy 没有 `RequiresApproval`。
- **Effect 分类**：`[LiveLinkTool]` 只有 `IsMutation` bool，无法声明 `ExternalSideEffect`；设备/评估类动作会被当成普通 state mutation 放行。

**产品后果：**

Agent 可以让一个物体瞬移，但不能可靠地“走到目标点、显示进度、被用户取消、失败后回滚”。如果应用要这些，必须自己写 `start_*` / `get_*_status` / `cancel_*` 三个工具 + 一张 action 表 + 一个状态机。这已经是一个小型 action runtime，而且每个应用都会重复。

**建议：**

- P0：`EntityRef` 进入 `CapabilityCallContext`；descriptor 增加 entity scope；policy 能拿到完整 `CapabilityRequest`。
- P0：实例方法绑定走 generated typed invoker 或显式 delegate，避免 IL2CPP reflection。
- P1：独立的 `ActionRuntime` / `ActionHandle`，不要污染 `CapabilityResult` 的终态语义；MCP 可映射 `notifications/progress`，A2A 可映射 `TaskStatusUpdate`。
- P1：`start_*` / `get_*` / `cancel_*` 三工具投影，per-action timeout，`PendingApproval` 状态。
- P1：preconditions + approval + audit，默认高风险动作需要人工确认。

---

### 3.4 Interaction — 只有文本 chat，没有 situated interaction

**已有：**

- `RunAsync(string)` / `RunStreamingAsync(string)` / `StartTurn` / `CancelTurn`。
- MAF `AgentResponse` / `AgentResponseUpdate`，包含 messages、tool calls、usage、finish reason。
- UnityEvents：`OnResponseDelta`、`OnToolCall`、`OnToolResult`、`OnTurnEnded`。
- Editor-only `EmbeddedAgentChatWindow`，支持 streaming、tool foldout、token/duration、Stop。

**缺失：**

- **Content parts**：`AgentRequest` 只有 string；无法附加 image/audio/selection/JSON。`RunMicrosoftAsync` 直接 `entry.Agent.RunAsync(message)`。
- **Interaction context**：who/what/where/when/current task/referenced object 都没有对象化。
- **Structured output**：`ChatOptions` 只有 `Instructions` / `Tools`；没有 `ResponseFormat`、schema validation、repair retry。`AgentResult` 只有 `Text`。
- **Runtime UI**：聊天窗是 `EditorWindow`，不能进 Player；`/chat` 浏览器页存在但未文档化，默认 Origin 可能 403。
- **Event parity**：`OnResponseDelta` / `OnToolResult` 只在 `StartTurn` 触发；`RunStreamingAsync` 不触发；`OnToolCall` 在流式路径可能重复；`LastAgentResponse` 在 streaming 后不更新。
- **Output channels**：没有 speech、visual highlight、interactive UI、avatar behaviour 的一等 capability。

**产品后果：**

Quest 上用户指着一个设备说“这个怎么用？”，当前需要：

1. 应用自己做 controller/head raycast；
2. 取 UUID、对象名、hit point、camera pose、user id、current task；
3. 拼成一个长字符串；
4. 调 `StartTurn`；
5. 用外部 STT/TTS 处理语音。

这不是 SDK 在支持 situated interaction，而是应用在替 SDK 完成多模态融合。

**Structured Output 同样缺失：**

Tutor 想返回：

```json
{"assessment":"incorrect_operation","feedback":"请先关闭电源",
 "highlight_objects":["power_switch"],"next_activity":"safety_check"}
```

当前只能：prompt 里要求 JSON → 从 `response.Text` 提取 → 自己反序列化/校验/重试；或者注册 `submit_feedback` tool，让模型调用。前者脆弱，后者仍要求 tool call，违背“Agent 不必通过 tool 表达一切”的目标。

**建议：**

- P0：`AgentRequest.Content` / `AgentResult.Content` / `AgentEvent.Content`，支持 Text/Image/Audio/Json/EntityRef。
- P0：`ResponseSchema` + `AgentResult.OutputJson` + validation/repair。
- P0：neutral result/event parity（Usage/FinishReason/CallId/Timestamp），修复 streaming 事件语义。
- P1：camera/gaze/selection providers，组装 `InteractionContext`。
- P1：highlight/UI/avatar output capabilities。
- P2：voice adapter（STT/TTS/VAD/barge-in），不要求 SDK 自研模型。

---

### 3.5 Agency — Agent 不会主动参与应用

**已有：**

- On-demand：用户消息 → `RunAsync` / `StartTurn`。
- `SceneEventTracker` 记录 scene object created/destroyed/transform/parent/active/name/scene load/unload。
- `OnToolCall` / `OnToolResult` / `AgentEvent` 可作为观察素材。

**缺失：**

- **Event-driven**：`SceneEventTracker` 没有 C# event / UnityEvent / subscriber；只能 poll `GetRecentEvents`。它只记录 `LiveLinkManager` 自己执行的 mutation，应用自己的 `Instantiate/Destroy`、组件变化、游戏事件不会进入。
- **Conditional / Scheduled / Goal-driven**：全缺。
- **Trigger policy**：没有 filter、debounce、coalesce、cooldown、max activations、busy 策略。
- **Run control**：`StartTurn` 在 streaming 时直接丢弃事件（`EmbeddedAgentRuntime.cs:1134-1138`）；`RunAsync` 在 per-session `SemaphoreSlim` 上无界等待。
- **Budget**：没有 token/tool-call/wall-time/activation budget；`AgentResult` 不返回 Usage。
- **Event context**：`AgentRequest` 没有 `Context` / `TriggerId` / `Policy`；只能把 JSON 序列化进 message 字符串。

**产品后果：**

“AI 观察用户完成实验，在错误步骤主动提示”这个场景，当前必须由应用写一个 bridge MonoBehaviour：订阅自己的事件、过滤、拼 prompt、调 `StartTurn`、自己做 throttle。多个事件同时来，要么丢，要么堆 LLM 调用。Agent 不是应用运行时的参与者，只是一个被应用调用的函数。

**建议：**

- P0：`ApplicationEvent` / `IApplicationEventBus` / `AgentTrigger`。
- P0：`ActivateAsync(AgentActivation)`，携带 source/context/policy；事件型默认只读。
- P0：明确 busy 策略（drop/coalesce/queue）、per-trigger budget、cooldown、max-per-window。
- P1：goal loop 放在 action lifecycle 之后，不要同时引入“动作状态”和“自主循环”两类复杂度。

---

### 3.6 Embodiment — 多 Agent 只是“多个组件”

**已有：**

- 可以放多个 `EmbeddedAgentRuntime`，各自有 config、session 字典、工具列表。
- A2A principal/context/session 绑定是全仓最接近“per-principal isolation”的代码。
- `AgentName` 只作为 `AIAgent.Name`。

**缺失：**

- `CapabilityCallContext` 没有 `AgentId` / `RoleId` / `EntityId` / `BindingScope`；所有 in-process agent 都是 `PrincipalId="embedded-agent"`。
- 没有 Agent 身份、角色、目标、感知范围、可用动作、独立上下文的抽象。
- 没有 Entity Binding：Agent 不能绑定到某个 NPC/机器人/设备，也没有“只能看/操作这个 root”的 scope。
- 多个 runtime 共享同一个 `LiveLinkManager` / `CapabilityRuntime` / provider / scene；工具在 init 时快照，无法按 Agent 动态变化。
- `/chat/api` 只有一个 handler slot，最后初始化的 Agent 覆盖前面所有 Agent（`LiveLinkManager.cs:176-181`、`EmbeddedAgentRuntime.cs:1852-1857`）。
- 持久化 history 路径没有 Agent ID；两个 runtime 共用 config 时可能写同一个文件。
- A2A 自定义 authenticator 未接线：`EmbeddedAgentRuntime` 固定传 `authenticator: null`（`EmbeddedAgentRuntime.cs:404-411`），单 bearer 把所有客户端映射成同一个 principal。

**产品后果：**

Teacher + Student + Robot 三个 Agent 今天可以放三个组件，但：

- Student 能读到 Teacher/Robot 的全部场景对象和事件；
- Teacher/Robot 的 `transform_object` 可以操作任意 UUID；
- 三者的 local calls 都是 `embedded-agent`，policy/audit 无法区分；
- dynamic tool allowlist 是 manager 全局的，不能给 Teacher 和 Student 不同集合；
- Web chat 只能进最后一个初始化的 Agent。

这不是 multi-agent application，只是“多个 chat agent 共享一个全局世界”。

**建议：**

- P1：`AgentId` / `RoleId` / `BindingScope` 进入 `AgentRequest` 和 `CapabilityCallContext`。
- P1：`AgentCapabilityProfile`（按 ID/category/tag/effect/entity allow/deny），在 tool discovery 和 invocation 两端执行。
- P1：`AgentBinding`（Application/Scene/Entity/User）+ per-agent perception/action scope。
- P1：session key 改为 `AgentId + PrincipalId + SessionId`；history 路径包含 AgentId；`/chat/api` 支持 Agent 路由或明确只服务 default agent。
- P2：本地 Agent registry / message bus / blackboard；A2A 作为跨进程补充，不是本地 multi-agent 的替代品。

---

### 3.7 Governance — 只有全局开关，没有应用语义

**已有：**

- `DefaultCapabilityExecutionPolicy`：ReadOnly / StateMutation / ExternalSideEffect。
- `LiveLinkToolExposurePolicy`：visibility、consumer、mutation、allow/deny、category/tag（`LiveLinkToolContracts.cs:159-307`）。
- A2A turn 的 principal/context/task 绑定与 mutation gating。
- WebSocket/MCP Origin、Bearer、payload 限制。

**缺失：**

- **Policy 看不到请求参数**：`Evaluate(descriptor, context)` 没有 `CapabilityRequest`，无法检查目标对象、参数、expected revision。
- **Policy 是同步的**：没有 `Task<Decision>`，无法 `RequiresApproval`。
- **Policy 不可注入**：`LiveLinkManager` 固定构造 policy 集，应用无法 `AddPolicy`。
- **内置工具不受动态工具 allowlist 约束**：`LiveLinkCapabilityProvider.Authorize` 只对 dynamic tools 应用 `LiveLinkToolExposurePolicy`；`read_scene_*`、`spawn_object` 等 legacy tools 不受 `AgentAllowList` 控制。
- **Context Access**：没有字段级 redaction、数据分类、tenant filter。
- **Conditional Permission**：无法表达“实验开始后才允许操作设备”。
- **Execution Budget**：没有 tool-call/token/wall-time/cost budget。
- **Human-in-the-loop**：没有审批 hook；`OnToolCall` 只是通知。
- **Traceability**：没有结构化 `InvocationRecord`（actor、decision、args、result、outcome、duration），只有 UnityEvent 和 Debug.Log。
- **Intervention**：`CancelTurn` 不能停止已经进入 tool 的 action。

**产品后果：**

对企业/教育/医疗客户，只有两个极端：

- 打开 `AllowSceneMutationTools`：Agent 可以改任何东西，不可审计、不可审批；
- 关闭：Agent 什么都不能做，应用没有意义。

“只能操作这个设备”“实验开始后才能调用”“删除前必须确认”“每个学生每天最多 50 次”这些应用语义，当前都无法表达。

**建议：**

- P1：`ICapabilityInterceptor.BeforeAsync(CapabilityRequest, AgentCallContext)` 返回 `Allow/Deny/RequireApproval`；`AfterAsync` 发 `InvocationRecord`。
- P1：`AgentCapabilityProfile` + `ContextAccessPolicy` + `ExecutionBudget`。
- P1：`IApprovalProvider`，默认超时拒绝；审批 UI 只需一个 `Func<...>`，不要做工作流引擎。
- P1：audit sink 可选；至少让 A2A task history 和 Unity event 能关联到同一条记录。
- 不做：policy DSL、可视化治理平台、通用 workflow engine。

---

### 3.8 Connectivity — 单机最强，跨设备被高估

**已有：**

- `CapabilityRuntime` 统一 discovery/invoke/policy/effect/timeout/Unknown/retry/cache。
- MCP 2025：Streamable HTTP、legacy SSE、initialize-first、session、202、Origin/body/header limits，官方 C# SDK loopback smoke。
- A2A v1.0：agent card、SendMessage、streaming、GetTask/CancelTask、task isolation、principal binding。
- WebSocket：Bearer、Origin、frame/size/connection/idle limits。
- `RemoteCapabilityProvider` + `HttpRemoteCapabilityConnection`：outcome-unknown、HTTPS、discovery cache/TTL。
- `AIIA.Core` engine-free，assembly 边界清晰，依赖锁/SBOM。

**缺失：**

- **Remote**：没有默认 `IRemoteCapabilityWireCodec` 实现（Runtime 只有接口）；没有 Gateway/device agent；README 示例里的 `gatewayCodec` 是未定义变量。
- **Remote 生命周期**：`RefreshAsync` 在 Runtime 没有调用点；TTL 到期后 `BindInvocation` 返回空，Runtime 报 `capability_not_found`，不是 `Unavailable` 或自动刷新。
- **A2A 可部署性**：agent card 永远是 `http://localhost:{port}/a2a`；没有 `PublicUrl`；单 bearer、无 TLS、task 只在内存。
- **Multi-device**：没有 device registry/presence/heartbeat/session；`deviceId` 完全由调用方字符串决定；本地 provider 固定 `"local"`；同名 capability 会互相遮蔽；工具列表只在 init 构建一次；设备加入必须重启 Agent。
- **Cross-platform**：Windows Mono 与 WebGL 只有窄 smoke；Android/Quest/iOS/visionOS/Windows IL2CPP 未 build+run；没有 XR input、mobile pause/resume、WebGL outbound adapter。
- **Packaging**：没有 Unity sample；`package.json` 没有 `samples` 字段；Python sample 仍用 3001/legacy SSE；没有 2.0 tag。

**产品后果：**

Connectivity 是真实资产，但它证明的是“单机/同进程 Agent 可以安全地调用 Unity 能力”，不是“跨设备 Agent 基础设施”。如果现在对外主打 remote/multi-device，开发者会先卡在“自己写 wire codec / Gateway / 设备注册”。

**建议：**

- P0/P1 不做新协议；冻结 Connectivity，把精力放回 Context/Event/Action。
- P1：给 remote 路径一个默认 JSON codec + 最小 reference Gateway（可先 loopback fixture）；修 TTL refresh/Unavailable。
- P1：给 A2A 加 `PublicUrl`，非 loopback 无 public URL 拒绝启动。
- P2：设备身份/命名空间/最小设备会话；先证明 2–3 台设备，不做 fleet 平台。
- 跨平台验证贯穿所有阶段：至少 Quest IL2CPP + 一次 agent turn 的 build+run，不是只跑 `livelink_echo`。

---

## 4. 跨维度根因

| 根因 | 代码证据 | 影响维度 | 最小修复 |
|---|---|---|---|
| Agent 契约是 chat request | `AgentContracts.cs:8-48` | Context / Interaction / Agency / Embodiment | `AgentRequest` v2：AgentId、Content、Context、ResponseSchema、RunId、Usage |
| Capability 是 unary action RPC | `CapabilityContracts.cs:92-125` | Perception / Action / Agency | 不重写；在旁边加 Context/Event/Action 层 |
| Policy 是 boolean gate | `CapabilityContracts.cs:237-242` | Governance / Embodiment | async interceptor + full request + entity + decision |
| Host 是全局 MonoBehaviour | `LiveLinkManager.cs`、`EmbeddedAgentRuntime.cs` | Embodiment / Governance / Session | `AgentHost` + explicit injection + per-agent profile |
| Event / Entity 不是一等公民 | `SceneEventTracker.cs`、`SceneStateContracts.cs` | Agency / Embodiment / Context | `ApplicationEvent` bus + `EntityRef` |
| Interaction 是 Editor-only | `Editor/Agent/EmbeddedAgentChatWindow.cs` | Interaction / DevEx | runtime chat sample + content parts |
| 产品叙事仍是 bridge | `package.json`、`README.md` | 全部 | 重写 positioning / metadata / samples |

**一句话：现有 capability runtime 应该保留为 Action substrate；不要把它继续当成 Perception/Context/Event 的万能抽象。**

---

## 5. 对 P0/P1 路线图的修正

### 5.1 先加一个 P0.0

| 阶段 | 时间 | 交付 | 退出标准 |
|---|---|---|---|
| **P0.0 Foundations** | 2–3 周 | Agent contract v2；`AgentHost`；`ICapabilityInterceptor`；`IChatClient` 注入；runtime chat sample | 两个 Agent 有不同 ID/session/tool profile；fake model 可在 CI 驱动 tool call |
| **P0.1 Context + Event** | 3–4 周 | `IContextProvider`；`ApplicationEvent` bus；`AgentTrigger`；Structured Output | Tutor-lite：事件 → context → 结构化反馈；1000 事件不产生 1000 次 LLM |
| **P0.2 Action + Approval** | 3–4 周 | `EntityRef`；instance action；`ActionHandle`；approval；audit | 两个 NPC 同名方法；10 秒导航可进度/取消；mutation 需审批 |
| **P1 Embodiment + Multi-agent** | 4–6 周 | Agent binding/scope；registry；session isolation；budget/trace | Teacher/Student/Robot 感知/动作/会话隔离 |
| **P2 Perception + Voice + XR** | 6–8 周 | camera/selection/gaze/hand/voice adapters；平台 gate | Quest build + 一次完整 agent turn |
| **P3 Multi-device** | 按需 | device session/presence/capability sharing | 2–3 台设备真实链路 |

时间为 2–3 人团队的粗略量级，不含生产加固。

### 5.2 原始 P0/P1 的真实前置

| 你的优先级 | 项目 | 真实前置 | 建议阶段 | 备注 |
|---|---|---|---|---|
| P0 | Application Context Provider | Agent contract + provider interface | P0.1 | 必须是 per-run 注入，不是 tool |
| P0 | Application Event & Agent Trigger | Event bus + run control + budget | P0.1 | `SceneEventTracker` 不够 |
| P0 | Instance-bound Action | EntityRef + instance discovery + policy request | P0.2 | registry 目前 static-only |
| P0 | Multimodal Agent Request | Content parts + media envelope | P0.0 契约；P0.1 image/selection；P2 voice | 建议拆分 |
| P0 | Structured Agent Output | Response schema + neutral result | P0.0/P0.1 | additive，成本低 |
| P1 | Agent Entity Binding & Scope | AgentId + binding + per-agent profile | P1 | 依赖 P0.0 |
| P1 | Action Lifecycle | ActionRuntime + handle | P0.2/P1 | 10 秒动作必须 |
| P1 | Session & User Isolation | AgentId + principal + session key | P1 | A2A 模式可复用 |
| P1 | Human Approval & Execution Policy | async interceptor | P0.2 | 必须先于自主 mutation |
| P1 | Camera / Gaze / Selection | Perception source + content parts | P2 | selection 先做，gaze 可选 |
| P2 | Voice Interaction | Audio content + STT/TTS adapter | P2 | 不自研模型 |
| P2 | Multi-device Capability Sharing | Device registry/session | P3 | 现在冻结 |
| P2 | Replay & Testing | Fake `IChatClient` | P0.0 | 应提前，不是 P2 |

### 5.3 两个 vertical slice

不要按“功能清单”推进，按两条端到端链路推进：

**Slice A — Agent 参与应用状态（定位证明）**

```
App Event → Trigger → Context Snapshot → Agent Run → Structured Decision → App renders feedback
```

验证：Tutor-lite。应用不再手动 `RunAsync`，Agent 能在正确时机、带着正确上下文、返回可消费的决策。

**Slice B — Agent 在应用世界中行动（Action 证明）**

```
User Intent → Plan → Human Approval → ActionHandle → Progress → Commit/Undo
```

验证：Scene Design Copilot。Agent 不是发一个不可查询的 RPC，而是执行一个可观察、可取消、可审批的动作。

两条 slice 共用 P0.0 契约；先做 A 还是 B，取决于你要验证的假设。

### 5.4 明确不要现在做

- 不要新增 MCP/A2A/WS 协议版本、Gateway、设备联邦。
- 不要重写 `CapabilityRuntime`、不要继续拆 assembly。
- 不要做通用 goal/workflow engine；先做 bounded trigger。
- 不要做 policy DSL / 可视化治理平台。
- 不要做完整 NPC 框架、RAG/vector memory、语音模型。
- 不要为每个传感器都做适配器；先 camera + selection。
- 不要继续扩 AOT 工具机器；先把 instance/lifecycle 的生成路径设计对。

---

## 6. 三个 Reference App 的可行性

| App | 今天能否“配置 + 少量代码”完成 | 主要缺口 | 粗略工作量 |
|---|---|---|---|
| AI Scene Designer | **Buildable with glue**，但不能满足完整 Structured Output + Approval | response schema、approval gate、pending action/undo、runtime UI、示例 prefab | 1–2 周 text-only；2–3 周含审批/语音 |
| Adaptive AI Tutor | **Not buildable as specified**；reactive tutor 可 glue | context provider、event bus、trigger、task state、proactive policy | 3–5 周 glue；6–8 周稳定 |
| Multi-agent Simulation | **Not buildable without new SDK features** | agent identity/scope、local registry/bus、per-agent perception/action、action lifecycle、human UI | 6–10 周，且大量一次性 glue |

### 6.1 建议的顺序：风险优先，而不是工作量优先

你的原计划是 Scene Designer → Tutor → Multi-agent。这个顺序“最快出 demo”，但会**验证错误的东西**：Scene Designer 主要复用现有的场景动作能力，容易给出“SDK 已经够用”的假阳性；Tutor 才验证“Agent 参与应用运行”这个新定位。

我建议：

1. **HelloAgent（2–3 天）**：空场景 + manager + config + agent + runtime chat prefab。验证安装/onboarding，不演示 AI。
2. **Tutor-lite（3–4 周）**：2D/UI 课程即可，不依赖 3D 视觉。验证 Context + Event + Trigger + Structured Output。这是定位证明。
3. **Scene Design Copilot（2–3 周）**：plan → approve → apply，验证 Instance Action + Approval + Action Lifecycle。这是 Action 证明。
4. **Multi-agent Simulation（6–8 周）**：在 Agent scope/identity/registry 之后做。这是平台证明。

如果必须优先出可录屏 demo，可以先把 Scene Designer 做成 2–3 天的 micro-spike；但不要把它的成功当成定位验证。

### 6.2 参考应用的退出标准

建议在开始前写死：

- **集成代码量**：每个 App 的 AI 集成代码 < 500 行（不含业务逻辑/UI）。
- **零自定义基础设施**：不自己写 context 管道、事件总线、action 状态机、审批队列。
- **场景覆盖**：Tutor 至少 5 个学习场景；Scene Designer 至少 5 类编辑动作；Multi-agent 至少 3 个角色。
- **确定性测试**：fake model + scripted transcript，CI 可重放。
- **性能**：事件到首次反馈 < 2s（不含模型延迟）；场景动作进度更新 < 200ms；无事件风暴导致的重入/堆积。
- **安全**：所有 mutation 可审批/可审计；Agent 不能越过绑定 scope。

---

## 7. 规划本身还缺什么

除了“仓库 vs 规划”的差距，规划本身还有 6 个需要补的点：

1. **Memory 不是一等维度。** 规划只在 Embodiment 的 Agent 定义里提了“Session / Memory”。但 working memory、episodic memory、semantic memory、per-user/per-agent 隔离、summarization/retrieval、save/load 都没有需求。当前只有 flat JSON chat history（200 条），没有检索/摘要/状态快照。对 Tutor 和长期伴侣 Agent，这是核心。
2. **确定性测试被放到 P2 太晚。** 没有 fake `IChatClient` / scripted transcript，就无法在 CI 验证 context、trigger、approval、structured output。当前 `EmbeddedAgentRuntime` 硬编码 `OpenAIClient`，agent turn 完全不可确定性测试。应把 Replay & Testing 提到 P0.0。
3. **Context 安全没有定义。** 应用 context 包含用户名、对象名、业务状态，可能是不可信输入。规划有 Context Access，但没有 trust boundary、prompt injection、PII redaction、retention、consent。对教育/企业，这是 blocker。
4. **Cross-platform 的定义不清。** 是指 Unity 的 PC/Mobile/XR/Web，还是跨引擎？当前 Agent runtime 是 Unity-bound，Core 只是 engine-free contracts。若对外说“cross-platform SDK”，必须明确边界；否则会被理解为 Unreal/Godot 也能用。
5. **Multi-agent 协调语义缺失。** Embodiment 讲绑定，但没讲 Agent 之间怎么通信：shared blackboard、message bus、turn-taking、arbitration、shared memory。Multi-agent Reference App 一定会撞上这个问题。要么 SDK 提供最小 blackboard/bus，要么明确“SDK 只提供 registry + transport，协调由应用定义”。
6. **Authoring UX 没有产品化。** “配置 + 少量业务代码”需要回答：Agent 怎么定义？ScriptableObject？Prefab？代码 builder？Trigger 怎么配？Context provider 怎么注册？当前 config 是静态 asset，字段 private/get-only，运行时不能按用户/角色改 persona。Authoring 是 SDK 产品的一部分，不是实现细节。

另外两个次要但重要：

7. **API 版本与迁移**：Agent Contract v2 如何与 2.0 的 `RunAsync(string)` / `AgentResponse` / dynamic tools 共存？需要兼容策略和 deprecation 计划。
8. **成功指标**：三个 Reference App 需要量化退出标准，否则“能构建”是主观判断。

---

## 8. 需要立即修正的文档/元数据

| 文件 | 问题 | 建议 |
|---|---|---|
| `package.json` | `displayName="Unity LiveLink"`、keywords 是 websocket/bridge/networking/python；没有 `samples` 数组 | 改为 AIIA 品牌；description 改成“build agent-enabled games/XR/training apps”；keywords 加 ai-agents/game-ai/xr/simulation/education；加 samples |
| `README.md` | 开头是“capability-driven AI runtime”；Quick start 从 scene bridge 开始；没有 use cases | 前置“What you can build”；10 分钟 Hello Agent；协议/安全/迁移下沉 Advanced |
| `Samples~/PythonClient` | 仍用 3001/legacy SSE；有 `__pycache__`；不能 UPM 导入 | 更新到 8081/Streamable HTTP，删缓存，或标记 legacy fixture |
| `mcp-config.example.json` | `http-sse`、metadata `1.1.0` 过时 | 更新或删除 |
| `Documentation~/architecture.md` | 自称“portable capability and agent runtime with a Unity SDK” | 改成“application SDK；capability/agent runtime 是 substrate” |
| `Documentation~/embedded-agent.md` | 缺 Tutor/perception/entity agent 模式；session isolation 表述需核对 | 增加应用模式；明确 session id ≠ identity |
| `Editor/Agent/EmbeddedAgentChatWindow.cs` | Editor-only，但被当作 interaction surface | 明确“调试工具”；补 runtime chat prefab |
| 1.x Roadmap 的视觉/事件条目 | 2.0 重写时删除，导致方向断层 | 如果视觉/事件是新方向，重新写成 explicit roadmap；不要暗示“已有计划” |

**具体文档漂移：**

- `embedded-agent.md` 声称 `RunStreamingAsync` 触发 `OnResponseDelta/OnToolResult`，代码只在 `StartTurn` 触发。
- `architecture.md` 声称 explicit session 隔离 external A2A/web callers；`/chat/api` 实际只进 default session。
- `README` 的 `aiia://desktop-01/camera/capture` 容易被误读为已实现；应标注“URI 示例，不是 capability”。
- `capability-runtime.md` 的 remote TTL 描述与 `RemoteCapabilityProvider` 实际行为不完全一致。

---

## 9. 最终建议

**保留：**

- `CapabilityRuntime` 作为 Action substrate。
- effect/Unknown/trusted context 的安全设计。
- MCP/A2A/WS 的协议实现与安全边界。
- `AIIA.Core` 的 engine-free 边界。
- 主线程 scheduler、scene revision/incarnation。

**新增（按顺序）：**

1. Agent Contract v2 + AgentHost + async interceptor + fake `IChatClient`。
2. Context Provider + per-run assembly。
3. Application Event Bus + Trigger + bounded run control。
4. Structured Output。
5. EntityRef + Instance Action + Action Lifecycle + Approval。
6. Agent Binding/Scope + per-agent profile + session isolation。
7. Perception adapters（camera/selection/gaze/hand）+ Voice。
8. Multi-device（最后）。

**停止：**

- 继续扩协议、Gateway、AOT 工具机器、assembly 拆分。
- 把 capability 当成所有问题的答案。
- 用 Editor chat window 代表 interaction。
- 用“多个 EmbeddedAgentRuntime”代表 multi-agent。

**一句话产品判断：**

> AIIA 现在最需要的不是更多“让 Agent 访问 Unity”的能力，而是让应用能够**声明自己的世界、事件、角色和动作**，并让 Agent 在这些声明之内参与运行。  
> 这正是 `Context`、`Event`、`Entity`、`Action` 四个契约要解决的问题。

---

## 附录 A：关键证据索引

| 主题 | 文件 |
|---|---|
| Agent 契约 | `Runtime/Core/Agent/AgentContracts.cs:8-48` |
| Capability 契约 / policy | `Runtime/Core/Capabilities/CapabilityContracts.cs:36-52,58-80,92-125,237-269` |
| Capability runtime | `Runtime/Core/Capabilities/CapabilityRuntime.cs:29-58,97-207` |
| Embedded agent | `Runtime/Agent/EmbeddedAgentRuntime.cs:515-611,636-760,1127-1172,1491-1655,1852-1888` |
| Agent 配置 | `Runtime/Agent/AgentRuntimeConfig.cs:45-105` |
| Dynamic tools | `Runtime/Scripts/Tools/LiveLinkToolContracts.cs:23-44,147,159-307` |
| Tool registry/invoker | `Runtime/Scripts/Tools/LiveLinkToolRegistry.cs:324,420-426`；`LiveLinkToolInvoker.cs:161-230` |
| Scene scanner | `Runtime/Scripts/SceneScanner.cs:243-342,437-454` |
| Scene events | `Runtime/Scripts/SceneEventTracker.cs:14,84-319,390-408` |
| View context | `Runtime/Scripts/LiveLinkManager.cs:1226-1333` |
| Selection | `Runtime/Scripts/MCPResourceProvider.cs:642-676` |
| Chat window | `Editor/Agent/EmbeddedAgentChatWindow.cs` |
| Package metadata | `package.json` |
| Samples | `Samples~/PythonClient/*` |
| Validation | `Documentation~/validation.md` |
| Architecture | `Documentation~/architecture.md` |

## 附录 B：审计分工

| 线程 | 覆盖 |
|---|---|
| 1 | Perception + Context |
| 2 | Action + Agency |
| 3 | Interaction + Structured Output |
| 4 | Embodiment + Governance |
| 5 | Connectivity + Cross-platform + Packaging |
| 6 | Reference Apps + Samples + DevEx |
| 7 | Core Architecture Readiness / Extensibility |

7 路均为只读代码审计；本文由主线程交叉核对后综合。
