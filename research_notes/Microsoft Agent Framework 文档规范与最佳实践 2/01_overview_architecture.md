# Microsoft Agent Framework (MAF) Overview, Architecture and Core Concepts

> 说明：以下笔记均为 2026-12-07 当天从官方来源（Microsoft Learn、GitHub、NuGet、PyPI、devblogs）抓取所得；版本号以抓取时页面显示为准。

## 1. What is Microsoft Agent Framework? Its history and relationship to Semantic Kernel / AutoGen

### Takeaway

Microsoft Agent Framework (MAF) 是 Microsoft 开源的、多语言的 agent 与 multi-agent workflow 框架（.NET、Python，2026 年起另有 Go SDK），于 **2025-10-01** 以 public preview 发布，是 Semantic Kernel 与 AutoGen 的"汇合"与直接后继（successor），于 **2026-04-02** 达到 1.0 GA。

### Cited Findings

- MAF 定义："Microsoft Agent Framework (MAF) is an open, multi-language framework for building **production-grade AI agents and multi-agent workflows** in **.NET and Python**."，并称其提供 "a consistent foundation for building, orchestrating, and operating agent systems across Python, .NET and Go"；支持 Microsoft Foundry、Azure OpenAI、OpenAI、GitHub Copilot SDK 等生态。 — [GitHub README](https://github.com/microsoft/agent-framework)
- 发布时间：2025 年 10 月 1 日，Azure 官方博客宣布 MAF public preview（作者 Yina Arenas，Corporate Vice President, Microsoft Foundry）。 — [Azure Blog: Introducing Microsoft Agent Framework](https://azure.microsoft.com/en-us/blog/introducing-microsoft-agent-framework/)
- 同日发布多篇配套博客：.NET Blog（2025-10-01）、Microsoft Foundry Blog（"October 1st, 2025"）、Microsoft Community Hub。 — [.NET Blog](https://devblogs.microsoft.com/dotnet/introducing-microsoft-agent-framework-preview/); [Foundry Blog](https://devblogs.microsoft.com/foundry/introducing-microsoft-agent-framework-the-open-source-engine-for-agentic-ai-apps/); [Community Hub](https://techcommunity.microsoft.com/blog/azuredevcommunityblog/introducing-the-microsoft-agent-framework/4458377)
- 与 SK/AutoGen 的关系（官方表述）："It converges AutoGen, a former Microsoft Research project, and the enterprise-ready foundations of Semantic Kernel into a unified, commercial-grade framework"。Foundry 博客同样表述："Microsoft Agent Framework doesn't replace Semantic Kernel and AutoGen — it builds on them."，并把 "Microsoft.Extensions.AI – Delivers standardized AI building blocks for .NET" 列为三大来源之一。 — [Azure Blog](https://azure.microsoft.com/en-us/blog/introducing-microsoft-agent-framework/); [Foundry Blog](https://devblogs.microsoft.com/foundry/introducing-microsoft-agent-framework-the-open-source-engine-for-agentic-ai-apps/)
- Semantic Kernel 官方立场（2025-10-07 博客，Shawn Henry, Principal Group Product Manager）："Microsoft Agent Framework is the successor to Semantic Kernel for building AI agents."，并称 "Think of Microsoft Agent Framework as Semantic Kernel v2.0 (it's built by the same team!)"；SK v1.x 继续支持，"for a least one year after Microsoft Agent Framework leaves Preview and is Generally Available"。 — [devblogs: Semantic Kernel and Microsoft Agent Framework](https://devblogs.microsoft.com/agent-framework/semantic-kernel-and-microsoft-agent-framework/)
- AutoGen / SK 进入 maintenance mode：据 VentureBeat（2025-10-01）报道，两者 "remain in maintenance mode, which means they will not receive new feature investments but will continue to receive bug fixes, security patches and stability updates"，且 "no breaking changes are planned"。 — [VentureBeat](https://venturebeat.com/orchestration/microsoft-retires-autogen-and-debuts-agent-framework-to-unify-and-govern)
- Learn 官方文档表述："The Agent Framework is the direct successor, created by the same teams. It combines AutoGen's simple abstractions ... with Semantic Kernel's enterprise-grade features such as session-based state management, type safety, filters, telemetry ... In short, Agent Framework is the next generation of both Semantic Kernel and AutoGen." — [Learn: MAF Overview](https://learn.microsoft.com/en-us/agent-framework/overview/)
- 官方另提供两份迁移指南："Migrate from Autogen" 与 "Migrate from Semantic Kernel"。 — [Learn 文档首页](https://learn.microsoft.com/en-us/agent-framework/)

### Inferences

- MAF 的定位不是"第三个竞争框架"，而是 Microsoft 把 AutoGen 的研究型 multi-agent 编排能力并入 Semantic Kernel 的企业级底座后的统一产品线；SK/AutoGen 仅是兼容维护，不再有新功能投入。
- 由于 SK 承诺"GA 后至少一年"支持，结合 2026-04-02 GA，可推断 SK v1.x 的关键支持至少延续到 2027 年 4 月左右（具体截止期官方未公布）。

### Gaps

- AutoGen 与 Semantic Kernel 各自最终的 EOL/归档日期未见官方明确公告。
- "converges" 的具体代码继承比例（多少来自 SK、多少来自 AutoGen）官方未披露。

## 2. Current status as of late 2026: repository, license, latest versions, GA vs preview, roadmap

### Takeaway

截至 2026-12-07：仓库 microsoft/agent-framework 为 Public、**MIT license**；.NET 最新稳定包 **Microsoft.Agents.AI 1.28.0**（NuGet，2026-11-06），Python 最新稳定包 **agent-framework 1.26.0**（PyPI，2026-11-12）；两者已于 **2026-04-02/03** 1.0 GA，当前处于 1.x 稳定期并持续发布新功能；Go SDK 仍为 public preview。

### Cited Findings

- 仓库：github.com/microsoft/agent-framework，Public，MIT license，topics 包括 agent-framework、agentic-ai、agents、dotnet、multi-agent、orchestration、python、sdk、workflows。抓取页面时显示 672 open issues、219 pull requests、892 forks、4,121 commits（页面同时显示 "199 stars"，与 forks 数明显不成比例，疑为渲染异常，不建议引用 star 数）。 — [GitHub Repo](https://github.com/microsoft/agent-framework)
- NuGet：`Microsoft.Agents.AI` **1.28.0**，Last updated 2026-11-06；总下载量 15.4M（该包）；目标框架 .NET 8.0、.NET Standard 2.0、.NET Framework 4.7.2；依赖 `Microsoft.Extensions.AI (>= 10.11.0)`、`Microsoft.Extensions.VectorData.Abstractions (>= 10.10.0)`、`Microsoft.ML.Tokenizers (>= 2.0.0)` 等。版本历史显示 1.10.0（2026-06-10）→ 1.28.0 约每 1–2 周一个 release。 — [NuGet: Microsoft.Agents.AI](https://www.nuget.org/packages/Microsoft.Agents.AI)
- NuGet 生态包（下载量）：`Microsoft.Agents.AI.OpenAI` 6.2M、`Microsoft.Agents.AI.Workflows` 5.9M、`Microsoft.Agents.AI.Hosting` 1.9M、`Microsoft.Agents.AI.Hosting.AGUI.AspNetCore` 1.0M。 — [NuGet: Microsoft.Agents.AI](https://www.nuget.org/packages/Microsoft.Agents.AI)
- PyPI：`agent-framework` **1.26.0**，Released **Nov 12, 2026**；License MIT；Requires Python >=3.11（classifiers 覆盖 3.11–3.15）；Development Status: 5 - Production/Stable；"This package contains core and a curated set of optional integrations."。 — [PyPI: agent-framework](https://pypi.org/project/agent-framework/)
- Python 版本历史关键点：首个版本 1.0.0b251001（2025-10-01，preview 当天）；1.0.0rc1 2026-02-20；**1.0.0 stable 2026-04-02**；此后每周/每两周 1.x 递增（1.20.0 于 2026-10-02，1.25.0 于 2026-11-07，1.26.0 于 2026-11-12）。 — [PyPI release history](https://pypi.org/project/agent-framework/#history)
- GitHub Releases：最新 tag 为 `python-1.26.0`（Latest，2026-11-13 08:28 发布）与 `dotnet-1.28.0`（2026-11-06 22:00 发布）；`dotnet-1.0.0` tag 发布于 **2026-04-02T16:43:20Z**。Releases 使用 `python-x.y.z` / `dotnet-x.y.z` 双轨 tag。 — [GitHub Releases](https://github.com/microsoft/agent-framework/releases)
- GA 宣布：官方博客《Microsoft Agent Framework Version 1.0》（Shawn Henry，**April 3rd, 2026**）："Microsoft Agent Framework has reached version 1.0 for both .NET and Python. This is the production-ready release: stable APIs, and a commitment to long-term support."；并提到 "When we hit Release Candidate in February"。BUILD 2026 博客明确："MAF reached 1.0 GA on April 2, 2026"。 — [devblogs: MAF Version 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0/); [devblogs: MAF at BUILD 2026](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-at-build-2026-announce/)
- 1.0 GA 包含的能力（官方列举）：Single Agent and Service Connectors、Middleware Hooks、Agent Memory and Context Providers、Agent Workflows、Multi-Agent Orchestration（sequential/concurrent/handoff/group chat/Magentic-One）、Declarative Agents and Workflows (YAML)、A2A 与 MCP、Migration Assistants。1.0 时仍为 preview 的新特性：DevUI、Foundry Hosted Agent Integration、Foundry Tools/Memory/Observability/Evaluations、AG-UI/CopilotKit/ChatKit、Skills、GitHub Copilot SDK 与 Claude Code SDK、Agent Harness。 — [devblogs: MAF Version 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0/)
- BUILD 2026（2026-06-03 博客）路线图要点：Agent Harness、Hosted Agents、CodeAct 等。 — [devblogs: MAF at BUILD 2026](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-at-build-2026-announce/)
- Go SDK：2026 年新增，独立仓库 microsoft/agent-framework-go；文档写明 "Agent Framework for Go is in public preview and requires Go 1.26 or later. Declarative agents, CodeAct, and functional workflows aren't implemented in Go." — [Learn: Overview](https://learn.microsoft.com/en-us/agent-framework/overview/); [Go Repo](https://github.com/microsoft/agent-framework-go)
- 官方 blog 入口：devblogs.microsoft.com/agent-framework/。文档首页最近更新时间为 2026-11-24。 — [devblogs](https://devblogs.microsoft.com/agent-framework/); [Learn 文档首页](https://learn.microsoft.com/en-us/agent-framework/)

### Inferences

- 1.0 GA 发生在 preview 发布约 6 个月后（2025-10-01 → 2026-04-02），RC 阶段约 6 周（2 月中 → 4 月初）。
- .NET 与 Python 的版本号并不对齐（1.28.0 vs 1.26.0），".NET 与 Python 特性对等"仅对标记为 GA 的功能成立（SK 博客原话："We intend to support Python and C#/.NET at parity for features that are marked General Availability"）。
- 1.x 期间仍有 [BREAKING] 变更（release notes 中常见），说明 "stable API" 承诺并非零破坏性；升级需阅读 release notes 的 Migration 段。

### Gaps

- 官方没有独立的 public roadmap 页面；路线图只能从 BUILD 2026 博客、devblogs 与 release notes 拼合��
- 抓取日（2026-12-07）距离最新 release 约 3 周，可能已有未反映在这些页面上的新版本；需以 NuGet/PyPI 实时页面为准。
- Star 数无法可靠确认（页面显示 199，与 892 forks 矛盾）。
- Go SDK 的版本号未核实（独立仓库/独立发布节奏）。

## 3. Core abstractions and concepts: agents, sessions/threads, messages, tools, middleware, memory, workflows, run pipeline

### Takeaway

MAF 以统一的 Agent 抽象为核心（.NET：`AIAgent` 基类 + `ChatClientAgent` 实现；Python：`Agent` 类），围绕它提供 session 状态、message/content、tools、middleware、context providers（memory）、workflows 六大机制；一次 agent run 是从 agent middleware → context providers → chat client → tool 调用的分层管道。

### Cited Findings

- Agent 定义（官方）："An Agent Framework agent combines an agent abstraction, a model or remote-agent connection, instructions, tools, middleware, context providers, and session state behind a consistent run interface."。 — [Learn: Agent concepts](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/)
- .NET agent 类型：核心抽象为 `AIAgent`；"Any inference client that implements `Microsoft.Extensions.AI.IChatClient` can back a `ChatClientAgent`"：`AIAgent agent = new ChatClientAgent(chatClient, instructions: "You are a helpful assistant.");`。其余 agent 包括 `A2AAgent`、`GitHubCopilotAgent`、`CopilotStudioAgent`（连接远端服务，不用本地 `IChatClient`，但同样支持 agent middleware）。 — [Learn: Agent concepts](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/); [Learn: Agent pipeline](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/agent-pipeline)
- Python agent 类型："Create a standard `Agent` from any client that implements `SupportsChatGetResponse`"：`Agent(client=client, instructions="...")`；另有直接 agent 类型 `FoundryAgent`、`A2AAgent`、`GitHubCopilotAgent`、`ClaudeAgent` 连接 managed/remote runtime。Python 支持 `async with agent` / `agent.open()` / `agent.close()` 生命周期。 — [Learn: Agent concepts](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/)
- 命名演变（outdated 提示）：2025-10-01 的 Foundry 博客写 "The AssistantAgent maps directly to the new ChatAgent"，而 2026 年当前文档中 Python 为 `Agent`、.NET 为 `ChatClientAgent`（继承 `AIAgent`）；早期 "Agent thread" 的说法也已由 `AgentSession` 取代（2025 博客："Agent threads and workflows can pause, resume..."）。引用旧博客代码时需注意。 — [Foundry Blog 2025](https://devblogs.microsoft.com/foundry/introducing-microsoft-agent-framework-the-open-source-engine-for-agentic-ai-apps/); [Learn: Conversations](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/)
- Session（对话状态）："Use `AgentSession` to keep conversation context between invocations."。.NET 模式：`CreateSessionAsync()` → 每次 `RunAsync(..., session)` → `SerializeSession(session)` / `DeserializeSessionAsync(...)` 恢复；Python：`agent.create_session()` → `agent.run(..., session=session)` → `session.to_dict()` / `AgentSession.from_dict(...)`，或通过 `agent.get_session(service_session_id=...)` 按 service conversation ID 恢复。Session 可包含 service-managed storage 的 opaque service-side session ID。 — [Learn: Conversations & Memory](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/)
- Messages 与 content（.NET）：消息用 `ChatMessage`，所有 content 继承 `Microsoft.Extensions.AI` 的 `AIContent`；常见类型 `TextContent`、`DataContent`、`UriContent`、`FunctionCallContent`、`FunctionResultContent`。响应对象：非流式 `AgentResponse`（含 `Messages`、聚合文本 `Text`），流式 `AgentResponseUpdate`（含 `Contents`、`Text`）。 — [Learn: Running Agents](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/running-agents)
- Messages 与 content（Python）：`Message` + 统一 `Content` 类（用 `type` 字段判别，工厂方法如 `Content.from_text()`、`Content.from_data()`、`Content.from_function_call()`、`Content.from_usage()`、`Content.from_function_approval_request()`、`Content.from_oauth_consent_request()` 等 20 余种）。流式返回 `ResponseStream`（支持 async iteration、`get_final_response()`、`buffer_updates()`、gate/transform 等）。 — [Learn: Running Agents](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/running-agents)
- 运行方式：.NET `RunAsync` / `RunStreamingAsync`；Python `agent.run(...)`（`stream=True` 时为流式）；Go `RunText(...)` 返回 `ResponseStream`，`Collect()` 聚合。.NET 可通过 `ChatClientAgentRunOptions(ChatOptions)` 传入 `ChatOptions`（例如 `Tools = [AIFunctionFactory.Create(GetWeather)]`）；Python 通过 `options` TypedDict（如 `OpenAIChatOptions`）在构造期 `default_options` 或每次 run 时传入 `temperature`、`max_tokens`、`model`、`response_format` 等。 — [Learn: Running Agents](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/running-agents)
- Tools：.NET 用 `AIFunctionFactory.Create(...)` 包装普通方法为 `AIFunction`；Python 直接把带 docstring/类型注解的 Python 函数放入 `tools=[...]`（自动 schema 推断）；MCP 工具通过 MCP client 接入；另支持 provider-hosted tools。2025 博客还提到 "add tools by wrapping existing methods as AIFunctions" 与 AutoGen 迁移中的 `@ai_function` decorator。 — [Learn: Running Agents](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/running-agents); [PyPI README](https://pypi.org/project/agent-framework/); [Foundry Blog 2025](https://devblogs.microsoft.com/foundry/introducing-microsoft-agent-framework-the-open-source-engine-for-agentic-ai-apps/)
- Middleware（.NET）：通过 builder 模式添加：`originalAgent.AsBuilder().Use(runFunc: MyAgentMiddleware, runStreamingFunc: MyStreamingMiddleware).Build();`，或用 `UseAIContextProviders(...)`；agent middleware 包裹整个 agent 执行（对 `A2AAgent`、`GitHubCopilotAgent` 等所有 agent 都适用），chat client middleware 只适用于使用 `IChatClient` 的 agent。Python：`Agent(client=..., middleware=[my_middleware_func])`；`Agent` 继承 `AgentMiddlewareLayer` 与 `AgentTelemetryLayer`。官方概念文档覆盖 "definition, scope, ordering, shared state, run-time context, termination, errors, and result overrides"。 — [Learn: Agent pipeline](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/agent-pipeline); [Learn: Middleware concepts](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/middleware/)
- Memory / context providers：.NET `ChatClientAgent` 有两种 provider：单个 `ChatHistoryProvider`（管理对话历史存储/检索）与列表 `AIContextProviders`（注入 memories、RAG 文档、动态 instructions）。Python 用统一的 `context_providers` 列表（如 `InMemoryHistoryProvider()`、自定义 `MyMemoryProvider()`、`MyRagProvider()`），provider 还能通过 `SessionContext.extend_middleware()` 为单次调用附加 chat/function middleware。相关概念页：Session、Context Providers、Context Compaction、Storage、Chat History Memory Provider。 — [Learn: Agent pipeline](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/agent-pipeline); [Learn: Conversations](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/)
- Workflows：基于图（graph-based）的 workflow 引擎，可在 agents 与 functions 之间建立显式执行路径，支持 streaming、checkpointing、human-in-the-loop、time-travel；orchestration patterns 为 Sequential、Concurrent、Group Chat、Handoff、Magentic。官方对比："Use an agent when the task is open-ended or conversational ... Use a workflow when the process has well-defined steps / you need explicit control over execution order."。 — [GitHub README](https://github.com/microsoft/agent-framework); [Learn: Overview](https://learn.microsoft.com/en-us/agent-framework/overview/)
- Harness Agent（1.0 后新增的重要概念）："An opinionated agent with batteries-included capabilities for long, multi-step tasks — planning and todo tracking, context compaction, file access and memory, don't-ask-again tool approval, and observability."。 — [Learn: Overview](https://learn.microsoft.com/en-us/agent-framework/overview/)
- Agent run pipeline（.NET `ChatClientAgent` 三层）：(1) **Agent middleware**（可选 decorator，`.Use()`）；(2) **Context layer**（`ChatHistoryProvider` + `AIContextProviders`）；(3) **Chat client layer**（`IChatClient` 及其 middleware decorators）。执行流：agent middleware → `ChatHistoryProvider` 载入历史 → `AIContextProviders` 追加 messages/tools/instructions → `IChatClient` middleware → `IChatClient` 调用 LLM → 响应沿原路返回 → provider 收到新消息通知。Python：`AgentMiddlewareLayer`/`AgentTelemetryLayer` → `RawAgent` → context providers → `ChatClient`（`FunctionInvocation` 工具循环 + `ChatMiddleware` + `RawChatClient`）。默认 `ChatClientAgent` 会自动包裹 function-calling 支持，可用 `UseProvidedChatClientAsIs = true` 跳过。 — [Learn: Agent pipeline](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/agent-pipeline)
- 安全：agent safety 设计模式页面 + FIDES 安全执行机制（release notes 中出现大量 FIDES、approval、replay-provenance 相关修复）。 — [Learn: Agent concepts](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/); [GitHub Releases](https://github.com/microsoft/agent-framework/releases)

### Inferences

- 概念分层可归纳为：Agent（AIAgent/Agent）→ Session（AgentSession）→ Message/Content → ChatClient（IChatClient/SupportsChatGetResponse）→ Tool（AIFunction/普通函数/MCP）→ Middleware → ContextProvider（memory）→ Workflow。其中 ChatClient 是与 Microsoft.Extensions.AI 对齐的边界。
- .NET 与 Python 的抽象一一对应但命名不同（AIAgent↔Agent、ChatMessage↔Message、AIContent↔Content、AgentSession↔AgentSession、ChatHistoryProvider↔history provider、AIContextProvider↔context provider）；文档写作时需分别给出两种语言的名称。
- "Thread" 是过时术语，当前文档统一用 "Session"。

### Gaps

- .NET 中是否仍保留 `ChatAgent` 类型/别名未能确认（当前文档只出现 `ChatClientAgent`）。
- `AgentSession` 的内部结构（消息列表 vs 键值状态）文档只说 "structure and serialization" 详见 Session 子页，本次未抓取该子页。
- FIDES 的完整定义与安全模型未深入核实。

## 4. Architecture: Microsoft.Extensions.AI (IChatClient), Python package structure, relationship with Foundry Agent Service

### Takeaway

.NET 侧 MAF 构建在 Microsoft.Extensions.AI 之上，以 `IChatClient` 为模型调用边界（NuGet 依赖 `Microsoft.Extensions.AI >= 10.11.0`）；Python 侧是模块化的多包体系（`agent-framework` 元包 + `agent-framework-core` + 各类 provider/hosting 包）；与 Azure 的关系是：MAF 可在本地运行，也可作为 Foundry Hosted Agent 部署到 Foundry Agent Service。

### Cited Findings

- .NET 架构基座：官方称 MAF 结合 "Microsoft.Extensions.AI – Delivers standardized AI building blocks for .NET"；`ChatClientAgent` 接受任意实现 `Microsoft.Extensions.AI.IChatClient` 的推理客户端；`Microsoft.Agents.AI` 包直接依赖 `Microsoft.Extensions.AI`、`Microsoft.Extensions.AI.Abstractions`（>= 10.11.0）与 `Microsoft.Extensions.AI.Evaluation`（net8.0+）。 — [.NET Blog](https://devblogs.microsoft.com/dotnet/introducing-microsoft-agent-framework-preview/); [Learn: Agent concepts](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/); [NuGet](https://www.nuget.org/packages/Microsoft.Agents.AI)
- .NET 主包布局：`Microsoft.Agents.AI`（核心）、`Microsoft.Agents.AI.Abstractions`、`Microsoft.Agents.AI.Workflows`、`Microsoft.Agents.AI.OpenAI`、`Microsoft.Agents.AI.Hosting`、`Microsoft.Agents.AI.Hosting.AGUI.AspNetCore`、`Microsoft.Agents.AI.Foundry`（Foundry 集成）等。安装：`dotnet add package Microsoft.Agents.AI`。注意 README 与 Learn overview 对 `Microsoft.Agents.AI.Foundry` 是否需 `--prerelease` 的写法不一致（README 无，overview 有 `--prerelease`），以 NuGet 实际版本状态为准。 — [NuGet](https://www.nuget.org/packages/Microsoft.Agents.AI); [GitHub README](https://github.com/microsoft/agent-framework); [Learn: Overview](https://learn.microsoft.com/en-us/agent-framework/overview/)
- Python 包结构：`agent-framework` 是元包（"core and a curated set of optional integrations"）；可细粒度安装 `agent-framework-core`（含 Azure OpenAI/OpenAI 支持、workflows、orchestrations）、`agent-framework-foundry`、`agent-framework-copilotstudio`（preview，需 `--pre`）、`agent-framework-lab`（experimental）。Release notes 中还出现大量子包：`agent-framework-openai`、`-anthropic`、`-gemini`、`-mistral`、`-ollama`、`-bedrock`、`-foundry`、`-foundry-hosting`、`-foundry-local`、`-redis`、`-postgres`、`-mongodb`、`-azure-cosmos`、`-mem0`、`-qdrant`、`-sql-server`、`-declarative`、`-devui`、`-orchestrations`、`-ag-ui`、`-a2a`、`-hosting`/`-hosting-a2a`/`-hosting-mcp`/`-hosting-responses`/`-hosting-telegram`、`-tools`、`-typesafe`、`-hyperlight`、`-monty`、`-purview` 等。Python 3.11+（3.11–3.15），Windows/macOS/Linux。 — [PyPI](https://pypi.org/project/agent-framework/); [GitHub Releases](https://github.com/microsoft/agent-framework/releases)
- 与 Microsoft Foundry Agent Service 的关系（官方）：Foundry Agent Service 是托管平台，"Hosted agents in Microsoft Foundry Agent Service let you deploy containerized agent applications to Microsoft-managed infrastructure"，平台负责 scaling、session state persistence、security、lifecycle；MAF 提供 hosting 集成，用 `ResponsesHostServer`（Python，包 `agent-framework-foundry-hosting`，prerelease）把 `Agent` 通过 Foundry Responses 或 Invocations 协议暴露；Python 还支持直接托管原生 `Workflow`。Microsoft Foundry Hosted Agents 服务本身已 GA。 — [Learn: Foundry Hosted Agents](https://learn.microsoft.com/en-us/agent-framework/hosting/foundry-hosted-agent); [Learn: Hosted agents in Foundry Agent Service](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/hosted-agents)
- `FoundryAgent`（Python）用于连接 Foundry 中已定义的 agent："`FoundryAgent` connects Agent Framework to an agent definition managed by Microsoft Foundry Agent Service. The agent's model, instructions, hosted tools, and version are configured in Foundry; your application connects to that definition and uses the standard Agent Framework run, streaming, and session APIs."。支持 Prompt Agents 与 Hosted Agents；.NET 侧对应 `AIProjectClient.AsAIAgent(...)`。Foundry definition 是 source of truth：客户端传入的 `model`、`instructions`、`tools` 等多数会被忽略或过滤。 — [Learn: Microsoft Foundry Agent Service integration](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/agent-services/foundry)
- Foundry 托管部署细节：每个 hosted agent 自动获得专属 Microsoft Entra ID（agent identity）与专属 endpoint（Responses: `{project_endpoint}/agents/{name}/endpoint/protocols/openai/responses`；Invocations；A2A v1.0）；session 在 per-session VM-isolated sandbox 中运行，`$HOME` 与 `/files` 持久化，支持 scale-to-zero 后恢复。2026-05-06 的 MAF 博客称与 Foundry Hosted Agent 的集成 "working hard to bring ... to General Availability soon"（该说法可能已过期，Learn 现行页面称 Hosted Agents 服务 GA、`agent-framework-foundry-hosting` 为 prerelease）。 — [Learn: Foundry Hosted Agents](https://learn.microsoft.com/en-us/agent-framework/hosting/foundry-hosted-agent); [devblogs: From Local to Production](https://devblogs.microsoft.com/agent-framework/from-local-to-production-deploy-your-microsoft-agent-framework-agent-with-foundry-hosted-agents/)
- 历史表述：2025-10-01 的 Azure 博客称 MAF 将推进与 "the Microsoft 365 Agents SDK and a shared runtime with Azure AI Foundry Agent Service" 的集成（前瞻性表述，非既成事实）。 — [Azure Blog](https://azure.microsoft.com/en-us/blog/introducing-microsoft-agent-framework/)
- 其他 hosting/integration 形态：A2A、MCP、OpenAPI 是一等公民（README、1.0 博客）；Durable Extension 独立仓库 microsoft/agent-framework-durable-extension（Azure Durable Functions）；AG-UI / CopilotKit / ChatKit 前端适配；DevUI 本地调试 UI。 — [GitHub README](https://github.com/microsoft/agent-framework); [devblogs: MAF Version 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0/)
- Go SDK 独立仓库 microsoft/agent-framework-go（Go 1.26+，public preview）。 — [Learn: Overview](https://learn.microsoft.com/en-us/agent-framework/overview/)

### Inferences

- 架构上 MAF 可理解为"三层解耦"：模型接入（IChatClient / chat client packages）↔ agent 运行时（MAF 自身）↔ 部署托管（Foundry Hosted Agents / Durable / 自托管）。这让同一份 agent 代码既能本地跑也能托管到 Foundry。
- .NET 与 Python 的架构不对称：.NET 直接复用 Microsoft.Extensions.AI 的接口生态，Python 则是自建的 `SupportsChatGetResponse` 协议 + 多包分发。
- Foundry 集成有两个方向：(a) MAF 代码部署到 Foundry（hosted agents）；(b) 连接已在 Foundry 定义的 agent（`FoundryAgent` / `AsAIAgent`）。

### Gaps

- 未核实 Python 端 `agent-framework` 元包与各子包的确切依赖关系（PyPI 页面只列描述，未列完整 Requires-Dist）。
- Microsoft 365 Agents SDK 与 MAF 的当前集成状态未核实（只有 2025 年的前瞻表述）。
- Go SDK 的架构细节（是否也基于 Microsoft.Extensions.AI 风格接口）未深入查阅。

## 5. Official documentation structure

### Takeaway

主文档站为 **learn.microsoft.com/en-us/agent-framework/**（另有 aka.ms/agent-framework 短链），按 "Get Started → Concepts → Agent Capabilities → Workflow Capabilities → Integrations & Hosting → Support" 组织；代码与设计文档在 GitHub 仓库（docs/、python/、dotnet/、declarative-agents/、skills/），动态消息在 devblogs.microsoft.com/agent-framework/。

### Cited Findings

- Learn 文档首页（更新于 2026-11-24）目录结构：
  - **Overview**：Introduction to Agent Framework；Build Agent Framework apps with a coding agent；GitHub Repository；Python/C# samples。
  - **Get Started**：Steps 1-2 Your First Agent and Tools；Step 3 Multi-Turn Conversations；Step 4 Memory & Persistence；Step 5 Workflows；Step 6 Agent Harness；Step 7 Host Your Agent。
  - **Concepts**：Concepts overview；Agents；Workflows；Agent Harness；Conversations and memory；Middleware。
  - **Agent Capabilities**：overview；Tools；Agent Skills；RAG；Security；Background agents。
  - **Workflow Capabilities**：Workflows overview；Agents in workflows；Human-in-the-loop；Checkpoints and resuming；Orchestrations。
  - **Integrations & Hosting**：Integrations overview；Hosting overview；Integrations by provider；Self-hosting；Durable Extension；Integrations by component。
  - **Support**：Get support；FAQ；Migrate from Autogen；Migrate from Semantic Kernel。 — [Learn 文档首页](https://learn.microsoft.com/en-us/agent-framework/)
- Concepts 子结构："Agent Framework is built around a couple of foundational concepts, Agents and building on that: Workflows and Harness Agents."；Agents 概念区覆盖 "Agent types, runtime execution, sessions, conversations, middleware, and safety"：子页包括 Running agents、Agent pipeline、Runtime model routing、Custom agents、Model providers、Agent services、Conversations and memory、Middleware、Safety。Workflows 概念区覆盖 "Workflow APIs, graph primitives, execution, state, and advanced composition"。Harness："How an opinionated harness assembles agents, providers, middleware, tools, loops, and operational capabilities."。 — [Learn: Concepts](https://learn.microsoft.com/en-us/agent-framework/concepts/)
- Conversations 子文档的 guide map：Session（`AgentSession` structure and serialization）、Context Providers、Context Compaction、Storage、Chat History Memory Provider。 — [Learn: Conversations & Memory](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/)
- GitHub 文档/示例资产：`docs/`（含 `docs/design` 设计文档、`docs/decisions` Architectural Decision Records、`docs/assets`）、`declarative-agents/`、`skills/`（consumer skills catalog）、`python/samples/01-get-started`…`05-end-to-end`、`dotnet/samples/01-get-started`…`05-end-to-end`。README 还链接 "Agent Skills for Coding Agents"（`gh skill install microsoft/agent-framework agent-framework-builder-python@main` 或 `npx skills add ...`）。 — [GitHub README](https://github.com/microsoft/agent-framework)
- 训练资源：2025-10-07 SK 博客提到 "Microsoft Learn modules for Agent Framework and AI Agents for Beginners"；1.0 博客提到 quickstart guide 与 samples。具体训练模块链接未在本次抓取中出现。 — [devblogs: SK and MAF](https://devblogs.microsoft.com/agent-framework/semantic-kernel-and-microsoft-agent-framework/)
- 文档的 multi-language 组织：Learn 页面用 zone pivot（`programming-languages`，C# / Python / Go tab）在同一页展示三种语言代码。 — [Learn: Agent pipeline](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/agent-pipeline)
- 文档源文件位于 MicrosoftDocs/azure-ai-docs-pr 私有仓库（页面 metadata `original_content_git_url` 指向该仓库 `agent-framework/` 路径），因此 GitHub 公开仓库中的 docs/ 并非 Learn 文档的全部来源。这是从页面 metadata 得出的。 — [Learn: Agent concepts metadata](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/)
- 博客与社区：devblogs.microsoft.com/agent-framework/；Discord（discord.gg/b5zjErwbQM）；每周 office hours（COMMUNITY.md）。NuGet 包 README 仍写着 "Follow the team on Semantic Kernel blog"，属于未更新的旧信息。 — [devblogs](https://devblogs.microsoft.com/agent-framework/); [NuGet](https://www.nuget.org/packages/Microsoft.Agents.AI)

### Inferences

- 文档的信息架构是 "教程（Get Started 7 步）→ 概念（Concepts）→ 能力（Agent/Workflow Capabilities）→ 集成与托管 → 支持/迁移"，适合按读者旅程引用。
- 学习 MAF 的推荐入口：先 Concepts/Agents + Agent pipeline，再 Get Started；版本敏感信息以 GitHub Releases 与 NuGet/PyPI 为准而非 Learn 页面。

### Gaps

- 具体的 Microsoft Learn training module（learning path）链接与名称未核实。
- Go SDK 的 Learn 文档覆盖程度未逐一核实（独立仓库有 examples/）。

## 6. Minimal code examples (C# and Python, from official docs)

### Takeaway

官方最小示例：安装 `agent-framework` / `Microsoft.Agents.AI` 后，Python 用 `Agent(client=..., instructions=...)` + `await agent.run(...)`，C# 用 `new ChatClientAgent(chatClient, instructions: ...)` 或 `AIProjectClient.AsAIAgent(...)` + `await agent.RunAsync(...)`。

### Cited Findings

- 安装命令（README）：Python `pip install agent-framework`；.NET `dotnet add package Microsoft.Agents.AI`（Foundry 集成另加 `Microsoft.Agents.AI.Foundry`、`Azure.AI.Projects`、`Azure.Identity`）。 — [GitHub README](https://github.com/microsoft/agent-framework)
- Python 基础 agent（README，使用 Microsoft Foundry）：

  ```python
  import asyncio
  from agent_framework import Agent
  from agent_framework.foundry import FoundryChatClient
  from azure.identity import AzureCliCredential

  async def main():
      agent = Agent(
          client=FoundryChatClient(credential=AzureCliCredential()),
          name="HaikuAgent",
          instructions="You are an upbeat assistant that writes beautifully.",
      )
      print(await agent.run("Write a haiku about Microsoft Agent Framework."))

  if __name__ == "__main__":
      asyncio.run(main())
  ```
  — [GitHub README](https://github.com/microsoft/agent-framework)

- C# 基础 agent（README，Foundry）：

  ```csharp
  using Azure.AI.Projects;
  using Azure.Identity;
  using Microsoft.Agents.AI;

  string endpoint = Environment.GetEnvironmentVariable("FOUNDRY_PROJECT_ENDPOINT") ?? throw new InvalidOperationException("FOUNDRY_PROJECT_ENDPOINT is not set.");
  string deploymentName = Environment.GetEnvironmentVariable("FOUNDRY_MODEL") ?? "gpt-5.4-mini";

  AIAgent agent =
      new AIProjectClient(new Uri(endpoint), new DefaultAzureCredential())
      .AsAIAgent(model: deploymentName, instructions: "You are an upbeat assistant that writes beautifully.", name: "HaikuAgent");

  Console.WriteLine(await agent.RunAsync("Write a haiku about Microsoft Agent Framework."));
  ```
  — [GitHub README](https://github.com/microsoft/agent-framework)

- C# 最小 ChatClientAgent 示例（概念文档）：

  ```csharp
  using Microsoft.Agents.AI;

  AIAgent agent = new ChatClientAgent(
      chatClient,
      instructions: "You are a helpful assistant.");
  ```
  — [Learn: Agent concepts](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/)

- C# 多轮（session）示例：

  ```csharp
  AgentSession session = await agent.CreateSessionAsync();
  var first = await agent.RunAsync("My name is Alice.", session);
  var second = await agent.RunAsync("What is my name?", session);
  var serialized = agent.SerializeSession(session);
  AgentSession resumed = await agent.DeserializeSessionAsync(serialized);
  ```
  — [Learn: Conversations & Memory](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/)

- Python 多轮（session）示例：

  ```python
  session = agent.create_session()
  first = await agent.run("My name is Alice.", session=session)
  second = await agent.run("What is my name?", session=session)
  service_session = agent.get_session(service_session_id="<service-conversation-id>")
  serialized = session.to_dict()
  resumed = AgentSession.from_dict(serialized)
  ```
  — [Learn: Conversations & Memory](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/)

- Python 带工具示例（PyPI README）：

  ```python
  from typing import Annotated
  from pydantic import Field
  from agent_framework import Agent
  from agent_framework.openai import OpenAIChatClient

  def get_weather(location: Annotated[str, Field(description="The location to get the weather for.")]) -> str:
      """Get the weather for a given location."""
      return f"The weather in {location} is sunny with a high of 22°C."

  agent = Agent(
      client=OpenAIChatClient(),
      instructions="You are a helpful assistant that can provide weather information.",
      tools=[get_weather],
  )
  response = await agent.run("What's the weather in Amsterdam?")
  ```
  （为简洁有删改；原文见链接） — [PyPI README](https://pypi.org/project/agent-framework/)

- 流式调用：C# `await foreach (var update in agent.RunStreamingAsync("...")) { ... }`；Python `async for update in agent.run("...", stream=True): ...`。 — [Learn: Running Agents](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/running-agents)

### Inferences

- 官方示例的默认 provider 已从 preview 期的 Azure AI Foundry 项目客户端演变为 "Foundry 优先、多 provider 可选"（OpenAI、Anthropic、Gemini、Ollama 等均可作为 client）。
- 文档中的模型名 `gpt-5.4-mini` 只是示例 deployment 名，实际以环境变量 `FOUNDRY_MODEL` 为准。

### Gaps

- 官方 Quickstart 页面（learn.microsoft.com/agent-framework/tutorials/quick-start）未单独抓取；上述示例来自 README、Overview、Concepts、Running Agents 与 PyPI 页面。
- Go 最小示例仅在 Overview 中出现，未整理。
