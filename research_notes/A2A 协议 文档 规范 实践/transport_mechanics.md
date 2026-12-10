# A2A 协议机制、绑定与消息传输（截至 2026 年，v1.0.0 与 v0.3.0 对照）

## JSON-RPC 2.0 方法：`message/send`、`message/stream`、`tasks/get`、`tasks/cancel`、pushNotificationConfig 系列与 Agent Card 获取方法的确切名称是什么？是否存在 `tasks/resend` 或 `agents/getCard`？

### Takeaway
当前规范（latest = 1.0.0）已把 JSON-RPC 方法名从 v0.3.0 的小写斜杠形式全面改名为 PascalCase：`SendMessage`、`SendStreamingMessage`、`GetTask`、`CancelTask`、`SubscribeToTask`、`CreateTaskPushNotificationConfig` 等；v0.3.0 的 `message/send`、`message/stream`、`tasks/get`、`tasks/cancel`、`tasks/resubscribe`、`tasks/pushNotificationConfig/set|get|list|delete`、`agent/getAuthenticatedExtendedCard` 仅是旧版本名称 — [Source](https://a2a-protocol.org/latest/specification/)；[Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)。规范中不存在 `tasks/resend`，也不存在 `agents/getCard`：公开 Agent Card 经 well-known URI 获取，认证扩展卡经 `GetExtendedAgentCard`（v0.3.0 为 `agent/getAuthenticatedExtendedCard`）获取 — [Source](https://a2a-protocol.org/v0.3.0/specification/)；[Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)。

### Cited Findings
- v1.0.0 JSON-RPC 核心方法全集（§9.4）：`SendMessage`、`SendStreamingMessage`、`GetTask`、`ListTasks`、`CancelTask`、`SubscribeToTask`、`CreateTaskPushNotificationConfig`、`GetTaskPushNotificationConfig`、`ListTaskPushNotificationConfigs`、`DeleteTaskPushNotificationConfig`、`GetExtendedAgentCard` — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 绑定要求明确写明方法命名为 PascalCase 且与 gRPC 约定一致，例 `SendMessage`、`GetTask` — [Source](https://a2a-protocol.org/latest/specification/)
- v0.3.0 JSON-RPC 方法全集（§7）：`message/send`、`message/stream`、`tasks/get`、`tasks/cancel`、`tasks/pushNotificationConfig/set`、`tasks/pushNotificationConfig/get`、`tasks/pushNotificationConfig/list`、`tasks/pushNotificationConfig/delete`、`tasks/resubscribe`、`agent/getAuthenticatedExtendedCard` — [Source](https://a2a-protocol.org/v0.3.0/specification/)
- v0.3.0 的 `tasks/pushNotificationConfig/set` 在 v1.0 改名为 `CreateTaskPushNotificationConfig`，`get/list/delete` 分别改名为 `GetTaskPushNotificationConfig`、`ListTaskPushNotificationConfigs`、`DeleteTaskPushNotificationConfig`；且模型由扁平的 `PushNotificationConfig` 改为 `TaskPushNotificationConfig` — [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)；[Source](https://a2a-protocol.org/latest/specification/)
- v0.3.0 的 `tasks/resubscribe`（重连中断的 SSE 流）在 v1.0 改名为 `SubscribeToTask` — [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)
- v0.3.0 的 `agent/getAuthenticatedExtendedCard` 在 v1.0 改名为 `GetExtendedAgentCard`，可用条件由顶层布尔 `supportsAuthenticatedExtendedCard` 改为 `capabilities.extendedAgentCard` — [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)；[Source](https://a2a-protocol.org/v0.3.0/specification/)
- `ListTasks` 为 v1.0 新增操作，v0.3.0 无此操作（v0.3.0 方法映射表注记 `tasks/list` 仅 gRPC/REST，JSON-RPC 无对应）— [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)；[Source](https://a2a-protocol.org/v0.3.0/specification/)
- 两版规范的方法表与 proto 中均无 `tasks/resend`、`agents/getCard`、`agent/getCard` 类方法；对 v0.3.0 规范全文检索 `resend` 无命中 — [Source](https://a2a-protocol.org/v0.3.0/specification/)；[Source](https://a2a-protocol.org/latest/specification/)
- 公开 Agent Card 的发现方式为 well-known URI `https://{server_domain}/.well-known/agent-card.json`（RFC 8615），并非 RPC 方法 — [Source](https://a2a-protocol.org/v0.3.0/specification/)
- v1.0 规范正文 §9.3 的 Base Request Structure 示例仍残留旧写法 `"method": "category/action"`，与 §9.1/§9.4 的 PascalCase 要求相矛盾，应以 §9.4 的具体方法名为准 — [Source](https://a2a-protocol.org/latest/specification/)
- 第三方实现侧现状可佐证版本混杂：LangChain Agent Server 文档称在 v0.3 名称下只接受 `message/send`、`message/stream`、`tasks/get`、`tasks/cancel` 四个方法名，其余（含 `tasks/resubscribe`）返回错误 — [Source](https://docs.langchain.com/langsmith/agent-server-api/a2a/a2a-json-rpc)

### Inferences
- 2026 年的实际互操作现实是双轨：大量已部署实现仍使用 v0.3.0 小写方法名（如 LangChain、部分 SDK 的 v0.3 兼容层），v1.0 PascalCase 方法名仅在按新规范实现的客户端/SDK 中出现；新代码必须以 Agent Card 中所声明接口的 `protocolVersion` 决定用哪一套方法名，不能假设单一命名 — [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)；[Source](https://docs.langchain.com/langsmith/agent-server-api/a2a/a2a-json-rpc)
- `tasks/resend` 若在某些博客/旧草案中出现，无官方规范依据，不应作为标准方法实现或调用 — [Source](https://a2a-protocol.org/latest/specification/)

### Gaps
- 无法从规范确认 v1.0 服务端是否被要求同时接受 v0.3.0 小写方法名（兼容别名）：v1.0 规范 §1.4 只说 SDK/schema 应提供 deprecated alias 类型、旧名保留至下一 major，未明确 JSON-RPC 服务端必须双接受；需查具体 SDK 实现确认 — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 well-known URI 的确切路径是否仍为 `/.well-known/agent-card.json`：§14.3 注册了 well-known URI，但已获取文本中未展开其值 — [Source](https://a2a-protocol.org/latest/specification/)

## Transports/Bindings：JSON-RPC over HTTP(S)、gRPC、HTTP+JSON/REST 三种绑定各自如何定义（`preferredTransport`、Content-Type、序列化与 protobuf 映射）？

### Takeaway
三种标准绑定地位相等、必须功能等价：JSON-RPC 2.0 over HTTP(S)（v1.0 方法名 PascalCase）、gRPC over HTTP/2+TLS（protobuf v3，规范性源为 `specification/a2a.proto` 中的 `A2AService`）、HTTP+JSON/REST（资源式 URL + 标准 HTTP 动词）；v0.3.0 用 `preferredTransport`/`additionalInterfaces` 声明接口，v1.0 改为有序的 `supportedInterfaces[]`（首项即首选，无 `preferredTransport` 字段）— [Source](https://a2a-protocol.org/latest/specification/)；[Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)。

### Cited Findings
- v0.3.0：通信必须经 HTTP(S)、Agent 至少实现三种核心传输协议之一（§3.1/§3.2）；JSON-RPC 要求 `Content-Type: application/json`、方法名 `{category}/{action}`；gRPC 必须用 `specification/grpc/a2a.proto`、protobuf v3、实现 `A2AService`、用 `json_name` 注解保证 HTTP/JSON 转码兼容、HTTP/2+TLS；HTTP+JSON/REST 必须用标准 HTTP 动词、URL 形如 `/v1/message:send`、`/v1/tasks/{id}`、`application/json`、相应 HTTP 状态码 — [Source](https://a2a-protocol.org/v0.3.0/specification/)
- v1.0 三层结构：Layer 1 为以 Protocol Buffers 表达的协议无关规范性数据模型（`spec/a2a.proto` 是唯一权威定义，生成的 `a2a.json` 为非规范构建产物），Layer 2 为绑定无关的抽象操作，Layer 3 为 JSON-RPC/gRPC/HTTP+JSON 三种绑定及自定义绑定 — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 JSON-RPC 绑定（§9.1）：JSON-RPC 2.0 over HTTP(S)、请求/响应 `Content-Type: application/json`、方法名 PascalCase 与 gRPC 一致、流式用 SSE `text/event-stream` — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 gRPC 绑定（§10.1）：gRPC over HTTP/2 with TLS、规范定义为 `specification/a2a.proto`、protobuf v3、实现 `A2AService`；利用 Google API 设计模式简化 gRPC↔HTTP 映射 — [Source](https://a2a-protocol.org/latest/specification/)；[Source](https://github.com/a2aproject/A2A/blob/main/specification/a2a.proto)
- v1.0 REST 绑定使用媒体类型 `application/a2a+json`（§14.1.1 注册，示例中请求/响应/错误均为该类型），而非 v0.3.0 的 `application/json`；REST 错误不再用 RFC 9457/`application/problem+json`，改用 `application/json`（示例中为 `application/a2a+json`）承载 `google.rpc.Status` ProtoJSON — [Source](https://a2a-protocol.org/latest/specification/)；[Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)
- v1.0 REST URL 去除 v0.3.0 的 `/v1` 前缀：`POST /message:send`、`POST /message:stream`、`GET /tasks/{id}`、`GET /tasks`、`POST /tasks/{id}:cancel`、`POST /tasks/{id}:subscribe`、`POST /tasks/{id}/pushNotificationConfigs`、`GET /tasks/{id}/pushNotificationConfigs/{configId}`、`GET /tasks/{id}/pushNotificationConfigs`、`DELETE /tasks/{id}/pushNotificationConfigs/{configId}`、`GET /extendedAgentCard` — [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)；[Source](https://a2a-protocol.org/latest/specification/)
- v0.3.0 同一映射表为 `/v1/...` 前缀形式，且 `agent/getAuthenticatedExtendedCard` 对应 `GET /v1/card`、gRPC `GetAgentCard` — [Source](https://a2a-protocol.org/v0.3.0/specification/)
- v0.3.0 Agent Card 传输声明（§5.6）：顶层 `url` 为首选端点且必须支持 `preferredTransport`（未指定则默认 `JSONRPC`，取值 `JSONRPC`/`GRPC`/`HTTP+JSON`）；`additionalInterfaces[]` 声明其余 `(url, transport)` 组合；无动态传输协商协议，客户端按静态 Agent Card 自行选传输并宜实现 fallback — [Source](https://a2a-protocol.org/v0.3.0/specification/)
- v1.0 Agent Card 传输声明：`supportedInterfaces[]` 为有序数组、首项即首选，每项含 `url`、`protocolBinding`（核心取值 `JSONRPC`、`GRPC`、`HTTP+JSON`，开放字符串）、`protocolVersion`（如 `"0.3"`、`"1.0"`，按 Major.Minor）、可选 `tenant`；客户端在其中挑选与自身支持版本匹配的接口实现版本协商 — [Source](https://a2a-protocol.org/latest/specification/)；[Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)
- v1.0 全部在同一端点支持多个绑定时，各绑定必须功能等价：相同操作集、语义等价结果、一致的错误映射、等价认证（§5.1）— [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 允许自定义绑定（§12）：须实现全部核心操作、保留数据模型语义、定义服务参数传输方式、错误映射与流式支持，并在 Agent Card 以自定义 `protocolBinding` 标识声明 — [Source](https://a2a-protocol.org/latest/specification/)；[Source](https://a2a-protocol.org/latest/topics/custom-protocol-bindings)
- v1.0 JSON 字段命名约定为 `camelCase`（ProtoJSON），protobuf 字段 `snake_case` 映射到 JSON `camelCase`，如 `page_token`→`pageToken`、`context_id`→`contextId`；REST 中无请求体的方法以同名 camelCase query 参数传参 — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 枚举值改为 ProtoJSON 规范的 `SCREAMING_SNAKE_CASE` 并带类型前缀：`TaskState` 为 `TASK_STATE_SUBMITTED/WORKING/COMPLETED/FAILED/CANCELED/REJECTED/INPUT_REQUIRED/AUTH_REQUIRED`，`Role` 为 `ROLE_USER`/`ROLE_AGENT`；v0.3.0 为小写 kebab 值（`"submitted"`…`"input-required"`、`"user"`/`"agent"`）— [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)；[Source](https://a2a-protocol.org/latest/specification/)
- v1.0 `Part` 由 v0.3.0 的三类分离类型（`TextPart`/`FilePart`/`DataPart`，`kind` 判别）改为单一统一 `Part` 与 `oneof content`：成员 `text`/`url`/`raw`/`data` 决定类型，`mimeType` 改为全类型可用的 `mediaType`，文件嵌套对象（`file.fileWithUri/fileWithBytes`）被扁平化为 `url`/`raw`（base64）加 `filename` — [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)；[Source](https://a2a-protocol.org/latest/specification/)
- 官方 JS SDK 自述同时支持三种绑定（JSON-RPC、HTTP+JSON/REST 全部支持，GRPC 仅 Node.js）并指向 v1.0.0 规范，可作为 SDK 层实现现状的旁证 — [Source](https://github.com/google-a2a/a2a-js)

### Inferences
- `preferredTransport` 是 v0.3.0 时代字段，在 v1.0 Agent Card 中已不存在；按 v1.0 解析时把 `supportedInterfaces[0]` 当首选、读 `protocolBinding` 而非 `transport`，按 v0.3.0 解析时则正相反 — 互操作层必须双解析 — [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)
- 内容类型存在版本陷阱：v0.3.0 JSON-RPC 与 REST 均为 `application/json`，v1.0 JSON-RPC 仍为 `application/json`，但 v1.0 REST 与 push webhook 为 `application/a2a+json`；客户端发 REST 请求时应从目标接口的 `protocolVersion` 推断期望类型 — [Source](https://a2a-protocol.org/v0.3.0/specification/)；[Source](https://a2a-protocol.org/latest/specification/)

### Gaps
- v1.0 规范部分示例（§9.2/§11.2）仍写 `A2A-Version: 0.3` 而方法已是 PascalCase，示例与正文不一致，未能确认这是笔误还是刻意表示 0.3 兼容模式 — [Source](https://a2a-protocol.org/latest/specification/)
- gRPC 方法的完整请求/响应 proto 字段（如 `GetTaskRequest` 的 `tenant`/`history_length`）本次未逐字段核对 proto 文件，仅核对了服务定义表 — [Source](https://github.com/a2aproject/A2A/blob/main/specification/a2a.proto)

## SSE Streaming：`TaskStatusUpdateEvent`/`TaskArtifactUpdateEvent`、`append`/`lastChunk` 与事件判别（`kind`）的版本差异是什么？

### Takeaway
流式响应的统一载体在两版均为 `StreamResponse`（oneof `task`/`message`/`statusUpdate`/`artifactUpdate`，恰含其一）；v0.3.0 靠 `kind: status-update|artifact-update` 判别且 `TaskStatusUpdateEvent` 带 `final` 布尔，v1.0 删除 `kind` 与 `final`，改靠 JSON 成员名判别、靠绑定层流关闭表示终态，`TaskArtifactUpdateEvent` 保留 `append`/`lastChunk` 并新增 `index` — [Source](https://a2a-protocol.org/latest/specification/)；[Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)。

### Cited Findings
- v0.3.0 流式传输（§3.3）：JSON-RPC 与 REST 流式返回 HTTP 200、`Content-Type: text/event-stream`，每个 SSE `data` 字段含一个完整 JSON-RPC 2.0 Response 对象（`SendStreamingMessageResponse`）；gRPC 用 server-streaming RPC — [Source](https://a2a-protocol.org/v0.3.0/specification/)
- v1.0 JSON-RPC 流式（§9.4.2）：`SendStreamingMessage` 请求与 `SendMessage` 相同，响应为 HTTP 200 `text/event-stream`，每条 `data:` 为含 `StreamResponse` 的完整 JSON-RPC Response — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 REST 流式（§11.7）：`POST /message:stream` 的 SSE `data` 直接装 JSON 序列化的 `StreamResponse` 对象（无 JSON-RPC 外壳）；序列为首项 `Task`（或单个 `Message`）→ 零或多个 status/artifact 事件 → 终态/中断态时关闭流，可选地在关闭前重发最终 `Task` 快照 — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 gRPC 流式（§10.7）：server-streaming RPC，消息为 `StreamResponse` union — [Source](https://a2a-protocol.org/latest/specification/)
- `StreamResponse` 必须恰含 `task`、`message`、`statusUpdate`、`artifactUpdate` 之一（§3.2.3）；流的两种合法模式（§3.1.2）：Message-only 流恰含一个 `Message` 后立即关闭；Task 生命周期流以 `Task` 开头、后跟零或多个 `TaskStatusUpdateEvent`/`TaskArtifactUpdateEvent`，任务达终态（`TASK_STATE_COMPLETED/FAILED/CANCELED/REJECTED`）时关闭 — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 `TaskStatusUpdateEvent` 字段：必填 `taskId`、`contextId`、`status`（`TaskStatus`），可选 `metadata`；无 `kind`、无 `final` — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 `TaskArtifactUpdateEvent` 字段：必填 `taskId`、`contextId`、`artifact`，可选 `append`（为真时内容应追加到先前同 ID 的 artifact）、`lastChunk`（为真时为该 artifact 的最后一块）、`metadata`；v1.0 进一步新增 `index` 字段表示该 artifact 在任务 artifacts 数组中的位置 — [Source](https://a2a-protocol.org/latest/specification/)；[Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)
- v0.3.0 流事件带 `kind` 判别符（`"status-update"`/`"artifact-update"`）且 `TaskStatusUpdateEvent` 有 `final: boolean`；v1.0 两者均删除，改以成员名 `statusUpdate`/`artifactUpdate` 包装判别、终态由流关闭信号 — [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)
- 事件顺序：实现必须按生成顺序投递、不得在传输中重排；同一任务可有多个并发流，事件广播到所有活跃流、各流顺序一致，关闭一条流不影响其他流、任务生命周期独立于单条流（§3.5.2）— [Source](https://a2a-protocol.org/latest/specification/)
- 流式可靠性警告（§3.7）：客户端断开重连后可能收不到全部状态更新消息，Message 不得作为关键信息的可靠投递机制；是否持久化消息由 Agent 决定，客户端除非带外协商不得依赖 — [Source](https://a2a-protocol.org/latest/specification/)
- `SubscribeToTask`（v0.3.0 `tasks/resubscribe`）：建立流后必须以 `Task` 对象作为流中首事件（防 `GetTask` 与订阅之间的信息丢失）；任务已在终态时返回 `UnsupportedOperationError` — [Source](https://a2a-protocol.org/latest/specification/)

### Inferences
- `append`/`lastChunk` 是 artifact 内容分块的拼接协议：客户端须按 `artifact.id` 聚合分块、`append=true` 时拼接、`lastChunk=true` 时收口；它与 v1.0 新增 `index` 并用（`index` 定位 artifacts 数组槽位，`append` 决定槽位内拼接方式）— [Source](https://a2a-protocol.org/latest/specification/)
- 流消费端不能靠事件自带标志判终，需要同时监听传输层关闭（SSE 流结束 / gRPC 流结束）并以最后状态的 `TaskState` 是否为终态为准 — [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)

### Gaps
- 规范未定义 SSE 的 `id:`/Last-Event-ID 断线续传语义（重连后是否补发中间事件），仅说明可新建 `SubscribeToTask` 流且可能丢消息 — [Source](https://a2a-protocol.org/latest/specification/)
- v0.3.0 `TaskArtifactUpdateEvent` 是否已有 `index` 字段未在已获取文本中确认（whats-new 称 v1.0 为 NEW）— [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)

## 长运行/异步任务：轮询、push webhook 配置（`url`、`token`、`authentication`）以及 `input-required`/`auth-required` 回合如何处理？

### Takeaway
异步交付有三 complementary 机制：轮询 `GetTask`、流式（`SendStreamingMessage`/`SubscribeToTask`）、push webhook；长任务靠 `SendMessageConfiguration.returnImmediately=true` 立即返回后由客户端轮询/订阅/接收 webhook，`input-required`/`auth-required` 为非终态中断态，客户端用带相同 `taskId`/`contextId` 的新 `Message` 继续回合 — [Source](https://a2a-protocol.org/latest/specification/)。

### Cited Findings
- 三种更新机制总览（§3.5.1）：Polling（周期调用 Get Task，延迟高、适合防火墙后/低频）、Streaming（实时、需长连接、需 `capabilities.streaming=true`）、Push Notifications（Agent 向客户端注册端点发 HTTP POST、无需长连接、适合长任务与服务器间集成、需 `capabilities.pushNotifications=true`）— [Source](https://a2a-protocol.org/latest/specification/)
- 执行模式（§3.2.2）：`SendMessageConfiguration.returnImmediately` 为 `false`（默认）时操作必须等任务达终态（`TASK_STATE_COMPLETED/FAILED/CANCELED/REJECTED`）或中断态（`TASK_STATE_INPUT_REQUIRED/AUTH_REQUIRED`）才返回；为 `true` 时创建任务后立即返回（状态如 `TASK_STATE_WORKING`），后续由客户端轮询/订阅/webhook 跟进；返回直接 `Message` 时该字段无效 — [Source](https://a2a-protocol.org/latest/specification/)
- v0.3.0 对应字段名为 `MessageSendConfiguration.blocking`（true=等终态），为 v0.3.0→v1.0 的更名项之一 — [Source](https://a2a-protocol.org/v0.3.0/specification/)；[Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)
- 轮询语义：`GetTask` 返回 `Task`（`id`、`contextId`、`status`、`artifacts`、`history`、`metadata`）；参数含 `id`（必填）、可选 `historyLength`（未设=不限、0=不返回任何消息、>0 至多返回最近 N 条，服务端可给更少）、可选 `tenant` — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 新增 `ListTasks` 支持按 `contextId`、`status`、`statusTimestampAfter` 过滤与 `pageToken`/`nextPageToken` 游标分页（摘要基础上默认至多 50、范围 1–100，`nextPageToken` 末页必须为空字符串），且只返回对已认证客户端可见的任务、按更新时间倒序 — [Source](https://a2a-protocol.org/latest/specification/)
- `TaskPushNotificationConfig` 字段（v1.0 §4.3.1）：可选 `tenant`、可选 `id`（配置唯一标识，如 UUID）、可选 `taskId`、必填 `url`（通知投递地址）、可选 `token`（该任务/会话唯一 token）、可选 `authentication`（`AuthenticationInfo`）— [Source](https://a2a-protocol.org/latest/specification/)
- `AuthenticationInfo` 字段：必填 `scheme`（IANA HTTP 认证方案，如 `Bearer`/`Basic`/`Digest`，大小写不敏感）、可选 `credentials`（格式依方案，如 Bearer 的 token）— [Source](https://a2a-protocol.org/latest/specification/)
- 在 `SendMessage` 请求里也可内嵌响应 push 配置：`SendMessageConfiguration.taskPushNotificationConfig`，此时 `TaskPushNotificationConfig.taskId` 应为空（任务尚未创建）— [Source](https://a2a-protocol.org/latest/specification/)
- Webhook 投递（§4.3.3）：任务更新时 Agent 向 `{url}` 发 HTTP POST，头含按 `authentication` 构造的 `Authorization: {scheme} {credentials}` 与 `Content-Type: application/a2a+json`，体为 `StreamResponse`（四成员之一，与流式事件同构）；无论原绑定为何，webhook 一律用纯 HTTP + HTTP 绑定定义的 JSON 载荷 — [Source](https://a2a-protocol.org/latest/specification/)
- 投递可靠性：Agent 必须至少尝试投递一次，可指数退避重试，建议超时 10–30 秒，连续失败可停止；客户端必须以 HTTP 2xx 确认，应幂等处理（可能重复投递）、校验 taskId 为期望任务、验证通知来源 — [Source](https://a2a-protocol.org/latest/specification/)
- 安全要求（§13.2）：`TaskPushNotificationConfig` 中的 token 应视为秘密并定期轮换，客户端应为每个配置使用唯一、单用途 token — [Source](https://a2a-protocol.org/latest/specification/)
- 能力门控：`capabilities.pushNotifications` 为 false 或未声明时，push 配置的 Create/Get/List/Delete 必须返回 `PushNotificationNotSupportedError`；`capabilities.streaming` 为 false 或未声明时，`SendStreamingMessage`/`SubscribeToTask` 必须返回 `UnsupportedOperationError`（§3.3.4）— [Source](https://a2a-protocol.org/latest/specification/)
- 多回合与中断态（§3.4）：Agent 中途需信息时转 `TASK_STATE_INPUT_REQUIRED`，客户端以相同 `taskId`+`contextId` 发新 `Message` 继续；仅给 `taskId`（不给 `contextId`）时服务端须推断 contextId，二者不匹配必须拒绝；可用 `referenceTaskIds` 显式引用相关任务 — [Source](https://a2a-protocol.org/latest/specification/)
- 任务内认证（v0.3.0 §4.5，v1.0 §7.6 对应）：Agent 执行中需要访问另一系统所需的额外凭据时，应转 `auth-required` 态，`TaskStatus.message`（常为 DataPart）给出所需次级认证的细节；客户端带外获取新凭据后再以 `message/send`/`message/stream`（v1.0 为 `SendMessage`/`SendStreamingMessage`）提交 — [Source](https://a2a-protocol.org/v0.3.0/specification/)；[Source](https://a2a-protocol.org/latest/specification/)
- 终态任务不可再收消息：向 `TASK_STATE_COMPLETED/FAILED/CANCELED/REJECTED` 任务发消息返回 `UnsupportedOperationError`；引用不存在的 taskId 返回 `TaskNotFoundError` — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 的 push 配置操作支持一个任务多个配置（Create 返回配置对象、List 支持 `pageToken`/`nextPageToken` 分页、Delete 返 empty），v0.3.0 `set` 为覆盖式设置单个配置 — [Source](https://a2a-protocol.org/latest/specification/)；[Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)

### Inferences
- 长任务标准客户端流程为：`SendMessage(returnImmediately=true)`（或在 Configuration 中内嵌 push 配置）→ 立即拿到 `Task` → 三选一跟进（轮询 `GetTask` / `SubscribeToTask` 流 / 等 webhook 后再 `GetTask` 拉全量）→ 遇 `INPUT_REQUIRED`/`AUTH_REQUIRED` 时以同 taskId 发补充 `Message` 续回合 — [Source](https://a2a-protocol.org/latest/specification/)
- webhook 只是事件提示而非完整状态的可靠通道（载荷为单条 `StreamResponse` 事件），无论 push 还是流式，落地状态都应以 `GetTask` 为准 — [Source](https://a2a-protocol.org/latest/specification/)

### Gaps
- 规范未定义 webhook 失败后的死信/持久重试队列语义、签名验签机制（如 HMAC 头）；来源验证被写为客户端“应”实现的端外措施 — [Source](https://a2a-protocol.org/latest/specification/)
- `token` 与 `authentication.credentials` 的关系（两者并存时谁进 Authorization 头）规范未明确，需以 §4.3.3 的 `Authorization: {scheme} {credentials}` 为准，`token` 疑为供客户端自校验的会话标识 — [Source](https://a2a-protocol.org/latest/specification/)

## 请求/响应对象、`taskId`/`contextId`/`messageId`、幂等、错误模型与传输层认证头如何定义？

### Takeaway
请求外壳三绑定同构（JSON-RPC `{jsonrpc,id,method,params}`、REST 裸请求对象、gRPC 强类型消息）；`taskId` 由服务端生成、`contextId` 标识会话上下文、`messageId` 为单条消息标识并可用于去重；幂等仅 Get 类天然幂等、`CancelTask` 幂等、`SendMessage` 可选地用 `messageId` 去重；错误分标准码与 A2A 专码 `-32001`…`-32009`，v1.0 统一用 `google.rpc.ErrorInfo`（`reason`+`domain:"a2a-protocol.org"`）承载；身份只走传输头（`Authorization` 等），不进 A2A 载荷 — [Source](https://a2a-protocol.org/latest/specification/)；[Source](https://a2a-protocol.org/v0.3.0/specification/)。

### Cited Findings
- JSON-RPC 请求结构（v1.0 §9.3）：`{"jsonrpc":"2.0","id":"unique-request-id","method":"...","params":{...}}`，`id` 为每次调用的唯一请求标识；所有请求/响应为 JSON-RPC 2.0 对象（SSE 每条 data 同样是完整 Response）— [Source](https://a2a-protocol.org/latest/specification/)；[Source](https://a2a-protocol.org/v0.3.0/specification/)
- 非流式响应 `result` 恰含 `task` 或 `message` 之一（`SendMessageResponse`）；`GetTask`/`CancelTask` 返回 `Task`，`CreateTaskPushNotificationConfig` 返回配置对象，`DeleteTaskPushNotificationConfig` 返回 empty — [Source](https://a2a-protocol.org/latest/specification/)
- `SendMessageRequest` 字段：必填 `message`，可选 `configuration`（含 `acceptedOutputModes`、`taskPushNotificationConfig`、`historyLength`、`returnImmediately`）、可选 `metadata`（字符串键→任意 JSON 值的灵活映射）、可选 `tenant` — [Source](https://a2a-protocol.org/latest/specification/)
- `Task` 字段：必填 `id`（服务端生成，如 UUID）、必填 `status`（`state`+`message`+`timestamp`），可选 `contextId`、`artifacts`、`history`、`metadata` — [Source](https://a2a-protocol.org/latest/specification/)
- `taskId` 语义（§3.4.2）：新任务的 taskId 由服务端生成、必须唯一且出现在返回的 `Task` 中；客户端不能自选 taskId 创建新任务，引用不存在的 taskId 必须返回 `TaskNotFoundError` — [Source](https://a2a-protocol.org/latest/specification/)
- `contextId` 语义（§3.4.1）：逻辑分组多个相关 Task/Message；Message 无 contextId 时 Agent 可生成新值并必须在响应中回传；客户端提供的值 Agent 可接受保留，不接受则必须报错且不得另行生成；服务端生成的 contextId 客户端应视为不透明标识 — [Source](https://a2a-protocol.org/latest/specification/)
- `messageId`：`Message` 上的单条消息唯一标识（示例为 UUID）；幂等章节称 Agent 可利用 messageId 检测重复消息 — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 简化 ID 形式：v0.3.0 的复合资源名 `tasks/{taskId}/pushNotificationConfigs/{configId}` 改为独立字段 `taskId` 与配置 `id`；所有 ID 为简单字面值可直映数据库主键；REST 路径则仍以 path 段携带这些 id — [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)
- 幂等（§3.3.1）：Get 类操作（Get Task、List Tasks、Get Extended Agent Card）天然幂等；Send Message MAY 幂等（以 messageId 去重）；Cancel Task 幂等，重复取消可因任务已清除而返回 `TaskNotFoundError` — [Source](https://a2a-protocol.org/latest/specification/)
- 无标准幂等密钥/Idempotency-Key 头机制：规范仅提及 messageId 去重；webhook 接收方须幂等处理重复投递 — [Source](https://a2a-protocol.org/latest/specification/)
- 标准 JSON-RPC 错误码：`-32700` JSONParseError、`-32600` InvalidRequestError、`-32601` MethodNotFoundError、`-32602` InvalidParamsError、`-32603` InternalError — [Source](https://a2a-protocol.org/latest/specification/)
- A2A 专属错误码 `-32001`…`-32009` 及三绑定映射（§5.4）：`TaskNotFoundError` -32001/NOT_FOUND/404；`TaskNotCancelableError` -32002/FAILED_PRECONDITION/400；`PushNotificationNotSupportedError` -32003/FAILED_PRECONDITION/400；`UnsupportedOperationError` -32004/FAILED_PRECONDITION/400；`ContentTypeNotSupportedError` -32005/INVALID_ARGUMENT/400；`InvalidAgentResponseError` -32006/INTERNAL/500；`ExtendedAgentCardNotConfiguredError` -32007/FAILED_PRECONDITION/400；`ExtensionSupportRequiredError` -32008/FAILED_PRECONDITION/400；`VersionNotSupportedError` -32009/FAILED_PRECONDITION/400 — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 错误细节统一为 ProtoJSON `Any` 数组、每项含 `@type`：JSON-RPC 绑定中 A2A 错误在 `error.data` 放 `google.rpc.ErrorInfo`（`reason` 为去 Error 后缀的大写蛇名如 `TASK_NOT_FOUND`、`domain:"a2a-protocol.org"`、metadata 可含 taskId/timestamp）；REST 中为 `google.rpc.Status` 的 `error.details`；gRPC 中为 `status.details`；校验错误用 `google.rpc.BadRequest` 的 `fieldViolations` — [Source](https://a2a-protocol.org/latest/specification/)；[Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)
- v0.3.0 错误细节为较自由的 `error.data` 对象（如 `{"taskId":"123"}`）；REST 草案曾用 RFC 9457 Problem Details（`application/problem+json`），v1.0 已替换为 `google.rpc.Status` — [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)；[Source](https://a2a-protocol.org/v0.3.0/specification/)
- 错误类别的绑定示例：认证失败 HTTP 401/gRPC `UNAUTHENTICATED`，越权 HTTP 403/gRPC `PERMISSION_DENIED`，校验失败 HTTP 400/gRPC `INVALID_ARGUMENT`/JSON-RPC `-32602`，不存在 HTTP 404/gRPC `NOT_FOUND`，系统错误 HTTP 500/503/gRPC `INTERNAL`/`UNAVAILABLE`/JSON-RPC `-32603`；服务端不得区分“不存在”与“无权访问”以免泄漏 — [Source](https://a2a-protocol.org/latest/specification/)
- 传输层认证（v0.3.0 §4，v1.0 §7 对应）：身份信息不进 A2A JSON-RPC 载荷，客户端通过 Agent Card 的 `securitySchemes`/`security` 发现要求、带外获取凭据（API Key/OAuth token/JWT）、在每个请求的 HTTP 头携带（如 `Authorization: Bearer <token>`、`X-API-Key: <value>`，gRPC 为 metadata `authorization`）；生产必须 HTTPS（建议 TLS 1.3+）、客户端应校验服务端 TLS 证书，服务端对每个请求认证、401 应带 `WWW-Authenticate` — [Source](https://a2a-protocol.org/v0.3.0/specification/)；[Source](https://a2a-protocol.org/latest/specification/)
- 服务参数走传输头而非请求体（v1.0 §3.2.6）：名带 `a2a-` 前缀、键大小写不敏感、值大小写敏感；JSON-RPC/REST 用 HTTP 头，gRPC 用 metadata（键自动小写化如 `a2a-version`、`a2a-extensions`），多值以逗号分隔放单头/单条目 — [Source](https://a2a-protocol.org/latest/specification/)

### Inferences
- JSON-RPC 的 `id`（请求关联）、`messageId`（消息去重）、`taskId`（任务定位）、`contextId`（会话分组）是四层不同的标识，不可混用；重试发送时保持 `messageId` 不变才可能被服务端去重 — [Source](https://a2a-protocol.org/latest/specification/)
- 错误处理客户端逻辑应分层：先看绑定层码定位类别，再看 `ErrorInfo.reason` 做 A2A 语义分支，因为多个 A2A 错误同映射 400/FAILED_PRECONDITION，仅 HTTP 码无法区分 — [Source](https://a2a-protocol.org/latest/specification/)

### Gaps
- `messageId` 的生成方（客户端必填还是可缺省由服务端补）与唯一性范围未查到强制条款，仅从示例与幂等章节推断客户端提供 — [Source](https://a2a-protocol.org/latest/specification/)
- v0.3.0 的 A2A 专属错误码分配是否与 v1.0 的 -32001…-32009 完全一致，本次仅从 whats-new 示例（-32001 Task not found 两版相同）确认了首项 — [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)
- 未核对官方 SDK（a2a-python/a2a-js）的重试与幂等实现细节 — [Source](https://github.com/google-a2a/a2a-js)

## 版本协商、Agent Card 能力协商与扩展机制（`streaming`/`pushNotifications`/`stateTransitionHistory`、URI 扩展与 required）如何定义？

### Takeaway
版本协商靠 Agent Card 的 per-interface `protocolVersion`（Major.Minor）+ 请求头 `A2A-Version`（空值按 0.3），不支持即 `VersionNotSupportedError`；能力在 `capabilities` 中声明（v1.0 为 `streaming`、`pushNotifications`、`extensions[]`、`extendedAgentCard`，v0.3.0 的 `stateTransitionHistory` 已不在 v1.0 清单中）；扩展以 URI 标识（宜含版本号、破坏性变更换新 URI），客户端经 `A2A-Extensions` 头选择性加入，`required:true` 的扩展未被客户端声明时服务端必须报错 — [Source](https://a2a-protocol.org/latest/specification/)；[Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)。

### Cited Findings
- 版本标识只用 Major.Minor（如 `1.0`），规范的 patch 号不影响兼容、不得用于协商（§3.6）— [Source](https://a2a-protocol.org/latest/specification/)
- 客户端职责（§3.6.1）：每请求必须发 `A2A-Version` 头（0.3 客户端例外——空头按 0.3 假设），否则 Agent 升级后会静默改变语义；也可改用请求参数形式如 `GET /tasks/task-123?A2A-Version=1.0` — [Source](https://a2a-protocol.org/latest/specification/)
- 服务端职责（§3.6.2）：必须按请求 `A2A-Version` 的 Major.Minor 语义处理，不支持该版本即返回 `VersionNotSupportedError`（-32009/400）；空值解释为 0.3；可为同一传输在同/不同 URL 暴露多版本接口 — [Source](https://a2a-protocol.org/latest/specification/)
- 工具/SDK 职责（§3.6.3）：必须提供传输与版本协商机制；需要新特性的客户端应显式请求特定版本、避免自动回退旧版本以免静默丢功能 — [Source](https://a2a-protocol.org/latest/specification/)
- v1.0 版本的载体变迁：`protocolVersion` 从 AgentCard 顶层移到每个 `AgentInterface`，同一 Agent 可在多接口同时提供 0.3 与 1.0，客户端在卡中找到与自身支持版本匹配的接口、选对应适配器 — [Source](https://github.com/a2aproject/A2A/blob/main/docs/whats-new-v1.md)
- v0.3.0 的 `protocolVersion` 是 AgentCard 顶层单字段、默认 `"0.3.0"` — [Source](https://a2a-protocol.org/v0.3.0/specification/)
- `AgentCapabilities` v1.0 字段（§4.4.3）：`streaming`（布尔）、`pushNotifications`（布尔）、`extensions`（`AgentExtension[]`）、`extendedAgentCard`（布尔）；均为可选，未声明即视为不支持 — [Source](https://a2a-protocol.org/latest/specification/)
- v0.3.0 `AgentCapabilities` 含 `streaming`、`pushNotifications`、`stateTransitionHistory`（布尔）与 `extensions`，且 `supportsAuthenticatedExtendedCard` 在顶层而非 capabilities；`stateTransitionHistory` 未出现在 v1.0 的 AgentCapabilities 清单中 — [Source](https://a2a-protocol.org/v0.3.0/specification/)；[Source](https://a2a-protocol.org/latest/specification/)
- 能力校验（§3.3.4）：用未声明能力发操作必须报错——push 相关操作回 `PushNotificationNotSupportedError`、流式回 `UnsupportedOperationError`、扩展卡回 `UnsupportedOperationError`（声明了却未配置回 `ExtendedAgentCardNotConfiguredError`）、required 扩展未声明回 `ExtensionSupportRequiredError`；客户端应先读卡校验再调用 — [Source](https://a2a-protocol.org/latest/specification/)
- `AgentExtension` 字段（§4.4.4）：`uri`（唯一标识）、`description`、`required`（true 时客户端必须理解并遵守）、可选 `params`（扩展专属配置对象）— [Source](https://a2a-protocol.org/latest/specification/)
- 扩展版本（§4.6.3）：URI 宜内含版本信息用于协商，扩展的破坏性变更必须新建 URI；客户端请求了 Agent 不支持的扩展版本时，Agent 应忽略该扩展继续处理，除非该扩展 `required:true` 则必须报错，且不得自动回退到旧版本扩展 — [Source](https://a2a-protocol.org/latest/specification/)
- 扩展的启用方式（§4.6.1）：Agent 在 Agent Card 的 `capabilities.extensions` 声明，客户端按绑定机制 opt-in（HTTP 头 `A2A-Extensions`、gRPC metadata、或 JSON-RPC 请求参数列出 URI）；§14.2.2 注册了 `A2A-Extensions` 头为逗号分隔 URI 列表 — [Source](https://a2a-protocol.org/latest/specification/)
- 扩展注入点（§4.6.2）：Message 级（`Message.extensions[]` 列 URI + `metadata[uri]` 放强类型数据）与 Artifact 级（同样两字段），可为进展消息或产物提供结构化扩展数据 — [Source](https://a2a-protocol.org/latest/specification/)
- v0.3.0 扩展声明位置：`capabilities.extensions[]`（含 `AgentExtension` 的 `uri`/`description`/`required`/`params`），与 v1.0 同构 — [Source](https://a2a-protocol.org/v0.3.0/specification/)
- 规范变更控制（§1.4）：proto 更名时旧名保留并标 deprecated 至下一 major，旧文档锚点须以隐藏锚保留，SDK/schema 宜提供 deprecated alias，生成物须从 proto 重新生成不得手改 — [Source](https://a2a-protocol.org/latest/specification/)

### Inferences
- `stateTransitionHistory` 是 v0.3.0 独有能力名：按 v1.0 卡解析时它不会出现（状态变更历史当前改由流式事件/`TaskStatusUpdateEvent` 与 push 的 `StreamResponse` 承载），跨版本代码若检查该字段须按卡的 `protocolVersion` 分支 — [Source](https://a2a-protocol.org/v0.3.0/specification/)；[Source](https://a2a-protocol.org/latest/specification/)
- 扩展兼容判定本质是“URI 精确匹配”：版本号写在 URI 路径里（`/v1`），无独立的 version 协商字段，升版即新 URI — [Source](https://a2a-protocol.org/latest/specification/)

### Gaps
- 未确认 `stateTransitionHistory` 是在 v1.0 被正式删除还是仅从规范文本清单中省略；需核对 v1.0 proto 的 `AgentCapabilities` 定义 — [Source](https://github.com/a2aproject/A2A/blob/main/specification/a2a.proto)
- 扩展的 `params` 在协议层无 schema 约束机制，强类型校验完全由扩展自身规范承担 — [Source](https://a2a-protocol.org/latest/specification/)
- 客户端在 `GetExtendedAgentCard` 返回后“以扩展卡替换缓存公开卡”的有效期/版本变化判定，规范仅以“until the card's version changes”表述，无版本号比对算法 — [Source](https://a2a-protocol.org/latest/specification/)
