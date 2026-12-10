# AIIA 的 MCP / A2A / Loopback Security 与行业规范核查（2026-12-06）

## 证据边界：supported code、design-only 与 unknown 如何划分

### Takeaway

本报告把 **supported code** 限定为当前工作树中可以直接读到的实现，不等同于“安全通过”或“已在设备验证”；把文档、注释中的未来方案归为 **design-only**；把真实部署配置、SDK 内部行为、Unity 真机及第三方客户端互操作归为 **unknown**。结论是：代码已有若干有效加固，但仍有明确协议错误与可利用的权限绕过路径，不能以 .NET 测试通过替代规范和安全审查。[当前适配器组合根](../../Runtime/Scripts/LiveLinkManager.cs#L348-L375)；[A2A 测试把错误方法名作为预期值](../../Tests~/A2A.Tests/A2AClientTests.cs#L330-L364)

### Cited Findings

- **SUPPORTED CODE（仅表示实现存在）**：`LiveLinkManager` 实际创建一个 `CapabilityRuntime`，再分别创建 HTTP MCP 与 WebSocket MCP adapter；runtime 同时安装默认 effect policy 和动态工具 policy。[`LiveLinkManager.cs:348-375`](../../Runtime/Scripts/LiveLinkManager.cs#L348-L375)；[`CapabilityRuntime.cs:26-37`](../../Runtime/Core/Capabilities/CapabilityRuntime.cs#L26-L37)
- **SUPPORTED CODE**：当前源码审查覆盖 `MCPHttpServer`、`LiveLinkServer`、`LiveLinkMcpProtocolAdapter`、capability contracts/runtime、全部 `Runtime/Agent/A2A` 主要类型、agent transport factory/config，以及相关 docs、example config 和测试。[MCP 服务端文件](../../Runtime/Scripts/Network/MCPHttpServer.cs)；[A2A 客户端文件](../../Runtime/Agent/A2A/A2AClient.cs)；[相关配置](../../Runtime/Agent/AgentRuntimeConfig.cs)
- **DESIGN-ONLY**：`Documentation~/capability-runtime.md` 明说 browser/gateway implementation 和进一步拆分仍是 future work；`Documentation~/websocket-api.md` 中 token middleware、framer、ping/pong、rate limit 等属于重构建议及示例代码，不是现有实现。[Capability migration status](../../Documentation~/capability-runtime.md#L57-L59)；[WebSocket refactoring suggestions](../../Documentation~/websocket-api.md#L1398-L1519)
- **DESIGN-ONLY**：`A2AHostServer` 注释将 `GET /a2a/stream` 标成 future，实际路由没有该端点；流式行为实际由 `POST /a2a` 的 `SendStreamingMessage` 处理。[端点注释](../../Runtime/Agent/A2A/A2AHostServer.cs#L16-L25)；[实际路由](../../Runtime/Agent/A2A/A2AHostServer.cs#L297-L329)
- **测试证据的边界**：`GetTaskAsync_SendsCorrectPayload` 和 `CancelTaskAsync_SendsCorrectPayload` 分别断言 `tasks/get`、`tasks/cancel`；这能证明测试与当前实现一致，但官方 A2A v1.0 JSON-RPC 名称是 `GetTask` 和 `CancelTask`，所以这些测试并不证明行业互操作。[测试断言 1](../../Tests~/A2A.Tests/A2AClientTests.cs#L351-L364)；[测试断言 2](../../Tests~/A2A.Tests/A2AClientTests.cs#L447-L481)；[A2A v1.0 §9.4.3](https://a2a-protocol.org/v1.0.0/specification/#943-gettask)；[A2A v1.0 §9.4.5](https://a2a-protocol.org/v1.0.0/specification/#945-canceltask)

### Inferences

- **最高优先级的 supported-code 问题**不是“计划未做”，而是现有默认 WebSocket 能够不经过统一 policy 执行命令、MCP 外部上下文无条件允许 mutation、A2A 协议方法/binding/version 错误，以及 HTTP 读超时和 A2A body 限制缺失。[WebSocket 调用链](../../Runtime/Scripts/LiveLinkManager.cs#L586-L696)；[MCP 上下文](../../Runtime/Scripts/Capabilities/LiveLinkMcpProtocolAdapter.cs#L173-L187)；[A2A 请求解析](../../Runtime/Agent/A2A/A2AHostServer.cs#L626-L677)
- 文档中的“同一 policy pipeline”只能用于已经进入 `CapabilityRuntime` 的调用，不能外推为所有网络入口、所有外部 MCP server 或所有 A2A delegation 都受控。[文档中的实际范围](../../Documentation~/capability-runtime.md#L33-L37)；[绕过 runtime 的现存路径](../../Runtime/Scripts/LiveLinkManager.cs#L614-L696)

### Gaps

- **UNKNOWN / 未验证**：本轮没有执行 Unity Editor、IL2CPP、移动/XR 真机、浏览器恶意站点 PoC、官方第三方 MCP/A2A SDK 互操作或压力测试；静态代码路径可以确认，但不能据此声明所有运行时 exploit 条件、性能和平台行为完全相同。A2A 测试也只是 mock/自实现 server 的测试结构，而非独立参考实现认证。[A2A mock 测试](../../Tests~/A2A.Tests/A2AClientTests.cs#L330-L364)
- **UNKNOWN / 部署差异**：`BindAddress`、`AllowedOrigins` 是 public static，可由宿主代码修改；Inspector/场景资产和线上网关可能改变默认暴露面。因此以下结论针对当前源码默认值及直接 raw-socket listener，不代替部署审计。[MCP 可变绑定/allow-list](../../Runtime/Scripts/Network/MCPHttpServer.cs#L155-L208)；[WebSocket 可变绑定](../../Runtime/Scripts/Network/LiveLinkServer.cs#L102-L115)
- 本轮搜索接口多次返回 cancelled，因此没有继续做广泛搜索；已稳定打开并直接阅读下述官方原文：MCP `2025-11-25` transports/lifecycle/tools/authorization/security、MCP `2026-07-28` Streamable HTTP、A2A v1.0 specification、OWASP API4/API5、WebSocket/CORS/MCP cheat sheets。后续只依据这些已打开页面及源码。[MCP 2026-07-28 transport](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http)；[A2A v1.0](https://a2a-protocol.org/v1.0.0/specification/)；[OWASP WebSocket](https://cheatsheetseries.owasp.org/cheatsheets/WebSocket_Security_Cheat_Sheet.html)

## Header role 自保是否隔离？LocalMcp credential 是否构成真正认证边界？loopback/CORS 是否足够？

### Takeaway

`X-LiveLink-Consumer` role 自保已被隔离：仅凭该 header 不能升级为 embedded agent，当前实际信任依据改为另一个带外共享 secret。该 secret 只是同一 Unity 进程内 manager 与可选 LocalMcp client 共享的 bearer capability，不是用户、进程或 OS 强身份认证边界；loopback 与 CORS allow-list 是纵深防御，不是认证，且 MCP 对非法 `Origin` 的处理尚未符合规范的 403 要求。[身份解析](../../Runtime/Scripts/Network/MCPHttpServer.cs#L1011-L1023)；[secret 生命周期](../../Runtime/Scripts/LiveLinkManager.cs#L271-L285)；[MCP Origin 硬性要求](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports#security-warning)

### Cited Findings

- **SUPPORTED CODE / 正面改进**：`ParseConsumer` 完全不再查询 `X-LiveLink-Consumer`，仅在 `X-LiveLink-Agent-Credential` 与 manager 中的 expected secret 做 ordinal 完全匹配时返回 `EmbeddedAgent`；其余调用均为 `External`。[`MCPHttpServer.cs:1011-1023`](../../Runtime/Scripts/Network/MCPHttpServer.cs#L1011-L1023)
- **SUPPORTED CODE / secret 实质**：secret 由两个 `Guid.NewGuid()` 拼接，在 `[NonSerialized]` 字段中惰性创建，通过 public getter 返回；`AgentMcpClientFactory` 将它放进自定义 HTTP header，而不是标准 `Authorization: Bearer`。它没有过期、轮换、吊销、scope、audience 或按会话派生逻辑。[secret 生成/存储](../../Runtime/Scripts/LiveLinkManager.cs#L271-L285)；[`[NonSerialized]`](../../Runtime/Scripts/LiveLinkManager.cs#L325-L329)；[client 注入](../../Runtime/Agent/AgentMcpClientFactory.cs#L106-L123)
- **SUPPORTED CODE / 实际授权效果**：LocalMcp match 后上下文设置 `Origin=InProcess`、`IsAuthenticated=true`，这会把动态工具 consumer 变为 embedded；但是 `DefaultCapabilityExecutionPolicy` 并不检查 `IsAuthenticated`，且 built-in 的两类 mutation 在 adapter 中始终为 true，所以 secret 主要影响 embedded 动态工具可见性，并非所有权限的总开关。[Adapter context](../../Runtime/Scripts/Capabilities/LiveLinkMcpProtocolAdapter.cs#L173-L187)；[dynamic consumer 判定](../../Runtime/Scripts/Capabilities/LiveLinkCapabilityProvider.cs#L58-L77)；[默认 effect policy](../../Runtime/Core/Capabilities/CapabilityContracts.cs#L173-L198)
- **SUPPORTED CODE / 默认绑定**：MCP、WebSocket、A2A listener 默认均为 `IPAddress.Loopback`，值得一提；MCP 还设置 32 KiB header、4 MiB body 限制，WebSocket 设置 1 MiB frame payload 限制。[MCP defaults](../../Runtime/Scripts/Network/MCPHttpServer.cs#L198-L212)；[WebSocket defaults](../../Runtime/Scripts/Network/LiveLinkServer.cs#L102-L115)；[A2A defaults](../../Runtime/Agent/A2A/A2AHostServer.cs#L93-L112)
- **SUPPORTED CODE / CORS 正面与缺口并存**：MCP/A2A 的 `AllowedOrigins` 默认空，只有精确 allow-list match 才 echo origin 并加 `Vary: Origin`，不再使用 `*`；但是 server 并未在非法 `Origin` 出现时拒绝请求，只是不给跨域读取响应的权限。[MCP allow-list](../../Runtime/Scripts/Network/MCPHttpServer.cs#L155-L196)；[OPTIONS 与请求继续处理](../../Runtime/Scripts/Network/MCPHttpServer.cs#L375-L397)
- **官方规范**：MCP `2025-11-25` 与 `2026-07-28` 都要求 server 验证所有连接上的 `Origin`，存在且无效时必须 403；本地应只绑 localhost，并应实现认证。[MCP 2025-11-25 transport](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports#security-warning)；[MCP 2026-07-28 transport](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http#security--endpoint)
- **OWASP**：CORS 不是访问控制、不能防 CSRF，非浏览器客户端能够任意构造 `Origin`，server 必须像 CORS 不存在一样认证和授权；内部/本地服务应要求认证。[OWASP CORS — What CORS Does and Doesn't Protect](https://cheatsheetseries.owasp.org/cheatsheets/CORS_Security_Cheat_Sheet.html#what-cors-does-and-doesnt-protect)；[Internal Network Services](https://cheatsheetseries.owasp.org/cheatsheets/CORS_Security_Cheat_Sheet.html#internal-network-services)
- **文档失真**：`Documentation~/mcp-protocol.md` 仍写“所有 responses 都是 permissive CORS”“Access-Control-Allow-Origin: *”，`embedded-agent.md` 仍写 A2A 所有响应 `*`，与当前默认空 allow-list 的源码不符。[MCP docs](../../Documentation~/mcp-protocol.md#L141-L151)；[A2A docs](../../Documentation~/embedded-agent.md#L634-L647)

### Inferences

- **对“Header role 自保是否安全隔离”的回答：是，已完成应用层身份隔离的关键修复。** 外部请求只声明 `X-LiveLink-Consumer: embedded-agent` 无法取得 embedded 动态工具，现有集成测试也专门覆盖了这一预期；但不能把这种修复扩大解释为 server 已有统一认证。[身份代码](../../Runtime/Scripts/Network/MCPHttpServer.cs#L1011-L1023)；[测试预期](../../Tests/Editor/McpProtocolIntegrationTests.cs#L35-L62)
- **对“同进程随机 bearer credential 是否真正认证边界”的回答：不是。** 它是带外共享、长期有效、可重放的进程内 capability。任何能在同一 Unity 进程执行脚本且取得 manager 引用的代码都可调用 public getter，故不能防御恶意/被注入的 in-process 组件；对其他本机进程可提供“无法盲猜”的保护，但没有证明 OS 用户、签名进程或具体用户身份，也没有 token 发放者与 audience 验证链。[public getter](../../Runtime/Scripts/LiveLinkManager.cs#L271-L285)；[MCP OAuth resource-server/token 要求](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization#access-token-usage)
- LocalMcp 用自定义 secret 并不自动错：MCP authorization 是可选的，官方 security guide 也明确建议本地 HTTP server 采用 token 或受限 IPC；问题在于不能把这一兼容机制当成完整安全模型，更不能同时让无 credential 的外部 built-in mutation 保持畅通。[MCP authorization optional/HTTP conformance](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization#introduction)；[MCP local server mitigation](https://modelcontextprotocol.io/specification/2025-11-25/basic/security_best_practices#local-mcp-server-compromise)
- 单纯不发 CORS header 可能挡浏览器读响应，却不能可靠阻止请求被执行；server 还不校验 `Content-Type`。因此“默认 loopback + 空 CORS”不能推出“恶意网页无法造成 mutation”，特别是当前 WebSocket 不验证 Origin 且 MCP 不拒绝非法 Origin。[MCP 请求解析未设置 Origin/Content-Type gate](../../Runtime/Scripts/Network/MCPHttpServer.cs#L359-L479)；[WebSocket handshake](../../Runtime/Scripts/Network/LiveLinkServer.cs#L244-L267)；[OWASP CORS — CORS doesn't prevent CSRF](https://cheatsheetseries.owasp.org/cheatsheets/CORS_Security_Cheat_Sheet.html#what-cors-does-and-doesnt-protect)

### Gaps

- **UNKNOWN**：没有验证各 Unity/.NET 版本上 `Guid.NewGuid()` 的具体熵源、内存dump/本地嗅探可行性或浏览器 Local Network Access 在各版本的额外阻挡；本报告只把它当作随机 secret，不声称其满足密码学 token 全生命周期标准。[secret 代码](../../Runtime/Scripts/LiveLinkManager.cs#L275-L285)
- **UNKNOWN**：是否应让 `LocalMcp` 成为独立 OS 进程认证，需要产品 threat model 决定；如果功能目标仅是“区分本进程 embedded client 与网络调用”，secret 是合理的兼容证据，但不是用户授权或 consent 的替代品。[代码里的 LocalMcp 兼容定义](../../Runtime/Scripts/LiveLinkManager.cs#L271-L275)；[MCP human-in-loop guidance](https://modelcontextprotocol.io/specification/2025-11-25/server/tools#user-interaction-model)

## external WebSocket 非 MCP 命令是否绕过权限？外部 mutation 默认 true 是否安全？unified effect policy 是否统一？

### Takeaway

非 MCP `CommandPacket` 确实绕过 `CapabilityRuntime` 及其 effect/dynamic policy，直接执行 `ExecuteCommandInternal`；MCP/WebSocket adapter 对外部调用还固定设置 `AllowStateMutation=true` 和 `AllowExternalSideEffects=true`。这不是安全的 deny-by-default 全局面，只是“为兼容保留 built-in 外部 mutation + 单独对动态工具默认拒绝”的双轨策略；统一 runtime 存在，但没有覆盖所有入口和所有 agent 工具。[绕过路径](../../Runtime/Scripts/LiveLinkManager.cs#L586-L696)；[固定授权](../../Runtime/Scripts/Capabilities/LiveLinkMcpProtocolAdapter.cs#L173-L187)

### Cited Findings

- **SUPPORTED CODE / 明确权限绕过**：WebSocket 消息优先尝试 MCP；若不是 MCP 则解析 `CommandPacket`，随后直接调用 `ExecuteCommandInternal`，可执行 spawn、transform、delete、rename、set_parent、set_active 等，无 `CapabilityRequest`、`CapabilityCallContext`、`DefaultCapabilityExecutionPolicy` 或动态暴露 policy。[`ProcessCommand`](../../Runtime/Scripts/LiveLinkManager.cs#L586-L645)；[`ExecuteCommandInternal`](../../Runtime/Scripts/LiveLinkManager.cs#L647-L696)
- **SUPPORTED CODE / WebSocket 无认证与 Origin 检查**：握手只检查 GET 与 `Upgrade: websocket`，生成 accept key，没有 token、Origin allow-list、WSS 或 message-level permission gate。[握手实现](../../Runtime/Scripts/Network/LiveLinkServer.cs#L198-L267)；[OWASP WebSocket — handshake/message-level auth](https://cheatsheetseries.owasp.org/cheatsheets/WebSocket_Security_Cheat_Sheet.html#authentication-and-authorization)
- **SUPPORTED CODE / 外部 effect 始终放行**：`CreateContext` 对 trusted LocalMcp 与普通 MCP/WebSocket 都无条件设置两类 allow=true；代码注释明确说这是为 built-in scene command 的历史外部 mutation 兼容。[Adapter CreateContext](../../Runtime/Scripts/Capabilities/LiveLinkMcpProtocolAdapter.cs#L173-L187)
- **SUPPORTED CODE / 动态工具默认较安全但不覆盖 built-in**：manager 的 `_allowDynamicMutationToolsForExternal=false`，而 embedded dynamic mutation 默认 true；该设置只由动态工具 exposure policy 使用。[Manager defaults](../../Runtime/Scripts/LiveLinkManager.cs#L91-L105)；[dynamic policy 应用](../../Runtime/Scripts/Capabilities/LiveLinkCapabilityProvider.cs#L58-L77)
- **SUPPORTED CODE / policy 双重检查有效**：`ListCapabilities` 会过滤不允许的 descriptor，`InvokeAsync` 又按 ID 找 descriptor 并再次评估所有 policy，所以已进入 runtime 的路径能防止“隐藏后直接猜名调用”。[Listing check](../../Runtime/Core/Capabilities/CapabilityRuntime.cs#L58-L86)；[Invocation check](../../Runtime/Core/Capabilities/CapabilityRuntime.cs#L121-L150)
- **SUPPORTED CODE / A2A 不继承网络 principal**：A2A 外部消息调用同一个 embedded agent；其本地 capability tools 使用 `CapabilityCallContext.CreateInProcess`，而 scene mutation 配置默认 true。外部 A2A 请求不是以 `Origin=A2A`/anonymous principal 进入 capability policy。[A2A-to-agent wiring](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L393-L405)；[in-process tool invocation](../../Runtime/Agent/CapabilityAIFunction.cs#L37-L49)；[agent mutation default](../../Runtime/Agent/AgentRuntimeConfig.cs#L53-L72)
- **SUPPORTED CODE / 非统一的外部工具面**：外部 MCP config 默认不启用 allow-list，未启用时 `IsToolAllowed` 返回 true；A2A remote delegation wrapper 直接作为 `AIFunction`，不是从协议到本地 effect policy 的统一抽象。[MCP downstream default](../../Runtime/Agent/AgentExternalMcpServerConfig.cs#L11-L50)；[allow-list logic](../../Runtime/Agent/AgentExternalMcpServerConfig.cs#L66-L81)；[A2A wrapper](../../Runtime/Agent/A2A/A2AAgentToolWrapper.cs#L75-L105)
- **官方安全标准**：OWASP API5 建议所有业务函数共用一致授权模块并默认拒绝；MCP tool 规范要求 server 验证输入、实施适当访问控制并 rate-limit invocation。[OWASP API5 — How To Prevent](https://owasp.org/API-Security/editions/2023/en/0xa5-broken-function-level-authorization/#how-to-prevent)；[MCP Tools — Security Considerations](https://modelcontextprotocol.io/specification/2025-11-25/server/tools#security-considerations)

### Inferences

- **外部 mutation=true 在“显式兼容已授权 LAN client”的封闭假设下可以是产品选择，但以当前默认 listener + 无认证 WS + MCP 无通用认证来看，不是 secure-by-default。** 动态工具默认 false 并不能关闭 built-in 删除/变换/spawn，也不能阻止 non-MCP CommandPacket。[命令处理代码](../../Runtime/Scripts/LiveLinkManager.cs#L647-L696)；[OWASP API5](https://owasp.org/API-Security/editions/2023/en/0xa5-broken-function-level-authorization/)
- **恶意网页无需知道 LocalMcp secret 就能触及另一条高权限入口**：当前 WebSocket handshake 接受任意浏览器 Origin，且命令无需 credential；这条静态可达路径比“role header 是否可伪造”更关键，不应被 credential 修复掩盖。[Handshake](../../Runtime/Scripts/Network/LiveLinkServer.cs#L244-L267)；[Command dispatch](../../Runtime/Scripts/LiveLinkManager.cs#L586-L696)；[OWASP Origin validation](https://cheatsheetseries.owasp.org/cheatsheets/WebSocket_Security_Cheat_Sheet.html#origin-header-validation)
- **A2A 是 confused-deputy 风险而非统一外部 policy**：一个通过/未通过共享 A2A bearer 的网络请求，可以让 embedded agent 使用 in-process principal 和 embedded 动态工具。若产品把 A2A endpoint 暴露给不同信任主体，需要额外 per-principal policy/consent，而不是依赖 capability origin 标签已经隔离。[A2A wiring](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L393-L405)；[OWASP MCP — confused deputy/least privilege](https://cheatsheetseries.owasp.org/cheatsheets/MCP_Security_Cheat_Sheet.html#key-risks)
- 建议优先删除双轨：所有非 MCP `CommandPacket` 映射成 capability request；外部 context 默认 `AllowStateMutation=false`、`AllowExternalSideEffects=false`，再以明确的 per-principal、per-effect、per-capability grant 开放。兼容模式应是显式且带警告的 opt-in，而不是 adapter 中不可配置的两行 true。[现状](../../Runtime/Scripts/Capabilities/LiveLinkMcpProtocolAdapter.cs#L173-L187)；[runtime 可执行 policy 的能力基础](../../Runtime/Core/Capabilities/CapabilityContracts.cs#L54-L80)

### Gaps

- **UNKNOWN**：暂未一一验证每个 third-party dynamic method 自身的输入校验和业务授权；runtime 外层授权不能替代 method-specific validation、object-level authorization 或人类确认。[MCP server MUST validate all tool inputs](https://modelcontextprotocol.io/specification/2025-11-25/server/tools#security-considerations)
- **UNKNOWN**：`_allowDynamicMutationToolsForExternal` 看似可在 Inspector 修改，但 built-in 外部 mutation 是否还有宿主专用 gate，需要检查实际集成项目；当前审查范围内没有独立配置项。[Manager 配置与 adapter 固定 true 的差异](../../Runtime/Scripts/LiveLinkManager.cs#L91-L121)

## MCP tools discovery/call adapter、HTTP/SSE 与 protocol version 有哪些已证实兼容错误？

### Takeaway

`tools/list`/`tools/call` 已经真实适配到 capability runtime，且 listing/invoke 都有 policy 检查；这属于实现进展，不是 design-only。但当前实现仍有明确的 `2025-11-25` 协议问题：streamable POST 不强制 initialize-first、notification 返回 204 而非 202、忽略非法/不支持的 protocol version header、unknown tool 使用 -32601 而非官方示例的 -32602；此外 `listChanged:true` 与实际通知能力不匹配。[Runtime adapter](../../Runtime/Scripts/Capabilities/LiveLinkMcpProtocolAdapter.cs#L73-L170)；[HTTP 行为](../../Runtime/Scripts/Network/MCPHttpServer.cs#L481-L624)；[MCP lifecycle](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle#initialization)

### Cited Findings

- **SUPPORTED CODE / discovery/call**：adapter 对 `tools/list` 枚举 runtime，对 `tools/call` 调用 `InvokeAsync`，返回 content 和 `isError`；其他 methods 才 fall through legacy handler。[`HandleRequestAsync`](../../Runtime/Scripts/Capabilities/LiveLinkMcpProtocolAdapter.cs#L73-L81)；[`ListTools`](../../Runtime/Scripts/Capabilities/LiveLinkMcpProtocolAdapter.cs#L83-L107)；[`CallToolAsync`](../../Runtime/Scripts/Capabilities/LiveLinkMcpProtocolAdapter.cs#L109-L170)
- **SUPPORTED CODE / annotation 只是 hint**：listing 把 effect 转为 `readOnlyHint`，并用名称启发式计算 `destructiveHint`；MCP 官方明确说 client 必须把不受信 server 的 annotations 视为不可信，annotations 不能替代执行前授权。[Adapter annotations](../../Runtime/Scripts/Capabilities/LiveLinkMcpProtocolAdapter.cs#L83-L104)；[MCP tool warning](https://modelcontextprotocol.io/specification/2025-11-25/server/tools#data-types)
- **协议错误 / initialize-first 未覆盖 streamable**：`requiresSession` 和 `requiresInitialized` 只在 query 中提供 legacy `sessionId` 时生效，普通 `POST /mcp` 可以直接 tools/list；官方 lifecycle 明确 initialization MUST 是第一次 client-server interaction。[Server session conditions](../../Runtime/Scripts/Network/MCPHttpServer.cs#L492-L571)；[MCP lifecycle initialization](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle#initialization)
- **协议错误 / notification HTTP status**：`notifications/initialized` 经 handler 得 null，server 返回 HTTP 204；`2025-11-25` transport 要求接受 notification 时返回 **202 Accepted with no body**。[Server null-response branch](../../Runtime/Scripts/Network/MCPHttpServer.cs#L573-L613)；[MCP sending messages](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports#sending-messages-to-the-server)
- **协议错误 / version 未校验**：initialize 忽略 requested version 后固定回复 `2025-11-25`，每个 POST response 固定加同版本 header，但没有读取请求的 `MCP-Protocol-Version`；对应规范要求非法/不支持的 header 返回 400。[Initialize handler](../../Runtime/Scripts/MCPToolHandler.cs#L156-L195)；[固定响应 header](../../Runtime/Scripts/Network/MCPHttpServer.cs#L481-L489)；[MCP Protocol Version Header](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports#protocol-version-header)
- **协议错误 / unknown tool code**：capability NotFound 被映射为 JSON-RPC `-32601`；官方 `2025-11-25` tools error example 对 unknown tool 使用 `-32602 Invalid params`，并将 `-32601` 保留给未知 RPC method。[Adapter mapping](../../Runtime/Scripts/Capabilities/LiveLinkMcpProtocolAdapter.cs#L130-L141)；[MCP Tools — Error Handling](https://modelcontextprotocol.io/specification/2025-11-25/server/tools#error-handling)
- **能力宣告不一致**：initialize 宣告 `tools.listChanged=true`，仓库 `Runtime/Scripts` 中没有 `notifications/tools/list_changed` 发送路径；MCP 说明该字段表示 server 会在工具列表变化时发通知，建议动态变化时发送。[Capability declaration](../../Runtime/Scripts/MCPToolHandler.cs#L156-L179)；[MCP Tools — Capabilities/List Changed](https://modelcontextprotocol.io/specification/2025-11-25/server/tools#capabilities)
- **SUPPORTED CODE / transport 结构**：`GET /sse` 是已弃用的 2024 HTTP+SSE legacy endpoint，`POST /mcp` + `GET /mcp` 是 2025 Streamable HTTP 组合；后者每 POST 返回单个 JSON，GET 可开独立 SSE 并 heartbeat。[Route table](../../Runtime/Scripts/Network/MCPHttpServer.cs#L385-L417)；[SSE lifecycle](../../Runtime/Scripts/Network/MCPHttpServer.cs#L626-L676)；[MCP backwards compatibility](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports#backwards-compatibility)
- **2026 migration 差距扩大**：`2026-07-28` 移除 protocol-level sessions 与 GET stream，要求每个 POST 都带 version header，并新增 `Mcp-Method`、适用时的 `Mcp-Name` 及 body `_meta` 对应校验；当前 server 继续 GET + legacy sessions，未实现这些 metadata/header 规则。[MCP 2026-07-28 transport overview](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http)；[Request Metadata](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http#request-metadata)
- **迁移注意——并非所有差异都应“按最新版立刻删掉”**：2026 规范也要求需要兼容 2025 client 的 server 实现对应旧 revision 行为，2025 client 的 GET/session 是历史机制；因此当前需要可审计的版本协商与分版本处理，而不是不加判断地混用。[MCP 2026 backward compatibility](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http#backward-compatibility)

### Inferences

- initialize 固定返回自身唯一支持的 `2025-11-25` 本身可以等客户端不支持就断开，不必然是错误；真正错误是后续不校验请求版本、没有记录并按协商版本行事，以及 streamable lifecycle 未被强制。[MCP version negotiation](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle#version-negotiation)；[当前处理](../../Runtime/Scripts/Network/MCPHttpServer.cs#L492-L613)
- `MCP-Session-Id` 不是当前最大问题：2025 server 是可选择 stateful session，2026 又移除它；文档“应返回 client 发来的 session header”的 9.6 建议不应被当成强制规范。更急的是 Origin、版本、lifecycle、deadline 与 mutation。[MCP 2025 optional sessions](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports#session-management)；[文档建议](../../Documentation~/mcp-protocol.md#L725-L727)
- 现有 `BroadcastSSE` 能把同一 data 发给所有活跃 SSE connection，但本轮未发现 `Runtime/Scripts` 内部调用点；它应被作为潜在 misuse API/待明确语义处理，而不是声称当前每次 JSON-RPC 都实际广播违规。[Broadcast helper](../../Runtime/Scripts/Network/MCPHttpServer.cs#L733-L748)；[MCP Multiple Connections](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports#multiple-connections)

### Gaps

- **UNKNOWN**：没有验证当前 C# MCP SDK 对该 server 的初始化容错、突然 204、错误码与 header mismatch 的实际表现；这些协议错误是根据 wire 实现与官方 wire 规范得出的，不能靠“某个 SDK 恰好接受”来淡化。[当前集成测试直接从 tools/list 开始，未按 lifecycle 初始化](../../Tests/Editor/McpProtocolIntegrationTests.cs#L35-L45)
- **UNKNOWN**：MCP `logging:{` 宣告对应完整 logging workflow 的外部兼容性、资源/prompt 全量 schema 以及 SSE Last-Event-ID 外部行为未逐项验证；后者在 2025 是可选 resumability，不能将“未实现”误报为 MUST 违反。[Initialize capabilities](../../Runtime/Scripts/MCPToolHandler.cs#L161-L179)；[MCP resumability MAY rules](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports#resumability-and-redelivery)

## transport deadlines、payload bounds、token lifecycle、multiplexing 与版本迁移还缺什么？

### Takeaway

已有请求体大小上限和 capability timeout 是积极措施，但并非完整资源安全边界：raw HTTP header/body 读取没有 deadline，A2A body 无最大限制，WebSocket 缺 idle/rate/connection controls，timeout 后的任务可能继续执行。AIIA 自己只配置静态 headers 与 connection timeout，OAuth refresh/rotation 或 SDK 内部 per-request multiplexing 属于未验证，不能在报告里替 SDK 宣称已经实现。[OWASP API4](https://owasp.org/API-Security/editions/2023/en/0xa4-unrestricted-resource-consumption/)；[读取实现](../../Runtime/Scripts/Network/MCPHttpServer.cs#L1025-L1137)；[MCP client factory](../../Runtime/Agent/AgentMcpClientFactory.cs#L87-L143)

### Cited Findings

- **SUPPORTED CODE / 正面 bounds**：MCP 先检查 32 KiB headers、4 KiB×1024=4 MiB Content-Length 后再分配 body；chunked 明确不支持；WebSocket 在 payload allocation 前检查 1 MiB。[MCP header/body 检查](../../Runtime/Scripts/Network/MCPHttpServer.cs#L1025-L1137)；[WebSocket payload 检查](../../Runtime/Scripts/Network/LiveLinkServer.cs#L269-L335)
- **SUPPORTED CODE / deadline 缺口**：MCP 的 header/body `NetworkStream.ReadAsync` 没有 timeout 或 cancellation token，Accept 后每 client 一个业 Task；reader 可长期挂起。[`AcceptClientsAsync`](../../Runtime/Scripts/Network/MCPHttpServer.cs#L330-L357)；[`ReadHttpRequestAsync`](../../Runtime/Scripts/Network/MCPHttpServer.cs#L1025-L1057)
- **SUPPORTED CODE / A2A 更严重 bounds 缺口**：仅有 32 KiB header cap；`Content-Length` 用 `TryParse`，失败按 0，且无最大值/负数验证，直接 `new byte[contentLength]` 后同步 `stream.Read` 等待 body。[A2A header reader](../../Runtime/Agent/A2A/A2AHostServer.cs#L595-L624)；[A2A body reader](../../Runtime/Agent/A2A/A2AHostServer.cs#L626-L677)
- **SUPPORTED CODE / WS 协议和 DoS 缺口**：handshake 一次读 4 KiB，read loop 不设置 idle deadline；FIN 被读但不做 continuation 重组，没有看到 ping/pong、per-IP/total connection cap、message rate limit 或 backpressure control。[WS handshake/read loop](../../Runtime/Scripts/Network/LiveLinkServer.cs#L244-L337)；[OWASP WebSocket DoS controls](https://cheatsheetseries.owasp.org/cheatsheets/WebSocket_Security_Cheat_Sheet.html#denial-of-service-protection)
- **SUPPORTED CODE / runtime timeout 不是系统取消**：capability 默认 30s，超时把 linked token 取消并 observe fault 后返回，但不会等待或保证业务操作停止，需 provider 真正合作。[Default request timeout](../../Runtime/Core/Capabilities/CapabilityContracts.cs#L83-L90)；[`InvokeWithTimeoutAsync`](../../Runtime/Core/Capabilities/CapabilityRuntime.cs#L169-L201)；[fault observer](../../Runtime/Core/Capabilities/CapabilityRuntime.cs#L246-L252)
- **SUPPORTED CODE / 另一个 non-cancelling timeout**：`WithTimeout` 只做 `Task.WhenAny(task, Task.Delay(timeout))`，超时抛异常但不会 cancel 原 task；tool discovery 还明确给原 SDK task 传 `CancellationToken.None`。[`WithTimeout`](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L2146-L2159)；[tool discovery](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L1421-L1425)
- **SUPPORTED CODE / HTTP 没有连接复用**：普通 HTTP response 一律 `Connection: close`，HandleClient 只处理一个 request 后关闭；这是带宽/时延和连接复用差距，不是核心安全合规豁免。[HTTP response](../../Runtime/Scripts/Network/MCPHttpServer.cs#L1266-L1278)；[single-request lifecycle](../../Runtime/Scripts/Network/MCPHttpServer.cs#L359-L479)
- **SUPPORTED CODE / LocalMcp SSE 配置不一致**：配置文档称 legacy SSE 为可选模式，但 `GetEffectiveLocalTransportMode` 在 local 选择 SSE 时会 warn 并强制改为 StreamableHttp；外部 HTTP MCP config 才能直接映射 SSE。[Local override](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L1746-L1761)；[factory transport mapping](../../Runtime/Agent/AgentMcpClientFactory.cs#L158-L168)；[文档表述](../../Documentation~/capability-runtime.md#L24-L31)
- **SUPPORTED CODE / token lifecycle**：`AgentExternalMcpServerConfig` HTTP headers 和 `A2AHostConfig.AuthToken` 都是 serialized fields；client 创建时复制 headers。重连会复用同一个 stored config，未看到 refresh token、token cache expiry、rotation、revocation listener 或 audience/issuer 验证。[External MCP headers](../../Runtime/Agent/AgentExternalMcpServerConfig.cs#L25-L33)；[A2A serialized auth](../../Runtime/Agent/A2A/A2AHostConfig.cs#L35-L45)；[reconnect reuse](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L1942-L1968)
- **官方要求**：MCP lifecycle 建议所有 request 配置 timeout 与最大 timeout；MCP OAuth 要求安全存储、短期 access token、refresh rotation、token audience validation；但 MCP authorization 是可选，不能把未声明 OAuth 的 AIIA 静态 header 模式直接说成违反必选的 OAuth 条款。[MCP lifecycle timeouts](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle#timeouts)；[MCP authorization scope](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization#introduction)；[MCP token handling](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization#token-handling)
- **OWASP**：无限/不当的 execution timeout、maximum allocable memory、upload size、operations/request 和第三方 spending limits 都属于 API4 风险；应限制 request frequency、payload 大小和业务成本。[OWASP API4 — vulnerability list/prevention](https://owasp.org/API-Security/editions/2023/en/0xa4-unrestricted-resource-consumption/#is-the-api-vulnerable)

### Inferences

- 4 MiB/1 MiB 上限能限制单个 request/frame 的分配，但无法抵御 slowloris、海量 idle connections、message flood、A2A 巨型 Content-Length 或大型 scene 出站响应；不能把 TODO 中“已限制 payload”解读为“已完成 DoS 防护”。[three server implementations](../../Runtime/Scripts/Network/LiveLinkServer.cs#L269-L349)；[OWASP API4](https://owasp.org/API-Security/editions/2023/en/0xa4-unrestricted-resource-consumption/)
- 建议将 transport deadline 与 capability timeout 分开：header/body read deadline、write deadline、idle timeout、max concurrent connections、per-IP/principal rate、max body/response、request complexity、model/tool spending quota 分别限值；超时必须连同业务取消与审计，不能只让调用方停止等待。[OWASP API4 prevention](https://owasp.org/API-Security/editions/2023/en/0xa4-unrestricted-resource-consumption/#how-to-prevent)；[MCP lifecycle timeouts](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle#timeouts)
- 当前 raw sockets 没有 HTTPS/WSS server，任何绑定到非 loopback 的 bearer 或 scene 数据都面临明文传输风险；非本地部署应改用经审计 TLS gateway/reverse proxy，而不是仅放宽 `BindAddress`。[TCP listener implementations](../../Runtime/Agent/A2A/A2AHostServer.cs#L166-L183)；[OWASP Always Use WSS](https://cheatsheetseries.owasp.org/cheatsheets/WebSocket_Security_Cheat_Sheet.html#always-use-wss-websocket-secure)；[A2A production HTTPS](https://a2a-protocol.org/v1.0.0/specification/#71-protocol-security)

### Gaps

- **UNKNOWN / SDK 内部**：C# MCP SDK 可能提供 per-request timeout、client-side OAuth、并发 request response multiplexing 或 reconnect 策略，但 AIIA 的 factory 只传 `HttpClientTransportOptions` 与 static `AdditionalHeaders`；未审阅其锁定版本包源码，所以只断言“AIIA 集成层未实现/未显现 lifecycle”，不断言 SDK 一定没有能力。[`AgentMcpClientFactory`](../../Runtime/Agent/AgentMcpClientFactory.cs#L87-L143)
- **UNKNOWN / provider 合作取消**：具体 dynamic tool 或 glTF 模块是否尊重 linked token 决定超时后是否真正停止；本轮没有逐方法确认。[Provider invocation](../../Runtime/Scripts/Capabilities/LiveLinkCapabilityProvider.cs#L144-L207)

## A2A contextId 与 auth 是否形成会话隔离和授权边界？

### Takeaway

A2A 默认未启用 host、默认 loopback 是较好的起点，但一旦启用，默认无 auth、单 bearer、无 OAuth/scopes，且 `contextId` 是 client 可控路由键而非身份。不同请求可借相同 `contextId` 进入同一 agent session/history，server 没有把 context/task 绑定到 authenticated principal，因此只能视作单一信任域的实现，不能视作多用户会话隔离。[A2A defaults](../../Runtime/Agent/A2A/A2AHostConfig.cs#L12-L58)；[context/session mapping](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L909-L964)；[A2A authorization scoping](https://a2a-protocol.org/v1.0.0/specification/#131-data-access-and-authorization-scoping)

### Cited Findings

- **SUPPORTED CODE / host defaults**：`_enabled` 默认 false；port 8082；streaming 默认 true；`AuthToken` 默认空意味着认证 disabled；`RateLimitPerMinute` 默认 0 意味着 unlimited。listener 本身默认 loopback。[`A2AHostConfig`](../../Runtime/Agent/A2A/A2AHostConfig.cs#L12-L58)；[`ValidateAuth`](../../Runtime/Agent/A2A/A2AHostServer.cs#L558-L571)；[BindAddress](../../Runtime/Agent/A2A/A2AHostServer.cs#L93-L103)
- **SUPPORTED CODE / bearer 实现只是单 token**：Authorization header 必须逐字等于 `Bearer <configured token>`，没有 principal、claims、scope、expiry、issuer、audience、token refresh；401 也没有 WWW-Authenticate challenge。[ValidateAuth](../../Runtime/Agent/A2A/A2AHostServer.cs#L558-L571)
- **SUPPORTED CODE / discovery 与安全声明断裂**：auth check 在 route 之前，所以配置 token 后 public well-known card 也要求 token；但 AgentCard 类型没有 `securitySchemes` / `security` 字段，builder 也只输出 interface/skills/capabilities/modes。官方要求 client 从 public AgentCard 的 `securitySchemes` 发现要求。[Auth-before-discovery](../../Runtime/Agent/A2A/A2AHostServer.cs#L240-L305)；[AgentCard model](../../Runtime/Agent/A2A/A2ATypes.cs#L8-L37)；[Card builder](../../Runtime/Agent/A2A/A2AAgentCardBuilder.cs#L32-L77)；[A2A client auth process](https://a2a-protocol.org/v1.0.0/specification/#73-client-authentication-process)
- **SUPPORTED CODE / contextId client-canonicalization 但无 ownership**：优先取 message.contextId，其次非标准 JSON-RPC envelope fallback；没有 context 时用 `task:<client taskId>` 或 `message:<messageId>`，没有验证 task 是否存在、task 和 context 是否匹配。[`ResolveContextId`](../../Runtime/Agent/A2A/A2AHostServer.cs#L468-L491)
- **官方规范**：当 client 只提供 taskId 时 server MUST 从既有 task 推导 contextId，两者不一致时 MUST reject；taskId 必须引用已存在 task，不能用 client taskId 创建新 task。当前实现没有 task store 或相应检查。[A2A Task Identifier Semantics](https://a2a-protocol.org/v1.0.0/specification/#342-task-identifier-semantics)；[Multi-Turn Patterns](https://a2a-protocol.org/v1.0.0/specification/#343-multi-turn-conversation-patterns)
- **SUPPORTED CODE / context 变为 agent session**：`BuildA2ASessionId` 直接以 caller-provided context 构造 stable session key，`GetOrCreateSessionEntry` 为该 key 创建/复用 session，且没有按 bearer 或 remote IP namespace。[Session ID](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L909-L920)；[session dictionary behavior](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L934-L964)
- **官方安全基线**：server 在每次操作上 MUST 做授权，并把结果 scope 到 authenticated caller 的访问边界；contextId 不是授权的替代品。[A2A §13.1](https://a2a-protocol.org/v1.0.0/specification/#131-data-access-and-authorization-scoping)
- **SUPPORTED CODE / rate limit 不是 sliding window**：实现是 `windowStart + count`，一分钟后整体 reset，属于 fixed window；`ConcurrentDictionary` 也没有 expiry cleanup。文档却写 sliding window。[Rate limiter](../../Runtime/Agent/A2A/A2AHostServer.cs#L573-L591)；[错误文档](../../Documentation~/embedded-agent.md#L643-L647)
- **官方传输安全**：A2A production deployment MUST HTTPS，client SHOULD 验证 server TLS certificate；raw A2A listener 只有 HTTP。outbound config 的 self-signed 开关实际 callback 对全部证书返回 true。[A2A §7.1/7.2](https://a2a-protocol.org/v1.0.0/specification/#71-protocol-security)；[raw HTTP server construction](../../Runtime/Agent/A2A/A2AHostServer.cs#L166-L181)；[self-signed implementation](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L1284-L1300)

### Inferences

- 若多个 client 共用 bearer 或匿名接入，知道目标 `contextId` 就能向同一 conversation 注入后续消息，模型回答还可能携带该历史中的信息；这是 context spoofing/cross-conversation interference。若明确设计成单用户、单信任主体共享受话，则可以是可接受的简化，但必须文档化“不是多租户隔离”。[context 到 session 的调用链](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L393-L405)；[A2A caller-boundary requirement](https://a2a-protocol.org/v1.0.0/specification/#131-data-access-and-authorization-scoping)
- client contextId 还可不断创建新 session key，代码里没有看到 per-principal session quota/idle eviction；结合 A2A body/rate 默认无界，除会话混淆外还存在资源扩张面。[Session creation](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L934-L964)；[OWASP API4](https://owasp.org/API-Security/editions/2023/en/0xa4-unrestricted-resource-consumption/)
- 修复顺序应是：必须认证外部 A2A→将 `contextId/taskId` 与 principal/tenant 绑定并拒绝错配→按 principal 限 session/history→声明 public card 的 schemes/scopes→生产 HTTPS。仅添加 `A2AHostConfig.AuthToken` 并不完成授权。[现状](../../Runtime/Agent/A2A/A2AHostServer.cs#L468-L491)；[A2A §7.3-7.5](https://a2a-protocol.org/v1.0.0/specification/#73-client-authentication-process)

### Gaps

- **UNKNOWN**：产品可能仅计划单 tenant 单 agent endpoint，这会影响“同一 bearer 共享历史是否越权”的风险定级，但不会改变 `contextId` 不是认证、task/context 规范未验证以及默认无 auth 的代码事实。[`ResolveContextId`](../../Runtime/Agent/A2A/A2AHostServer.cs#L468-L491)
- **UNKNOWN**：未检查实际持久化 chat provider 对任意 contextId 的文件名、长度和敏感数据处理，也没有证实跨会话敏感数据实际泄漏；报告只确认 session 路由与潜在历史混合条件。[File history association](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L972-L989)

## A2A v1.0 协议兼容：哪些错误已被官方原文确认？

### Takeaway

A2A `SendMessage`/`SendStreamingMessage` 与 response wrapper 基本形状有实现支持，但至少存在四类确定错误：旧式 get/cancel 方法名、Agent Card binding 宣告错误、缺少 `A2A-Version` 发送/校验、message-only SSE 额外发送 task update。现有 mock tests 与自建 server 会互相接受这些私有行为，不能证明与官方 v1.0 peer 互操作。[A2A JSON-RPC binding](https://a2a-protocol.org/v1.0.0/specification/#9-json-rpc-protocol-binding)；[当前 client](../../Runtime/Agent/A2A/A2AClient.cs#L147-L310)；[测试方法名断言](../../Tests~/A2A.Tests/A2AClientTests.cs#L330-L364)

### Cited Findings

- **SUPPORTED CODE / 正确部分**：v1.0 官方 names 是 PascalCase `SendMessage` 和 `SendStreamingMessage`，且 SendMessageResponse 的 result 包含 exactly one of task/message；当前 client/host 使用这两个 method，`A2ASendMessageResult` 也有 task/message oneof wrapper。[A2A v1.0 §9.4.1/9.4.2](https://a2a-protocol.org/v1.0.0/specification/#941-sendmessage)；[`A2ASendMessageResult`](../../Runtime/Agent/A2A/A2ATypes.cs#L521-L553)；[host response](../../Runtime/Agent/A2A/A2AHostServer.cs#L391-L405)
- **确定的协议错误 / 方法名**：client 发送 `tasks/get` 和 `tasks/cancel`，v1.0 JSON-RPC 官方 names 为 `GetTask`、`CancelTask`。[`A2AClient.cs:195-288`](../../Runtime/Agent/A2A/A2AClient.cs#L195-L288)；[A2A §9.4.3](https://a2a-protocol.org/v1.0.0/specification/#943-gettask)；[A2A §9.4.5](https://a2a-protocol.org/v1.0.0/specification/#945-canceltask)
- **确定的协议错误 / binding**：`A2AAgentCardBuilder` 宣告 `ProtocolBinding="HTTP+JSON"`，但 server 实际接收 JSON-RPC envelope 并路由 PascalCase methods，应该宣告 `JSONRPC`；官方 core values 正是 JSONRPC/GRPC/HTTP+JSON。[Card builder](../../Runtime/Agent/A2A/A2AAgentCardBuilder.cs#L50-L75)；[Host JSON-RPC dispatch](../../Runtime/Agent/A2A/A2AHostServer.cs#L331-L371)；[AgentInterface protocolBinding](https://a2a-protocol.org/v1.0.0/specification/#446-agentinterface)
- **确定的 client selection 错误**：outbound discovery 只选择第一个 `HTTP+JSON` interface 并随后用 JSON-RPC client；官方 client 必须按 supportedInterfaces 顺序选择首个支持的 transport、使用正确 URL 和版本，而不是把 REST binding 当 JSONRPC。[`ConnectA2AAgentAsync`](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L1284-L1322)；[A2A Client Protocol Selection](https://a2a-protocol.org/v1.0.0/specification/#832-client-protocol-selection)
- **确定的版本错误 / client**：`BuildPostRequest` 只复制自定义 headers；`GetAgentCardAsync` 也只复制自定义 headers，没有自动 `A2A-Version: 1.0`。v1.0 client MUST 每 request 发送该 header；空 header 被 server 按 0.3 解释。[BuildPostRequest](../../Runtime/Agent/A2A/A2AClient.cs#L472-L483)；[Card discovery headers](../../Runtime/Agent/A2A/A2AClient.cs#L91-L128)；[A2A versioning](https://a2a-protocol.org/v1.0.0/specification/#36-versioning)
- **确定的版本错误 / server**：host 没有读取/校验 `A2A-Version`，不支持时也不返回 `VersionNotSupportedError`；官方要求按 requested Major.Minor 语义处理。[Host request processing](../../Runtime/Agent/A2A/A2AHostServer.cs#L240-L371)；[A2A Server Responsibilities](https://a2a-protocol.org/v1.0.0/specification/#362-server-responsibilities)
- **确定的 streaming 错误**：host 等完整 `agentResponse` 后才输出一个 `Message`，随后又输出 `StatusUpdate(Completed)`；官方 message-only stream MUST exactly one Message then close，不应再有 task tracking/status events。[`HandleStreamingRequestAsync`](../../Runtime/Agent/A2A/A2AHostServer.cs#L493-L543)；[A2A §3.1.2 Stream patterns](https://a2a-protocol.org/v1.0.0/specification/#312-send-streaming-message)
- **确定的 streaming object shape 错误**：第二个 event 的 `TaskStatusUpdateEvent` 没有 taskId；v1.0 对 TaskStatusUpdateEvent 要求 taskId、contextId、status 均为必填。[Complete event shape](../../Runtime/Agent/A2A/A2AHostServer.cs#L522-L542)；[A2ATaskStatusUpdateEvent type](../../Runtime/Agent/A2A/A2ATypes.cs#L477-L494)；[A2A §4.2.1](https://a2a-protocol.org/v1.0.0/specification/#421-taskstatusupdateevent)
- **不是实时 streaming**：host 在写 SSE headers 后只等待一次完整字符串再发两个 events，所以没有 incremental agent deltas/artifacts；`A2AClient` 自己的 streaming reconnect 会再次 POST 原始 JSON，而 server 不做 `messageId` dedup。规范允许 messageId 做 idempotency，但并不保证所有 agents 自动去重。[Host streaming implementation](../../Runtime/Agent/A2A/A2AHostServer.cs#L493-L520)；[Client reconnect loop](../../Runtime/Agent/A2A/A2AClient.cs#L296-L374)；[A2A Idempotency](https://a2a-protocol.org/v1.0.0/specification/#331-idempotency)

### Inferences

- 自建 client 与 host 同时选择 `HTTP+JSON` 又私下讲 JSONRPC，会掩盖 binding/version 错误；标准 v1.0 server 可能把缺少 A2A-Version 的请求理解为 0.3，标准 JSONRPC peers 也不会接受 `tasks/get` 等旧方法。这些应作为外部互操作阻断项，而不是低优先级 cleanup。[Official binding requirements](https://a2a-protocol.org/v1.0.0/specification/#91-protocol-requirements)；[Current wrong methods](../../Runtime/Agent/A2A/A2AClient.cs#L195-L288)
- streaming 修复需先选择一种官方形态：无 task 的 message-only response 就返回且仅返回一个 Message 后关闭；要发送 status/artifact 则必须先创建/返回真实 server-generated Task，并维护 taskId/contextId、任务生命周期及最终关闭条件。[A2A stream semantics](https://a2a-protocol.org/v1.0.0/specification/#312-send-streaming-message)；[Task ID server-generated semantics](https://a2a-protocol.org/v1.0.0/specification/#342-task-identifier-semantics)
- SSE reconnect 在成功执行后但响应丢失时可能再次触发模型、付费服务和 mutation；不能把相同 requestId/messageId 当成充分的 exactly-once 保证。应只在可恢复 task/明确 idempotency contract 下重放，或对 server 做 messageID dedup 和结果缓存。[Client retry](../../Runtime/Agent/A2A/A2AClient.cs#L296-L374)；[Host 仅提取文本且不查重](../../Runtime/Agent/A2A/A2AHostServer.cs#L374-L405)

### Gaps

- **UNKNOWN**：本轮没有穷尽 A2A AgentCard signatures、tenant、metadata、extensions、push notification、extended card 和 REST binding 的所有字段兼容性；当前 card 的 `pushNotifications=false` 与没有 push 路由是一致的，不应把未实现 optional push 误报为违规。[Card capabilities](../../Runtime/Agent/A2A/A2AAgentCardBuilder.cs#L67-L74)；[A2A capability validation](https://a2a-protocol.org/v1.0.0/specification/#334-capability-validation)
- **UNKNOWN**：未验证不同语言官方 SDK 对数字 JSON-RPC id、额外 envelope `contextId`、SSE event names 的容忍程度；因此这些只列为后续 conformance tests，不扩写为已确认失败。[A2ATypes envelope](../../Runtime/Agent/A2A/A2ATypes.cs#L555-L602)

## 修复优先级、配置/文档真实状态与最终判断

### Takeaway

若只允许一句话：**不能把当前实现标为“MCP/A2A 安全且符合 2026 行业规范”**。当前可接受的定位是“已默认 loopback、初步统一 capability policy、修复 role-header 提权的开发期实现”；在向非完全可信本机进程、浏览器、LAN 或公网开放前，应先完成 P0 访问控制与 WSS/TLS 边界，再修复确定的协议错误和 deadline/resource/token lifecycle。[MCP local security](https://modelcontextprotocol.io/specification/2025-11-25/basic/security_best_practices#local-mcp-server-compromise)；[OWASP API5](https://owasp.org/API-Security/editions/2023/en/0xa5-broken-function-level-authorization/)

### Cited Findings

- **可保留的正面现状**：默认 loopback、精确 CORS allow-list、无 role-header 提权、MCP 4 MiB/WS 1 MiB 入站上限、capability list/invoke 双 policy 检查、外部 dynamic mutation 默认 false，都是当前源码中已实现的控制。[Loopback/CORS](../../Runtime/Scripts/Network/MCPHttpServer.cs#L155-L212)；[identity](../../Runtime/Scripts/Network/MCPHttpServer.cs#L1011-L1023)；[dynamic defaults](../../Runtime/Scripts/LiveLinkManager.cs#L91-L105)；[runtime policy](../../Runtime/Core/Capabilities/CapabilityRuntime.cs#L127-L150)
- **不应作为已实现能力描述的现状**：WebSocket 文档的 token middleware、framer、rate limiter 是建议；browser/gateway 是 future work；`mcp-config.example.json` 仍是 `http-sse` 示例，不代表 2026 Streamable HTTP 或 OAuth 支持；TODO checked item 也不能代替证据。[WebSocket suggestions](../../Documentation~/websocket-api.md#L1400-L1519)；[migration status](../../Documentation~/capability-runtime.md#L57-L59)；[example config](../../mcp-config.example.json#L1-L43)
- **需立即纠正的文档**：MCP/A2A CORS `*` 已过时，A2A rate limit 是 fixed 而非 sliding，LocalMcp 选择 SSE 实际被强制 StreamableHttp。[MCP CORS docs](../../Documentation~/mcp-protocol.md#L141-L151)；[A2A security docs](../../Documentation~/embedded-agent.md#L643-L647)；[SSE override](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L1746-L1761)

### Inferences

1. **P0 / 阻断未授权外部 mutation**：外部 MCP/WS 默认 effect allow=false；non-MCP WebSocket `CommandPacket` 全部进入同一 runtime/policy；WS handshake 同时验证 Origin allow-list 和 credential，message 级逐次授权；非法 MCP Origin 立即 403；未配置认证时不得 bind 非 loopback。对应依据：[现存绕过](../../Runtime/Scripts/LiveLinkManager.cs#L586-L696)；[固定 true](../../Runtime/Scripts/Capabilities/LiveLinkMcpProtocolAdapter.cs#L173-L187)；[MCP Origin](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http#security--endpoint)；[OWASP WebSocket](https://cheatsheetseries.owasp.org/cheatsheets/WebSocket_Security_Cheat_Sheet.html#authentication-and-authorization)。
2. **P0 / A2A 安全边界**：对外启用时默认要求认证并生产 HTTPS；Agent Card 用 JSONRPC 正确宣告及发布 `securitySchemes`/`security`；context/task 按 principal/tenant 隔离，阻止 client task 创建伪造和 context/task mismatch；外部 A2A 调用应映射到受限 policy，而非自动获得 embedded privilege。[Current context/card/privilege](../../Runtime/Agent/A2A/A2AAgentCardBuilder.cs#L50-L75)；[A2A authorization](https://a2a-protocol.org/v1.0.0/specification/#131-data-access-and-authorization-scoping)
3. **P1 / 先修 A2A wire correctness**：`tasks/get`→`GetTask`，`tasks/cancel`→`CancelTask`；selection 支持 JSONRPC；client 每 request 加 `A2A-Version:1.0`，server 校验并按真实支持版本回复；message-only SSE 只发一个 Message；另建官方参考 SDK conformance tests，不再只断言自实现输出。[Wrong names](../../Runtime/Agent/A2A/A2AClient.cs#L195-L288)；[Official A2A v1.0 JSONRPC](https://a2a-protocol.org/v1.0.0/specification/#9-json-rpc-protocol-binding)
4. **P1 / 完整 resource/cancellation 控制**：A2A/MCP/WS 共用严格 HTTP parser limits；加 read/write/idle/request max deadlines、connection/concurrency/message-rate/backpressure、响应大小和模型/tool 成本 quota；所有 timeout 与 cancellation/redaction/audit 对齐，禁止未取消的后台 mutation 无限继续。[A2A unsafe body allocation](../../Runtime/Agent/A2A/A2AHostServer.cs#L626-L677)；[non-cancelling WithTimeout](../../Runtime/Agent/EmbeddedAgentRuntime.cs#L2146-L2159)；[OWASP API4](https://owasp.org/API-Security/editions/2023/en/0xa4-unrestricted-resource-consumption/)
5. **P1 / auth token lifecycle**：LocalMcp secret 仅限兼容信任区分，不冒充 user auth；外部 MCP/A2A 用 credential provider/secret store、短期 token、refresh/rotation/revocation、per-server audience 与最小 scope，避免 serialized production tokens。OAuth 实现如果宣称 MCP conformance，还要完整实现 RFC9728 discovery、protected-resource metadata、resource indicator 与 401/403 challenges。[Current serialized headers](../../Runtime/Agent/AgentExternalMcpServerConfig.cs#L25-L33)；[MCP Authorization](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization)
6. **P2 / 明确版本化迁移**：先修正 `2025-11-25` lifecycle/202 status/version/unknown-tool/listChanged；再以独立 feature flag 支持 `2026-07-28` 的 POST-only/sessionless/metadata headers 语义，不可在 request 中混用版本。Postel 式宽容不应代替 MUST 校验。[2026 migration rules](https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http#backward-compatibility)；[current fixed version](../../Runtime/Scripts/Network/MCPHttpServer.cs#L481-L489)

### Gaps

- 本报告没有为“已完成安全认证”“完全兼容 MCP 2026-07-28”或“完全兼容 A2A v1.0”背书；这些需要补充独立参考 SDK 互操作、malicious-origin、跨 principal context、slowloris/oversize/cancellation、重连幂等、TLS/device 测试后再评估。[当前测试为局部 loopback/mock](../../Tests/Editor/McpProtocolIntegrationTests.cs#L19-L111)；[A2A tests](../../Tests~/A2A.Tests/A2AClientTests.cs)
- 全部结论都基于本次工作树与已打开官方版本原文，未推断未读 SDK 代码、实际部署网关或线上配置。最终报告撰写者应保留 supported code / design-only / unknown 的措辞边界，不要把建议性 P0/P1 误写成已提交修复。[Reviewed design status](../../Documentation~/capability-runtime.md#L57-L59)
