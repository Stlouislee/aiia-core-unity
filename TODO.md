# AIIA 架构重构执行清单

> 产品路线图：Agentic Application SDK 的实现 backlog 见 [`PRODUCT_TODO.md`](PRODUCT_TODO.md)，总 tracker 为 [#101](https://github.com/Stlouislee/aiia-core-unity/issues/101)。本文件保留为架构/生产整改基线。

> 目标：在保留 Unity、C#、Microsoft Agent Framework、MCP、A2A、WebSocket 和现有 Inspector/API 兼容性的前提下，把系统从协议驱动的 LiveLink 桥逐步重构为能力驱动的 Agent Runtime。
>
> 完成标记仅表示代码与可在当前环境执行的验证已完成，不表示已经通过 Unity Player、IL2CPP 或真机验证。

## Phase 0 — 基线与兼容约束

- [x] 检查当前工作树；保留已有未提交修改，不执行破坏性重置。
- [x] 记录现有测试基线（A2A 124 项通过）。
- [x] 新增契约、迁移边界、安全默认值和平台验证说明。

## Phase 1 — Capability Core 与本地解耦（最高优先级）

- [x] 新建不依赖 `UnityEngine` 的 `AIIA.Core` Assembly。
- [x] 定义 `CapabilityDescriptor`、`CapabilityRequest`、`CapabilityResult`、`ExecutionAffinity`、`CapabilityEffect`。
- [x] 定义 `ICapabilityProvider`、注册/解析、统一执行策略、调用上下文和设备寻址契约。
- [x] 实现支持 local/remote provider 的 `CapabilityRuntime`，统一发现、权限校验、超时、取消和异常结果。
- [x] 将现有 Unity 工具适配为进程内 Capability Provider；动态工具与内置工具走同一执行入口。
- [x] MCP tools/list 与 tools/call 适配到 Capability Runtime。
- [x] WebSocket MCP 传输复用同一 Capability Runtime。
- [x] 新增 Microsoft Agent Framework In-Process AITool Adapter。
- [x] Embedded Agent 默认直接调用本地 Capability Runtime，不启动、不等待、不健康检查 localhost MCP。
- [x] 保留显式 localhost MCP 兼容模式，以及外部 MCP Server 支持。
- [x] 核心单元测试覆盖发现、调用、本地/远程路由、权限、取消、错误和冲突（77 项通过）。
- [x] 将内置命令、资源读取、动态工具与可选 glTF 的执行迁移出旧 MCP handler，Capability 输出不再依赖 MCP envelope；旧 tool schema/prompt/resource 协议定义留在兼容适配层。

## Phase 2 — Unity Runtime 与 Scheduler

- [x] 定义引擎无关的 `IExecutionScheduler` 与直接实现。
- [x] Unity Scheduler 支持有界队列、协作取消、关闭时完成等待者、时间预算和每帧数量上限。
- [x] 动态工具调用接入 Scheduler cancellation token，保留 async 工具的主线程上下文。
- [x] 修复 `_queued` 竞态，避免队列静默休眠。
- [x] 保留 `MainThreadDispatcher` 现有静态 API 作为兼容门面。
- [x] 建立 Scene Capability 服务边界（`scene.read` / `scene.delta`，无 MCP envelope），避免新协议复制场景业务逻辑。
- [x] Delta 检测覆盖 scale、name、parent、active 等可观察状态。
- [x] 增加 Device/Scene/Entity 身份和单调 Scene Revision 的基础契约与变更流。
- [x] 支持 after-revision delta 与 snapshot recovery 的基础 API；不宣称完整 Event Sourcing。

## Phase 3 — Agent、平台与 AOT 隔离

- [x] 定义 AIIA 自有 `IAgentRuntime`、`AgentRequest`、`AgentResult`、`AgentEvent`。
- [x] Microsoft Agent Framework 作为适配实现；现有 `RunAsync(string)` 保留。
- [x] 为显式 `SessionId` 提供会话隔离和独立并发控制，A2A 请求不隐式共享本地 UI 会话。
- [x] 定义 Platform Services 抽象（Scheduler、Connections、Storage、Credentials、Capabilities）。
- [x] 提供默认桌面/移动与 WebGL 能力描述；WebGL 不创建原生监听 Server。
- [x] 凭据提供者优先级明确，新增不序列化生产密钥的 Environment Credential Provider。
- [x] 动态工具描述支持 generated direct invoker；Reflection 仅作为受控 fallback。
- [x] Editor 构建时代码生成入口生成直接调用注册表，并报告无法安全生成的方法。
- [x] Unity/import/codegen 验证脚本与文档；Unity 6000.2 import 与生成代码编译通过，AOT/真机项目保持未验证状态。

## Phase 4 — Connectivity 与跨设备基础

- [x] 实现 `aiia://{device}/{capability}` 地址解析和 local/remote provider 路由。
- [x] 定义 Outbound Connection、设备身份与 Capability Discovery 契约。
- [x] 提供可选 Remote Capability Provider，不强制 Gateway、不引入微服务依赖。
- [x] Server binding 默认 loopback；LAN/Any 必须显式启用。
- [x] 统一 MCP、WebSocket、In-Process 的身份与 Capability 执行策略，不信任客户端自报身份。
- [x] 检查并限制 WebSocket/MCP payload；统一 capability timeout、cancellation、scheduler shutdown。

## Phase 5 — 验证、文档与收尾

- [x] .NET Core/Agent Contracts 单元测试（77 项通过）。
- [x] 现有 A2A 回归与 AITool 测试（134 项通过，包含 context/cancellation/adapter）。
- [x] Protocol integration/smoke tests（Unity Editor 自定义 smoke 31 项通过，含真实 HTTP MCP 与最终审查回归；官方 EditMode Test Runner 31/31 通过）。
- [x] CI 同时运行 Core 与 A2A 测试，并提供 Unity 构建矩阵骨架。
- [x] 更新 README、架构文档、迁移说明和 CHANGELOG。
- [x] 最终审查 public API、asmdef 依赖、安全默认值与未提交用户修改；四项同步/lifecycle 阻断问题已修复并回归。
- [x] 明确列出未执行的 Unity Player、Android/Quest、iOS、WebGL、visionOS 项（见 `Documentation~/validation.md`，不声称支持已验证）。

## Phase 6 — 生产整改与互操作（详见 `PRODUCTION_PLAN.md`）

### 6.1 身份与授权

- [x] Legacy WebSocket 命令映射到 Capability Runtime，保留 wire 兼容且不再绕过 policy。
- [x] 外部 mutation/external side effects 默认拒绝，并提供宿主显式授权配置。
- [x] WS 增加 token/Origin 安全校验；非 loopback 监听不能无认证启用。
- [x] A2A principal/context/task 与 session/history/tool permissions 绑定，跨主体访问拒绝。
- [x] 增加伪造身份、跨主体历史、Legacy WS/MCP、兼容 MCP 构造路径及 A2A→LocalMcp 授权回归。

### 6.2 协议与资源弹性

- [x] 落地 A2A v1.0 JSON-RPC 方法名、Agent Card、版本、SSE 形态与重试边界。
- [x] MCP initialize-first、202、version validation、Origin403、错误码/listChanged 修复。
- [x] raw HTTP read/write/idle deadline、body bounds 与统一生命周期补齐。
- [x] WS frame、连接数、idle 与写超时有界处理；慢消费者受写超时约束。
- [ ] 按命令速率限制尚未实现；当前作为部署限制，由代理或后续版本补充。
- [x] 官方 MCP C# SDK 的 Streamable HTTP 初始化/工具授权 smoke，及官方 A2A Python SDK Agent Card、消息、SSE、GetTask/CancelTask smoke。

### 6.3 确定性 Runtime 缺陷

- [x] AIFunction失败 + 有效输出始终包含错误语义并增加回归。
- [x] Async scheduler全面Dispose、SubsystemRegistration静态重置、MaxRunning、运行超时和过期队列拒绝。
- [x] EditMode 删除命令改用 `DestroyImmediate`（播放模式仍用 `Destroy`），修复官方 EditMode 套件中的 Unity 日志错误。
- [x] timeout outcome-unknown、幂等key/禁止非幂等自动重试写入契约。

### 6.4 Scene 恢复

- [x] scene incarnation/identity生命周期与 committed revision。
- [x] 有序逐条changes wire、legacy兼容、snapshot/delta join与重放去重。
- [x] 删除重建、同逻辑 ID 的场景替换、gap/overflow 和旧 incarnation 恢复回归。

### 6.5 Remote/缓存/设备边界

- [x] discovery generation/TTL、按主体及连接隔离的 provider resolver；Runtime 对授权的连接绑定调用。
- [x] 可注入HTTP JSON RemoteConnection基于契约对接Gateway，不把抽象当浏览器实现。
- [x] 非幂等不可盲重试、显式重试策略与带IdempotencyKey的只读短期LRU/TTL result cache及隔离测试。

### 6.6 Unity/AOT/打包

- [x] 下一版本明确为2.0.0并收紧Unity支持声明为由证据覆盖的版本。
- [x] Generator ABI/目标/defines/hash/manifest；构建目标必须与 Editor 编译目标一致，WebGL IL2CPP 遇到缺失 direct invoker 的 `ref` 工具时已实测构建拒绝。
- [x] generated 注册确定性、生成文件原子替换和 emitter/Roslyn 差分测试。
- [ ] 增加生成注册的跨域卸载/reset 验证，以及 IL2CPP Player 内完整参数/取消差分验证。
- [x] 依赖锁、生产同版测试与 SBOM；确认 Unity 的 `netstandard2.1` 资产和已知低版本引用计数为 0。
- [x] 41 个 DLL 的 NuGet 来源字节核对；修复 `Microsoft.Bcl.Memory` 的 CVE-2026-26127，重扫当期 NuGet advisory 无匹配。
- [ ] 完成再分发许可及随包 notices 的发布审查。

### 6.7 验证与发布

- [x] .NET 四套回归通过（Emitter 5 + Core 139 + A2A 153 + Security 21 = 318）。
- [x] Unity 6000.2.14f1 消费工程导入、生成和自定义 Editor smoke（31 项）通过。
- [x] 官方 Unity EditMode Test Runner 生成非零且零失败的 XML（31/31 通过，0 失败；`aiia-unity-validation/editmode-results.xml`）。
- [x] Windows Mono Player构建与runtime smoke已实际通过（启动、真实`livelink_echo`调用、正常退出）；IL2CPP仍列为外部阻断。
- [x] README、architecture、migration、validation、CHANGELOG、version 与支持矩阵同步。
- [x] WebGL IL2CPP 构建与 Chrome 的生成工具 smoke 通过。
- [ ] 完成桌面/移动/XR IL2CPP 真机验收、WebGL/Gateway 远程路径及目标负载 soak。现有短时本地基线见验证报告。

### 6.8 终审

- [x] 落实终审发现的授权、缓存、HTTP outcome、spawn、队列 reset 和 legacy SSE 阻断，并加回归。
- [x] 在 [生产计划](PRODUCTION_PLAN.md#发布准入) 定义逐项发布门槛。
- [ ] 所有发布门禁通过后签收生产版本。
