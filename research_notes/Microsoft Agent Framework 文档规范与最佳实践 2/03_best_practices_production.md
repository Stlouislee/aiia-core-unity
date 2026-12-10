# Microsoft Agent Framework (MAF) 最佳实践与生产加固

> 研究范围：MAF 官方文档（learn.microsoft.com/agent-framework）、GitHub `microsoft/agent-framework` 的 issues/discussions、Microsoft devblogs / Foundry blog、第三方博客与社区讨论。
> 采集时间：2026-12-07。MAF 迭代很快，文档页带有 `ms.date` / `updated_at`；关键页面的日期标注在引用处。"截至"指该信息在所引来源发布时的状态，不保证今天仍成立。
> 标记约定：**[官方]** = Microsoft 官方文档、官方博客或官方仓库内容；**[社区]** = 第三方博客、GitHub issue/discussion 中的用户报告或观点（不代表 Microsoft 立场）、Tech Community 用户讨论。MAF 同时提供 Python / .NET 实现，另有独立的 Go SDK（`microsoft/agent-framework-go`）。

## 官方设计指南：instructions、工具、上下文、线程、长会话与 RAG

### Takeaway
官方文档的核心态度是"能不用 agent 就不用"、agent 与 workflow 按控制需求选择；安全上把所有 LLM 可见输入（用户、工具参数、RAG 内容、历史）都视为不可信。会话一律通过 `AgentSession` 显式传递，长会话用（实验性的）compaction 控制 token，RAG 通过 context provider 或在模型按需调用搜索工具实现。

### Cited Findings

**Agents vs workflows / 总体设计**

- [官方] "If you can write a function to handle the task, do that instead of using an AI agent." Use an agent when the task is open-ended or conversational, needs autonomous tool use and planning, or a single LLM call (possibly with tools) suffices; use a workflow when the process has well-defined steps or you need explicit control over execution order and coordination. — [Overview](https://learn.microsoft.com/en-us/agent-framework/overview/)
- [官方] MAF 不会自动加载 `.env` 文件；需要自己调用 `load_dotenv()` 或在 shell/IDE 中设置环境变量。 — [Overview](https://learn.microsoft.com/en-us/agent-framework/overview/)
- [官方] MAF 面向"预计在生产中运行"的 agent：需要 durability、restartability、observability、governance、human-in-the-loop，以及 graph-based orchestration（sequential / concurrent / handoff / group collaboration）。 — [GitHub README](https://github.com/microsoft/agent-framework)

**Instructions / prompt 设计与信任边界**

- [官方] 消息角色信任表：`system` 是最高信任，必须永远不含不可信输入；`user`、`assistant`、`tool` 全部不可信。不要把终端用户输入放进 system-role 消息；框架会把无类型的文本默认归为 user role，但程序化构造消息时要自己小心。 — [Agent Safety](https://learn.microsoft.com/en-us/agent-framework/agents/safety)
- [官方] Context provider 和 history provider 能注入任意角色（包括 `system`）的消息，因此只能挂载可信的 provider；注意间接 prompt injection：被检索到的 RAG 文档可能含有隐藏指令，诱导 LLM 偏离或通过工具外泄数据。 — [Agent Safety](https://learn.microsoft.com/en-us/agent-framework/agents/safety)
- [官方] LLM 输出同样是不可信输出：幻觉、间接 prompt injection、恶意 payload（用于 XSS 的 HTML/JS、SQL、shell 命令）。在渲染到 HTML、当作代码执行、拼进数据库查询或任何安全敏感上下文前都要校验和清洗。 — [Agent Safety](https://learn.microsoft.com/en-us/agent-framework/agents/safety)

**工具 / function 设计**

- [官方] 把 LLM 提供的工具参数当作不可信输入（等价于 web API 的用户输入）：优先 allow-listing 而不是过滤已知坏模式；强制类型与取值范围（数值边界、字符串长度、日期范围）；限制字符串长度；接受文件路径时解析为绝对路径并验证落在允许目录内。 — [Agent Safety](https://learn.microsoft.com/en-us/agent-framework/agents/safety)
- [官方] 日志中的敏感数据：在 `Trace` 级别会记录完整 `ChatMessages` 集合（可能含 PII），"Trace level should never be enabled in production"；开启 `EnableSensitiveData` 后 telemetry 会包含完整聊天文本、function calls 与结果，生产环境不要开启。 — [Agent Safety](https://learn.microsoft.com/en-us/agent-framework/agents/safety)
- [官方] `AgentSession` 是可序列化的敏感数据；从不可信来源恢复 session 等同于接受不可信输入（存储后端被攻破可以篡改角色以提升信任），应存放在有访问控制与加密的存储中。 — [Agent Safety](https://learn.microsoft.com/en-us/agent-framework/agents/safety)
- [官方] 工具审批（HITL）：Python 用 `@tool(approval_mode="always_require")`（或 `never_require`），.NET 用 `ApprovalRequiredAIFunction` 包装工具；agent 返回 `result.user_input_requests` / `ToolApprovalRequestContent`，调用方展示工具名与参数后用 `to_function_approval_response(True/False)` / `CreateResponse(approved: ...)` 回传，并用同一个 session 继续运行；多个待审批调用要循环处理。 — [Tool approval](https://learn.microsoft.com/en-us/agent-framework/agents/tools/tool-approval)
- [官方] .NET 源码注释：`FunctionInvokingChatClient` 对 approval 的行为是 all-or-nothing——一个响应里只要有一个 `ApprovalRequiredAIFunction`，该响应中所有 `FunctionCallContent` 都会被转成 `ToolApprovalRequestContent`（包括本不需要审批的工具）；判断规则默认 closed：只有"已知且明确不是 ApprovalRequiredAIFunction"的工具才算不需要审批，未知工具名一律按需要审批处理。 — [ApprovalRequirement.cs](https://github.com/microsoft/agent-framework/blob/main/dotnet/src/Microsoft.Agents.AI/ChatClient/ApprovalRequirement.cs)
- [官方] 在拒绝时向模型说明原因，例如 `CreateResponse(approved: false, reason: "The user rejected this tool call. Do not retry it.")`，避免模型重试。 — [Agent_Step01_UsingFunctionToolsWithApprovals](https://github.com/microsoft/agent-framework/blob/main/dotnet/samples/02-agents/Agents/Agent_Step01_UsingFunctionToolsWithApprovals/Program.cs)
- [官方] `ToolApprovalMiddleware` 可把宿主策略转成审批响应：只批准本次、拒绝本次、记住该工具、或仅记住"相同参数"的调用；示例还演示了低风险调用的启发式自动批准。相关辅助函数：`create_always_approve_tool_response`、`create_always_approve_tool_with_arguments_response`。 — [tool_approval_middleware.py](https://github.com/microsoft/agent-framework/blob/main/python/samples/02-agents/tools/tool_approval_middleware.py)

**上下文、记忆与线程**

- [官方] `AgentSession` 在多次调用之间保存会话上下文；标准流程：创建 session → 每次 `run(...)` 传入 → 需要时按 service conversation ID 重建（`get_session(...)`）或从序列化状态恢复。 — [Conversations & Memory](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/)
- [官方] 使用服务端托管存储时，session 里可能只有不透明的服务端 ID。OpenAI Responses / Conversations 的 ID 默认按 API key 或 project 作用域隔离；如果同一个 key/project 服务多个终端用户，必须把这些 ID 存在服务端，并在恢复前校验已认证的用户或租户。 — [Conversations & Memory](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/)
- [官方] 会话相关文档分为：Session（结构与序列化）、Context Providers、Compaction、Storage、Chat History Memory Provider。 — [Conversations & Memory](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/)
- [官方] .NET `AgentSessionStore` 持久化的是完整 `AgentSession`，不只是消息：可能含服务端 conversation ID、框架管理的聊天历史、memory/context-provider 状态、排队消息、待审批项等；history provider 则单独决定消息存在哪里。 — [Self-hosting](https://learn.microsoft.com/en-us/agent-framework/hosting/self-hosting)

**长会话 / compaction**

- [官方] 对话变长会撞上 context window、抬高成本、增加延迟；compaction 通过删除/折叠/摘要旧消息来"保留重要上下文地缩小历史"。C# 与 Python 中该框架目前都是 experimental（C# 需 `#pragma warning disable MAAI001`）。 — [Compaction](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/compaction)
- [官方] Compaction 只适用于"自己在内存里管理历史"的 agent；对 Foundry Agents、开启了 store 的 Responses API（默认）和 Copilot Studio agent 这类服务端托管上下文的 agent 配置了也没有效果。 — [Compaction](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/compaction)
- [官方] 策略梯度（C#）：`ToolResultCompactionStrategy`（最低侵略性，只折叠工具结果）、`SummarizationCompactionStrategy`（中等，用 LLM 摘要）、`SlidingWindowCompactionStrategy`（高，按用户 turn 丢弃）、`TruncationCompactionStrategy`（高，token 预算兜底）、`PipelineCompactionStrategy`（组合，从温和到激进）。默认值举例：truncation 的 `MinimumPreserved` 为 32，tool-result 为 2，summarization 为 4。Python 对应 `ToolResultCompactionStrategy`、`SelectiveToolCallCompactionStrategy`、`SummarizationStrategy`、`SlidingWindowStrategy`、`TruncationStrategy`、`TokenBudgetComposedStrategy`；默认 tokenizer `CharacterEstimatorTokenizer` 使用 4 字符/token 的估算。 — [Compaction](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/compaction)
- [官方] Summarization 会把工具参数与结果发给摘要模型："Trust the summarizer client as much as the primary model"（工具参数/结果可能含敏感数据）；官方建议摘要用更小更便宜的模型（如 `gpt-4o-mini`）。 — [Compaction](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/compaction)
- [官方] .NET 中 `CompactionProvider` 的注册位置会改变语义：注册在 `ChatClientBuilder`（`UseAIContextProviders(...)`）上只压缩"本次请求在途"的消息，`ChatHistoryProvider` 保存的历史不变；若注册进 `ChatClientAgentOptions.AIContextProviders`，它在历史被存储之前运行，合成摘要可能进入持久化历史。想只压缩在途请求就注册在 chat client 层。 — [Compaction](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/compaction)
- [官方] Harness Agent 默认关闭 compaction：设置 `MaxContextWindowTokens` + `MaxOutputTokens` 才会创建默认的 `ContextWindowCompactionStrategy`，或用 `CompactionStrategy` 自定义；`DisableCompaction = true` 覆盖这些设置。 — [Compaction](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/compaction)

**RAG / context providers**

- [官方] MAF 的 RAG 有两条路：context provider（在模型调用前注入检索内容）和 search tool（模型按需检索 grounding 数据）。 — [RAG](https://learn.microsoft.com/en-us/agent-framework/agents/rag)
- [官方] .NET `TextSearchProvider` 关键选项：`SearchTime` 默认 `BeforeAIInvoke`，可设为 `OnDemandFunctionCalling`；`FunctionToolName` 默认 `"Search"`；`ContextPrompt` / `CitationsPrompt` 控制注入格式与引用要求；`RecentMessageMemoryLimit` 默认 0（禁用），用于把最近几条对话消息拼进搜索 query；`RecentMessageRolesIncluded` 默认 `ChatRole.User`。 — [RAG](https://learn.microsoft.com/en-us/agent-framework/agents/rag)
- [官方] Python `create_vector_search_tool()` 把任意 `SupportsVectorSearch` 实现变成 function tool：生成的工具始终带 `query` 字符串；filter/top/skip 里的 `Param` 会成为模型可见且被校验的额外参数（用 `Literal` 和数值约束限制取值）；支持 `approval_mode`、`search_type`（`vector` 或 `keyword_hybrid`）与 `result_mapper`；多个搜索工具必须使用不同的 name/description，便于模型选择。 — [RAG](https://learn.microsoft.com/en-us/agent-framework/agents/rag)
- [官方] Go 文档强调：在 search function 内做访问控制，并把检索文本和模型生成的搜索 query 都当作不可信输入。 — [RAG](https://learn.microsoft.com/en-us/agent-framework/agents/rag)

### Inferences
- Instructions/系统提示应由开发者完全拥有；用户输入、检索内容、工具输出只能进入 user/tool/assistant 消息。对 RAG 管道而言，这意味着 provider 输出要按不可信数据处理（内容隔离、引用标注、输出校验），而不是拼接进 system instruction。
- 工具 schema（`Literal`/enum、min/max、必填字段）既是 prompt engineering，也是输入校验的第一层；但服务端工具实现必须重复校验，不能依赖模型遵守 schema。
- 长会话成本控制应按"低侵略性优先"分层：先 `ToolResult` 折叠，再 `Summarization`，再窗口/截断；并且 .NET 中把 compaction 放在 chat-client 层，避免合成摘要污染持久历史。
- 选型前先确定 context 由谁管理：Foundry/Responses(store)/Copilot Studio 托管上下文时，本地 compaction 无意义，应改在平台侧做上下文与成本治理。

### Gaps
- Safety 页 "Implement resource limits" 一节的完整内容未抓取到（只有标题）。
- 没有找到单独成篇的官方 "prompt/instructions 设计" 最佳实践页；相关建议分散在 safety、overview、migration 文档中。
- 经典 RAG 最佳实践（分块、重排、召回评估）未在 MAF 文档中展开，只有集成方式。

## 可观测性（Observability）：OpenTelemetry、日志、指标、Tracing

### Takeaway
MAF 原生按 OpenTelemetry GenAI semantic conventions 埋点（Python 默认开启），所以工作重点是 exporter 配置、敏感数据开关和避免重复埋点；官方明确禁止在生产开启 sensitive data / Trace 日志。

### Cited Findings
- [官方] MAF 内置 observability：遵循 OpenTelemetry 标准，覆盖 agent/model 调用与工具执行，工作流也有自己的 span；可导出到任意 OTLP 兼容后端。 — [Observability](https://learn.microsoft.com/en-us/agent-framework/agents/observability)
- [官方] .NET 埋点方式：chat client 与 agent 分别 `.AsBuilder().UseOpenTelemetry(sourceName: SourceName, configure: cfg => cfg.EnableSensitiveData = true).Build()`；若代码中不指定 source name，默认是 `Experimental.Microsoft.Agents.AI`，则 tracer provider 要 `AddSource("Experimental.Microsoft.Agents.AI")`。 — [Observability](https://learn.microsoft.com/en-us/agent-framework/agents/observability)
- [官方] 同时在 chat client 和 agent 上开启 observability 会产生重复信息（prompt/response 在两个 span 中各出现一次）；按需只在一层开启。只在开发/测试环境开启 sensitive data。 — [Observability](https://learn.microsoft.com/en-us/agent-framework/agents/observability)
- [官方] .NET 导出示例：`Sdk.CreateTracerProviderBuilder().SetResourceBuilder(resourceBuilder).AddSource(SourceName).AddAzureMonitorTraceExporter(...)`；本地开发可用 Aspire Dashboard（OTLP `localhost:4317`）；metrics 用 `AddMeter`，logs 走 `Microsoft.Extensions.Logging`。 — [Observability](https://learn.microsoft.com/en-us/agent-framework/agents/observability)
- [官方] Python "natively instrumented and enabled by default"：只差 exporter 配置。推荐直接用标准 OTel 环境变量：启动时调用一次 `configure_otel_providers()`（自动读取 `OTEL_EXPORTER_OTLP_*`），或设置 `ENABLE_CONSOLE_EXPORTERS=true` 输出到控制台。 — [Python observability samples README](https://github.com/microsoft/agent-framework/blob/main/python/samples/02-agents/observability/README.md)
- [官方] `configure_otel_providers` 必须在应用启动时调用一次、在任何 telemetry 被捕获之前调用；"DO NOT call this method multiple times, as it may lead to unexpected behavior." — [agent_framework.observability API](https://learn.microsoft.com/en-us/python/api/agent-framework-core/agent_framework.observability?view=agent-framework-python-latest)
- [官方] 提供 5 种常见配置模式；`use_microsoft_opentelemetry(enable_azure_monitor=True)` 一次性配置 Microsoft OTel distro 与 Azure Monitor exporter；只想关闭 baseline GenAI message events 而保留第三方 provider 配置时用 `enable_instrumentation()`。 — [Python observability samples README](https://github.com/microsoft/agent-framework/blob/main/python/samples/02-agents/observability/README.md)
- [官方] 自定义 agent/chat client 可用类装饰器 `@use_agent_instrumentation` / `@use_instrumentation`（必须作用于类而不是实例）；`capture_usage=True` 默认捕获 token usage，若底层 traces 已捕获 token usage 应设为 `False` 以免重复计算。 — [agent_framework.observability API](https://learn.microsoft.com/en-us/python/api/agent-framework-core/agent_framework.observability?view=agent-framework-python-latest)
- [官方] MCP trace 传播：存在活动 span 时，MAF 会通过 `tools/call` 请求的 `params._meta` 字段，用全局配置的 propagator（默认 W3C Trace Context，生成 `traceparent`/`tracestate`）向 MCP server 传播 trace context；仅适用于 agent 进程通过 `MCPStreamableHTTPTool`、`MCPStdioTool` 等 client-opened MCP 连接。 — [Observability (Python)](https://learn.microsoft.com/en-us/agent-framework/agents/observability?pivots=programming-language-python)
- [官方] 共享 telemetry resource 应包含字符串属性 `"microsoft.agent-framework": "True"`（用于官方 dashboard 区分流量）；它不是 per-span tag。应用自己管理 provider 时要加到 `ResourceBuilder`，或在初始化前设置 `OTEL_RESOURCE_ATTRIBUTES=microsoft.agent-framework=True`。官方 Agent Overview / Workflow Overview dashboard：`aka.ms/amg/dash/af-agent`、`aka.ms/amg/dash/af-workflow`。 — [AgentOpenTelemetry README](https://github.com/microsoft/agent-framework/blob/main/dotnet/samples/02-agents/AgentOpenTelemetry/README.md)
- [官方] App Service 教程中的生产式接法：.NET `UseOpenTelemetry(agentSource, options => options.EnableSensitiveData = false)` + `AddOpenTelemetry().WithTracing(t => t.AddSource(agentSource)).WithMetrics(m => m.AddMeter(agentSource))`；Python 在启动时 `configure_azure_monitor(resource=create_resource())` + `enable_instrumentation(enable_sensitive_data=False)`。MAF 会发出 agent、model、tool、token、error telemetry，可在 App Insights 的 `customDimensions` 中看到 `gen_ai.agent.name`、`gen_ai.agent.id`、`gen_ai.usage.*`。 — [App Service monitoring tutorial](https://learn.microsoft.com/en-us/azure/app-service/tutorial-ai-agent-monitoring-dotnet)
- [官方] Python 默认安装的 OTel 包：`opentelemetry-api`、`opentelemetry-sdk`、`opentelemetry-semantic-conventions-ai`。 — [Observability](https://learn.microsoft.com/en-us/agent-framework/agents/observability?pivots=programming-language-python)

### Inferences
- 生产配置建议：启动时一次性初始化 exporter，设置采样率与脱敏 processor，保持 `EnableSensitiveData`/`enable_sensitive_data=False`，只在一层（chat client 或 agent）埋点，并给资源加 `microsoft.agent-framework=True` 以复用官方 dashboard。
- Python 默认埋点意味着真正的风险不是"没有 telemetry"，而是"没有配 exporter 而静默丢失"以及"配了控制台/详细 exporter 而泄露 PII"。
- MCP 的 `_meta` trace 传播对跨进程排障很有价值，但它只覆盖由 agent 进程打开的 MCP 连接，server 侧仍需自己接入 OTel。

### Gaps
- 未获取完整的 span/metric 名称清单与 GenAI semantic conventions 版本支持矩阵。
- 没有找到官方关于采样策略、OTel Collector 成本控制的建议。
- Go SDK 的 observability 细节未调研。

## 评估与测试（Evaluation & Testing）

### Takeaway
MAF 自带 provider-agnostic 的评估框架：本地 deterministic checks 适合 CI 内循环，Foundry 云端 evaluators 用于生产级评估，二者可在同一次运行中组合；企业级测试/红队要求来自 Cloud Adoption Framework 和 Foundry 的能力。

### Cited Findings
- [官方] 内置评估框架围绕三个原则：provider-agnostic（核心类型与编排函数适用于任何 evaluation provider）、zero friction、progressive disclosure。核心类型：`EvalItem`（包装完整对话，并按 split strategy 推导 query/response）、`EvalResults`；入口 `evaluate_agent` / `evaluate_workflow`。 — [Evaluation](https://learn.microsoft.com/en-us/agent-framework/agents/evaluation)
- [官方] `LocalEvaluator` 不发 API 调用，适合内循环开发、CI smoke test；内置检查如 `EvalChecks.KeywordCheck("weather", "temperature")`、`EvalChecks.ToolCalledCheck("get_weather")`（C#），也可传入自定义 check 函数。 — [Evaluation](https://learn.microsoft.com/en-us/agent-framework/agents/evaluation)
- [官方] 多轮对话必须按 split strategy 拆成 query/response 再评估：`Last turn`（默认，评估某一时点的回答质量）、`Full`（首个 user 消息为 query，其余为 response，评估任务完成度和整体轨迹）、`Per-turn`（每个 user→assistant 交换带累计上下文独立评分）。 — [Evaluation](https://learn.microsoft.com/en-us/agent-framework/agents/evaluation)
- [官方] 可在一次评估运行中组合本地 checks 与 Microsoft Foundry 的云端 evaluators。 — [Evaluation](https://learn.microsoft.com/en-us/agent-framework/agents/evaluation)
- [官方] Cloud Adoption Framework 对 agent 的运营标准：评估标准要求每个业务场景定义可度量的成功标准；测试标准区分 baseline testing（所有生产 agent）与 risk-based testing（访问敏感数据或执行有后果动作的 agent 需额外对抗/误用测试）；平台能力上 Foundry 有 AI Red Teaming Agent 做自动化对抗测试，Copilot Studio 有独立测试指南；还要求部署与生命周期标准。 — [CAF operational standards](https://learn.microsoft.com/en-us/azure/cloud-adoption-framework/ai-agents/operational-standards)
- [官方·相邻产品] Microsoft 365 Agents SDK 的 "Prepare an agent for production" 给出跨语言的 8 组控制项：deployment boundary、inbound authentication/authorization、service URL 与出站主机校验、configuration/identity/secrets、durable state and concurrency、HTTP and traffic protection、observability and operations、AI/retrieval/tools；并要求用 production-readiness contract 与 readiness matrix 记录 control ID、适用性、依赖与证据。注意这是 Agents SDK 文档，不是 MAF 专属。 — [Prepare an agent for production](https://learn.microsoft.com/en-us/microsoft-365/agents-sdk/production-ready-agent/production-ready-agent)

### Inferences
- 实用分层：CI 中用 `LocalEvaluator` + `ToolCalledCheck`/`KeywordCheck` 做回归与 smoke；发布门禁用 Foundry evaluators 对真实对话集评分；多轮场景要明确选 `Last turn` 还是 `Full`，否则评估结论会答非所问。
- "是否具有副作用"应决定测试强度：只读问答型 agent 可用代表性场景；有写操作、支付、对外发消息的 agent 必须有对抗测试与审批路径测试（参考 CAF 的 risk-based testing）。

### Gaps
- 未找到 MAF 专属的 red teaming 详细文档；CAF 只指向 Foundry 的 AI Red Teaming Agent。
- 官方 evaluator 的完整清单、默认阈值、如何把评估结果接入 CI 门禁的示例未获取。

## 部署与托管（Deployment & Hosting）

### Takeaway
官方托管首选 Foundry Hosted Agents（服务已 GA，`azd` 工具链成熟）；自托管仅在需要接入自有基础设施时使用，而 .NET/Python hosting 包截至 2026 年末仍是 prerelease，且 MAF 不自带通用持久 session store，生产必须自己实现。会话续接 ID 必须按已认证用户/租户隔离。

### Cited Findings
- [官方] 托管选项分三类：Foundry Hosted Agents（Microsoft 托管）、self-hosting（自有 ASP.NET Core/容器/运行时）、Durable Extension（长时运行/durable execution）。 — [Hosting 文档索引](https://learn.microsoft.com/en-us/agent-framework/); [Self-hosting](https://learn.microsoft.com/en-us/agent-framework/hosting/self-hosting)
- [官方] .NET 自托管：`Microsoft.Agents.AI.Hosting` 为 prerelease；提供 `AddAIAgent`（DI 注册命名 agent）、`AddWorkflow`（可链 `AddAsAIAgent`）、`IHostedAgentBuilder`、可选的 `AgentSessionStore`；协议集成包（`Microsoft.Agents.AI.Hosting.OpenAI`、`Microsoft.Agents.AI.Hosting.A2A.AspNetCore`）解析命名 `AIAgent` 并映射路由，例如 `app.MapOpenAIResponses(hostedAgent)`。应用自己负责 middleware、认证、授权、请求校验、允许的 model options 与持久存储。 — [Self-hosting](https://learn.microsoft.com/en-us/agent-framework/hosting/self-hosting)
- [官方] "MAF doesn't include a general-purpose durable session store." `InMemoryAgentSessionStore` 在进程退出后丢失全部 session，也不能跨实例共享；生产要实现自己的 `AgentSessionStore`（按 `agent.Id` + 不透明 continuation ID 建键），且 `GetSessionAsync` 每次都必须返回独立的 session 实例。 — [Self-hosting](https://learn.microsoft.com/en-us/agent-framework/hosting/self-hosting)
- [官方] Session 续接安全：continuation ID 只标识会话、不证明调用者拥有它。应按已认证用户/租户/授权边界分区；`IsolationKeyScopedAgentSessionStore` 用 `AgentIsolationKeyProvider` 把 isolation key 与协议 ID 组合；ASP.NET Core 可 `UseClaimsBasedAgentIsolation()`（默认声明 `ClaimTypes.NameIdentifier`），该 provider 不负责认证。`WithSessionStore(...)` 默认启用严格隔离。持久化 session 可能含敏感数据，需要访问控制与加密。 — [Self-hosting](https://learn.microsoft.com/en-us/agent-framework/hosting/self-hosting)
- [官方] Python 自托管包（`agent-framework-hosting`、`-hosting-responses`、`-hosting-telegram`、`agent-framework-a2a`、`-hosting-a2a`、`-hosting-mcp`）也是 prerelease；`AgentState` 把 agent target 与 `SessionStore` 配对；默认 `SessionStore` 是进程内存、无淘汰策略；`WorkflowState` 的 checkpoint 存储由应用自己负责；不绑定 web 框架（FastAPI、Django、Flask、Azure Functions 均可）。durable host 官方建议把 history 交给独立 `HistoryProvider`（按消息逐条追加比每轮重写整个 session 更高效）。 — [Self-hosting](https://learn.microsoft.com/en-us/agent-framework/hosting/self-hosting)
- [官方] Python 自托管的续接安全步骤：认证调用者 → 授权访问该状态 → 按租户/用户/工作区划分持久状态 → 只有在 run 或 stream 完成后才持久化 session/checkpoint。 — [Self-hosting](https://learn.microsoft.com/en-us/agent-framework/hosting/self-hosting)
- [官方] Foundry Hosted Agents 是运行在 Foundry Agent Service 里的容器化应用：每个 agent 分配专用 Entra ID，暴露 `{project_endpoint}/agents/{agent_name}` 端点，由平台负责伸缩、session 持久化、可观测性与生命周期；支持 scale to zero（空闲不收费）、冷启动可预测、scale-to-zero 后文件系统与会话身份完整恢复。 — [From Local to Production (devblogs, 2026-05-06)](https://devblogs.microsoft.com/agent-framework/from-local-to-production-deploy-your-microsoft-agent-framework-agent-with-foundry-hosted-agents)
- [官方] 未使用时的 session 默认保留最长 30 天；空闲计算 15 分钟后被取消分配，下次请求时无缝恢复。协议二选一/兼有：`Responses`（OpenAI 兼容 `/responses`，平台管理历史、流式事件、后台执行）与 `Invocations`（自定义 request/response schema，适合非对话型 workflow）；"We recommend starting with /responses if you are not sure which one to use." 每次部署是不可变的版本快照，可按版本分流流量做 canary 或 blue/green，并可即时回滚。 — [From Local to Production](https://devblogs.microsoft.com/agent-framework/from-local-to-production-deploy-your-microsoft-agent-framework-agent-with-foundry-hosted-agents)
- [官方] azd 工作流：`azd ai agent init -t <azure.yaml> --src .`（可用 `--deploy-mode container` 或 `code`、`--protocol responses|invocations`）、`azd ai agent run`、`azd ai agent invoke --local "Hello!"`、`azd deploy`、`azd up`（provision + deploy）。Foundry hosting 会向容器注入 `FOUNDRY_PROJECT_ENDPOINT`、`AZURE_AI_MODEL_DEPLOYMENT_NAME`、`APPLICATIONINSIGHTS_CONNECTION_STRING`。 — [Step 7: Host your agent](https://learn.microsoft.com/en-us/agent-framework/get-started/hosting); [Deploy a hosted agent](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/deploy-hosted-agent); [Foundry Hosted Agents](https://learn.microsoft.com/en-us/agent-framework/hosting/foundry-hosted-agent)
- [官方] Microsoft Foundry 的 azd 扩展 bundle（`microsoft.foundry`）于 2026-11-05 达到 1.0 GA；需要 azd 1.37.0+；agent 与部署配置保存在代码旁的 `azure.yaml` 中，可 eject 成可编辑的 Bicep/Terraform。`azd deploy` 会远程在 ACR 构建镜像、创建 agent version、创建专用 Entra agent identity 并分配 RBAC。 — [Foundry azd extension GA (devblogs)](https://devblogs.microsoft.com/foundry/microsoft-foundry-azure-developer-cli-ga); [Deploy a hosted agent](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/deploy-hosted-agent)
- [官方] "Microsoft Foundry Hosted Agents, the managed hosting service, is generally available"，但 "The Python agent-framework-foundry-hosting integration is prerelease." 托管 agent 协议已升到 2.0.0，与 1.0.0 不兼容；`agent-framework-foundry-hosting==1.0.0a260625` 是最后支持 1.0.0 的版本。升级需改 `agent.manifest.yaml`/`agent.yaml` 并升级包。 — [Foundry Hosted Agents](https://learn.microsoft.com/en-us/agent-framework/hosting/foundry-hosted-agent); [foundry-hosted-agents samples README](https://github.com/microsoft/agent-framework/blob/main/python/samples/04-hosting/foundry-hosted-agents/README.md)
- [官方] 官方 demo 模板把区域限制在同时支持 Responses API、evaluations、red teaming 的区域（示例：`eastus2`、`francecentral`、`northcentralus`、`swedencentral`）；`azd up` 一次部署 agent 和 workflow。 — [foundry-hosted-agentframework-demos](https://github.com/Azure-Samples/foundry-hosted-agentframework-demos)
- [官方] Microsoft Tech Community（Azure AI Foundry 团队博客）关于全球企业多 agent 系统的生产设计：数据驻留必须在设计阶段决定（多区域+托管本身不等于驻留或故障转移）；要把状态契约分类并指定所有者（进程内存、session 文件、对话/响应链、框架 session 与 checkpoint、审批与外部任务）；选择"最小充分"架构；追踪 identity chain；让恢复与取消可显式表达；盘点网络与容量倍数；知识访问必须带授权；每个控制路径都需要被验证的证据。 — [Global enterprise multi-agent systems in production: Design and security (Part 1)](https://techcommunity.microsoft.com/blog/azure-ai-foundry-blog/global-enterprise-multi-agent-systems-in-production-design-and-security-part-1/4564913)

### Inferences
- 默认路径应是 Foundry Hosted Agents + Responses protocol + azd；只有当组织需要自持会话存储、网络隔离或现有 ASP.NET Core/FastAPI 基础设施时才自托管，并且必须自带 durable `AgentSessionStore` + history provider + isolation key。
- Prerelease hosting 包意味着需要锁定版本、把升级当作发布事件（协议 1.0.0→2.0.0 的不兼容就是例证）。
- Scale-to-zero + 30 天 session 适合交互式对话；超过 15 分钟的空闲恢复、需要 exactly-once 的长任务则应使用 Durable Extension 或自建 checkpoint store。

### Gaps
- 未找到 Foundry Hosted Agents 的并发/配额/伸缩上限等具体数字。
- Durable Extension 的细节（支持的 backend、配置方式）未抓取。
- azd 模板与 hosting 协议组合未穷举；Go 的 hosting 能力有限（仅 protocol-specific 集成）。

## 安全（Security）

### Takeaway
官方立场：框架只提供 building blocks，输入校验、数据流安全、工具配置由开发者负责。生产落地要把工具审批、参数校验、最小权限凭据、输出清洗、会话存储隔离组合成纵深防御，并警惕"审批已回复 ≠ 副作用只执行一次"。

### Cited Findings
- [官方] 信任边界：工具函数执行开发者提供的代码，可能调用外部 API/数据库；外部服务的认证、加密、连接细节由开发者选择的 SDK 处理，MAF 不管理。连接外部服务前要确认信任 endpoint URL 与运营方。 — [Agent Safety](https://learn.microsoft.com/en-us/agent-framework/agents/safety)
- [官方] system 消息永远不要包含不可信输入；不要程序化地把用户输入放进 system-role 消息。 — [Agent Safety](https://learn.microsoft.com/en-us/agent-framework/agents/safety)
- [官方] 只挂载可信的 context/history provider；警惕 RAG 文档中的隐藏指令（间接 prompt injection）导致偏离或通过工具外泄数据。 — [Agent Safety](https://learn.microsoft.com/en-us/agent-framework/agents/safety)
- [官方] 工具参数按不可信输入处理：allow-listing、类型/范围约束、字符串长度上限、文件路径解析并限制目录。 — [Agent Safety](https://learn.microsoft.com/en-us/agent-framework/agents/safety)
- [官方] 生产日志策略：`Trace` 级别会记录完整 `ChatMessages`（可能含 PII），永不用于生产；`EnableSensitiveData` 只在开发/测试开启。 — [Agent Safety](https://learn.microsoft.com/en-us/agent-framework/agents/safety)
- [官方] Session 是敏感数据：从不可信来源恢复等同于接受不可信输入，存储需要访问控制与加密。 — [Agent Safety](https://learn.microsoft.com/en-us/agent-framework/agents/safety)
- [官方] 工具审批是官方 HITL 机制：`approval_mode="always_require"` / `ApprovalRequiredAIFunction`，在 run 返回的 `user_input_requests` 中检查 `function_call` 的 name/arguments，用户决定后回传 approval response 并复用同一个 session。工作流场景通过 RequestPort / `RequestInfoEvent` 携带 `ToolApprovalRequestContent` 暂停并恢复。 — [Tool approval](https://learn.microsoft.com/en-us/agent-framework/agents/tools/tool-approval); [Human-in-the-loop](https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop)
- [官方] `DefaultAzureCredential` 适合开发，生产中应改用具体凭据（如 `ManagedIdentityCredential`），避免延迟、非预期凭据探测和 fallback 机制带来的风险。 — [Observability](https://learn.microsoft.com/en-us/agent-framework/agents/observability); [SK migration guide](https://learn.microsoft.com/en-us/agent-framework/migration-guide/from-semantic-kernel/)
- [官方] Foundry Hosted Agents 为每个 agent 分配专用 Entra ID，可直接调用 Foundry 模型与 Toolbox，无需在镜像中保存密钥。 — [From Local to Production](https://devblogs.microsoft.com/agent-framework/from-local-to-production-deploy-your-microsoft-agent-framework-agent-with-foundry-hosted-agents)
- [社区] 生产集成 `agent_framework.security`（FIDES 污点模型）时的真实事故（issue #7455，2026-07-31）：`LabelTrackingFunctionMiddleware._context_label` 与 `PolicyEnforcementFunctionMiddleware._pending_policy_approvals` 是实例属性而非 session 状态，当同一个 Agent 被多个并发会话共享时，一个用户的 taint 会泄漏到该进程内所有其他会话；被策略拦截的调用会终止 turn 并返回空文本；审计字段 `turn_number` 从未被写入，日志里永远是 `turn: -1`。 — [Issue #7455](https://github.com/microsoft/agent-framework/issues/7455)
- [社区] Handoff workflow + Foundry Responses + `ApprovalRequiredAIFunction` 时，一次工具调用产生两个 `mcp_approval_request`（id 不同、参数相同）；带审批的 response 仍被标记为 `completed`；工具已执行并产生真实副作用（预订成功），但调用方收到的 run 却报失败，且日志无异常（所有 `POST /responses` 都是 200）→ 客户端若重试会重复预订（issue #8577，2026-09-21）。 — [Issue #8577](https://github.com/microsoft/agent-framework/issues/8577)
- [社区/官方维护者] 远程 MCP schema drift（discussion #4725）：MCP server 独立演进，工具消失或 schema 收紧并不罕见；此前 Python 会跨 reset 保留旧工具定义，两个 runtime 都只给出不透明的 transport 错误。修复方向：reset 时清理缓存、对 missing-tool / schema-mismatch 给出稳定分类标记、命中后刷新，并让 .NET 与 Python 收敛到同一 fail-closed 契约。 — [Discussion #4725](https://github.com/microsoft/agent-framework/discussions/4725)
- [官方] Foundry 部署可用 content safety guardrail 对 prompt/response 做内容安全策略筛查。 — [Deploy a hosted agent](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/deploy-hosted-agent)

### Inferences
- 纵深防御组合：审批（不可逆操作 `always_require`）+ 服务端参数校验 + 最小权限凭据（managed identity，按工具分权）+ 输出清洗 + 会话按租户隔离存储 + 审计日志（记录谁在何时批准了什么）。
- 共享 Agent 实例是真实风险点：所有 per-conversation 状态必须放进 `AgentSession`/middleware 的 session state，而不是 middleware 实例字段。
- 审批流程必须结合幂等（在工具内部生成并复用 idempotency key），因为"人已批准"不等于"副作用 exactly-once"。

### Gaps
- MAF 没有专门的 prompt injection 防护清单页；只有 safety 页的通用建议。
- Azure AI Content Safety / guardrail 与 MAF 的深度集成细节未调研。
- MCP server 侧的认证/授权（OAuth 等）最佳实践未覆盖。

## 可靠性与成本（Reliability & Cost）

### Takeaway
框架提供多轮工具循环、checkpoint 与 compaction 等机制，但重试、幂等和预算控制主要由应用负责；社区报告显示瞬态错误处理和"执行了但未确认"的副作用是主要生产风险。

### Cited Findings
- [官方] MAF 的 Agent 默认多轮：会持续调用工具直到能给出最终答案，并内置防止无限循环的安全机制；与之对比 AutoGen 的 `AssistantAgent` 默认单轮，除非设置 `max_tool_iterations`。 — [AutoGen migration guide](https://learn.microsoft.com/en-us/agent-framework/migration-guide/from-autogen/)
- [社区] 调用上限（discussion #10356，2026-11-14）：`client.function_invocation_configuration["max_iterations"]` 限制模型往返（默认 40）；它不限制单轮并行工具调用，所以还要设置 `max_function_calls`、`max_duration_seconds`，并在昂贵工具上设 `max_invocations`；写操作在工具内生成幂等 key 并在模型重试同一调用时复用；把 function call 与 result 分开记录在同一 run id 下。 — [Discussion #10356](https://github.com/microsoft/agent-framework/discussions/10356)
- [社区] 瞬态错误（issue #8282，2026-09-11）：Foundry 返回 `ReadError`、5xx `APIError`、`httpx.RemoteProtocolError` 等可重试异常时，MAF 直接终止整个 workflow 而不是从最后一个 checkpoint 重试该 agent step；崩溃后实例的 `_is_running` 仍为 `True`，再次 `.run()` 会抛 `RuntimeError: Workflow is already running. Concurrent executions are not allowed.`；streaming 与非 streaming 路径都受影响。 — [Issue #8282](https://github.com/microsoft/agent-framework/issues/8282)
- [官方/社区讨论] Workflow 本身已有 checkpointing 并可从 checkpoint 恢复（维护者 Eric Zhu 确认）；社区（含维护者讨论）指出 checkpointing 与真正 durable execution 的差别：崩溃发生在"步骤完成但 checkpoint 尚未落盘"之间会丢状态，且重启时取最新 checkpoint id 有竞态；Dapr 类 durable engine 用 append-only log 把 activity 与其记录作为单次提交。官方现在提供 Durable Extension 作为 durable execution 路径。 — [Discussion #1092](https://github.com/microsoft/agent-framework/discussions/1092); [Hosting 索引](https://learn.microsoft.com/en-us/agent-framework/)
- [社区] HITL + checkpoint 实测（MAF 1.26.0，2026-11-30）：checkpoint 开销约 0.47 ms（无 checkpoint）→ 0.69 ms（`InMemoryCheckpointStorage`）→ 1.65 ms（`FileCheckpointStorage`）/次；冷启动恢复约 340 ms（其中 285 ms 是 imports，34 ms 加载 checkpoint 并构建图，19 ms 恢复执行）；checkpoint 大小取决于 payload：短说明时单次最大 2.1 KB、一次运行 6 个共 8.9 KB；消息里带 1 MB 文档时每个 checkpoint 1.3 MB、整次运行 5.3 MB（同一消息出现在多个 checkpoint）→ 大文档应放 blob storage，只传 URL；`FileCheckpointStorage` 从不自动删除，需要清理规则。 — [Pondhouse Data blog](https://www.pondhouse-data.com/blog/human-in-the-loop-checkpoints-microsoft-agent-framework)
- [社区] 同一实测也强调：checkpoint 只保护步骤间状态，有副作用的操作无论托管在哪都需要 idempotency key；Microsoft 对 Durable Extension 明确说明 durable checkpointing 不等于 exactly-once，Foundry host 同理；pickle checkpoint 是信任边界（目录只对服务可写）；一个 Workflow 实例同时只能跑一个 run，第二个 `run()` 会报错，需要每请求新建图；框架没有"所有待审批项"的 inbox，需要自己的表/工单系统；谁在何时批准了什么应进入审计日志与 trace。 — [Pondhouse Data blog](https://www.pondhouse-data.com/blog/human-in-the-loop-checkpoints-microsoft-agent-framework)
- [官方] Compaction 直接降低 token、成本与延迟；摘要模型可用便宜的小模型。 — [Compaction](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/compaction)
- [官方] Foundry Hosted Agents 支持 scale to zero：空闲时不收费，15 分钟空闲后取消计算、下次请求恢复。 — [From Local to Production](https://devblogs.microsoft.com/agent-framework/from-local-to-production-deploy-your-microsoft-agent-framework-agent-with-foundry-hosted-agents)
- [社区] FinOps 讨论（Azure AI Foundry Tech Community）：agentic 系统成本被工具链和重试/推理深度放大；有效做法是平台级强制的 per-agent 预算、区分 always-on 与 burst agent、按业务单位对齐成本 telemetry（cost per ticket / document / workflow completion）。 — [Tech Community thread](https://techcommunity.microsoft.com/discussions/azure-ai-foundry-discussions/turning-%E2%80%9Ccool-agent-demos%E2%80%9D-into-accountable-systems-%E2%80%93-how-are-you-doing-this-in-/4477504/replies/4481539)
- [官方·示例] 模型选择在文档中没有统一原则；官方 samples 的默认值只是示例，例如 RAG 示例用 `gpt-5.4-nano`、compaction 摘要建议 `gpt-4o-mini`、Foundry 托管示例默认 `gpt-5.4-mini`。不要把它们当作官方推荐。 — [RAG](https://learn.microsoft.com/en-us/agent-framework/agents/rag); [Compaction](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/compaction)

### Inferences
- 框架不保证重试或幂等：生产需要在工具内实现幂等、在 workflow 外层实现带退避的重试与 checkpoint resume，并把"已执行但未确认"建模成显式状态（查询 provider 的真实结果），而不是自动重试。
- 成本 ≈ 上下文大小 × 轮数：三层最直接的控制是 compaction（控制上下文）、`max_iterations`/`max_function_calls`（控制轮数）、per-tool `max_invocations`（控制单工具爆炸）；再叠加平台级预算。
- Checkpoint 开销本身可忽略（毫秒级），真正的成本是 payload 大小和恢复时的 import 冷启动。

### Gaps
- 没有找到 MAF 官方的 retry policy / 错误分类文档；issue #8282 是否已在后续版本修复未验证。
- Token 计量 API、预算/配额强制、速率限制的官方细节未调研。
- Background agents 的文档（长时运行、取消）存在但未抓取。

## 迁移指南：从 Semantic Kernel / AutoGen 迁移

### Takeaway
官方迁移指南显示迁移主要是"做减法"：SK 的 Kernel/plugin/thread 类型被移除，统一为 `AIAgent` + `AgentSession`；AutoGen 的 Team/GraphFlow 被数据流的 Workflow 替代。但语义变化（agent 默认无状态、默认多轮工具循环、session 由 agent 创建）是常见迁移陷阱。

### Cited Findings

**从 Semantic Kernel**

- [官方] .NET 命名空间改为 `Microsoft.Extensions.AI`（消息/内容类型）+ `Microsoft.Agents.AI`；不再需要 `Kernel`。Provider 扩展方法直接创建 agent：`chatClient.AsAIAgent(instructions: ...)`、`aiProjectClient.AsAIAgent(model: ..., instructions: ...)`。 — [SK migration guide](https://learn.microsoft.com/en-us/agent-framework/migration-guide/from-semantic-kernel/)
- [官方] Thread 创建由 agent 负责：`AgentSession session = await agent.CreateSessionAsync();`（SK 需调用方知道 thread 类型并手动创建）。MAF 的 `AgentSession` 没有删除 API（并非所有 provider 支持托管历史或删除）；需要删除时由调用方跟踪 session 并通过 provider SDK 删除，例如 `await assistantClient.DeleteThreadAsync(session.ConversationId)`。OpenAI Assistants 已弃用，官方建议迁到 Responses 的 conversation 模型。 — [SK migration guide](https://learn.microsoft.com/en-us/agent-framework/migration-guide/from-semantic-kernel/)
- [官方] 工具注册不再需要 `[KernelFunction]`、Plugin 类或 Kernel：`AIFunctionFactory.Create(GetWeather)` 一步完成；方法上的 `[Description]` 是可选描述。调用 API 从 `InvokeAsync` 变为 `RunAsync`，非流式返回单个 `AgentResponse`（`.Text` 与 `.Messages`），流式用 `RunStreamingAsync` 返回 `AgentResponseUpdate`。参数选项用 `ChatClientAgentRunOptions(new() { MaxOutputTokens = 1000 })`（注意并非所有 `AIAgent` 都支持）。DI 中注册 `services.AddKeyedSingleton<AIAgent>(() => client.AsAIAgent(...));`。 — [SK migration guide](https://learn.microsoft.com/en-us/agent-framework/migration-guide/from-semantic-kernel/)
- [官方] 类型收敛：`ChatCompletionAgent`、`OpenAIAssistantAgent`、`AzureAIAgent` 统一为 `ChatClientAgent`（基于任何实现 `IChatClient` 的 SDK）。 — [SK migration guide](https://learn.microsoft.com/en-us/agent-framework/migration-guide/from-semantic-kernel/)
- [官方] Python：包从 `semantic-kernel` 变为 `agent-framework`（core 包 `agent-framework-core` + `agent-framework-openai` / `-foundry` / `-mem0` / `-copilotstudio` 等 provider 包；`pip install agent-framework` 是元包，可按需只装 provider）；导入仍来自 `agent_framework` 命名空间（如 `from agent_framework.foundry import FoundryChatClient`）。大多数 agent 用 `Agent`，另有 `CopilotStudioAgent` 与 `A2AAgent`；全部继承 `BaseAgent` 并满足 `SupportsAgentRun`。Session 可以是本地或服务端托管：`agent.create_session()`、`agent.get_session(service_session_id=...)`，或运行时的 `session=session`。 — [SK migration guide](https://learn.microsoft.com/en-us/agent-framework/migration-guide/from-semantic-kernel/)
- [官方] SK 兼容层：已有 `KernelFunction` 可用 `.as_agent_framework_tool(kernel=...)` 转成 MAF 工具（要求 `semantic-kernel` ≥ 1.38）；SK VectorStore collection 的 `create_search_function(...)` 结果同样可转换，适用于任何 SK VectorStore connector。这是渐进迁移的关键路径。 — [SK migration guide](https://learn.microsoft.com/en-us/agent-framework/migration-guide/from-semantic-kernel/)

**从 AutoGen**

- [官方] 概念对应：AutoGen 是事件驱动 core + 高层 `Team`；MAF 围绕类型化、图结构的 `Workflow`（typed edges、executor 就绪即激活、并发执行）。`FunctionTool` 手动包装 → `@tool` 自动推导 schema；`AssistantAgent` 默认单轮（除非 `max_tool_iterations`）→ MAF `Agent` 默认多轮、持续调用工具直到得到最终答案。 — [AutoGen migration guide](https://learn.microsoft.com/en-us/agent-framework/migration-guide/from-autogen/)
- [官方] 运行时：AutoGen 有 embedded 与实验性 distributed runtime；MAF 目前专注单进程组合，分布式执行是计划中的能力。 — [AutoGen migration guide](https://learn.microsoft.com/en-us/agent-framework/migration-guide/from-autogen/)
- [官方] `Agent` 默认无状态：不在调用之间保留历史，必须用 `AgentSession`（`session = agent.create_session()`，然后每次 `agent.run(..., session=session)`）。不传 session 时 "What about that number times 10?" 之类的追问会失去上下文。Session 可外部持久化（如 Redis history provider）。OpenAI Assistants 专属面已不在 Python 指南中，改用 Responses client 或 `FoundryAgent`。 — [AutoGen migration guide](https://learn.microsoft.com/en-us/agent-framework/migration-guide/from-autogen/)
- [官方] Workflow 与 GraphFlow 的本质差异：GraphFlow 是 control-flow（边是转换、消息广播给所有 agent、按广播内容条件转换）；Workflow 是 data-flow（消息沿特定边路由、executor 由边激活、支持并发）。Workflow executor 可以是 agent、普通函数或子 workflow，并可嵌套（`WorkflowExecutor`）；支持 request/response 暂停和 checkpoint/resume。`SequentialBuilder` / `ConcurrentBuilder` / `MagenticBuilder` 对应常见团队模式（Magentic 可配 `max_round_count`、`max_stall_count`、`max_reset_count`、plan review、stall 时人工介入）。 — [AutoGen migration guide](https://learn.microsoft.com/en-us/agent-framework/migration-guide/from-autogen/)
- [官方] AutoGen 没有 Middleware，MAF 有：可用于日志、安全（参数检查/阻断）、指标、缓存、限流、错误处理。MCP：`MCPStdioTool`、`MCPStreamableHTTPTool`；Python MAF 1.23 使用 MCP SDK 2.x 高层客户端生命周期，不支持 WebSocket transport 与 MCP Tasks。`as_tool()` 把 agent 变成工具时不需要像 AutoGen 那样关闭并行工具调用，因为 MAF agent 默认无状态。 — [AutoGen migration guide](https://learn.microsoft.com/en-us/agent-framework/migration-guide/from-autogen/)

### Inferences
- 迁移工作量最大的部分不是改名，而是状态语义：SK thread / AutoGen team 的隐式上下文在 MAF 中变成显式 `AgentSession`，忘记传 session 是最容易发生的行为回归。
- 从 SK 迁移可用兼容层逐步进行（先 `as_agent_framework_tool` 复用 plugin），但会暂时锁定 SK 版本。
- 从 AutoGen 迁移应把 Team 的"广播式协作"重画成显式数据流图；直接用 Workflow 的 orchestrations builders 能少写代码。

### Gaps
- Go 的迁移指南标记为 "coming soon"，无内容。
- 迁移指南没有给出性能基准或回归测试方法，只给了 API 对照。

## 社区经验与常见陷阱（Community Lessons）

### Takeaway
社区报告中的生产问题高度集中在三类：状态归属（session/checkpoint/approval 是否按会话隔离）、副作用的 exactly-once 语义、以及瞬态失败的重试恢复；而不是 prompt 质量。以下均为社区观点/报告，不代表 Microsoft。

### Cited Findings
- [社区] .NET 生产平台实践（Arinco，2026-09-10）：MAF 对生产最大的价值是 pipeline 分层（middleware、context providers、compaction、storage、telemetry），多 agent 特性反而次要。踩坑与修复：compaction 若注册在 agent 层会在历史存储前运行，合成摘要会泄漏进持久对话 → 改为注册在 chat-client 层；`TextSearchProvider` 的 `RecentMessageMemoryLimit` 修复了追问（"and what about the second one?"）检索到垃圾内容的问题；把所有工具包一层 redaction function、把 telemetry 放在外层，这样工具输出在记录前已被清洗；自己实现 `ChatHistoryProvider` 接 Cosmos DB，并在 assistant 消息上附加 token usage、compaction 阶段、引用编号等元数据。作者结论："we own persistence completely, and we own none of the tool-calling loops." — [Arinco blog](https://arinco.com.au/blog/why-the-microsoft-agent-framework-pipeline-matters-for-production-net-agents)
- [社区] HITL/checkpoint 生产教训（Pondhouse，MAF 1.26.0，2026-11-30）：测试中出现过重复订单和"暂停了但没有保存 checkpoint"；checkpoint 不等于 exactly-once；pickle 是信任边界；一个 Workflow 实例一次只能跑一个 run；没有全局待审批 inbox；大文档只传 URL。结论："Most of the effort sits outside the framework." — [Pondhouse blog](https://www.pondhouse-data.com/blog/human-in-the-loop-checkpoints-microsoft-agent-framework)
- [社区] Handoff 编排的静默失败（issue #7384，2026-07-29）：用真实 AG-UI client 跑脚本化 5 轮对话。MAF 默认配置 + 开启 reasoning 时，60 次 handoff 中 58 次静默（97%）；关闭 reasoning 后 19 次中 1 次（5%）。根因之一：`HandoffMessagesFilter` 只有在消息剩余内容数为 0 时才丢弃，开启 reasoning summary 后 assistant 消息还带有 `TextReasoningContent`，于是留下一条"无文本、无工具调用"的 assistant 消息，接收方直接静默。加自定义 handoff instructions 也只是从 11/20 降到 10/18，作者认为 "the fix cannot be a prompt"。此外 Responses API 使用服务端托管 ConversationId 时，本地只发送 delta，更容易出现 orphan tool message。 — [Issue #7384](https://github.com/microsoft/agent-framework/issues/7384)
- [社区] 瞬态异常导致 workflow 崩溃且实例不可复用（issue #8282）。 — [Issue #8282](https://github.com/microsoft/agent-framework/issues/8282)
- [社区] 共享 Agent 实例导致安全中间件状态跨会话污染、审计字段恒为 -1（issue #7455）。 — [Issue #7455](https://github.com/microsoft/agent-framework/issues/7455)
- [社区] 审批流程的双重请求 + "副作用已发生但 run 报失败"（issue #8577）。讨论者建议：不要只用"参数相同"作为去重键，否则会掩盖真正的新调用；如果没有 durable result 或 provider 查询能确认第一次预订的结果，应进入显式的 unresolved 状态而不是自动重试（gomission，2026-09-27）。 — [Issue #8577](https://github.com/microsoft/agent-framework/issues/8577)
- [社区/官方维护者] 远程 MCP schema drift 会把产品契约问题伪装成 transport 噪声，重试策略变成猜谜；修复方向是稳定分类标记 + fail-closed。 — [Discussion #4725](https://github.com/microsoft/agent-framework/discussions/4725)
- [社区] 可问责系统讨论（Azure AI Foundry Tech Community，2025-12-12）：生产就绪的试金石是"能否重建 agent 为何这样回答"（模型版本、数据源、调用过的工具都要可追溯）；成本护栏要早做；真实部署中最大风险往往不是模型而是数据访问；建议把 agent 绑定到数据产品/域而不是原始数据存储，定义清晰的读写契约，把工具访问当作特权操作；常见事故是"实验 agent 有不受限的数据访问直到安全评审才发现"、"测试时成本线性、生产指数增长"、"'临时' prompt 和工具永久化且无人审查"。 — [Tech Community thread](https://techcommunity.microsoft.com/discussions/azure-ai-foundry-discussions/turning-%E2%80%9Ccool-agent-demos%E2%80%9D-into-accountable-systems-%E2%80%93-how-are-you-doing-this-in-/4477504/replies/4481539)
- [社区] 调用上限/审批/幂等模式（discussion #10356）：对不可逆工具用 `@tool(approval_mode="always_require")`，run 暂停后检查 `result.user_input_requests`，再用 `to_function_approval_response` 恢复同一 `AgentSession`（"No answer counts as no"）；设置 `max_iterations`（默认 40）、`max_function_calls`、`max_duration_seconds`、每工具 `max_invocations`；在工具内或 middleware 中从工具名+参数生成 idempotency key 并在模型重试时复用；把 function call 与其 result 分开记录在同一 run id 下；来自其他 agent 的工具返回和消息是"要核对的数据，不是指令"。 — [Discussion #10356](https://github.com/microsoft/agent-framework/discussions/10356)
- [社区] Durable execution 争议（discussion #1092）：checkpointing 存在 atomicity gap 与"重启时取最新 checkpoint id"的竞态；讨论者也建议 MAF 团队先从真实场景需求出发。官方现已提供 Durable Extension。 — [Discussion #1092](https://github.com/microsoft/agent-framework/discussions/1092)

### Inferences
- 生产事故的共性模式：把"进程内共享对象"当成 per-conversation 状态；把"审批完成"当成"副作用完成且只完成一次"；在没有幂等和显式 unresolved 状态的情况下自动重试；把 reasoning 模型与 handoff/service-managed conversation 组合而不做端到端回归。
- 可操作清单：所有状态进 session；工具写操作带幂等键并记录 provider 侧结果；审批循环要有持久化（等待期间 session 必须可恢复）；对 handoff + reasoning + Responses conversation 组合做专门测试；MCP 工具定义变更要有 fail-closed 处理；大文档只通过 URL 进入 workflow。
- 社区一致的声音是：框架负责循环和抽象，持久化、幂等、审计、成本与租户隔离必须由应用自己拥有。

### Gaps
- 没有检索到 Reddit / Stack Overflow 上的 MAF 生产经验；社区信号主要来自 GitHub issues/discussions、厂商博客与 Tech Community。
- 各 issue 的当前状态（已修复/仍开放/在哪个版本修复）未在调研时逐一核实，日期已标注，读者应到 issue 页面确认。
- 社区数据多为单点案例，样本量小（如 handoff 统计来自单一团队），不能当作普遍性统计。
