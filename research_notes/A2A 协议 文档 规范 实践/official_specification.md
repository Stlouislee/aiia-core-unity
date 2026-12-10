# A2A (Agent2Agent) 协议官方文档与核心规范（截至 2026 年）

## Q1: A2A 是什么、由谁创建/管理、何时发布、当前版本与成熟度？

### Takeaway
A2A 是 Google 于 2025 年 4 月发布的 agent 间互操作开放标准，2025 年 6 月转入 Linux Foundation 治理，2026 年 8 月被 Agentic AI Foundation (AAIF) 接受为 Growth Stage 项目；当前稳定规范为 v1.0.0（2026-03-12），其后有不影响兼容性的 v1.0.1 patch 发布。

### Cited Findings
- A2A 全称 Agent2Agent Protocol，官方定义为“facilitate communication and interoperability between independent, potentially opaque AI agent systems”，即在不访问对方 internal state / memory / tools 前提下实现通信与协作的开放标准 — [Specification §1](https://a2a-protocol.org/latest/specification/)
- Google 于 2025 年 4 月 9 日在 Cloud Next 发布 A2A，称与 50 多个技术伙伴共同推出，目标是让不同框架/厂商的 agents 能安全交换信息、协调行动 — [Google Developers Blog, 2025-04-09](https://developers.googleblog.com/en/a2a-a-new-era-of-agent-interoperability)
- Linux Foundation 于 2025 年 6 月 23 日宣布成立 Agent2Agent 项目，称该协议由 Google 创建、捐赠其 spec/SDKs/tooling，并强调 vendor-neutral 治理 — [Linux Foundation press release](https://www.linuxfoundation.org/press/linux-foundation-launches-the-agent2agent-protocol-project-to-enable-secure-intelligent-communication-between-ai-agents)
- Google 捐赠公告称新实体创始成员包括 Amazon Web Services、Cisco、Google、Microsoft、Salesforce、SAP、ServiceNow，且当时支持公司已超过 100 家 — [Google Cloud donates A2A to Linux Foundation](https://developers.googleblog.com/en/google-cloud-donates-a2a-to-linux-foundation/)
- 官方仓库现为 `a2aproject/A2A`（早期为 `google/A2A`），主页为 https://a2a-protocol.org，许可证 Apache-2.0 — [GitHub a2aproject/A2A](https://github.com/a2aproject/A2A)
- 规范页顶部标注 “Latest Released Version `1.0.0`”，前序版本为 `0.3.0`、`0.2.6`、`0.1.0` — [Specification](https://a2a-protocol.org/latest/specification/)
- GitHub Releases 显示 `v1.0.0` 发布于 2026-03-12、`v1.0.1` 发布于 2026-05（2026-05-26，spec bug fixes），以及 `0.3.0` 于 2025-07-30 — [GitHub Releases](https://github.com/a2aproject/A2A/releases)
- 官方 v1.0 发布博客（2026-03-12）称 v1.0 是 “first stable, production-ready version”，并称由含 AWS、Cisco、Google、IBM Research、Microsoft、Salesforce、SAP、ServiceNow 代表的技术指导委员会引导 — [A2A Protocol Ships v1.0](https://a2a-protocol.org/latest/blog/2026/03/12/a2a-protocol-ships-v10-production-ready-standard-for-agent-to-agent-communication/)
- 2026-08-27 博客称 A2A 已被接受为 Agentic AI Foundation (AAIF) 的 Growth Stage 项目，与 MCP 等 sibling projects 并列，且 AAIF 为 Linux Foundation-directed — [A2A joins the Agentic AI Foundation](https://a2a-protocol.org/latest/blog/2026/08/27/a-new-chapter-for-a2a-joining-the-agentic-ai-foundation/)
- v1.0 的规范以 `specification/a2a.proto` 为单一权威定义（normative source of truth），生成 JSON 为非规范构建产物 — [Specification §1.4](https://a2a-protocol.org/latest/specification/)
- v1.0 结构为三层：Layer 1 Canonical Data Model（proto 定义的 Task/Message/AgentCard/Part/Artifact/Extension）、Layer 2 Abstract Operations、Layer 3 Protocol Bindings（JSON-RPC、gRPC、HTTP/REST）— [Specification §1.3](https://a2a-protocol.org/latest/specification/)
- 版本协商使用 `Major.Minor`（如 `1.0`），patch 版本不影响兼容性且不应出现在请求/Agent Card 中 — [Specification §3.6](https://a2a-protocol.org/latest/specification/)

### Inferences
- 规范页写 “Latest Released Version 1.0.0” 与 GitHub 已有 `v1.0.1` 并不冲突：1.0.1 为 patch 修复，按 §3.6 patch 不影响协议兼容性，撰写报告时应表述为“稳定主版本 v1.0，最新 patch 1.0.1（2026-05）”。
- 治理链为 Google 发起 → Linux Foundation 项目（2025-06）→ AAIF Growth Stage 项目（2026-08），AAIF 本身由 Linux Foundation 方向引导；引用“Linux Foundation 托管”需注明时间点，避免与 2026 年 8 月后状态混淆。
- 提问中常见的 `url`/`preferredTransport`/`authentication` 等字段名属于 v0.3 及更早形态，不能直接当作 v1.0 AgentCard 字段引用（见 Q3 的 v1 字段表）。

### Gaps
- 未找到 AAIF 对 A2A 的完整治理章程细则一手文本；目前只能确认“Growth Stage 项目 + Linux Foundation-directed AAIF”的官方博客表述。
- 规范正文 §1.4 一处写 `spec/a2a.proto`，而 §5.7 与仓库实际路径写 `specification/a2a.proto`；以仓库路径为准，引用规范原文路径时需留意该不一致。

## Q2: A2A 解决什么问题——agent-to-agent 互操作、opaque agents、企业多 agent 系统？

### Takeaway
A2A 解决的不是“单个 agent 如何用工具”，而是“异构、互不透明的 agents 如何发现彼此能力、协商交互方式、委派并追踪长时任务”，核心约束是 opaque execution：不共享内部推理、记忆与工具实现。

### Cited Findings
- 官方目标为使 agents 能 discover capabilities、negotiate modalities（text/files/structured data）、manage collaborative tasks，并 secure 地交换信息以达成用户目标，而无需访问彼此 internal state、memory 或 tools — [Specification §1](https://a2a-protocol.org/latest/specification/)
- 关键目标包括 Interoperability、Collaboration、Discovery、Flexibility（同步请求/流式/异步 push）、Security（企业级标准 web 安全实践）、Asynchronicity（长时任务与 human-in-the-loop）— [Specification §1.1](https://a2a-protocol.org/latest/specification/)
- 指导原则包括 Simple（复用 HTTP、JSON-RPC 2.0、Server-Sent Events）、Enterprise Ready（authn/authz、安全、隐私、tracing、monitoring）、Async First、Modality Agnostic、Opaque Execution — [Specification §1.2](https://a2a-protocol.org/latest/specification/)
- Google 发布文强调企业正部署跨 siloed data systems/applications 的自主 agents，需要 dynamic multi-agent ecosystem 与跨厂商互操作，并称此可降低长期成本 — [Google Developers Blog](https://developers.googleblog.com/en/a2a-a-new-era-of-agent-interoperability)
- 官方 “What is A2A?” 将问题归纳为：把 agent 包成 tool 效率低（wrapping 限制协商能力）、每对 agent 都需 custom point-to-point integration、难以动态发现能力等 — [What is A2A?](https://a2a-protocol.org/latest/topics/what-is-a2a/)
- 三个核心角色为 User（人类操作者或自动化服务）、A2A Client / Client Agent（代表 user 发起请求的 agent/应用）、A2A Server / Remote Agent（暴露 A2A endpoint 的远程 agent，对 client 而言是 opaque black-box）— [Core Concepts](https://a2a-protocol.org/latest/topics/key-concepts/)
- 交互机制包括 Request/Response + polling、Streaming with SSE、Push Notifications（server 向 client 提供的 webhook 发起 POST），以覆盖长时/断连场景 — [Core Concepts](https://a2a-protocol.org/latest/topics/key-concepts/)
- 官方首页定位为 “communication and interoperability between opaque agentic applications”，并列出 Interoperability、Complex Workflows、Secure & Opaque、Works with MCP、Extensible 五大特性 — [A2A Protocol home](https://a2a-protocol.org/latest/)

### Inferences
- A2A 的设计假设是 agent 是有自主性、可能跨组织边界、内部实现私有（IP/安全）的系统，因此协议只约定对外可验证的 capability 声明、任务状态机与内容交换格式，不约定内部 planner/memory/tool 结构。
- “Async First + push/streaming/polling 三种结果交付”说明其主要场景是可能持续数分钟至数天、需要中途澄清或 human-in-the-loop 的委派任务，而非单次函数调用。

### Gaps
- 官方文档未给出 agent 间互操作成功率、延迟等量化效果数据；企业收益类表述（如降本、提效）目前仅有发布方定性陈述，无独立一手量化依据。

## Q3: 核心概念与规范对象——AgentCard、Task 生命周期、Message、Part、Artifact、roles、metadata、extensions？

### Takeaway
v1.0 核心模型为 `Task`（有状态工作单元）+ `Message`（`ROLE_USER`/`ROLE_AGENT` 发送的一轮通信，含一个或多个 `Part`）+ `Artifact`（任务产出）；`Part` 在 v1.0 已统一为 `text`/`raw`/`url`/`data` 四选一并带 `mediaType`，`AgentCard` 则改用 `supportedInterfaces[]` 取代旧的 `url`/`preferredTransport`。

### Cited Findings
- 核心术语定义：Agent Card 为 server 发布的 JSON metadata document（身份、能力、skills、endpoint、auth 要求）；Message 含 `role`（`"user"`/`"agent"` 为旧版概念描述）与一个或多个 Parts；Task 以唯一 ID 标识、有定义生命周期；Part 是 Message/Artifact 中最小内容单元；Artifact 是任务输出 — [Specification §2.2](https://a2a-protocol.org/latest/specification/)
- `Task` 字段：`id`（Yes，server 生成，示例 UUID）、`contextId`（No）、`status`（Yes，`TaskStatus`）、`artifacts`（No）、`history`（No，`Message[]`）、`metadata`（No，key/value 对象）— [Specification §4.1.1](https://a2a-protocol.org/latest/specification/)
- `TaskStatus` 字段：`state`（Yes，`TaskState`）、`message`（No，关联 Message）、`timestamp`（No，ISO 8601）— [Specification §4.1.2](https://a2a-protocol.org/latest/specification/)
- `TaskState` v1.0 枚举（SCREAMING_SNAKE_CASE + `TASK_STATE_` 前缀）：`TASK_STATE_UNSPECIFIED`（未知/不确定）、`TASK_STATE_SUBMITTED`、`TASK_STATE_WORKING`、`TASK_STATE_COMPLETED`（terminal）、`TASK_STATE_FAILED`（terminal）、`TASK_STATE_CANCELED`（terminal）、`TASK_STATE_INPUT_REQUIRED`（interrupted）、`TASK_STATE_REJECTED`（terminal）、`TASK_STATE_AUTH_REQUIRED`（interrupted）— [Specification §4.1.3](https://a2a-protocol.org/latest/specification/)
- 旧版 kebab-case 映射：`submitted`→`TASK_STATE_SUBMITTED`、`working`→`TASK_STATE_WORKING`、`completed`→`TASK_STATE_COMPLETED`、`failed`→`TASK_STATE_FAILED`、`canceled`→`TASK_STATE_CANCELED`、`rejected`→`TASK_STATE_REJECTED`、`input-required`→`TASK_STATE_INPUT_REQUIRED`、`auth-required`→`TASK_STATE_AUTH_REQUIRED`；`TASK_STATE_UNSPECIFIED` 对应旧的 unknown 语义 — [What's New in v1.0](https://a2a-protocol.org/latest/whats-new-v1/)
- `Message` 字段：`messageId`（Yes）、`contextId`（No）、`taskId`（No）、`role`（Yes）、`parts`（Yes）、`metadata`（No）、`extensions`（No，extension URI 数组）、`referenceTaskIds`（No）— [Specification §4.1.4](https://a2a-protocol.org/latest/specification/)
- `Role` v1.0 枚举：`ROLE_UNSPECIFIED`、`ROLE_USER`（client→server）、`ROLE_AGENT`（server→client）；旧值 `"user"`/`"agent"` 已变更 — [Specification §4.1.5](https://a2a-protocol.org/latest/specification/)
- `Part` v1.0 为统一类型，必须恰含 `text` / `raw`（JSON 编码为 base64）/ `url` / `data`（任意 JSON 值）之一，另可带 `metadata`、`filename`、`mediaType`（适用于所有 part 类型，如 `text/plain`、`application/json`、`image/png`）— [Specification §4.1.6](https://a2a-protocol.org/latest/specification/)
- v1.0 移除了旧的 `TextPart`/`FilePart`/`DataPart` 分立类型与 `kind` discriminator，内容类型改由出现哪个字段判定，旧 `file.fileWithUri`/`file.mimeType` 改为顶层 `url`/`raw` 与 `mediaType` — [What's New in v1.0](https://a2a-protocol.org/latest/whats-new-v1/)
- `Artifact` 字段：`artifactId`（Yes，同一 task 内唯一）、`name`（No）、`description`（No）、`parts`（Yes，至少一个 `Part`）、`metadata`（No）、`extensions`（No）— [Specification §4.1.7](https://a2a-protocol.org/latest/specification/)
- Messages 与 Artifacts 分工：Message 用于发起任务、澄清、状态通知与交互，不应承载任务正式输出；输出应以 Task 关联的 Artifacts 返回 — [Specification §3.7](https://a2a-protocol.org/latest/specification/)
- Agent 的回复可以是直接 `Message`（即时、无状态）或 `Task`（长时、有状态、需跟踪进度/中断态）；终态（completed/canceled/rejected/failed）后不可再向该 Task 发消息，后续 refinement 必须以同 `contextId` 新建 Task — [Life of a Task](https://a2a-protocol.org/latest/topics/life-of-a-task/)
- `contextId` 用于在多个 Task 与独立 Message 间保持会话连续性；`referenceTaskIds` 用于提示新消息引用既往 Task 的结果做 refinement — [Life of a Task](https://a2a-protocol.org/latest/topics/life-of-a-task/)
- 流式事件为 `TaskStatusUpdateEvent`（`taskId`、`contextId`、`status`、`metadata`）与 `TaskArtifactUpdateEvent`（`taskId`、`contextId`、`artifact`、`append`、`lastChunk`、`metadata`）；v1.0 移除了 `kind` 与 `final` 字段，改用流关闭表示终态 — [Specification §4.2](https://a2a-protocol.org/latest/specification/)
- 抽象操作（与 binding 无关）包括 Send Message、Send Streaming Message、Get Task、List Tasks、Cancel Task、Subscribe to Task、Create/Get/List/Delete Task Push Notification Config、Get Extended Agent Card；三类 binding 映射分别为 JSON-RPC 方法（如 `SendMessage`）、gRPC 方法、HTTP+JSON REST 端点（如 `POST /message:send`、`GET /tasks/{id}`）— [Specification §3.1 / §5.3](https://a2a-protocol.org/latest/specification/)
- `SendMessage` 的返回为 `Task` 或直接 `Message`，且必须立即返回（blocking 或 non-blocking），出错情形包括 `ContentTypeNotSupportedError`、`UnsupportedOperationError`（终态 Task）、`TaskNotFoundError` — [Specification §3.1.1–3.1.2](https://a2a-protocol.org/latest/specification/)
- `metadata` 在 Task/Message/Part/Artifact/流事件中均为可选 key/value 对象，用于扩展上下文，核心语义不依赖它 — [Specification §4.1](https://a2a-protocol.org/latest/specification/)

#### AgentCard（v1.0）
- `AgentCard` 字段：`name`（Yes）、`description`（Yes）、`supportedInterfaces`（Yes，`AgentInterface[]`，有序，首项为首选）、`provider`（No，`AgentProvider`）、`version`（Yes，agent 自身版本如 `"1.0.0"`）、`documentationUrl`（No）、`capabilities`（Yes，`AgentCapabilities`）、`securitySchemes`（No，`map<string, SecurityScheme>`）、`securityRequirements`（No）、`defaultInputModes`（Yes，media types 数组）、`defaultOutputModes`（Yes）、`skills`（Yes，`AgentSkill[]`）、`signatures`（No，JWS 签名数组）、`iconUrl`（No）— [Specification §4.4.1](https://a2a-protocol.org/latest/specification/)
- `AgentInterface` 字段：`url`（Yes；HTTP 系须为绝对 HTTPS URL，gRPC 为 `hostname:port`）、`protocolBinding`（Yes，开放字符串，核心值为 `JSONRPC`/`GRPC`/`HTTP+JSON`）、`tenant`（No，不透明路由字符串）、`protocolVersion`（Yes，如 `"0.3"`/`"1.0"`）— [Specification §4.4.6](https://a2a-protocol.org/latest/specification/)
- v1.0 Breaking Change：`protocolVersion` 从 AgentCard 顶层移入每个 `AgentInterface`；`preferredTransport` 与 `additionalInterfaces` 合并进 `supportedInterfaces[]`；顶层 `url` 取消，主端点为 `supportedInterfaces[0].url` — [What's New in v1.0](https://a2a-protocol.org/latest/whats-new-v1/)
- `AgentCapabilities` 字段：`streaming`（No，boolean）、`pushNotifications`（No，boolean）、`extensions`（No，`AgentExtension[]`）、`extendedAgentCard`（No，boolean；由旧顶层 `supportsAuthenticatedExtendedCard` 移入）— [Specification §4.4.3](https://a2a-protocol.org/latest/specification/)
- `AgentSkill` 字段：`id`（Yes）、`name`（Yes）、`description`（Yes）、`tags`（Yes，string 数组）、`examples`（No）、`inputModes`（No，覆盖默认输入 media types）、`outputModes`（No）、`securityRequirements`（No）— [Specification §4.4.5](https://a2a-protocol.org/latest/specification/)
- `AgentProvider` 字段：`url`（Yes）、`organization`（Yes）— [Specification §4.4.2](https://a2a-protocol.org/latest/specification/)
- `securitySchemes` 的 `SecurityScheme` 为恰含其一的判别联合：`apiKeySecurityScheme`、`httpAuthSecurityScheme`、`oauth2SecurityScheme`、`openIdConnectSecurityScheme`、`mtlsSecurityScheme`（基于 OpenAPI 3.2 Security Scheme Object）— [Specification §4.5.1](https://a2a-protocol.org/latest/specification/)
- AgentCard 顶层不存在通用 `authentication` 字段（旧版/非规范指南曾如此描述）；v1.0 用 `securitySchemes` + `securityRequirements` 声明认证，push 通知另有独立的 `AuthenticationInfo`（`scheme` + `credentials`）— [Specification §4.4.1 / §4.3.2](https://a2a-protocol.org/latest/specification/)
- OAuth2 flows：v1.0 移除 implicit/password（spec 表中标 Deprecated），新增 Device Code（RFC 8628）与 Authorization Code 的 `pkceRequired`，并保留 client credentials — [What's New in v1.0](https://a2a-protocol.org/latest/whats-new-v1/)
- `AgentCardSignature` 为 RFC 7515 JWS 结构（`protected`、`signature`、可选 `header`），签名对象须先按 RFC 8785 JCS 规范化并排除 `signatures` 字段本身 — [Specification §4.4.7 / §8.4](https://a2a-protocol.org/latest/specification/)

#### Extensions（规范层概念）
- Extensions 用于在不改核心协议下提供额外能力/厂商特性，路径为社区实验 → 标准化进入核心 — [Specification §4.6](https://a2a-protocol.org/latest/specification/)
- 声明位置：AgentCard 的 `capabilities.extensions` 数组，元素 `AgentExtension` 含 `uri`、`description`、`required`、`params` — [Specification §4.4.4](https://a2a-protocol.org/latest/specification/)
- 启用/承载位置：Message 与 Artifact 的 `extensions`（URI 数组）+ `metadata` 中以 extension URI 为键的强类型数据；client 通过 binding 机制（如 `A2A-Extensions` header）opt-in — [Specification §4.6.1–4.6.2](https://a2a-protocol.org/latest/specification/)
- 版本与兼容：extension URI 应含版本信息，breaking change 必须换新 URI；client 请求服务器不支持的 extension 时，可选（`required=false`）应忽略继续，必选（`required=true`）必须报错，不得自动回退旧版本 — [Specification §4.6.3](https://a2a-protocol.org/latest/specification/)

### Inferences
- 提问清单中的 `submitted/working/input-required/...` 与 `user/agent`、`kind=text/file/data`、`url/preferredTransport` 均为 v0.3 及以前的线速表示；面向 v1.0 的实现/报告必须使用 `TASK_STATE_*`、`ROLE_*`、统一 `Part`、以字段存在性判别。旧值仍可作为“历史版本对照”出现，但不能标为当前规范。
- `TASK_STATE_UNSPECIFIED` 在 proto 语义上是“unknown/indeterminate”，对应旧描述的 `unknown`；它不是一个可被 client 主动请求的正常生命周期步。
- 终态不可变（terminal Task 不可再发消息、refinement 必须新 Task）是刻意设计：以 `contextId` + `referenceTaskIds` + 新 `artifactId`（同 `name`）实现可追溯的版本化工作单元。

### Gaps
- 未逐字核查 `specification/a2a.proto` 每个字段的 field number 与 `google.api.field_behavior` 注解；撰写实现级报告时应回 proto 原文（normative）复核，而非仅靠本文档的表格转述。
- OAuth flows 在规范 §4.5.7 表中仍列 `implicit`/`password` 并标注 Deprecated，与 “What's New” 所称 “Removed” 口径略有差别；正式引用时应注明显式 deprecated 而非断言 proto 已删除。

## Q4: 发现与能力协商如何运作（含 `/.well-known/agent-card.json` 路径变化）？

### Takeaway
发现以 Agent Card 为中心，走三种路径：well-known URI（`https://{domain}/.well-known/agent-card.json`，v1.0 未改此路径）、curated registry、direct/private configuration；能力协商靠卡内 `supportedInterfaces` 顺序 + `protocolVersion` + `A2A-Version` header 与 `defaultInputModes`/`defaultOutputModes`（可被 skill 级 `inputModes`/`outputModes` 覆盖）。

### Cited Findings
- 规范要求 A2A Server 必须使 Agent Card 可用，客户端据此发现合适 agent 并配置交互 — [Specification §8.1](https://a2a-protocol.org/latest/specification/)
- 三种发现机制：Well-Known URI `https://{server_domain}/.well-known/agent-card.json`、Registries/Catalogs（策展目录查询）、Direct Configuration（预配置 URL/内容）— [Specification §8.2](https://a2a-protocol.org/latest/specification/)
- Well-Known URI 遵循 RFC 8615，流程为已知域名后 HTTP GET 该标准路径获取 JSON Agent Card，适合公开/broad discovery — [Agent Discovery](https://a2a-protocol.org/latest/topics/agent-discovery/)
- Curated registry 由中间服务维护 Agent Card 集合，client 按 skills/tags 等条件查询，规范未定义 registry 标准 API — [Agent Discovery](https://a2a-protocol.org/latest/topics/agent-discovery/)
- 路径变更史：`0.3.0` Breaking Change 将 well-known 路径由 `agent.json` 改为 `agent-card.json` — [GitHub Releases v0.3.0](https://github.com/a2aproject/A2A/releases)
- v1.0 未改变 well-known 路径，仍为 `/.well-known/agent-card.json`；且 §14.3 含 Well-Known URI Registration — [Specification §8.2 / §14.3](https://a2a-protocol.org/latest/specification/)
- Agent Card 承担：identity（`name`/`description`/`provider`）、endpoint（接口 URL 集合）、capabilities（如 streaming/pushNotifications）、authentication schemes、skills（含 `inputModes`/`outputModes`/`examples`）— [Agent Discovery](https://a2a-protocol.org/latest/topics/agent-discovery/)
- 协议声明要求：`supportedInterfaces` 应按偏好顺序声明全部支持组合，首项为首选；client 须解析后选择第一个自己支持的 transport、用其 URL、并在每个请求带上该 interface 的 `tenant`（若有）— [Specification §8.3](https://a2a-protocol.org/latest/specification/)
- 协商失败处理：纯媒体类型不支持返回 `ContentTypeNotSupportedError`；客户端应发 `A2A-Version`（Major.Minor，如 `1.0`）header，不支持则 server 返回 `VersionNotSupportedError`，空值按 0.3 解释 — [Specification §3.1.1 / §3.6](https://a2a-protocol.org/latest/specification/)
- 输入/输出模态协商：AgentCard 用 `defaultInputModes`/`defaultOutputModes`（media types）声明全体默认，`AgentSkill.inputModes`/`outputModes` 可逐 skill 覆盖；Part 的 `mediaType` 字段承载实际内容类型据以继续协商 — [Specification §4.4.1 / §4.4.5](https://a2a-protocol.org/latest/specification/)
- 安全发现：敏感 Agent Card 应受认证保护（如 authenticated extended agent card、mTLS/OAuth/IP 白名单、registry 按身份选择性披露），不得在卡内嵌入静态 secret — [Agent Discovery](https://a2a-protocol.org/latest/topics/agent-discovery/)
- 缓存：Card 端点应带 `Cache-Control: max-age` 与基于 `version`/内容哈希的 `ETag`，client 应以条件请求复用缓存，规范 §8.6 为 normative 要求 — [Agent Discovery §Caching](https://a2a-protocol.org/latest/topics/agent-discovery/)
- 多 binding 等价性：agent 支持多协议时所有 binding 必须功能一致、结果语义等价、错误映射一致、认证等价；agent 必须在卡中声明全部支持协议，client 可任选（建议 fallback）— [Specification §5.1–5.2](https://a2a-protocol.org/latest/specification/)
- HTTP+JSON binding 已去除 `/v1` URL 前缀（如 `POST /message:send`），版本改由 base URL 与 interface 级 `protocolVersion` 管理 — [What's New in v1.0](https://a2a-protocol.org/latest/whats-new-v1/)

### Inferences
- “能力协商”在 A2A 中不是运行时握手协议，而是四段静态/头协商的组合：卡发现（读 skills/modes/security）→ 接口选择（`supportedInterfaces` 顺序 + `protocolVersion`）→ 版本头（`A2A-Version`）与扩展头（`A2A-Extensions`）→ 发送时以 Part `mediaType` / `ContentTypeNotSupportedError` 做运行期校验。
- Registry 路径是企业发现的现实形态，但规范只给概念不给 API，意味着跨厂 registry 互通目前是 implementation-defined，需在报告中明确标注为未标准化部分。

### Gaps
- 官方规范未定义 curated registry 的查询 API、信任/评级模型（reputation/trustworthiness 被列为后续标准工作方向），无法给出统一 registry 协议细节。
- Agent Card 为何“变化不频繁”以及 extended card 与公开卡的披露边界，文档以建议（recommend）表述，缺少强制分级规则；安全实现评估需结合具体部署。

## Q5: A2A 与 MCP 的关系——为何互补而非竞争？

### Takeaway
官方立场一致且在 v1.0 再次重申：MCP 是“vertical”（agent 向内连工具/上下文），A2A 是“horizontal”（agent 间横向协作）；工具通常无状态、结构化，agent 自主、有状态、多轮协商，把 agent 强行当 tool 会丢失其核心能力。

### Cited Findings
- 规范附录 B 定义：MCP 标准化模型/agent 与 tools、APIs、data sources 及外部资源的连接（类似 LLM function calling 的结构化能力描述与输入输出）；A2A 标准化独立、不透明 agents 作为 peer 的通信协作（discover、negotiate modalities、manage shared tasks、交换对话上下文与复杂结果）— [Specification Appendix B](https://a2a-protocol.org/latest/specification/)
- 协作模式：A2A Client agent 请求 A2A Server agent 执行复杂任务，server 内部再用 MCP 与其底层 tools/APIs/data sources 交互完成任务 — [Specification Appendix B](https://a2a-protocol.org/latest/specification/)
- 官方对比页以方向比喻：MCP vertical（深化单个应用内的 agent，每加一连接多一工具/资源/技能），A2A horizontal（跨团队/部门/伙伴组织边界接触他方 agent，发现、协商、交换信息，甚至被指引到更合适的 agent）— [A2A and MCP](https://a2a-protocol.org/latest/topics/a2a-and-mcp/)
- 领域区分：Tools & Resources 为 well-defined structured I/O、常无状态的具体函数（如 calculator、database query、weather lookup），目的是获取信息/执行离散功能；Agents 为能 reasoning/planning、使用多工具、长时维护状态、进行复杂多轮对话的自主系统，目的是协作攻克更宏大、新颖或演进中的目标 — [A2A and MCP](https://a2a-protocol.org/latest/topics/a2a-and-mcp/)
- 典型分工示例（汽车维修）：用户与 Shop Manager 的对话、Manager 与 Mechanic/Supplier 的委派走 A2A；Mechanic 调用 Vehicle Diagnostic Scanner、Repair Manual Database、Platform Lift 等专用工具走 MCP — [A2A and MCP](https://a2a-protocol.org/latest/topics/a2a-and-mcp/)
- 边界情形：A2A Server 可将部分定义良好、无状态的 skills 暴露为 MCP-compatible resources（可能源自 Agent Card），便于以 tool-like 方式发现；但 A2A 的主要优势在于灵活、有状态、协作式交互，超出典型 tool call — [A2A and MCP](https://a2a-protocol.org/latest/topics/a2a-and-mcp/)
- v1.0 发布文再次强调 “Complementary to MCP, not a replacement”：MCP 面向单个 agent 的 tool/context integration，A2A 面向 agent 间通信与协调，实践中二者并用（MCP inside agents, A2A between agents）— [A2A Protocol Ships v1.0](https://a2a-protocol.org/latest/blog/2026/03/12/a2a-protocol-ships-v10-production-ready-standard-for-agent-to-agent-communication/)
- Google 最初发布文已定调：A2A complements Anthropic's MCP，并列五原则之首为 embrace agentic capabilities——即使不共享 memory/tools/context 也要以自然非结构化模态协作，不把 agent 限缩为 “tool” — [Google Developers Blog](https://developers.googleblog.com/en/a2a-a-new-era-of-agent-interoperability)
- 官方首页总结为 “MCP connects an agent to tools, APIs, and data. A2A connects it to other agents. Use both.” — [A2A Protocol home](https://a2a-protocol.org/latest/)

### Inferences
- 判断用哪个协议的判据是对端性质：对端是调用即得的确定能力（tool/resource）用 MCP；对端是需要理解目标、自主规划、可能反问澄清、长时多轮推进的 agent 用 A2A。二者可在同一系统分层叠放，而非二选一。
- “A2A agent 暴露为 MCP resource”只是兼容层技巧，适合无状态技能；将其推广为 agent 的默认表示会与 A2A 的 Task 生命周期/中断态/多轮上下文相冲突，报告中应提醒这一限制。

### Gaps
- 两协议在身份、授权委派（delegated authority）、声誉/信任方面的衔接（如以 MCP 暴露的 A2A skill 如何继承 Task 级授权）尚无规范级定义；Google 2025-06 捐赠文将其列为后续互补标准方向，未给出具体机制 — [Google Cloud donates A2A](https://developers.googleblog.com/en/google-cloud-donates-a2a-to-linux-foundation/)
- 未发现官方对 MCP 具体版本与 A2A v1.0 的逐字段互映射表；跨协议桥接目前停留在概念与示例层。
