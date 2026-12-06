# AIIA 生产级与 SOTA 目标实施计划

本计划针对 `reports/AIIA 架构行业评估.md` 的整改项。`SOTA` 在这里不是功能数量或某个框架复制品，而是：协议可互操作、权限不可绕过、状态恢复可证明、构建失败关闭、依赖可追踪、目标平台有实测证据。产品代码完成不等于发布认证；必需的 Unity/独立 SDK/真实设备验证会从检查清单中单独保留。

## 验收口径

- **P0：安全/正确性/协议/发布底线。** 默认拒绝、无静默副作用、无虚假兼容声明、构建 fail-closed。
- **P1：生产弹性。** 有界资源、可恢复会话、独立 peer 协议互操作、性能/负载证据。
- **P2：需求驱动的先进性。** 长结果 streaming、设备发现与重连恢复、可选扩展，不把事件溯源或多主场景强加给所有用户。
- 每项必须给出：当前问题、目标契约、迁移策略、实施文件、测试证据、发布门槛。
- 对外公开行为变更按 2.0 处理。旧 Unity 2020.3 声明必须撤回或换成实测支持矩阵，不能以 Unity 6000 Editor 验证反推 Player。

## Phase A — 身份、授权与 Agent 边界（P0）

### A1 所有入口统一 Capability 执行

- 问题：非 MCP `CommandPacket` 绕过 Capability Policy。
- 契约：legacy packet ID 只作兼容映射，最终执行必须形成带 external principal 的 `CapabilityRequest`。
- 迁移：保留 packet/request/response JSON 形状；非 mutating 命令默认工作时也不经 MCP 网络。
- 文件：`LiveLinkManager.cs`、`LiveLinkMcpProtocolAdapter.cs`、`LiveLinkServer.cs`。
- 验收：旧 WS read-only 调用可用；伪造身份/未授权 mutation 被拒；旧 ping/scene dump 形状保留。

### A2 默认拒绝外部副作用与明确认证

- 问题：外部 built-in mutation 固定放行，WS无认证/Origin约束。
- 契约：外部 Origin 默认 mutation=false、external effects=false；WS 非 loopback 必须校验 Bearer，A2A 非 loopback 必须认证，原生 MCP 仅 bind loopback。跨机器 MCP 由独立部署的认证/TLS Gateway 接入。
- 迁移：Inspector增加显式授权开关与运行时 credential provider，禁止生产密钥进资产。single-user loopback 可作为明确开发/单信任域配置，不把 loopback 当认证。
- 文件：Manager、MCP/WS servers、`AgentRuntimeConfig`、平台凭据。
- 验收：no token、forged Origin、forged consumer、remote-without-auth 全拒绝；授权只按 host/principal/effect放行。

### A3 A2A principal、会话与工具权限绑定

- 问题：contextId由客户端控制，直接进入本地 Agent 的 full-trust工具和历史。
- 契约：`PrincipalId + ContextId` 限定会话；多租户认证器负责返回包含 tenant 命名空间的全局唯一 `PrincipalId`。A2A 不继承本地 UI 权限，`LocalMcp` 按请求携带进程内可信 turn 上下文；未分类下游工具按潜在副作用拒绝。context/task 错配拒绝。
- 迁移：默认既有单 bearer service identity；保留注入 authenticator 的边界，避免伪称完整 OIDC。每个 session 定义 agent/tool context。
- 文件：`A2AHostServer`、`A2AHostConfig`、`A2ATypes`、`EmbeddedAgentRuntime`、history provider。
- 验收：跨 principal context 读取/改写拒绝；每人独立锁和历史，外部命令不继承UI mutation。

## Phase B — 官方协议互操作（P0/P1）

### B1 A2A v1.0

- `GetTask`、`CancelTask` 方法名；正确 JSONRPC transport/card selection；请求/响应 `A2A-Version`。
- message-only 与 Task streaming 形态分离，不伪装增量 token stream；taskId/server-generated Task 生命周期明确。
- SSE断线重试不得盲目重放副作用；增加 message/result去重界限。
- 文件：`Runtime/Agent/A2A/*` 与 `Tests~/A2A.Tests`。
- 验收：保留原 124+回归；新增针对任务/流式/版本的wire合同；不把自建互认等同独立 SDK 互认。

### B2 MCP 2025兼容与版本化入口

- initialize-first、notification 202 Accepted、protocol-version header校验、非法浏览器Origin 403、unknown tool -32602、诚实listChanged。
- 2026 transport变化放到显式版本/adapter，不删除现有2025兼容。
- raw HTTP有 body上限与read/write/idle deadline；同步facade不在失败后执行副作用。
- 验收：合法2025 client可用，版本错误/Origin/未初始化请求按合同拒绝；独立 MCP SDK smoke独立验收。

### B3 WebSocket 与资源弹性

- 认证握手、合法frame、大小上限、frame fragmentation控制、idle/rate/connection caps。
- 当前实现：frame、大小、idle、连接数和写超时有界；按命令速率限制未实现，部署需由代理或后续版本补充。
- non-MCP命令进入Capability Runtime；传输不可用时快速失败，不无限挂起。
- 验收：oversize/unauth/origin/idle/慢客户端有明确结果，不造成无限分配或后台任務泄漏。

## Phase C — Runtime、同步与恢复契约（P0/P1）

### C1 正确性和调度资源边界

- AIFunction失败 + 有效OutputJson必含错误语义；超时区分 cancelled/failed/outcome-unknown。
- Async normal/exception finally释放全部资源；`SubsystemRegistration`重置静态状态；MaxRunning限运行中任务。
- soft time budget文档保持真实：长操作需协作分片，不能强杀任意delegate。
- 验收：对应 defect 回归，running overflow、dispose/destroy、no-domain-reload与迟到完成有确定结果。

### C2 Scene incarnation与有序恢复

- `(device_id, logical_scene_id, scene_incarnation_id, revision)` 作为状态命名空间。
- 新scene/session/reload使用新incarnation；对象ID区分持久化与incarnation-local。
- wire携带逐条 ordered changes `{revision, entity_id, operation, data}`，不再把remove/change交错关系丢失；保留兼容 objects/removed fields。
- snapshot/delta join：snapshot revision S之后的变更按序应用，小于等于S去重，incarnation不符/历史淘汰回到snapshot。
- mutation回传 committed revision；命令幂等键与不可重放 outcome-unknown 分开。
- 兼容 `spawn_object` 的显式 UUID；重复 ID 在实例化前拒绝，实例化后异常清理对象并报告未知结果，避免保证 Unity 生命周期回调已回滚。
- 验收：reload、同 scene 名重开、update→delete→recreate、乱序/重复/gap/慢客户端均可恢复。

### C3 Remote Provider 与 Gateway 边界

- Core增加版本/发现generation/staleness、可注入 resolver/credential/retry策略，设备连接session fence旧连接。
- 提供实际可注入 HTTP JSON remote connection和协议契约；不把 `CanConnect` 当浏览器实现。WebGL browser adapter只作为明确目标fixture。
- Gateway仍是可选组件，负责认证/路由/liveness/resume；device保持单写者Scene authority。
- 非幂等capability不得自动重试；只读请求可注入 bounded retry/circuit breaker，旧discovery响应不能覆盖新发现。
- resolver 快照按连接实例和可信主体隔离；Runtime 授权与调用绑定同一连接，过期快照只供展示。HTTP 转发关联 ID/幂等键；发送后观察不到最终结果时返回 `Unknown`，不自动补发写操作。
- 验收：双provider/resolver、过期response、断线/重复response、旧连接迟到消息不造成错误提交。

## Phase D — Unity/AOT、包与依赖（P0/P1）

### D1 Version 与支持矩阵

- 下一架构版本改为 2.0.0；公开 MAJOR behavior changes与neutral API版本策略。
- 移除不可信的 Unity2020.3兼容承诺，把最低版本提高到有实际构建测试的版本（当前最低候选6000.2）；未实际覆盖平台一律标为未验证。
- 验收：package/changelog/README/support matrix一致，不偷换 API target与Player support。

### D2 AOT Fail-closed

- 构建清单包含 generator ABI、Unity/target/backend/defines、输入输出hash、tools/skipped reasons。
- Generation exception、ABI mismatch、发现工具丢失、expected count不完整在 IL2CPP build fail；不可再打印整体成功。
- atomic write、模块owner/确定性排序、registration unload/reset；shared discovery metadata减少漂移。
- 验收：人为失败/过期/缺失registration导致build失败；generated-vs-reflection差分覆盖 nested DTO、nullable、enum、collection/default、async/cancel。

### D3 依赖闭合与SBOM

- 重建并锁定 MAF与扩展依赖的实际TFM/version/hash/license；测试尽量直接引用生产同版DLL，不以MEAI 9.x代替10.x。
- 生成 `DependencyLock`/SBOM与dependency report，第三方license/provenance单独审计，不混同版本差异与已知漏洞。
- 验收： clean restore、锁文件受控变更、实际二进制加载与测试一致；不再有无记录版本漂移。

## Phase E — 验证与生产门槛（全阶段）

- .NET portable + A2A + protocol contract tests强制 PR 运行。
- Unity consumer import、官方 EditMode/PlayMode使用新结果目录；运行前清旧XML，缺XML/0 tests/license failure为红色INFRA_FAILURE。
- 发布候选加Windows Player，随后Android/Quest/iOS IL2CPP跟WebGL Browser matrix（只有机器/SDK存在时运行并上传精确日志；不可用平台不宣称通过）。
- 性能基线：固定硬件、固定scene/tool workload，记录frame time、p50/p95/p99、queue age、GC、大场景分片、1000+/长时间任务、并发会话和慢消费者。
- 外部互操作：至少一个独立 MCP SDK和一个独立A2A参考peer；自建wire tests只算自洽性。
- 文档：新的恢复/版本/身份/超时/重试/API契约与support matrix同步CHANGELOG。

## 实施顺序

1. 确定性小型漏洞、协议正确性、统一入口与版本底线。
2. 同步身份/恢复、AOT fail-closed、资源弹性、依赖/SBOM。
3. 真实CI、Player/SDK/性能/独立peer互操作证据。
4. 可证明的稳定内核成熟后，再按真实规模添加 streaming/watch/更复杂设备编排。

## 发布准入

以 [`Documentation~/validation.md`](Documentation~/validation.md) 的证据为准。每个发布候选保留对应提交、运行环境、原始日志和通过结果。以下门禁独立验收：

| 门禁 | 通过条件 |
|---|---|
| 核心、协议、安全和依赖 | 四个 .NET 项目均执行非零测试且无失败；locked restore 与 DLL/SBOM 校验通过；依赖来源、许可与漏洞分别完成审计。 |
| Unity 与 AOT | 最低声明 Unity 版本导入成功，官方 Test Runner 产出非零且无失败的 XML；Player 日志与退出码一致；至少在一个 IL2CPP 目标跑通生成调用，并确认缺失/变更生成产物时构建拒绝。 |
| 协议互操作 | MCP 官方 SDK 覆盖 `initialize`、list/call 和拒绝场景；A2A 独立 peer 验证 Agent Card、版本、任务生命周期及取消；实际 Gateway 验证凭据路由、断线与超时。 |
| 发布平台 | 每个广告或支持矩阵中承诺的平台都要有该后端的构建、运行、恢复与关停证据。 |
| 生产负载 | 固定硬件、代表场景和流量跑空载、峰值、慢消费者与长时 soak。记录帧时、队列深度、内存、GC、p50/p95/p99 和错误率； 资源不得持续增长或突破配置上限，丢失 delta 必须可检测并恢复。帧时与延迟预算由目标场景和设备确定后作为上线硬门槛。 |
