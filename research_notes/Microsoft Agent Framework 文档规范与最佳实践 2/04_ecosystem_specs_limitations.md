# Microsoft Agent Framework (MAF) 生态：规范、集成与局限

> 研究日期：2026-12-07。MAF 于 2026-04-03 发布 1.0（.NET + Python）。以下区分官方文档事实、独立评测观点与推断。

## 协议与规范支持（MCP / A2A / AG-UI / OpenAI APIs / OpenAPI / Declarative YAML）

### Takeaway
MAF 原生支持 MCP（client 与 hosted/local tools）、A2A（客户端、服务端 hosting、Foundry 内 A2A tool）、AG-UI（Preview）以及 OpenAI Chat Completions / Responses 两种 API 形态，并支持 YAML/JSON declarative agents；OpenAPI tool 的专门支持未能在官方文档中核实。

### Cited Findings
- MCP 是框架的基础构件之一：Overview 将 "MCP clients for tool integration" 列为核心组件，Agent 可调用 "MCP servers" — [MS Learn Overview](https://learn.microsoft.com/en-us/agent-framework/overview/)
- Tool 文档区分两类 MCP：**Hosted MCP Tools**（"MCP servers invoked by the provider runtime"）与 **Local MCP Tools**（"MCP servers running locally or on custom hosts"）；Go 侧为 `tool/mcptool`（本地）与 `tool/hostedtool.MCPServer`（hosted） — [MS Learn Tools](https://learn.microsoft.com/en-us/agent-framework/agents/tools/)
- MCP tool 的 provider 支持矩阵（Python/.NET）：Hosted MCP 在 OpenAI/Azure OpenAI **Responses** ✅、**Chat Completion** ❌、Foundry ✅、Anthropic ✅、GitHub Copilot ✅、Ollama ❌；Local MCP 在几乎所有 provider（含 Ollama、Foundry Local）均 ✅，因为对 provider 而言它就是 function tool — 同页
- A2A 客户端：`A2AAgent` "enables your application to connect to remote agents that are exposed via the Agent-to-Agent (A2A) protocol" — [MS Learn A2A Agent](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/agent-services/a2a)
- A2A 服务端 hosting：MAF 提供 hosting packages，把 agent 以 A2A agent card + JSON-RPC endpoint 暴露；`MapWellKnownAgentCard` 可做 agent card 发现，但 "only one agent can be advertised per host"；Python 侧为 `agent-framework-hosting-a2a` 增量构件 — [MS Learn A2A Hosting](https://learn.microsoft.com/en-us/agent-framework/hosting/agent-to-agent)、[Self-host A2A](https://learn.microsoft.com/en-us/agent-framework/hosting/self-hosting/a2a)
- A2A 版本：1.0 发布时官方仅称 "A2A (Agent-to-Agent) protocol (A2A 1.0 support coming soon)"；后续官方博客称 "With the release of A2A Protocol v1.0 and updated support in the Microsoft Agent Framework, you can now connect and expose your AI agents"（即后来已支持 1.0） — [DevBlog 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0)、[A2A category](https://devblogs.microsoft.com/agent-framework/category/a2a/)
- Foundry 内的 A2A tool（把一个远程 A2A agent 当工具调用）标记为 **preview**；A2A agent 的能力由远端 agent 配置决定，不在 MAF 客户端矩阵中 — [MS Learn Tools](https://learn.microsoft.com/en-us/agent-framework/agents/tools/)
- AG-UI 集成：官方 Integrations 页面将 AG-UI、ChatKit、DevUI 三者均标为 **Preview**；AG-UI 通过 SSE 流式传输，定义 7 个 showcase scenarios（Agentic Chat、Backend Tool Rendering、Human in the Loop、Agentic Generative UI、Tool-based Generative UI、Shared State、Predictive State Updates），但 "MAF support varies by SDK" — [MS Learn Integrations](https://learn.microsoft.com/en-us/agent-framework/integrations/)、[MS Learn AG-UI](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/ui/ag-ui)
- AG-UI 包：.NET `Microsoft.Agents.AI.Hosting.AGUI.AspNetCore`（`--prerelease`，`MapAGUIServer`）、Python `agent-framework-ag-ui`、Go `provider/aguiprovider`（server + client）；与 CopilotKit 前端配套（`HttpAgent`） — AG-UI 页同上
- OpenAI API：MAF 同时支持 **Chat Completions** 与 **Responses** 两类 client（.NET/Python/Go）。Responses 支持 service-managed conversation history 与 hosted tools（code interpreter、file search、hosted MCP 等）；Chat Completions 不支持 service-managed history，也不支持 code interpreter/file search/hosted MCP。已废弃的 OpenAI **Assistants API** 不再有文档（迁移参照 Semantic Kernel guide） — [MS Learn Model providers](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/model-providers/)、Tools 页
- Declarative agents：用 YAML 或 JSON 定义 agent（`kind: Prompt`、instructions、`model.options`、`outputSchema`、`=Env.VAR` 表达式等），代码中加载运行。.NET 包 `Microsoft.Agents.AI.Declarative`（prerelease，`ChatClientPromptAgentFactory.CreateFromYamlAsync`），Python 包 `agent-framework-declarative`（`AgentFactory.create_agent_from_yaml` / `..._from_yaml_path`，含 `safe_mode` 选项）；Go 文档写 "Go support for this feature is coming soon" — [MS Learn Declarative Agents](https://learn.microsoft.com/en-us/agent-framework/agents/declarative)
- 1.0 公告把 "Declarative Agents and Workflows (YAML)" 列为 1.0 内容：instructions、tools、memory 配置与 orchestration topology 都可版本化在 YAML 中，并 "load and run them with a single API call" — [DevBlog 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0)

### Inferences
- MAF 的 MCP 支持是"深度 + 分层"的：本地/远程 MCP 都可作为 tool，hosted MCP 则依赖 provider 的 Responses 类运行时；在 Chat Completions 或本地模型路径下，MCP 只能以 local/function-tool 形式工作。
- AG-UI/A2A 的定位是"互操作边界"：AG-UI 面向 UI，A2A 面向跨 runtime agent 协作，MCP 面向工具与上下文。
- OpenAI Responses API 事实上是 MAF 的"一等"运行时（service-managed history、hosted tools），Chat Completions 是兼容路径（见下方 Geekflare 实测：默认 `OpenAIChatClient` 走 Responses API，OpenRouter 因不支持 `previous_response_id` 而失败）。

### Gaps
- **OpenAPI tools**：本研究中未能从官方文档核实 MAF 是否有专门的 OpenAPI tool 支持。仅在第三方 Medium 文章（关于 Foundry A2A）中被顺带提及 "OpenAPI tool"（[Medium](https://medium.com/@manoranjan.rajguru/a2a-in-microsoft-foundry-making-your-hosted-agent-callable-by-agents-you-dont-own-29b804321fd6)），不足以作为结论。
- MCP / A2A / AG-UI 的具体规范版本号（除 A2A 1.0 外）官方页面未逐一列出；MCP 规范站点 modelcontextprotocol.io 与 ag-ui.com 本次未逐页核对。
- AG-UI 7 个场景在每个 SDK（.NET/Python/Go）中的逐项支持级别未取得完整矩阵。

## 模型与平台集成（Foundry / Azure OpenAI / OpenAI / Anthropic / Gemini / Ollama / GitHub Models / Microsoft.Extensions.AI）

### Takeaway
1.0 官方一等连接器覆盖 Microsoft Foundry、Azure OpenAI、OpenAI、Anthropic Claude、Amazon Bedrock、Google Gemini、Ollama；.NET 通过 Microsoft.Extensions.AI 的 `IChatClient` 可接入任意实现。GitHub Models 未被发现作为 provider 文档化（GitHub Copilot SDK 是另一回事）。

### Cited Findings
- 1.0："Agent Framework ships with first-party service connectors for Microsoft Foundry, Azure OpenAI, OpenAI, Anthropic Claude, Amazon Bedrock, Google Gemini and Ollama" — [DevBlog 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0)
- Overview："Supports Microsoft Foundry, Anthropic, Azure OpenAI, OpenAI, Ollama, and more" — [MS Learn Overview](https://learn.microsoft.com/en-us/agent-framework/overview/)
- Provider 能力对比（官方表格，节选）：
  - Azure OpenAI / OpenAI / Microsoft Foundry：Function Tools ✅、Structured Outputs ✅、Code Interpreter ✅、File Search ✅、MCP Tools ✅、Background Responses ✅
  - Anthropic：Function Tools ✅、Structured Outputs ✅、Code Interpreter ✅、File Search ❌、MCP Tools ✅、Background Responses ❌
  - Ollama：Function Tools ✅、Structured Outputs ✅，其余 ❌
  - Foundry Local：仅 Function Tools ✅
  - Amazon Bedrock：Function Tools ✅，Structured Outputs "Varies"
  - Google Gemini：Function Tools/Structured Outputs/Code Interpreter/File Search/MCP ✅，Background Responses ❌
  - Mistral：Function Tools ✅、Structured Outputs ✅；ONNX：全部 ❌；Dapr：全部 "Varies"
  - TypeSafe AI（Python）：alpha，constrained tools，非普通 JSON-schema 输出
  — [MS Learn Model providers](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/model-providers/)
- .NET 与 Microsoft.Extensions.AI："Any inference service that provides a `Microsoft.Extensions.AI.IChatClient` implementation can back a `ChatClientAgent`"；declarative YAML 示例也直接使用 `Microsoft.Extensions.AI.IChatClient` — Model providers 页、Declarative 页
- 额外 provider：Foundry Local（本地 Foundry 模型）、ONNX Runtime GenAI、Dapr Conversation building block、Mistral、NVIDIA NIM（embeddings）、TypeSafe AI（alpha） — Model providers 页
- Anthropic 可经 Anthropic 原生 API、Microsoft Foundry（.NET `Anthropic.Foundry`）、Amazon Bedrock、Google Vertex AI（Python）；Gemini 可经 Gemini Developer API 或 Vertex AI — Model providers 页、[Integrations](https://learn.microsoft.com/en-us/agent-framework/integrations)
- Azure/Foundry 的 .NET SDK 组合：Foundry 用 `Azure.AI.Projects` + `Microsoft.Agents.AI.Foundry`；Azure OpenAI 用 `Azure.AI.OpenAI` + `Microsoft.Agents.AI.OpenAI`；也可用 OpenAI SDK 走 `openai/v1` 端点；Anthropic 用 `Anthropic` / `Anthropic.Foundry` + `Microsoft.Agents.AI.Anthropic` — Model providers 页
- Ollama：Python samples 提供 `OllamaChatClient`（"recommended"）与 OpenAI-compatible 配置两条路径；官方称其支持 "native and OpenAI-compatible clients"（Integrations 页）；Ollama 的 hosted MCP/代码解释器等能力不支持（见上表）
- GitHub 生态：官方文档化的是 **GitHub Copilot SDK** 作为 agent harness（在 MAF 编排中直接使用 Copilot 的自主循环），以及 GitHub Copilot 作为 agent service/tool provider；1.0 公告还提到 Claude Code SDK 可作为 harness — [DevBlog 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0)、[MS Learn Tools](https://learn.microsoft.com/en-us/agent-framework/agents/tools/)
- 命名：2026 年的官方文档普遍使用 "Microsoft Foundry"（含 Foundry Hosted Agents、Foundry Local、Foundry Toolbox），不再以 "Azure AI Foundry" 为主名 — 各处 MS Learn 页面
- 第三方系统免责声明：官方明确 "Third-Party Systems are Non-Microsoft Products... you do so at your own risk"，数据是否流出 Azure 合规/地理边界由客户自行负责，并需自建 responsible AI 缓解措施 — [MS Learn Overview](https://learn.microsoft.com/en-us/agent-framework/overview/)、[GitHub README](https://github.com/microsoft/agent-framework)

### Inferences
- 官方"支持"分三层：一等 provider 包（Foundry/Azure OpenAI/OpenAI/Anthropic/Bedrock/Gemini/Ollama）、兼容层（任意 OpenAIChatClient 兼容端点、ONNX/Dapr/Foundry Local）、以及框架外社区集成。能力差异主要来自 provider 是否实现 Responses 风格的 hosted tools。
- 以 Azure/.NET 为中心的路径功能最全（Foundry toolbox、hosted tools、托管 agent、可观测性）；非 Azure 路径（Ollama、本地 ONNX）以 function tools 为主。

### Gaps
- **GitHub Models**：没有找到官方文档把 GitHub Models 列为 MAF provider；官方文档化的是 GitHub Copilot SDK/Copilot agent service。二者不可混淆。
- Google Gemini 与 Anthropic 的具体集成成熟度（哪些语言支持哪些 hosted 能力）只在 provider 表格层面有信息，缺少逐语言细节。
- 未验证 Microsoft.Extensions.AI 各抽象（`IChatClient` 之外的 embeddings、tool 抽象等）与 MAF 的完整关系。

## 工具链（DevUI / 模板 / samples / hosting / Aspire）

### Takeaway
官方工具链包括 DevUI（本地浏览器调试器，Preview）、Python 与 .NET 大量 samples、Foundry Hosted Agents / Azure Functions / Durable Task 等 hosting 路径，以及与 Aspire 的整合（DevUI 作为 AppHost 资源、starter pack）。

### Cited Findings
- DevUI：本地 Web 调试器，用于可视化 agent 执行、消息流、tool calls 与编排决策；官方标注为 Preview/beta。Python `agent_framework.devui.DevServer` 被描述为 "Development Server - OpenAI compatible API server for debugging agents"，且 "Each agent service exposes OpenAI Responses and Conversations endpoints"；Aspire AppHost 会 "adds one DevUI resource and connects the agent services"；.NET 有 `Microsoft.Agents.AI.DevUI` 包（`DevUIExtensions`） — [MS Learn DevUI](https://learn.microsoft.com/en-us/agent-framework/devui)、[Python API 参考](https://learn.microsoft.com/en-us/python/api/agent-framework-core/agent_framework.devui.devserver?view=agent-framework-python-latest)、[GitHub DevUIExtensions.cs](https://github.com/microsoft/agent-framework/blob/main/dotnet/src/Microsoft.Agents.AI.DevUI/DevUIExtensions.cs)
- 模板：Telerik 博客称 "install the project templates from NuGet. The templates provide a starter project for building and debugging agent-based applications in .NET"；具体模板名未在官方页核实 — [Telerik blog](https://telerik.com/blogs/from-devui-to-observability-evolving-the-agent-dev-loop-in-microsoft-agent-framework)
- Samples：Python 分 `01-get-started`、`02-agents`（tools/middleware/providers）、`03-workflows`、`04-hosting`（A2A、self-hosted protocol helpers、Foundry hosted agents）、`05-end-to-end`；.NET 对应 `01-get-started`、`02-agents/Agents`、`02-agents/AgentProviders`、`03-workflows`、`04-hosting`、`05-end-to-end`；Durable Task 与 Azure Functions 示例放在独立仓库 `microsoft/agent-framework-durable-extension` — [GitHub README](https://github.com/microsoft/agent-framework)
- Hosting：Foundry Hosted Agents（官方称 "with just 2 additional lines of code"）、Azure Functions、Azure Durable Functions、自托管 A2A、AG-UI endpoint；1.0 公告把 "Foundry Hosted Agent Integration" 列为 preview 新特性 — README、[DevBlog 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0)
- Aspire：官方 Foundry starter pack 仓库提供 Blazor 前端 + ASP.NET 后端 + Microsoft Foundry + Aspire 的模板（`aka.ms/agentframework/starter/dotnet`）；Geekflare 指出 OpenTelemetry spans 可进 Azure Monitor、Aspire 或任意 OTel 后端；DevUI 也可作为 Aspire AppHost 资源 — [Azure starter pack](https://github.com/Azure/microsoft-agent-framework-foundry-starter-pack-net)、[Geekflare](https://geekflare.com/open-source/microsoft-agent-framework)、[MS Learn DevUI](https://learn.microsoft.com/en-us/agent-framework/devui)
- AF Labs：`agent-framework-lab`（Python）承载实验性功能（benchmarking、reinforcement learning、研究项目），与标准包分开安装 — [GitHub README](https://github.com/microsoft/agent-framework)
- 安装与版本：Python 3.10+（Geekflare），Go 需 Go 1.26+ 且为 public preview（MS Learn Overview）；Python 包 `agent-framework`，.NET 包 `Microsoft.Agents.AI`（另按 provider 分包） — 同上

### Inferences
- DevUI 的实际价值在 .NET/Aspire/Azure 开发闭环中最大：它既是 UI 也是 OpenAI 兼容的本地 API server，便于用 Responses/Conversations 客户端调试。
- Microsoft 的"工具链"更多是 samples + hosting 模板的组合，而非像 LangGraph Studio 那样单一的托管可视化产品；Geekflare 也把它列为 "not for ... teams that want a hosted visual builder"。

### Gaps
- `dotnet new` / `pip` 具体模板 ID 与安装命令未在官方页面核实（Telerik 只说"从 NuGet 安装模板"）。
- DevUI 在 Python 与 .NET 中的功能对等性、以及 1.x 后的正式 GA 时间表未找到官方说明。
- Aspire 集成只在 DevUI 文档与 starter pack 层面得到确认，官方是否有独立 Aspire hosting 包未核实。

## 与其他框架的比较（LangGraph / CrewAI / Google ADK / OpenAI Agents SDK）

### Takeaway
独立评测普遍认为 MAF 在 .NET/Azure 场景最合适、功能完整（workflows、checkpointing、OTel、HITL），但在 Python 生态的成熟度、社区资料量上不及 LangGraph；各框架评分接近，MAF 属"有竞争力但较年轻"。

### Cited Findings
- ReviewRamble 评分（编辑评分，非基准测试）：MAF **4.2/5**，LangGraph **4.6**，OpenAI Agents SDK **4.4**，Google ADK **4.2**，CrewAI **4.1**。其结论："The obvious home for .NET and Azure teams building agents, and a capable but less proven choice for Python teams elsewhere"；"Outside Azure the argument narrows. LangGraph has more tutorials and a longer production record for Python" — [ReviewRamble](https://reviewramble.com/github-repos/microsoft-agent-framework)（观点/评测）
- ReviewRamble 对各框架的一句话定义：LangGraph 是 "low-level framework for building stateful agents as graphs, with durable execution, memory, streaming and human-in-the-loop"；OpenAI Agents SDK 是 "lightweight Python framework for agents with tools, handoffs, guardrails, sessions and sandboxed workspaces"；Google ADK 是 "graph-based workflow runtime since 2.0"；CrewAI 是 "role-playing agents (Crews) plus event-driven Flows" — 同页
- ReviewRamble 的规模数据（2026-10-26）：MAF 约 **14,300** GitHub stars，AutoGen 约 **61,500**；其框架列表显示 LangGraph ~44k、CrewAI ~60k、OpenAI Agents SDK ~30k、Google ADK ~22k。注意：不同来源的 star 数互相矛盾（Geekflare 写 176 stars，GitHub 页面快照显示 199 stars），应视为不可靠数据 — 同页、[Geekflare](https://geekflare.com/open-source/microsoft-agent-framework)、[GitHub](https://github.com/microsoft/agent-framework)
- Geekflare 评测（2026-10-19，含实测）：Pros 为 ".NET/Python 一致 API、graph workflows + checkpointing/HITL/time travel、内置 OpenTelemetry、AutoGen/SK 迁移指南"；Cons 为 "Most samples and quickstarts start from Azure and Foundry"、"DevUI is still a beta package"、"No TypeScript version, and Go is in preview"。Verdict："natural choice for .NET shops and teams already on Azure" — [Geekflare](https://geekflare.com/open-source/microsoft-agent-framework)（观点 + 实测）
- Geekflare 横向实测：7 个框架中 MAF 安装最慢（78 秒、峰值 362 MB）；用 OpenRouter 时默认 `OpenAIChatClient` 因 Responses API 的 `previous_response_id` 不被支持而失败，改用 `OpenAIChatCompletionClient` 后 3 次运行全部通过（约 20 秒，$0.0007–$0.0023/次） — 同页
- Medium 对比文章（观点）："CrewAI wins for self-hosted setups. LangGraph requires you to build your own. Winner: MS Agent Framework — if you're already standardized"（搜索摘要，原文未完整读取） — [Medium](https://iamkarmesh.medium.com/microsoft-agent-framework-1-0-vs-langgraph-vs-crewai-a-production-ready-comparison-2026-356fa8d45eff)
- 其他对比文章标题即定位：LangChain 官方 "The best AI agent frameworks in 2026" 把 MAF 与 LangChain/CrewAI/LlamaIndex/ADK/OpenAI Agents SDK 等并列；Speakeasy 对比 "six code-first agent frameworks, three SDKs, and one low-code platform"；RPA Bots World 把 MAF 称为 "AutoGen's successor" 做 practitioner 选型指南 — [LangChain](https://www.langchain.com/resources/ai-agent-frameworks)、[Speakeasy](https://www.speakeasy.com/blog/ai-agent-framework-comparison)、[RPA Bots World](https://rpabotsworld.com/langgraph-vs-crewai-vs-microsoft-agent-framework-vs-google-adk/)

### Inferences
- MAF 的差异化优势：.NET 一等公民、Microsoft Foundry/Azure 深度、graph workflow + checkpoint/time-travel + HITL、OpenTelemetry、MIT 许可、AutoGen/SK 官方迁移路径。
- 劣势：Python 社区与教程体量小于 LangGraph；无 TypeScript；Go 仍 preview；托管可视化工具弱于部分竞品；版本迭代快导致稳定性预期管理成本高。
- 各评测的评分差异很小（4.1–4.6），说明 2026 年主流框架功能已趋同，选型更多取决于语言栈、云平台与团队既有资产，而非能力有无。

### Gaps
- 没有找到严格 benchmark（延迟、token、任务成功率）层面的独立对比；现有比较主要是评测者主观打分与功能清单。
- Google ADK 与 CrewAI 的最新版本文档未逐页核对，比较结论依赖二手评测。
- "社区 sentiment" 缺少可量化的数据（如开发者调查），只有评测文章的定性判断。

## 已知局限与批评（issues / 缺失功能 / preview 不稳定 / 学习曲线 / 社区声音）

### Takeaway
主要批评集中在：Go SDK 与多个 UI/Foundry 功能仍是 preview、周更节奏与大量 open issues、2026-10 的 MCP/hosting 安全通告、Python 生态资料较 LangGraph 薄、默认 Responses 客户端对 OpenAI 兼容端点的兼容性问题；官方本身也对第三方系统与数据边界发出免责声明。

### Cited Findings
- **Go 仍为 public preview 且缺功能**：官方文档称 "Agent Framework for Go is in public preview and requires Go 1.26 or later. Declarative agents, CodeAct, and functional workflows aren't implemented in Go"，且 Go 在独立仓库 `microsoft/agent-framework-go` 维护 — [MS Learn Overview](https://learn.microsoft.com/en-us/agent-framework/overview/)
- **Preview 状态的功能面较广**：AG-UI、ChatKit、DevUI 均为 Preview（Integrations 页）；Foundry 相关工具中，Bing Grounding 为 experimental、Bing Custom Search/SharePoint/Microsoft Fabric/Memory Search/Computer Use/Browser Automation/A2A tool 为 preview（Tools 页）；1.0 公告明确 DevUI、Foundry Hosted Agent、AG-UI/CopilotKit/ChatKit、Skills、GitHub Copilot SDK、Agent Harness 等为 "preview features"
- **安全通告（2026-10-07）**：ReviewRamble 称同日发布三个 GitHub advisories，其中一个 high severity，涉及：(1) declarative MCP 调用可能把受保护 workflow 值暴露给外部服务器；(2) 已批准的 MCP 调用可能以不同 transport headers 执行；(3) Foundry hosting toolbox 可能把 agent 的 Azure bearer token 发往非预期 origin。"All sit in the newer MCP and hosting layers, which is exactly where enterprises are being encouraged to build"（评测者观点） — [ReviewRamble](https://reviewramble.com/github-repos/microsoft-agent-framework)（原始来源：GitHub security advisories）
- **Issue/PR 负担**：GitHub 仓库页面（2026-12-07 抓取）显示 Issues `672`、Pull requests `219`；ReviewRamble（2026-10-26）称 "820 open issues and pull requests"；二者为不同时间点，均说明积压规模不小。ReviewRamble："Youth shows in the details. Python releases arrive roughly weekly" — [GitHub](https://github.com/microsoft/agent-framework)、[ReviewRamble](https://reviewramble.com/github-repos/microsoft-agent-framework)
- **周更节奏**：ReviewRamble 报告 Python 约每周发版（python-1.23.0 于 2026-10-22 发布），建议企业 "Weekly releases need a pinning policy"；Geekflare 记录最新版 1.26.0（2026-11-13） — 同上、[Geekflare](https://geekflare.com/open-source/microsoft-agent-framework)
- **仍带 prerelease 的 .NET 包**：ReviewRamble 的 Limits 指出 "some .NET packages still install with --prerelease"；官方 quickstart 也使用 `dotnet add package Microsoft.Agents.AI.Foundry --prerelease`、`Microsoft.Agents.AI.OpenAI --prerelease` 等 — [ReviewRamble](https://reviewramble.com/github-repos/microsoft-agent-framework)、[MS Learn Overview](https://learn.microsoft.com/en-us/agent-framework/overview/)
- **平台/语言局限**：无 TypeScript 版本；Go 为 preview；DevUI 仍 beta（Geekflare 观点）；多数 samples/quickstarts 以 Azure/Foundry 起步（Geekflare） — [Geekflare](https://geekflare.com/open-source/microsoft-agent-framework)
- **OpenAI 兼容性坑**：默认 `OpenAIChatClient` 使用有状态的 Responses API，OpenRouter 等不支持 `previous_response_id` 的端点会报错，需改用 `OpenAIChatCompletionClient`；Geekflare 还观察到最终答案文本混入了 agent 的中间话语（"saying it would check another page"） — 同页（实测）
- **安装体积/时间**：完整 `agent-framework` 安装 78 秒、峰值 362 MB，"the longest install of the seven" 被测框架 — 同页（实测）
- **持久性（durability）批评**：Diagrid 文章标题 "Still Not Durable: How Microsoft Agent Framework and Strands Agents Repeat the Same Mistake"，其论点（搜索摘要）是消息历史虽保留，但崩溃后 event loop 从头开始，工具调用序列的中间执行无法无缝续跑 — [Diagrid](https://diagrid.io/blog/still-not-durable-how-microsoft-agent-framework-and-strands-agents-repeat-the-same-mistake)（观点/厂商博客，需谨慎）
- **官方自身的限制声明**：MAF "does not automatically load `.env` files"（Python）；`DefaultAzureCredential` 适合开发但不适合生产（可能产生凭证探测与延迟）；第三方模型/服务器风险自负；需自行实现 content filter、metaprompt 等 responsible AI 缓解措施；GitHub README 还列出 authentication/environment variable 排错项 — [MS Learn Overview](https://learn.microsoft.com/en-us/agent-framework/overview/)、[GitHub README](https://github.com/microsoft/agent-framework)
- **迁移压力**：AutoGen 已被归档、不再维护（ReviewRamble 引用其 README），官方提供 Semantic Kernel 与 AutoGen 迁移指南与 "migration assistants"；对既有用户而言这既是利好也是被迫迁移的负担 — [ReviewRamble](https://reviewramble.com/github-repos/microsoft-agent-framework)、[DevBlog 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0)
- **社区评价（观点）**：ReviewRamble 给 4.2/5，称"capable but less proven choice for Python teams elsewhere"；Geekflare 称其为 .NET/Azure 团队的自然选择，但 samples 偏向 Azure；Medium 对比文认为若已标准化在 Azure 栈上 MAF 胜出。整体 sentiment：.NET/Azure 圈积极，Python 圈更观望

### Inferences
- 1.0 意味着核心 agent/workflow API 稳定，但"周边生态"（UI adapters、DevUI、Foundry hosted tools、Go）仍是 preview；生产使用应对 preview 组件做隔离与降级设计。
- 快速周更 + preview 面广 + MCP/hosting 安全通告叠加，意味着企业需要版本 pin、供应链审查与 MCP server 白名单，而不仅是功能评估。
- Go SDK 目前只适合试验性服务端场景；跨语言一致性（"consistent APIs"）在 1.x 仍主要是 .NET/Python 的一致性。

### Gaps
- 未逐条打开 GitHub issues 或 discussions，无法给出 issue 分类统计（bug/feature/docs）或维护者响应时间；仓库页面只给出总量。
- 三个安全通告的官方原文未直接读取（本研究的引用来自 ReviewRamble 的转述），严重性评级与影响范围应以 GitHub advisories 原文为准。
- 学习曲线缺少量化数据（如 time-to-first-agent 的独立测试），只有评测者的定性评论。
- Diagrid 的 durability 批评来自竞品厂商博客，可能带有立场；未找到 Microsoft 的逐点回应。
