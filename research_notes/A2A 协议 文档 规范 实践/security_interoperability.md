# A2A（Agent2Agent）协议安全、认证、隐私与企业互操作（截至 2026）

## Agent Card 安全：`securitySchemes`、`securityRequirements`、逐技能要求与版本演进

### Takeaway
v1.0 的安全声明是 OpenAPI 风格的“方案字典 + 需求列表”：`AgentCard.securitySchemes` 定义方案、`AgentCard.securityRequirements` 与 `AgentSkill.securityRequirements` 声明必须满足的要求；凭据本身不由协议定义获取方式，必须带外（out-of-band）获得并在每请求传输层提交。`signatures` 是可选的完整性/来源签名，不等于访问控制。

### Cited Findings
- v1.0 规范页面标注 Latest Released Version 为 `1.0.0`，且 `spec/a2a.proto` 是唯一权威规范性数据源，派生 SDK/schema 不得手工编辑 — [Source](https://a2a-protocol.org/latest/specification/#14-normative-content)
- `AgentCard` 中 `securitySchemes` 是 `map<string, SecurityScheme>`（可选），`securityRequirements` 是 `SecurityRequirement[]`（可选），`signatures` 是 `AgentCardSignature[]`（可选，JWS）— [Source](https://a2a-protocol.org/latest/specification/#441-agentcard)
- `AgentSkill.securityRequirements` 亦为可选 `SecurityRequirement[]`，说明安全要求可下沉到逐技能级别，而非只有卡级要求 — [Source](https://a2a-protocol.org/latest/specification/#445-agentskill)
- `SecurityScheme` 是基于 OpenAPI 3.2 Security Scheme Object 的判别联合，且 MUST 恰含一个：`apiKeySecurityScheme`、`httpAuthSecurityScheme`、`oauth2SecurityScheme`、`openIdConnectSecurityScheme`、`mtlsSecurityScheme` — [Source](https://a2a-protocol.org/latest/specification/#451-securityscheme)
- `APIKeySecurityScheme` 必填 `location`（`query`/`header`/`cookie`）与 `name`，`description` 可选 — [Source](https://a2a-protocol.org/latest/specification/#452-apikeysecurityscheme)
- `HTTPAuthSecurityScheme` 必填 `scheme`（如 `Bearer`、`Basic`，IANA 注册名），可选 `bearerFormat`（如 `JWT`，仅提示）— [Source](https://a2a-protocol.org/latest/specification/#453-httpauthsecurityscheme)
- `OAuth2SecurityScheme` 必填 `flows`，可选 `oauth2MetadataUrl`（RFC 8414 metadata URL，规范注明 TLS required）— [Source](https://a2a-protocol.org/latest/specification/#454-oauth2securityscheme)
- `OpenIdConnectSecurityScheme` 必填 `openIdConnectUrl`（OIDC Discovery URL）— [Source](https://a2a-protocol.org/latest/specification/#455-openidconnectsecurityscheme)
- `MutualTlsSecurityScheme` 在 v1.0 规范表中仅有可选 `description`，没有证书、CA 或颁发者字段 — [Source](https://a2a-protocol.org/latest/specification/#456-mutualtlssecurityscheme)
- `OAuthFlows` 规范称 MUST 恰含一个 flow；当前表列出 `authorizationCode`、`clientCredentials`、`deviceCode`，同时保留已弃用标注的 `implicit` 与 `password`，并注记分别应改用 Authorization Code + PKCE、或 Authorization Code + PKCE / Device Code — [Source](https://a2a-protocol.org/latest/specification/#457-oauthflows)
- `AuthorizationCodeOAuthFlow` 含必填 `authorizationUrl`、`tokenUrl`、`scopes`，可选 `refreshUrl`、`pkceRequired`；规范称 public client 应用 PKCE 且建议所有 client 使用 — [Source](https://a2a-protocol.org/latest/specification/#458-authorizationcodeoauthflow)
- `ClientCredentialsOAuthFlow` 含必填 `tokenUrl`、`scopes`，可选 `refreshUrl` — [Source](https://a2a-protocol.org/latest/specification/#459-clientcredentialsoauthflow)
- `DeviceCodeOAuthFlow` 基于 RFC 8628，含必填 `deviceAuthorizationUrl`、`tokenUrl`、`scopes`，可选 `refreshUrl` — [Source](https://a2a-protocol.org/latest/specification/#4510-devicecodeoauthflow)
- v1.0 示例卡将方案命名为 `google`，其下使用 `openIdConnectSecurityScheme.openIdConnectUrl`，卡级要求写为 `"securityRequirements": [{ "schemes": { "google": { "list": ["openid", "profile", "email"] } } }]` — [Source](https://a2a-protocol.org/latest/specification/#85-sample-agent-card)
- v0.3.0 官方规范中字段为 `security`（`{ [scheme]: string[] }[]`），proto 注释将其语义定义为 OR of ANDs：列表元素之间为 OR，同一元素内多个 scheme 为 AND，例如“OAuth OR (API Key AND mTLS)” — [Source](https://a2a-protocol.org/v0.3.0/specification/#55-agentcard-object-structure)
- v0.3.0 时 `securitySchemes` 的值遵循 OpenAPI 3.0 Security Scheme Object，且卡顶层已有 `signatures?: AgentCardSignature[]` — [Source](https://a2a-protocol.org/v0.3.0/specification/#55-agentcard-object-structure)
- v1.0 “What's New”称 OAuth 更新移除了 deprecated 的 implicit/password flows、新增 Device Code、为 Authorization Code 新增 `pkce_required`，并增强安全方案声明（含 mutual TLS 支持）、新增签名验证与逐接口 `protocolVersion` — [Source](https://a2a-protocol.org/latest/whats-new-v1/#oauth-20-security-updates-1303)
- v1.0 “What's New”同时称 `supportsAuthenticatedExtendedCard` 移至 `capabilities.extendedAgentCard`，`preferredTransport`/`additionalInterfaces`/`url` 合并为 `supportedInterfaces[]` — [Source](https://a2a-protocol.org/latest/whats-new-v1/#agentcard-object)
- 规范 §13.3 仍出现旧称 `AgentCard.security`（与 §4.4.1 的 `securityRequirements` 不一致），GitHub issue #2044 已指出示例与 proto 定义不一致：proto 中 `SecurityRequirement` 是包一层 `schemes` map 的 message，而非裸 map — [Source](https://github.com/a2aproject/A2A/issues/2044)
- 企业指南称服务器在 Agent Card 的 `security` 字段描述认证方案并与 OpenAPI 对齐 — [Source](https://a2a-protocol.org/latest/topics/enterprise-ready/#authentication) ；该指南用语滞后于 v1.0 字段名，应以规范 §4.4.1/`a2a.proto` 为准。
- 客户端认证流程规范为：从 `securitySchemes` 发现要求 → 带外获取凭据 → 每请求在协议适用的 header/metadata 中提交凭据 — [Source](https://a2a-protocol.org/latest/specification/#73-client-authentication-process)
- 公共 Agent Card 的安全注意事项：MAY 含公开能力信息，SHOULD NOT 含敏感凭据或内部实现细节，SHOULD 以 HTTPS 提供，MAY 用 JWS 签名，客户端在签名存在时 SHOULD 验证 — [Source](https://a2a-protocol.org/latest/specification/#143-well-known-uri-registration)

### Inferences
- 从 v0.3 的 `security: {scheme: scopes}[]`（OR of ANDs）到 v1.0 的 `securityRequirements: [{schemes: {name: {list: scopes[]}}}]`，核心组合语义大概率保留，只是 proto 规范化后增加了一层 `schemes`/`list` 包装；但 v1.0 规范正文未在可检索段落中重述 OR/AND 语义，部署时应以目标 SDK 的 proto 生成类型与 TCK 为准，不能仅凭旧语义猜测。
- `implicit`/`password` 在 v1.0 §4.5.7 表中仍作为 deprecated 类型存在、而 “What's New” 称“removed”，两者存在表述冲突；保守结论是“新卡不应声明”，而非断言所有 v1.0 实现都已在 wire 上拒绝它们。
- `securitySchemes` 只是声明而非强制点：服务器 MUST 在每请求认证（见下节），卡上写了 Bearer/API Key 并不自动产生校验，校验责任在服务端实现与网关。

### Gaps
- 未找到 v1.0 规范正文对 `SecurityRequirement` 的 OR-of-ANDs 语义的明文重述；只有 v0.3 proto 注释与 v1.0 示例形状。此为官方文档内部不一致/缺口，报告中不应把该语义写成 v1.0 的明确 MUST。
- 未找到官方对 `oauth2MetadataUrl` 与 flows 并存时优先级、以及 OIDC 与 OAuth2 方案互斥/可组合规则的规范说明。

## 文献综述（Transport security、RPC 层认证授权、Push webhook 安全与 SSRF）

### Takeaway
生产环境强制加密（HTTPS/TLS）、服务端强制逐请求认证、授权模型故意留白给实现；push notification 是双向风险面：服务端外呼 webhook 有 SSRF 风险，接收端必须验真伪与防重放。规范层面的 webhook 认证只有 `AuthenticationInfo{scheme, credentials}` + `Authorization` header，JWT/JWKS/HMAC 签名通知是官方指南示例而非规范字段。

### Cited Findings
- 生产部署 MUST 使用加密通信：HTTP 类 binding 用 HTTPS、gRPC 用 TLS；SHOULD 用现代 TLS 配置（TLS 1.3+ 推荐）与强密码套件 — [Source](https://a2a-protocol.org/latest/specification/#71-protocol-security)
- 客户端 SHOULD 在 TLS 握手时以受信 CA 验证服务端证书 — [Source](https://a2a-protocol.org/latest/specification/#72-server-identity-verification)
- §13.4 重申：MUST 加密、SHOULD TLS 1.3+、HTTP 类 binding SHOULD 强制 HSTS、SHOULD 禁用 SSLv3/TLS 1.0/TLS 1.1 — [Source](https://a2a-protocol.org/latest/specification/#134-general-security-best-practices)
- 企业指南的措辞较弱：生产 “must” over HTTPS、TLS 1.2 or higher recommended、客户端验证证书防 MITM — [Source](https://a2a-protocol.org/latest/topics/enterprise-ready/#transport-level-security-tls) ；以规范 §7.1/§13.4 为准时应取 TLS 1.3+ 推荐。
- 身份不在 A2A payload 语义内，而在协议/传输层处理 — [Source](https://a2a-protocol.org/latest/specification/#7-authentication-and-authorization) ；企业指南同样称 JSON-RPC payload 不直接携带用户/客户端身份，身份在 transport/HTTP layer 建立 — [Source](https://a2a-protocol.org/latest/topics/enterprise-ready/#authentication)
- 服务端 MUST 基于所提供凭据与声明要求认证每一入站请求，SHOULD 返回适用 binding 的错误码并提供认证挑战信息 — [Source](https://a2a-protocol.org/latest/specification/#74-server-authentication-responsibilities)
- 企业指南（非规范）建议：凭据 MUST 以标准 HTTP header 传输（如 `Authorization: Bearer <TOKEN>`、`API-Key: <KEY_VALUE>`），缺失/无效回 `401`+`WWW-Authenticate`，凭据有效但无权回 `403` — [Source](https://a2a-protocol.org/latest/topics/enterprise-ready/#authentication)
- 授权由服务端依已认证身份与自身策略执行，MAY 考量技能、任务内动作、数据访问政策、OAuth scopes；逻辑为 implementation-specific — [Source](https://a2a-protocol.org/latest/specification/#75-server-authorization-responsibilities)
- §13.1 强制授权作用域：所有操作 MUST 做授权检查、MUST 将结果限于调用方授权边界（即使未给 `contextId` 等过滤器亦然），且检查 MUST 在任何可能泄露越界资源存在性的查询前执行 — [Source](https://a2a-protocol.org/latest/specification/#131-data-access-and-authorization-scoping)
- `ListTasks` MUST 只返回已认证客户端可见任务；`GetTask` 及 Cancel/Subscribe/Push 配置类操作 MUST 先验权 — [Source](https://a2a-protocol.org/latest/specification/#131-data-access-and-authorization-scoping)
- 授权模型可基于 user identity、组织角色/组、project/workspace 成员、组织或 tenant 边界、或其他领域自定义逻辑，均为示例而非协议强制模型 — [Source](https://a2a-protocol.org/latest/specification/#131-data-access-and-authorization-scoping)
- In-task authorization：agent 请求补授权时 MUST 用 Task 跟踪、MUST 转 `TASK_STATE_AUTH_REQUIRED`、MUST 附解释所需授权的 TaskStatus message（除非已带外或经扩展协商）；凭据 MUST 以带外方式接收，除非带内机制已带外协商或经扩展定义 — [Source](https://a2a-protocol.org/latest/specification/#761-in-task-authorization-agent-responsibilities)
- 客户端收到 `TASK_STATE_AUTH_REQUIRED` 后可协商/纠正/拒绝、联系他人/服务、或带外/经扩展直接满足；若客户端自身是处理中 Task 的 A2A agent，可再转自身 Task 至该状态形成链 — [Source](https://a2a-protocol.org/latest/specification/#762-in-task-authorization-client-responsibilities)
- 协议不定义该状态返回凭据的 scope、representation、validity、revocation 语义；MUST NOT 仅因状态转换就视作对任何操作的授权，后续消息的授权范围除非实现/颁发者/扩展明示否则 MUST NOT 假定 — [Source](https://a2a-protocol.org/latest/specification/#764-in-task-authorization-scope)
- 带内交换的风险与缓解（SHOULD 级）：凭据可能经多 agent 链暴露给参与方；SHOULD 将凭据绑定至发起请求的 agent、只有该 agent 可用，敏感凭据 SHOULD 加密到仅原 agent 可读 — [Source](https://a2a-protocol.org/latest/specification/#763-in-task-authorization-security-considerations)
- `TaskPushNotificationConfig` 含必填 `url`，可选 `token`（每 task/session 唯一）与 `authentication: AuthenticationInfo` — [Source](https://a2a-protocol.org/latest/specification/#431-taskpushnotificationconfig)
- `AuthenticationInfo` 仅有必填 `scheme`（IANA HTTP auth scheme，如 `Bearer`/`Basic`/`Digest`，大小写不敏感）与可选 `credentials` — [Source](https://a2a-protocol.org/latest/specification/#432-authenticationinfo)
- Webhook 请求格式为 `POST {webhook_url}` + `Authorization: {scheme} {credentials}` + `Content-Type: application/a2a+json`，body 为含恰一个成员的 `StreamResponse`；agent MUST 按 `authentication` 放凭据、MUST 至少尝试投递一次 — [Source](https://a2a-protocol.org/latest/specification/#433-push-notification-payload)
- §13.2 服务端侧：MUST 带认证凭据，SHOULD 设 10–30 秒超时、指数退避重试，SHOULD 校验 webhook URL 防 SSRF——拒绝私网段（`127.0.0.0/8`、`10.0.0.0/8`、`172.16.0.0/12`、`192.168.0.0/16`）、localhost 与 link-local，适当时实现 allowlist — [Source](https://a2a-protocol.org/latest/specification/#132-push-notification-security)
- §13.2 接收端侧：客户端 MUST 用所给凭据验证 webhook 真实性、MUST 以 2xx 确认，SHOULD 校验 payload 中 taskId 为自身预期任务、幂等处理、限流，并 SHOULD 用 HTTPS endpoint；配置中的 token SHOULD 作秘密并轮换、每配置用唯一单用途 token — [Source](https://a2a-protocol.org/latest/specification/#132-push-notification-security)
- 官方 Streaming/Async 指南（非规范正文）补充服务端防线：SHOULD NOT 盲信任意 URL，恶意客户端可用内网/第三方 URL 造成 SSRF 或成为 DDoS 放大器，建议 allowlist、ownership verification（challenge-response）、egress firewall；服务端 MUST 按 `TaskPushNotificationConfig.authentication` 向 webhook 自证，常见方案列 Bearer/OAuth2、API key、HMAC、mTLS — [Source](https://a2a-protocol.org/latest/topics/streaming-and-async/#a2a-server-security-when-sending-notifications-to-client-webhook)
- 同一指南的接收端建议：验签/token（如 JWT 对服务端公钥、HMAC、API key）、校验 `TaskPushNotificationConfig.token`、通知应带 timestamp 且过旧应拒、关键通知用 nonce/`jti` 防重放、以 JWKS 轮换非对称密钥 — [Source](https://a2a-protocol.org/latest/topics/streaming-and-async/#client-webhook-receiver-security-when-receiving-notifications-from-a2a-server)
- 同一指南给出非规范示例流程：`authentication.scheme="Bearer"` + JWT（`iss`/`aud`/`iat`/`exp`/`jti`/`taskId`、`kid`、JWKS endpoint）供接收端验签——这是示例模式，不是规范定义的签名 header/字段 — [Source](https://a2a-protocol.org/latest/topics/streaming-and-async/#example-asymmetric-key-flow-jwt-jwks)
- §14.1.1 媒体类型安全考虑另行 MUST：处理前按 schema 校验内容、sanitize 用户内容防注入、A2A 消息内文件引用 MUST 校验防 SSRF、敏感任务历史/工件须按数据保护法规保护 — [Source](https://a2a-protocol.org/latest/specification/#1411-applicationa2ajson)

### Inferences
- 滥用面是双向的：认证过的恶意客户端可把 agent 变成对内网的 POST 探针（SSRF），未认证的任意外部方也可伪造 webhook 通知；因此“服务端验 URL + 接收端验来源”缺一不可，单靠 `token` 字段的保密性不足以构成完整设计。
- 由于规范没有定义 signed-notification 的标准 header/签名算法/时间戳字段，声称“A2A 规范要求 HMAC 签名通知”是错误的；准确表述是：规范要求按选定 HTTP auth scheme 带凭据，指南建议 Bearer JWT+JWKS、HMAC 或 mTLS 等具体模式。
- In-task 授权是刻意留白的高风险扩展点：状态机只定义“需要授权时停下来问”，不定义授权对象、范围、过期与撤销，任何把 `AUTH_REQUIRED` 当作已授权信号的实现都违反 MUST NOT。

### Gaps
- 未检得规范对 gRPC metadata 中凭据如何编码、HTTP/2 头大小限制、以及 mTLS 客户端证书与 `Authorization` 并存优先级的细则；自定义 binding 必须自行补齐（见 §12.6 要求文档化认证集成 — [Source](https://a2a-protocol.org/latest/specification/#126-authentication-and-authorization)）。
- 未检得规范对 webhook 重定向跟随、DNS rebinding 的具体强制算法；§13.2 只给私网拒绝/allowlist 的 SHOULD 级措施，落地强度取决于实现。

## 官方文档中的威胁考量：冒充、恶意卡、注入、泄漏与不透明边界

### Takeaway
官方规范的威胁处理以“传输层认证 + 逐操作授权作用域 + 输入/File URL 校验 + 可选卡签名”为主，没有独立的 prompt-injection 威胁模型章节；恶意 Agent Card 通过自然语言字段影响选路、远程输出注入上游 agent 等风险主要出现在二级学术/行业分析中，应明确标注为非规范来源。

### Cited Findings
- A2A 定位为独立、潜在 opaque 的 agent 系统间标准，目标是在不访问彼此内部状态、记忆或工具的前提下安全交换信息 — [Source](https://a2a-protocol.org/latest/specification/#1-introduction)
- Guiding Principles 含 Opaque Execution：基于声明能力与交换信息协作，不共享内部想法、计划或工具实现 — [Source](https://a2a-protocol.org/latest/specification/#12-guiding-principles)
- 企业指南称 opacity 与标准 client-server 安全范式对齐：远程 agent 视作标准 HTTP 企业应用 — [Source](https://a2a-protocol.org/latest/topics/enterprise-ready/#enterprise-implementation-of-a2a)
- Agent Card 签名：MAY 用 RFC 7515 JWS 签名以保证真实性与完整性，签名允许客户端验证卡未被篡改且来自声称的提供方 — [Source](https://a2a-protocol.org/latest/specification/#84-agent-card-signing)
- 签名前 MUST 用 RFC 8785 (JCS) 规范化，MUST 排除 `signatures` 字段本身防循环依赖，且须遵 proto field-presence 语义决定省略/保留字段 — [Source](https://a2a-protocol.org/latest/specification/#841-canonicalization-requirements)
- `AgentCardSignature` 为 JWS JSON 形式：必填 `protected`（base64url header）与 `signature`，可选 `header` — [Source](https://a2a-protocol.org/latest/specification/#447-agentcardsignature)
- 验证方 MUST：从 `signatures` 取签名、以 `kid`/`jku` 或受信密钥库取公钥、删默认值、排除 `signatures`、以 RFC 8785 规范化、验签；SHOULD 在信任卡前至少验一签，公钥 SHOULD 经 HTTPS 取，MAY 维护受信提供方密钥库，过期/吊销密钥 MUST NOT 用于验证，可多签支持轮换 — [Source](https://a2a-protocol.org/latest/specification/#843-signature-verification)
- 发现/分发面：MUST 提供 Agent Card；客户端可经 well-known URI `https://{domain}/.well-known/agent-card.json`、registries/catalogs 或 direct configuration 获取 — [Source](https://a2a-protocol.org/latest/specification/#82-discovery-mechanisms)
- 敏感卡保护（官方指南）：含内部/受限 URL 或敏感 skill 描述时应考虑 authenticated extended cards、端点访问控制（mTLS/IP 限制/OAuth2）、registry 按身份选择性披露；强烈建议用带外动态凭据而非在卡内嵌静态秘密 — [Source](https://a2a-protocol.org/latest/topics/agent-discovery/#securing-agent-cards)
- Extended Agent Card：`GetExtendedAgentCard` MUST 要求认证，agent MUST 用公共卡声明的 scheme 认证请求，MAY 按身份返回不同内容，MUST 在返回特权信息前验权，SHOULD NOT 含可被利用的敏感信息（如内部服务 URL、未掩码凭据）— [Source](https://a2a-protocol.org/latest/specification/#133-extended-agent-card-access-control)
- §13.4 输入面：MUST 校验所有输入参数，SHOULD 限制消息/文件大小与复杂度、sanitize 或校验文件 content type、拒收意外 media type — [Source](https://a2a-protocol.org/latest/specification/#134-general-security-best-practices)
- §13.4 数据面：MUST 遵守适用数据保护法规，SHOULD 提供用户删除数据机制、制定留存策略、最小化敏感/个人数据日志；日志 MUST NOT 含凭据/个人数据除非必要且受保护 — [Source](https://a2a-protocol.org/latest/specification/#134-general-security-best-practices)
- 二级文献（非规范）：Hab­ler 等 arXiv 论文分析通过 AgentCard 字段（如 skill id/name）与 A2A Message Parts 嵌入 prompt injection、以及跨 agent 升级的风险，并提出上下文感知防御 — [Source](https://arxiv.org/html/2504.16902)
- 二级文献（非规范）：CSA 以 MAESTRO 框架威胁建模 A2A，称远程 agent 内容可操纵接收 agent 行为，agent 自主性放大无人工干预传播恶意消息的风险 — [Source](https://cloudsecurityalliance.org/blog/2025/04/30/threat-modeling-google-s-a2a-protocol-with-the-maestro-framework)

### Inferences
- 卡签名解决的是“卡在分发途中有没有被改、签名密钥是否延续”这一完整性问题；它不能证明 skill 描述是诚实的、端点背后真在做声称的事，也不能替代 TLS 服务器身份验证与调用方认证——三者是不同信任根。
- 规范对 prompt injection 的覆盖停留在通用层面（sanitize 用户内容、校验输入/文件类型）；把远程 agent 的 `text` Part 或卡的 `description`/`examples` 原样拼进本地 LLM 路由/执行提示，是规范之外的集成风险，须由客户端架构隔离（如结构化字段与指令分离、白名单选路、人工确认高危动作），官方未给出算法。
- “opaque” 同时是隐私特性与审计难点：你无法从协议层验证对方没把你发来的 Part 转交给工具/第三方；数据最小化与逐技能授权因此更重要（见企业节）。

### Gaps
- 官方规范/企业指南中未检得专门的 prompt-injection、agent impersonation 或 cross-agent data leakage 威胁模型章节；已检索到的系统性分析均为学术论文、CSA 等二级来源，报告须如此标注，不得写成规范要求。
- 未检得官方对卡签名密钥发现（`jku` 信任规则、提供方身份绑定、吊销列表格式）的完整信任模型；只有“或受信密钥库”“HTTPS 取公钥”“过期/吊销 MUST NOT 用”的原则。

## 企业部署考量：多租户、审计/可观测、隐私与合规、API 管理

### Takeaway
协议只提供路由与声明原语（`tenant`、`securityRequirements`、trace 友好型 HTTP 形态），租户隔离强度、审计留存、数据驻留完全由运营方与网关承担；官方企业指南是 SHOULD 级最佳实践合集，不是合规认证标准。

### Cited Findings
- 企业指南隐私条目（非规范）：实现者须意识到 Message/Artifact parts 的数据敏感性，按领域遵守 GDPR、CCPA、HIPAA 等法规，避免不必要的敏感信息交换，传输中用 TLS、持久化时按企业政策保护静态数据 — [Source](https://a2a-protocol.org/latest/topics/enterprise-ready/#data-privacy-and-confidentiality)
- 企业指南授权条目：基于已认证身份做细粒度授权，per-skill 控制（如 OAuth scopes 决定可调用技能），接触后端/数据库/工具前 MUST 强制授权，遵循 least privilege — [Source](https://a2a-protocol.org/latest/topics/enterprise-ready/#authorization)
- 企业指南可观测条目：client/server SHOULD 参与分布式追踪（如 OpenTelemetry 经标准 HTTP header 传 W3C Trace Context 的 trace/span id），日志含 `taskId`/`sessionId`/correlation id/trace context，SHOULD 暴露请求率、错误率、延迟、资源利用指标，并审计任务创建、关键状态变更、高影响操作 — [Source](https://a2a-protocol.org/latest/topics/enterprise-ready/#tracing-observability-and-monitoring)
- §13.4 审计/监控（规范 SHOULD/MUST 混合）：SHOULD 记录安全事件（认证失败、拒绝、异常请求）、监测异常模式、为敏感操作提供 audit trail；日志 MUST NOT 含凭据/个人数据（除非必要且受保护）— [Source](https://a2a-protocol.org/latest/specification/#134-general-security-best-practices)
- §13.4 还要求凭据作秘密管理：MUST 当秘密处理、仅经加密连接传输，SHOULD 轮换、SHOULD 实现吊销、SHOULD 记录认证失败并限流防暴力破解；所有操作 SHOULD 限流 — [Source](https://a2a-protocol.org/latest/specification/#134-general-security-best-practices)
- 多租户路由三选（官方指南）：① URL sub-path（如 `/billing`、`/support`，卡中各写 `supportedInterfaces[].url`）；② 以已有认证凭据路由（bearer claims 的 audience/scope、API key 映射）；③ body 的 `tenant` 字段做 opaque routing — [Source](https://a2a-protocol.org/latest/topics/multi-tenancy/#overview)
- `AgentInterface.tenant` 为 opaque string；设置时客户端 MUST 在发往该接口的每请求回显该值，未设置时 MUST 省略；其格式/语义由服务端运营方定义，协议不定义 — [Source](https://a2a-protocol.org/latest/specification/#446-agentinterface)
- 多 agent 同域时各 agent SHOULD 有独立 Agent Card，客户端分别以卡中 `supportedInterfaces`（含 `tenant`）通信 — [Source](https://a2a-protocol.org/latest/topics/multi-tenancy/#discovering-multiple-agents)
- v1.0 新增原生多租户：各请求 message 加 `tenant`，`AgentInterface` 加 `tenant`，per-request 提供并从 AgentInterface 继承，v0.3 无原生支持 — [Source](https://a2a-protocol.org/latest/whats-new-v1/#new-multi-tenancy-support)
- API 管理（官方指南建议）：对外/跨组织/大企业内暴露时高度推荐集成 API Management，收益为集中策略（认证授权、限流、配额）、流量管理、分析报表、开发者门户（含分发 Agent Card 与 onboarding）— [Source](https://a2a-protocol.org/latest/topics/enterprise-ready/#api-management-and-governance)
- 卡缓存：规范 §8.6 与发现指南建议用 `Cache-Control: max-age` + 由 `version`/内容哈希派生的 `ETag`，客户端过期后用条件请求；Extended Card 按会话级缓存（见 §13.3）— [Source](https://a2a-protocol.org/latest/topics/agent-discovery/#caching-considerations)

### Inferences
- `tenant` 是路由键而非授权证明：任何人都能在请求体写一个 tenant 字符串，真正的隔离必须靠 §13.1 的服务端授权作用域 + 凭据中的租户绑定（如 token audience/scope 或 mTLS 证书），把 tenant 字段本身当安全边界是误用。
- 可观测性在规范里只有 SHOULD 原则，没有强制的 traceparent 传播、日志字段 schema 或审计事件清单；“企业级可观测”实际依赖 HTTP 形态与网关/OpenTelemetry 生态，而非 A2A 载荷定义了完整遥测契约。
- 合规叙事（GDPR/CCPA/HIPAA、删除权、留存策略）全部停留在“实现者负责”层面；协议没有数据驻留声明字段、保留期字段或法定删除 RPC，因此不能宣称 A2A 本身提供数据驻留合规。

### Gaps
- 未检得官方关于数据驻留地域、跨境传输限制、特定行业（支付/医疗）留存期限的规范性要求；只有企业指南的通用合规提醒。
- 未检得官方的多租户隔离测试向量或“tenant 串扰”合规判据；TCK 将 tenant 传播准确性列为 `not-automatable`/MANUAL 项（见互操作节），说明自动化覆盖尚不完整。

## 互操作与合规：版本协商、扩展、能力发现、签名卡与 TCK

### Takeaway
互操作靠三套显式机制：`A2A-Version`（Major.Minor、版本不支持即报错、无静默回退）、`supportedInterfaces` 逐接口版本/绑定声明、`A2A-Extensions` 的 URI 版本化协商（required 扩展不满足即拒）；官方有 TCK 但签名验证等关键项为人工核查。Registry 无标准 API，签名卡为可选完整性机制而非官方 verified registry 制度。

### Cited Findings
- 版本标识只用 Major.Minor（如 `1.0`），patch 号不影响兼容、SHOULD NOT 出现在请求/响应/卡中、协商时 MUST 不考虑 — [Source](https://a2a-protocol.org/latest/specification/#36-versioning)
- 客户端 MUST 每请求发送 `A2A-Version`（0.3 客户端例外：空 header 视为 0.3），也可改以请求参数提供 — [Source](https://a2a-protocol.org/latest/specification/#361-client-responsibilities)
- 服务端 MUST 按所请求 `A2A-Version`（Major.Minor）语义处理，不支持 MUST 返回 `VersionNotSupportedError`，空值 MUST 解释为 0.3，可在同/不同 URL 暴露多版本接口 — [Source](https://a2a-protocol.org/latest/specification/#362-server-responsibilities)
- 工具/SDK MUST 提供协商传输与协议版本的机制；需要新特性的客户端应配置为请求特定版本、避免静默回退旧版本 — [Source](https://a2a-protocol.org/latest/specification/#363-tooling-support)
- `supportedInterfaces` 为有序列表、首项优先，客户端 MUST 解析后按偏好选首个支持的传输、用其 URL，并精确回显该 `AgentInterface.tenant` — [Source](https://a2a-protocol.org/latest/specification/#832-client-protocol-selection)
- 三种核心 binding（JSONRPC、GRPC、HTTP+JSON）须功能等价：语义、结果、错误映射（含 `VersionNotSupportedError` 的 -32009/`FAILED_PRECONDITION`/`400`）、认证方案一致 — [Source](https://a2a-protocol.org/latest/specification/#51-functional-equivalence-requirements)
- 自定义 binding MUST 在其规范中处理安全、文档化认证集成与凭据传输，并 SHOULD 遵循标准 binding 安全原则 — [Source](https://a2a-protocol.org/latest/specification/#134-general-security-best-practices)
- 扩展由 URI 标识、可加数据/要求/RPC 方法/状态机；Agent 在 `AgentCapabilities.extensions[]` 以 `AgentExtension{uri, description, required, params}` 声明 — [Source](https://a2a-protocol.org/latest/topics/extensions/#extension-declaration)
- `required: true` 表示客户端必须理解并遵守；data-only 扩展不应标 required；客户端未激活 required 扩展或未遵其协议时 agent 应拒绝 — [Source](https://a2a-protocol.org/latest/topics/extensions/#required-extensions)
- 激活靠请求 `A2A-Extensions` header（逗号分隔 URI），不受支持的可被忽略，响应 SHOULD 以同 header 回显实际激活者；客户端负责激活 required 依赖扩展 — [Source](https://a2a-protocol.org/latest/topics/extensions/#extension-activation)
- 扩展版本化：以 URI（宜含 `/v1`）作版本标识，破坏性变更 MUST 用新 URI；客户端请求版本不被支持时 agent SHOULD 忽略该激活且 MUST NOT 回退其他版本 — [Source](https://a2a-protocol.org/latest/topics/extensions/#implementation-considerations)
- 扩展安全：新字段/参数/方法 MUST 严格校验并视作不可信输入；标 required 须审慎（仅核心功能/安全，如消息签名扩展）；新增方法 MUST 受与核心方法相同的认证授权，MUST NOT 绕过主安全控制 — [Source](https://a2a-protocol.org/latest/topics/extensions/#implementation-considerations)
- 扩展限制：不得改核心数据结构定义或给 enum 加新值，应放 `metadata` 或用现有 enum+metadata 标注语义 — [Source](https://a2a-protocol.org/latest/topics/extensions/#limitations)
- 官方扩展治理：官方扩展用 `https://a2a-protocol.org/extensions/` 前缀与 `a2aproject` 下 `ext-` 仓库（实验为 `experimental-ext-`），URI 是标识符不预期 HTTP 访问 — [Source](https://a2a-protocol.org/latest/topics/extensions/#extension-governance)
- 能力发现的 registry 路径：curated registry 支持按 skill/tag 查卡、集中治理与信任框架，但现行规范未规定 registry 标准 API，需自建/维护 — [Source](https://a2a-protocol.org/latest/topics/agent-discovery/#2-curated-registries-catalog-based-discovery)
- 未来方向（官方指南）：社区在探索标准化 registry 交互与高级发现协议（Future Considerations）— [Source](https://a2a-protocol.org/latest/topics/agent-discovery/#future-considerations)
- §12.8 对自定义 binding 的互操作测试只给原则：对标准 binding 验证行为、记录差异、给示例报文、测错误/大载荷/长任务边界 — [Source](https://a2a-protocol.org/latest/specification/#128-interoperability-testing)
- 官方 TCK（a2aproject/a2a-tck）覆盖 gRPC/JSON-RPC/HTTP+JSON，以 RFC 2119 分级：MUST 硬失败、SHOULD 为 xfail 不阻塞兼容、MAY 未声明能力则 skip，可按 `--level must|should|may` 与 `--transport` 过滤 — [Source](https://github.com/a2aproject/a2a-tck#compatibility-levels)
- TCK 报告生成 `compatibility.json/html`、pytest HTML、JUnit XML；被标记 `not-automatable` 的要求（包括 signed-card verification、client tenant propagation）记为 MANUAL 且永不计通过，自动 100% 在 manual 未决时也不能宣称完全 conformance — [Source](https://github.com/a2aproject/a2a-tck#reports)
- TCK 默认以 vendored 1.0.1 的 HTTP+JSON media-type 为建议校验基线，可用 `--media-type-spec-version 1.0.0` 切回，但这只改 media-type 检查、不改其余规范版本选择 — [Source](https://github.com/a2aproject/a2a-tck#quick-start)

### Inferences
- 版本策略是“显式失败而非静默降级”：`A2A-Version` 不被支持返回 `VersionNotSupportedError`、扩展版本不匹配不回退、SDK 被建议避免自动落旧版。这降低了互操作事故，但要求部署方长期维护多接口/多版本端点，兼容窗口由服务端 UI 版本决定，而非单个全局版本字段（v1.0 已把 `protocolVersion` 从卡顶层移到每 `AgentInterface`）。
- 签名卡的生态位置是“可选防篡改 + 理想信任锚”，不是官方准入制度：规范只定义语法与验证算法，密钥信任、提供方身份绑定、registry 准入均无标准；TCK 也把签名验证放在 manual 范畴。把“有签名”读成“已验证供应商”会高估保证强度。
- Registry 目前是部署形态而非协议对象：规范只把 well-known/registry/direct 三种发现来源并列，registry 的查询、验签、选择性披露都无标准 wire 格式，跨厂商 registry 互操作在现行规范内不存在。

### Gaps
- 未检得官方 verified registry / 供应商准入分级（如 bronze/silver）的规范定义；市面 a2a-registry 等为第三方目录，其“verified”等级不属于 Linux Foundation 规范。
- 未检得官方认证计划、徽章授予或 TCK 分数阈值（例如多少分可宣称合规）的正式规则；TCK 自身只定义 MUST/SHOULD/MAY 的通过行为与 manual 待决状态。
- “What's New”示例代码中仍有按 `agentCard.extensions`（而非 `capabilities.extensions`）过滤 required 扩展的片段，与规范结构不符，引用时须以 §4.4.3 为准。

## 与 MCP、OpenAPI、OAuth/OIDC 的关系与企业栈组合

### Takeaway
官方定位是互补而非竞争：A2A 横向连接 agent、MCP 纵深连接工具；安全栈则明确复用 OpenAPI 3.2 方案对象与标准 OAuth2/OIDC，凭据获取与用户身份留在 A2A 之外，A2A 只消费声明与提交的 header 凭据。

### Cited Findings
- MCP 负责 agent 使用工具/资源（结构化输入输出、常为近无状态的原语），A2A 负责 agent 间发现、协商与有状态多轮协作；两者组合的官方图景是“A2A 连 agent 之间，MCP 连各 agent 自己的工具” — [Source](https://a2a-protocol.org/latest/topics/a2a-and-mcp/#a2a--mcp-complementary-protocols-for-agentic-systems)
- A2A Server 可将部分技能暴露为 MCP-compatible resources，适合定义良好、可工具式无状态调用的技能；但 A2A 的强项仍是有状态协作伙伴模式，常超出单次 tool call — [Source](https://a2a-protocol.org/latest/topics/a2a-and-mcp/#representing-a2a-agents-as-mcp-resources)
- 规范 Appendix B 同样区分：MCP 标准工具连接、A2A 作为应用层协议让独立 opaque agent 以 peers 协作并管理共享任务 — [Source](https://a2a-protocol.org/latest/specification/#appendix-b-relationship-to-mcp-model-context-protocol)
- `SecurityScheme` 明示基于 OpenAPI 3.2 Security Scheme Object（链接 OAS v3.2.0 锚点）作判别联合 — [Source](https://a2a-protocol.org/latest/specification/#451-securityscheme)
- 企业指南称认证委托标准 web 机制，主要依赖 HTTP header 与 OAuth2/OpenID Connect，需求由 Agent Card 声明、对齐 OpenAPI 规范，凭据须以标准 HTTP header 发送 — [Source](https://a2a-protocol.org/latest/topics/enterprise-ready/#authentication)
- Linux Foundation 2026 年通稿称 A2A 与 MCP 为互补标准（前者定义 agent 间跨组织边界沟通协调、后者定义 agent 连内部工具/数据源），v1.0 引入多协议支持、企业级多租户、现代化安全流程、Signed Agent Cards，并称已进入生产使用、150+ 组织支持 — [Source](https://www.linuxfoundation.org/press/a2a-protocol-surpasses-150-organizations-lands-in-major-cloud-platforms-and-sees-enterprise-production-use-in-first-year)
- 同一通稿称 roadmap（含 interoperability specification、registry consolidation、扩大测试工具、安全与部署最佳实践）指向未来工作 — [Source](https://www.linuxfoundation.org/press/a2a-protocol-surpasses-150-organizations-lands-in-major-cloud-platforms-and-sees-enterprise-production-use-in-first-year)

### Inferences
- 企业栈中的自然分工是：IdP/网关做 OAuth2/OIDC 颁发与校验、API Management 做策略与配额、A2A 层只声明方案并把任务语义绑到 opaque agent；但这恰意味着 A2A 本身没有跨企业的联邦身份、token exchange 或 on-behalf-of 链的规范算法，链式调用的身份传播须靠扩展、网关或各集成商约定。
- OpenAPI 复用使既有 OpenAPI 工具链可解析安全声明，但 v1.0 的派别联合字段名（如 `httpAuthSecurityScheme`）与 OpenAPI 3.2 的 `type: http`+`scheme` 并不完全同构，导入导出需做映射，不能假定无损透传。

### Gaps
- 未检得官方的 OAuth token exchange、JWT 嵌套/下行委派（delegation）、或 MCP 与 A2A 之间凭据透传的规范流程；只有 in-task authorization 的原则与风险提示。
- 未检得企业级互操作蓝图（如网关处理 `A2A-Version` 路由、mTLS 终止、签名卡验签的生产参考配置）；官方只给原则级指南与 TCK，落地配置仍属部署方自证。
