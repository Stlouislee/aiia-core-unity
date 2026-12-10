# Microsoft Agent Framework (MAF) Workflows 与 Multi-Agent Orchestration 研究笔记

> 研究日期：2026-12-07。主要来源为 learn.microsoft.com 的 Agent Framework 官方文档（2026-08 至 2026-12 更新）、microsoft/agent-framework GitHub 仓库 README，以及 Microsoft devblogs / Tech Community 文章。笔记中保留 API 名称、代码与关键引用的英文原文；平台区分以 **.NET (C#)** 与 **Python** 为主，Go SDK 仅在文档明确提及时附带说明。

## 关键问题 1：Workflow 模型（executors、edges、typed routes、shared state、workflow events、checkpointing 与 resume、sub-workflows、human-in-the-loop、streaming、visualization/DevUI）

### 答案要点

MAF 的 workflow 是显式的有向图：`Executor` 是带唯一 ID、收发 typed message 的处理单元，`Edge` 负责路由，运行时采用改良 Pregel 的 BSP（Bulk Synchronous Parallel）superstep 模型，每个 superstep 之间有同步屏障，checkpoint 也落在 superstep 边界。.NET 与 Python 都提供 graph-based `WorkflowBuilder`；Python 另有实验性的 functional `@workflow` API。共享状态、事件流、request/response（HITL）、sub-workflow 嵌套、checkpoint/resume 都是一等能力。官方 visualization 页面只覆盖 Mermaid/DOT/`WorkflowViz`，**未检索到 DevUI 与 workflow 可视化的官方说明**（见 Gaps）。

### 引用发现

#### 1.1 Workflow API 总览与概念

- MAF workflow 定义 "explicit, inspectable execution paths"，在同一个 workflow run model 之上提供 functional 与 graph-based 两套 API；所有 SDK 都支持 graph-based workflows，Python 额外提供实验性的 functional workflow API — [Workflow concepts](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/)
- .NET SDK 使用 graph-based `WorkflowBuilder`：连接 typed executors 与 edges/conditions，支持 fan-out/fan-in，发出 workflow 与 executor 事件，并在 superstep 边界 checkpoint；兼容的 workflow 可通过 `AsAIAgent()` 暴露为标准 agent 接口 — [Workflow concepts](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/)
- Python 两套 API 的对比（官方表格，节选）：control flow 分别是 native Python（`if`、loops、`asyncio.gather`）与 edges/conditions；parallelism 分别是 `asyncio.gather` 与 parallel edge groups + superstep execution；HITL 分别是 `ctx.request_info()` 与 `RequestInfoExecutor`；checkpointing 分别是 per-`@step` result caching 与 superstep-boundary checkpoints；agent wrapping 分别是 `FunctionalWorkflow.as_agent()` 与 `Workflow.as_agent()` — [Workflow concepts](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/)
- "A Workflow ties executors and edges together into a directed graph and manages execution. It coordinates executor invocation, message routing, and event streaming." — [Workflow Builder & Execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)
- Python `Workflow` 类文档：workflow "executes a directed graph of executors connected via edge groups using a Pregel-like model, running in supersteps until the graph becomes idle"；必须用 `WorkflowBuilder` 创建，不要直接实例化 — [agent_framework.Workflow API](https://learn.microsoft.com/en-us/python/api/agent-framework-core/agent_framework.workflow?view=agent-framework-python-latest)

#### 1.2 Executors（执行器）

- Executor 是 workflow 的基本构建块："autonomous processing units that receive typed messages, perform operations, and can produce output messages or events"；每个 executor 有唯一标识符，可以处理特定消息类型；既可以是 custom logic component，也可以是 AI agent — [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors)
- **.NET**：推荐在派生自 `Executor` 的 `partial` 类中用 `[MessageHandler]` 特性声明 handler；由 compile-time source generation 注册，带来更好的性能、编译期校验与 Native AOT 兼容性；source generator 包 `Microsoft.Agents.AI.Workflows.Generators` 不会传递引用，必须在使用 executor 的项目中直接引用 — [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors)；[Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges)
- .NET 基础 executor 示例：

```csharp
internal sealed partial class UppercaseExecutor() : Executor("UppercaseExecutor")
{
    [MessageHandler]
    private ValueTask<string> HandleAsync(string message, IWorkflowContext context)
    {
        string result = message.ToUpperInvariant();
        return ValueTask.FromResult(result); // Return value is automatically sent to connected executors
    }
}
```

  也可以用 `await context.SendMessageAsync(result);` 手动发送 — [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors)

- .NET function-based executor：`Func<string, string> uppercaseFunc = s => s.ToUpperInvariant(); var uppercase = uppercaseFunc.BindExecutor("UppercaseExecutor");` — [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors)
- .NET `IWorkflowContext` 关键方法：`SendMessageAsync`（向相连 executor 发消息）、`YieldOutputAsync`（产出 workflow output，返回/流式给调用方）；另外还有 `AddEventAsync`、`QueueStateUpdateAsync`、`ReadStateAsync`（见 events/state 页面） — [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors)
- .NET 协议声明：`[SendsMessage]` / `[YieldsOutput]` 声明 executor 可发送/可产出的类型；workflow 会校验 `SendMessageAsync` / `YieldOutputAsync` 调用，使用未声明类型会抛 `InvalidOperationException`；单 typed handler 可改为继承 `Executor<TInput>` 或 `Executor<TInput, TOutput>` 并 override `HandleAsync`；`[YieldsOutput]` 只表示允许产出，不表示它是 terminal output source，需用 `WorkflowBuilder.WithOutputFrom` 注册才会对调用方可见 — [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors)
- .NET `ExecutorOptions.AutoSendMessageHandlerResultObject` 与 `ExecutorOptions.AutoYieldOutputHandlerResultObject` 默认均为 `true`，非 void handler 返回值会自动加入 sent/yielded 协议类型 — [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors)
- **Python**：executor 继承 `Executor`，handler 用 `@handler` 装饰且必须有类型注解；也支持 `@executor(id="upper_case_executor")` 的函数式写法；可定义多个 `@handler` 处理多种输入类型；显式参数 `@handler(input=str, output=str)` 时**必须全部**通过装饰器指定，不能与类型注解混用，`input` 必填，`output` / `workflow_output` 可选 — [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors)
- Python 基础 executor 示例：

```python
class UpperCase(Executor):

    @handler
    async def to_upper_case(self, text: str, ctx: WorkflowContext[str]) -> None:
        """Convert the input to uppercase and forward it to the next node."""
        await ctx.send_message(text.upper())
```

  `WorkflowContext` 提供 `send_message`、`yield_output`；`WorkflowContext[Never, str]` 中第一个类型参数是下游消息类型，第二个是 yield 类型 — [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors)

- Python terminal vs intermediate 输出是**构建期**决定：`WorkflowBuilder(output_from=[...], intermediate_output_from=[...])`；`ctx.yield_output(...)` 没有 per-emission flag，也没有 `ctx.yield_intermediate(...)`；两个列表都省略时所有 `yield_output` 仍发 `"output"`（兼容行为）；若指定了列表，不在列表中的 executor 仍可 `send_message`，但其 yield 会被隐藏 — [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors)
- .NET stateful executor 若跨 run 共享，必须实现 `IResettableExecutor` 以在 run 之间清理状态 — [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors)

#### 1.3 Edges 与 typed routes

- 官方 Edge 类型表：**Direct**（一对一，线性 pipeline）、**Conditional**（带条件，if/else 二路路由）、**Switch-Case**（多分支）、**Multi-Selection (Fan-out)**（一个 executor 发给多个目标，并行）、**Fan-in**（多个 executor 汇聚到一个目标，聚合） — [Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges)
- .NET direct edge：`builder.AddEdge(sourceExecutor, targetExecutor);`；fan-in：`builder.AddFanInBarrierEdge(sources: [worker1, worker2, worker3], target: aggregatorExecutor);` — [Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges)
- Python direct edge：`WorkflowBuilder(start_executor=source_executor).add_edge(source_executor, target_executor)`；fan-in：`builder.add_fan_in_edges([worker1, worker2, worker3], aggregator_executor)`；fan-out 在 visualization 示例中为 `add_fan_out_edges(dispatcher, [researcher, marketer, legal])` — [Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges)；[Visualization](https://learn.microsoft.com/en-us/agent-framework/workflows/visualization)
- 条件边本质是 boolean predicate：.NET `AddEdge(..., condition: Func<object?, bool>)`；Python `add_edge(..., condition=callable)`，condition 接收上游 executor 的任意输出并返回 `True/False`；官方示例用 Pydantic `model_validate_json` 解析 agent 的结构化输出来路由，并建议 parse error 时 fail closed（返回 `False`） — [Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges)
- .NET switch-case 使用 `builder.AddSwitch(spamDetectionExecutor, switchBuilder => switchBuilder.AddCase(GetCondition(...), emailAssistantExecutor).AddCase(...).WithDefault(handleUncertainExecutor))`；case 顺序求值，首个匹配生效，`WithDefault()` 保证不会卡住 — [Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges)
- Python switch-case 示例从 `agent_framework` 导入 `Case` 与 `Default`（`from agent_framework import ..., Case, Default`） — [Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges)
- 构建期校验（builder-and-execution）：type compatibility（可用的声明消息协议）、graph connectivity（start executor 可达）、executor binding、edge validation（非法连接、重复边） — [Builder & Execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)

#### 1.4 Shared state（共享状态）

- .NET `QueueStateUpdateAsync` / `ReadStateAsync` 都是 scope-aware：`scopeName` 为 `null` 时用 executor 私有默认 scope；设置 `scopeName`（如 `"SharedResponse"`）时写入共享 scope，任何 executor 用同一 scope 名都可读；写入者在同一 handler 内立即可读，其他 executor 从下一个 superstep 才可见 — [State](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/state)
- Python 使用 `ctx.set_state(key, value)` / `ctx.get_state(key)`，下游 executor 在 workflow 执行期间可读；各 executor 需使用一致的 key — [State](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/state)
- Python 还有 "workflow-scoped runtime kwargs"：`workflow.run(..., function_invocation_kwargs=..., client_kwargs=...)` 把值传给 agents/tools 而不进入共享状态；普通 mapping 无 executor ID key 时为全局，有 executor ID key 时按 executor 定向；`WorkflowInvocationKwargs(global_kwargs=..., executor_kwargs=...)` 可组合，executor-specific override 优先；嵌套 workflow 中父 executor 命中的 key 留在父图，全局值和只命中子 executor 的条目继续下传 — [State](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/state)
- 状态隔离建议：workflow builder 可变而 built workflow 不可变；**不建议**复用同一个 workflow 实例处理多个任务/请求；应在 helper method 内创建 executor 与 workflow，每次调用得到全新实例；agent thread 会跨 workflow run 持久化，复用实例会造成非预期的上下文共享 — [State](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/state)

#### 1.5 Workflow events（事件）

- **.NET** 内建事件（类名）：`WorkflowStartedEvent`、`WorkflowOutputEvent`、`WorkflowErrorEvent`、`WorkflowWarningEvent`；executor 级：`ExecutorInvokedEvent`、`ExecutorCompletedEvent`、`ExecutorFailedEvent`、`AgentResponseEvent`、`AgentResponseUpdateEvent`；superstep 级：`SuperStepStartedEvent`、`SuperStepCompletedEvent`；请求级：`RequestInfoEvent`；当 agent 使用 approval-required tool 时，`RequestInfoEvent` 通常携带 `ToolApprovalRequestContent` — [Events](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/events)
- **Python** 统一使用 `WorkflowEvent` 加 type discriminator：生命周期 `"started"`、`"status"`（用 `.state`）、`"output"`、`"intermediate"`、`"failed"`（用 `.details`）、`"error"`、`"warning"`；executor 级 `"executor_invoked"`、`"executor_completed"`、`"executor_failed"`、`"data"`（`"intermediate"` 的 deprecated alias）；superstep 级 `"superstep_started"`、`"superstep_completed"`；请求级 `"request_info"`；`"output"` 与 `"intermediate"` 由构建期 designation 决定，`"data"` 将在未来版本移除，新代码应过滤 `"intermediate"` — [Events](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/events)
- 消费事件：.NET `await foreach (WorkflowEvent evt in run.WatchStreamAsync())` 配合 `switch` pattern matching；Python `async for event in workflow.run(input_message, stream=True)` 按 `event.type` 分支 — [Events](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/events)
- 自定义事件：.NET 继承 `WorkflowEvent`（如 `internal sealed class ProgressEvent(string step) : WorkflowEvent(step) { }`），在 handler 中 `await context.AddEventAsync(new ProgressEvent(...))`；Python 直接构造 `WorkflowEvent(type="progress", data=...)`，用 `await ctx.add_event(...)` 发出；`"started"`、`"status"`、`"failed"` 是框架保留类型，executor 尝试发出会被忽略并记录 warning — [Events](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/events)

#### 1.6 Superstep 执行模型与 streaming

- 采用改良 **Pregel** 模型 / **Bulk Synchronous Parallel (BSP)**，每个 superstep：收集上一 superstep 的 pending messages → 按 edge 定义路由 → 在 superstep 内并发运行所有目标 executor → 等待全部完成（synchronization barrier）→ 把新消息排队到下一 superstep — [Builder & Execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)
- BSP 提供三类保证：明确的 step 边界、checkpoint 边界、缓冲的 workflow-state 更新（在 superstep 之间提交）；但它**不保证**同一 superstep 内并发 executor 的执行或事件顺序，应用自有共享状态需自行同步 — [Builder & Execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)
- Fan-out 注意：一个分支是 executor 链、另一个是长时间 executor 时，链式分支必须等长任务结束才能进入下一 superstep；若需要真正独立的并行路径，可把顺序步骤合并进单个 executor，让两条路径处于同一 superstep — [Builder & Execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)
- **.NET streaming**：`StreamingRun run = await InProcessExecution.RunStreamingAsync(workflow, inputMessage);` 然后 `await foreach (WorkflowEvent evt in run.WatchStreamAsync())`；非 streaming：`Run result = await InProcessExecution.RunAsync(workflow, inputMessage);` 再遍历 `result.NewEvents` — [Builder & Execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)
- **Python streaming**：`async for event in workflow.run(input_message, stream=True):`；非 streaming：`events = await workflow.run(input_message)`，用 `events.get_outputs()` 取结果；`Workflow.run()` 同时支持 checkpoint restoration（`checkpoint_id`、可选 `checkpoint_storage`）、HIL continuation（responses）与 runtime checkpointing（`checkpoint_storage`） — [Builder & Execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)；[Workflow API](https://learn.microsoft.com/en-us/python/api/agent-framework-core/agent_framework.workflow?view=agent-framework-python-latest)

#### 1.7 Checkpointing 与 resume

- Checkpoint 在每个 superstep 结束时、该 superstep 所有 executor 完成后创建；捕获：所有 executor 的当前状态、下一 superstep 的 pending messages、pending requests and responses、shared states；适用场景：长期运行 workflow、暂停/恢复、审计合规、跨环境迁移 — [Checkpoints](https://learn.microsoft.com/en-us/agent-framework/workflows/checkpoints)
- **.NET**：运行时提供 `CheckpointManager checkpointManager = CheckpointManager.CreateInMemory();`，运行 `InProcessExecution.RunStreamingAsync(workflow, input, checkpointManager)`；可从 `SuperStepCompletedEvent.CompletionInfo?.Checkpoint` 或 `run.Checkpoints` 获取 checkpoint；同一 run 上 `await run.RestoreCheckpointAsync(savedCheckpoint)`；新实例用 `await InProcessExecution.ResumeStreamingAsync(newWorkflow, savedCheckpoint, checkpointManager)` — [Checkpoints](https://learn.microsoft.com/en-us/agent-framework/workflows/checkpoints)
- **.NET** rehydrate 要求 workflow 结构与 executor identity 一致；agent-based workflow 必须用相同的 `ChatClientAgentOptions.Id`（以及设置了的话相同的 `Name`）重新创建 agent，否则 resume 失败；executor identity 由 `Name` + `Id` 派生，二者变化都会导致不兼容；不要用 conversation/request/user ID 或 PII、secret 作为 agent ID — [Checkpoints](https://learn.microsoft.com/en-us/agent-framework/workflows/checkpoints)
- **Python**：创建 workflow 时提供 `CheckpointStorage`（`WorkflowBuilder(start_executor=..., checkpoint_storage=...)`）；内置三种实现：`InMemoryCheckpointStorage`（agent-framework，进程内，测试/演示）、`FileCheckpointStorage`（agent-framework，本地磁盘，需显式 `storage_path`，无默认目录）、`CosmosCheckpointStorage`（agent-framework-azure-cosmos，Azure Cosmos DB，生产/分布式）；三者实现同一 `CheckpointStorage` protocol，可互换 — [Checkpoints](https://learn.microsoft.com/en-us/agent-framework/workflows/checkpoints)
- Python 恢复：`async for event in workflow.run(checkpoint_id=saved_checkpoint.checkpoint_id, stream=True):`；新实例可传入 `checkpoint_storage=...` 恢复；也可同一调用中同时传 `checkpoint_id` 与 `responses`（HIL + checkpoint 组合） — [Checkpoints](https://learn.microsoft.com/en-us/agent-framework/workflows/checkpoints)；[HITL](https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop)
- 保存 executor 状态：.NET override `OnCheckpointingAsync(IWorkflowContext context, ...)` 并 `context.QueueStateUpdateAsync(StateKey, this.messages)`，恢复时 override `OnCheckpointRestoredAsync` 并 `context.ReadStateAsync<List<string>>(StateKey)`；Python override `on_checkpoint_save() -> dict[str, Any]` 与 `on_checkpoint_restore(state: dict[str, Any])`；内置 `AgentExecutor` 的 checkpoint state 用 `AgentExecutorCheckpointState` TypedDict 描述（`cache`、`full_conversation`、`agent_session`、`pending_agent_requests`、`pending_responses_to_agent`） — [Checkpoints](https://learn.microsoft.com/en-us/agent-framework/workflows/checkpoints)
- **版本差异（Python 1.13.0）**：workflow 现在会在第一个 superstep 之前创建 entry checkpoint 记录输入，并在 request 事件响应送达时再创建一个 entry checkpoint，使整个 run 可 replay；该版本对依赖 iteration counts、message source IDs、checkpoint ordering 的应用有 minor breaking changes；旧 checkpoint 仍被支持；迁移指南：`https://learn.microsoft.com/en-us/agent-framework/support/upgrade/python-1-13-0-workflow-checkpoint-upgrade-guide` — [Checkpoints](https://learn.microsoft.com/en-us/agent-framework/workflows/checkpoints)
- 安全：checkpoint storage 是信任边界，绝不要从不信任来源加载 checkpoint；Python 的 File/Cosmos/Foundry store 用 `pickle` 序列化非 JSON 原生状态，默认使用**受限 unpickler**，只允许安全内置类型与受支持的 Agent Framework/OpenAI SDK 类型；应用类型需通过 `allowed_checkpoint_types=["my_app.models:SafeState", ...]`（`"module:qualname"` 格式）或全局 `register_checkpoint_type(SafeState)` 注册；允许类仍可能定义自定义 pickle 重建行为，不能使不可信 pickle 变安全；若威胁模型完全不允许 pickle，可改用 `InMemoryCheckpointStorage` 或自定义 `CheckpointStorage` — [Checkpoints](https://learn.microsoft.com/en-us/agent-framework/workflows/checkpoints)

#### 1.8 Sub-workflows（子工作流）

- 定义："A sub-workflow is a complete workflow that runs as an executor within a parent workflow." 用于分解复杂度、复用、隔离状态、控制数据流；消息只能通过连接 sub-workflow executor 的 edges 进出，不跨层广播；每层维护自己的执行上下文，可任意深度嵌套，但每层增加一次 superstep loop 的开销 — [Sub-Workflows](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/advanced/sub-workflows)
- **.NET** 两种组合方式：`innerWorkflow.BindAsExecutor("TextProcessingSubWorkflow")`（直接绑定，保留原生输入/输出类型，得到 `ExecutorBinding`）或 `innerWorkflow.AsAIAgent(id: ..., name: ..., description: ...)` 后作为 agent executor 加入父图；`BindAsExecutor` 用于 typed executors，`AsAIAgent` 用于 agent-based workflows — [Sub-Workflows](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/advanced/sub-workflows)
- .NET 输出行为由 `ExecutorOptions` 控制：`AutoSendMessageHandlerResultObject` 默认 `true`（子工作流 output 作为消息转给父图下游）；`AutoYieldOutputHandlerResultObject` 默认 `false`（开启后子工作流 output 直接进入父 workflow 的 output event stream，绕过父内部路由） — [Sub-Workflows](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/advanced/sub-workflows)
- .NET request/response：子工作流内的 `RequestInfoEvent` 由 `WorkflowHostExecutor` 转发给父工作流，端口 ID 会加上子工作流 executor ID 前缀（如 `SubWorkflow.GuessNumber`），响应再路由回正确实例；父调用方视角与顶层 request 无差别；子工作流失败以 `SubworkflowErrorEvent` 传播；父 checkpoint 会序列化子 agent session state，恢复时可继续 — [Sub-Workflows](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/advanced/sub-workflows)
- **Python**：用 `WorkflowExecutor(workflow=inner_workflow, id="analysis-pipeline")` 包装子工作流再加入父 `WorkflowBuilder`；参数：`allow_direct_output: bool = False`（True 时子工作流输出直接 yield 到父事件流）、`propagate_request: bool = False`（True 时子工作流 request 作为普通 request info 传播；False 时包装为 `SubWorkflowRequestMessage` 供父 executor 拦截） — [Sub-Workflows](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/advanced/sub-workflows)
- Python 拦截 request 的默认方式：父 executor 处理 `SubWorkflowRequestMessage`，用 `request.create_response(my_response_data)` 创建 `SubWorkflowResponseMessage`，并 `ctx.send_message(response, target_id=request.executor_id)`；`create_response()` 会校验响应类型，不匹配抛 `TypeError`；`propagate_request=True` 时则用 `result.get_request_info_events()` 取请求并用 `workflow.run(responses={request_id: ...})` 恢复 — [Sub-Workflows](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/advanced/sub-workflows)
- 子工作流 `"intermediate"` 事件会自动冒泡到父事件流，并归属到 `WorkflowExecutor` 的 `id`（而非内部 executor），且无论父如何 designation 都保持 `"intermediate"` 标签；并发执行同一个 `WorkflowExecutor` 共享底层 workflow 实例，子工作流内部 executor 应保持 stateless — [Sub-Workflows](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/advanced/sub-workflows)

#### 1.9 Human-in-the-loop（request/response）

- HITL 通过 **request and response** 机制实现：executor 可向 workflow 外部（如人工操作员）发请求并等待响应后继续 — [Human-in-the-loop](https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop)
- **.NET**：使用特殊类型 `RequestPort` 作为通信通道。`var numberRequestPort = RequestPort.Create<NumberSignal, int>("GuessNumber");`；把它加入 workflow（`new WorkflowBuilder(numberRequestPort).AddEdge(numberRequestPort, judgeExecutor).AddEdge(judgeExecutor, numberRequestPort)...`）；`RequestPort` 收到请求时发出 `RequestInfoEvent`，外部处理后通过 `handle.SendResponseAsync(requestInputEvt.Request.CreateResponse(guess))` 送回，框架自动按原请求路由响应 — [Human-in-the-loop](https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop)
- **Python**：executor 直接用 `await ctx.request_info(request_data=NumberSignal(hint="below"), response_type=int)` 发请求，用 `@response_handler` 装饰方法处理响应；框架按 `original_request` 与 `response` 参数的类型注解匹配 handler；workflow 发出 `type == "request_info"` 的 `WorkflowEvent`，调用方用 `workflow.run(stream=True, responses={event.request_id: value})` 继续 — [Human-in-the-loop](https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop)
- Orchestration 场景的 HITL：**tool approval**。agent 调用 approval-required tool 时 workflow 暂停并发出 `RequestInfoEvent`，payload 在 C# 为 `ToolApprovalRequestContent`，Python 为 `Content` 且 `type == "function_approval_request"`；C# 用 `ApprovalRequiredAIFunction` 包装工具，Python 用 `@tool(approval_mode="always_require")`；需要自由文本多轮交互时用 handoff orchestration（默认 interactive），或把 `RequestPort` 与自定义 `WorkflowBuilder` 结合 — [Human-in-the-loop](https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop)
- Checkpoint 与 request：checkpoint 会保存 pending requests；恢复时 pending requests 会重新作为 `RequestInfoEvent` 发出，可捕获并响应；也可在同一调用中传 `checkpoint_id` + `responses` — [Human-in-the-loop](https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop)

#### 1.10 Functional workflow API（Python，实验性）

- `@workflow` 装饰 async 函数即可得到 stateless `FunctionalWorkflowDefinition`，用原生 Python 控制流（`if/else`、`for`、`asyncio.gather`）表达逻辑，而不是 executor 类 + edges + `WorkflowBuilder`；官方标注 "experimental and subject to change or removal in future versions without notice" — [Functional Workflow API](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/functional)
- 可带参数 `@workflow(name="my_pipeline", description="...")`；`.build()` 得到有状态的 `FunctionalWorkflow`（每个 built workflow 代表一个逻辑 caller/session，独立 caller 应 build 独立实例以隔离 run/replay state）；`.build(checkpoint_storage=storage)` 启用持久化（如 `InMemoryCheckpointStorage`） — [Functional Workflow API](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/functional)
- 函数第一个参数接收 `.run()` 的输入；需要 HITL、key/value state 或 custom events 时再加 `ctx: RunContext` 参数（按类型注解识别，其次按参数名 `ctx`）：
```python
@workflow
async def hitl_pipeline(data: str, ctx: RunContext) -> str:
    feedback = await ctx.request_info({"draft": data}, response_type=str)
    return feedback
```
  — [Functional Workflow API](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/functional)
- `run()` 参数：`message`、`stream`、`responses`、`checkpoint_id`、`checkpoint_storage`、`include_status_events`；每次调用只提供一种输入模式（`message` / `responses` / `checkpoint_id`），例外是 checkpoint resume 加外部输入时可 `checkpoint_id` + `responses`；非 streaming 返回 `WorkflowRunResult`，关键成员：`.text`、`.get_outputs()`、`.get_intermediate_outputs()`、`.get_final_state()`（`WorkflowRunState.IDLE` / `IDLE_WITH_PENDING_REQUESTS` / `FAILED` 等）、`.get_request_info_events()` — [Functional Workflow API](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/functional)

#### 1.11 Visualization

- **.NET**：`Workflow` 扩展方法 `ToMermaidString()` 与 `ToDotString()` 分别生成 Mermaid 和 Graphviz DOT；生成图片需安装 GraphViz，例如 `dotnet run | tail -n +20 | dot -Tpng -o workflow.png`；官方 visualization 页有 fan-out/fan-in 示例：`new WorkflowBuilder(dispatcher).AddFanOutEdge(dispatcher, [researcher, marketer, legal]).AddFanInBarrierEdge([...], aggregator).Build()` — [Visualization](https://learn.microsoft.com/en-us/agent-framework/workflows/visualization)
- **Python**：`viz = WorkflowViz(workflow)`，支持 `viz.to_mermaid()`、`viz.to_digraph()`、`viz.export(format="svg"/"png"/"pdf"/"dot")`、`viz.export(format="svg", filename="my_workflow.svg")`、`viz.save_svg(...)` / `save_png(...)` / `save_pdf(...)`；纯文本输出无额外依赖，图片导出需 `pip install graphviz>=0.20.0` 并安装 GraphViz 二进制 — [Visualization](https://learn.microsoft.com/en-us/agent-framework/workflows/visualization)
- 图形样式：start executor 绿色并标 "(Start)"，普通 executor 蓝色，fan-in 节点金色/椭圆；conditional edge 为虚线并带 "conditional" 标签；支持 top-down 布局与嵌套 workflow 的 subgraph clustering — [Visualization](https://learn.microsoft.com/en-us/agent-framework/workflows/visualization)

### 推论

- Workflow 的核心抽象是"消息在 typed graph 上按 superstep 批量流动"；理解 BSP 屏障是预测性能与并发行为的关键，尤其是 fan-out 场景。
- .NET 与 Python 在概念上高度对齐（Executor/Edge/Event/State/Checkpoint），但 API 形态差异明显：.NET 依赖 `[MessageHandler]` 源生成器与强类型 event 类，Python 依赖 `@handler` 注解与单一 `WorkflowEvent` + type discriminator。
- HITL 在底层就是 request/response + checkpoint 持久化；tool approval 只是 request payload 的特例，因此同一套事件循环可同时处理人工输入与工具审批。
- Python 的 functional API 适合"顺序 pipeline + 原生控制流"，graph API 适合"固定图、fan-out/fan-in、类型校验路由"；两者产生相同的可观察结果。

### 空白

- **DevUI**：本轮检索到的官方 Visualization 页面只描述 Mermaid/DOT/`WorkflowViz`，没有 DevUI 相关内容；无法确认 DevUI 与 workflow 的关系、安装方式或功能，故不写入结论。
- `Workflow Execution Modes`（advanced/execution-modes）页面未在本轮抓取，streaming/non-streaming 之外的模式细节（如 lockstep、off-thread、concurrent execution environment）只有零散信息（Magentic 页面出现 `ExecutionEnvironment.InProcess_Lockstep`、`InProcessExecution.OffThread` / `Concurrent` 默认逻辑）。
- Edges 页面很长，fan-out/multi-selection 的完整 API 细节在截断部分，未全部确认。
- Python switch-case 的完整代码在抓取结果中被截断，只确认了 `Case` / `Default` 的导入。

## 关键问题 2：Agent orchestration patterns（sequential、concurrent、group chat、handoff、magentic 及更新模式）

### 答案要点

截至 2026-12 的官方文档，MAF 提供五种内置多 agent orchestration：**Sequential、Concurrent、Handoff、Group Chat、Magentic**（没有检索到第六种"更新"模式）。Python 侧由 `agent_framework.orchestrations` 提供 `SequentialBuilder`、`ConcurrentBuilder`、`HandoffBuilder`、`GroupChatBuilder`、`MagenticBuilder`；.NET 侧由 `Microsoft.Agents.AI.Workflows` 的 `AgentWorkflowBuilder`（`BuildSequential` / `BuildConcurrent` / `CreateGroupChatBuilderWith` / `CreateHandoffBuilderWith`）与 `MagenticWorkflowBuilder` 提供。选择依据主要是"谁决定下一步"：固定顺序用 Sequential，独立并行用 Concurrent，中心协调的共享对话用 Group Chat，去中心化专家路由用 Handoff，开放式动态规划用 Magentic。

### 引用发现

#### 2.1 五种模式总表

- 官方定义：Sequential（agents execute one after another in a defined order）、Concurrent（agents execute in parallel）、Handoff（agents transfer control to each other based on context）、Group Chat（agents collaborate in a shared conversation）、Magentic（a manager agent dynamically coordinates specialized agents） — [Workflow orchestrations](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/)
- Orchestrations 支持通过 **tool approval** 与 **request info** 进行 human-in-the-loop 交互；agent 可使用 approval-required tools，在真正执行前暂停等待人工审核 — [Workflow orchestrations](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/)
- Python 包：`pip install agent-framework-orchestrations`；builder 提供 `output_from` / `intermediate_output_from` 输出选择：`output_from` 是 Workflow Output 的 allow-list，不是对所有 participant output 的路由规则，未被选中的 participant payload 默认隐藏，除非用 `intermediate_output_from` 显式选为 Intermediate Output；默认输出契约：Sequential 为最后一个 participant，Concurrent/GroupChat/Magentic 为 aggregator/orchestrator/manager，Handoff 为各 participants — [python/packages/orchestrations README](https://github.com/microsoft/agent-framework/blob/main/python/packages/orchestrations/README.md)

**.NET 与 Python API 对照（均来自官方 Learn 页面）：**

| Pattern | .NET (C#) | Python |
| --- | --- | --- |
| Sequential | `AgentWorkflowBuilder.BuildSequential(translationAgents)` | `SequentialBuilder(participants=[writer, reviewer]).build()` |
| Concurrent | `AgentWorkflowBuilder.BuildConcurrent(translationAgents)` | `ConcurrentBuilder(participants=[researcher, marketer, legal]).build()` |
| Group Chat | `AgentWorkflowBuilder.CreateGroupChatBuilderWith(agents => new RoundRobinGroupChatManager(agents){ MaximumIterationCount = 5 }).AddParticipants(writer, reviewer).Build()` | `GroupChatBuilder(participants=[...], selection_func=..., termination_condition=..., orchestrator_agent=...).build()` |
| Handoff | `AgentWorkflowBuilder.CreateHandoffBuilderWith(triageAgent).WithHandoffs(triageAgent, [mathTutor, historyTutor]).WithHandoffs([...], triageAgent).Build()` | `HandoffBuilder(participants=[...]).with_start_agent(triage_agent).add_handoff(...).build()` |
| Magentic | `new MagenticWorkflowBuilder(managerAgent).AddParticipants([researcherAgent, coderAgent])...Build()`（`Microsoft.Agents.AI.Workflows.Specialized.Magentic`） | `MagenticBuilder(participants=[...], manager_agent=manager_agent, max_round_count=10, ...).build()` |

来源：[Sequential](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/sequential)、[Concurrent](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/concurrent)、[Group Chat](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/group-chat)、[Handoff](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/handoff)、[Magentic](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/magentic)

#### 2.2 Sequential orchestration

- **做什么**：agents 排成 pipeline，每个 agent 依次处理任务并把输出传给下一个；适用于每一步建立在下一步之上，如 document review、data processing pipelines、multi-stage reasoning — [Sequential](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/sequential)
- **.NET**：`var workflow = AgentWorkflowBuilder.BuildSequential(translationAgents);`；运行 `InProcessExecution.RunStreamingAsync(workflow, messages)` + `run.TrySendMessageAsync(new TurnToken(emitEvents: true))`，用 `AgentResponseUpdateEvent` 观察进度、`WorkflowOutputEvent` 取最终 `List<ChatMessage>` — [Sequential](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/sequential)
- **Python**：`SequentialBuilder(participants=[writer, reviewer]).build()`；默认每个 agent 消费上一个 agent 的完整会话（输入 + 响应），可设 `chain_only_agent_responses=True` 只看上一条 agent response；`ensure_trailing_user_turn=True` 会在发给下一个 agent 的调用副本末尾追加合成的 `"please continue."` user message（不修改已存储会话），用于某些 chat-completions provider 在 assistant 结尾时返回空响应的情况；`intermediate_output_from=[...]` 把早期 participant 的输出标为 `"intermediate"`（默认只有最后一个 participant 是 terminal `output_from`） — [Sequential](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/sequential)
- Python sequential 可混入自定义 executor；若自定义 executor 是最后一个 participant（terminator），必须调用 `ctx.yield_output(AgentResponse(...))` 才能成为 workflow terminal output；紧随 agent 之后的 custom executor 收到的是 `AgentExecutorResponse`（agents 内部被 `AgentExecutor` 包装），可用 `agent_response.full_conversation` 访问完整会话 — [Sequential](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/sequential)
- **HITL**：.NET 中 tool approval 开箱即用，`ApprovalRequiredAIFunction` 包装敏感工具，workflow 自动暂停并发 `RequestInfoEvent`（含 `ToolApprovalRequestContent`）；Python 用 `@tool(approval_mode="always_require")`，并可 `.with_request_info(agents=["editor"])` 在指定 agent 响应后暂停等待外部反馈（agent 名称必须精确匹配，含大小写，否则构造时抛 `ValueError`） — [Sequential](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/sequential)
- **何时用**：多步流程且每步依赖前一步；需要迭代精炼（draft → review → improve）。若需要自由多轮用户交互，官方建议改用 Handoff 或自定义 `RequestPort` workflow，因为 Sequential 本身不会为自由文本输入暂停，也不能把控制权交回上一个 agent — [Sequential](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/sequential)

#### 2.3 Concurrent orchestration

- **做什么**：多个 agent 对同一任务并行、独立处理，结果被收集并聚合；适合 brainstorming、ensemble reasoning、voting systems 等需要多元视角的场景 — [Concurrent](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/concurrent)
- **.NET**：`var workflow = AgentWorkflowBuilder.BuildConcurrent(translationAgents);`；结果自动聚合进最终 `List<ChatMessage>`（官方示例输出包含 user 原始消息 + 每个 agent 的 assistant 消息） — [Concurrent](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/concurrent)
- **Python**：`ConcurrentBuilder(participants=[researcher, marketer, legal]).build()`；默认 aggregator 产生单个 `AgentResponse`，每个 participant 一条 assistant message（不含 user prompt）；`.with_aggregator(fn)` 可自定义聚合（同步或异步 callback 均可，workflow 会 await 返回值），官方示例用 summarizer agent 汇总各专家输出；`intermediate_output_from=[...]` 额外暴露各 participant 的 `"intermediate"` 事件；participants 可以是 Agent 或 Executor，也支持自定义 agent executor（`AgentExecutorRequest` → `AgentExecutorResponse`） — [Concurrent](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/concurrent)
- **何时用**：任务相互独立、希望降低延迟；需要不同方案/视角、投票或集成决策；不希望 agent 之间相互影响时。

#### 2.4 Group Chat orchestration

- **做什么**：多 agent 协作对话，由 orchestrator 决定下一个发言者与对话流程；内部是 **star topology**，orchestrator 在中心；可用 round-robin、prompt-based selection 或自定义逻辑；适合 iterative refinement、collaborative problem-solving、multi-perspective analysis、QA/review — [Group Chat](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/group-chat)
- **.NET**：`AgentWorkflowBuilder.CreateGroupChatBuilderWith(agents => new RoundRobinGroupChatManager(agents) { MaximumIterationCount = 5 }).AddParticipants(writer, reviewer).Build();`；自定义 manager 可继承 `RoundRobinGroupChatManager` 并 override `ShouldTerminateAsync(IReadOnlyList<ChatMessage> history, CancellationToken)`；`MaximumIterationCount` 控制最大 agent turn 数 — [Group Chat](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/group-chat)
- **Python**：`GroupChatBuilder(participants=[...], termination_condition=..., intermediate_output_from=[...], selection_func=round_robin_selector)`；`selection_func` 接收 `GroupChatState`（包含 `participants`、`current_round`、`conversation` 等）；也可传 `orchestrator_agent=...`（一个完整 Agent，可带 tools/context/observability）或自定义 `orchestrator`；官方提示：使用自定义 `BaseGroupChatOrchestrator` 高级实现时，必须设置所有属性（`participant_registry`、`max_rounds`、`termination_condition`），builder 上的 `max_rounds` / `termination_condition` 会被忽略 — [Group Chat](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/group-chat)
- **上下文同步**：agents 不共享同一个 `AgentSession` 实例（不同 agent 类型对 `AgentSession` 抽象的实现可能不同），orchestrator 在每轮前把共享对话历史同步进各 agent 的 session，并在每次 agent 发言后广播响应；Python 同步时保留 user text、inline data、URIs、hosted files、hosted vector stores，非 user 消息只保留 text，并在广播前过滤 function calls/results、approval payloads 等 tool-control 内容；若要在进入共享历史前脱敏，需在自定义 `GroupChatOrchestrator` 的 participant-response handler 中过滤（过滤 `workflow.run()` 返回的事件已经太晚） — [Group Chat](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/group-chat)
- **何时用**：需要多轮 review/refinement、协作解决问题、内容创作、多视角分析、自动 QA/approval。官方 alternatives：严格顺序 → Sequential；完全独立 → Concurrent；直接 agent-to-agent handoff → Handoff；复杂动态规划 → Magentic — [Group Chat](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/group-chat)

#### 2.5 Handoff orchestration

- **做什么**：agent 根据上下文或用户请求把控制权转交给更合适的 agent；内部是 **mesh topology**，agents 直接相连、没有 orchestrator；每个 agent 可基于预定义规则或消息内容决定何时 handoff；适合 customer support、expert systems、动态委派 — [Handoff](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/handoff)
- **限制**：Handoff orchestration 只支持 `Agent`，且 agents 必须支持 local tools execution；Go 支持 "coming soon"（本轮文档） — [Handoff](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/handoff)
- **.NET**：`AgentWorkflowBuilder.CreateHandoffBuilderWith(triageAgent).WithHandoffs(triageAgent, [mathTutor, historyTutor]).WithHandoffs([mathTutor, historyTutor], triageAgent).Build();`；`WithAutonomousMode()` 可开启自主模式（默认每个 agent 最多 50 个 autonomous turns，续写提示为 `"User did not respond. Continue assisting autonomously."`），可传 `turnLimit`、`continuationPrompt`、`agents` 子集；`WithTerminationCondition(conversation => ...)` 可与 autonomous mode 组合；tool approval 开箱即用（`ApprovalRequiredAIFunction` → `RequestInfoEvent` + `ToolApprovalRequestContent`，用 `SendResponseAsync` 响应） — [Handoff](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/handoff)
- **Python**：`HandoffBuilder(name=..., participants=[...], termination_condition=...).with_start_agent(triage_agent).add_handoff(triage_agent, [order_agent, return_agent]).enable_return_to_previous(False).build()`；默认所有 agent 可互相 handoff，`add_handoff()` 可限制路由；即使配置 rules，agents 仍在 mesh 中（为了同步上下文），rules 只决定"下一个可接管者"；`enable_return_to_previous(False)` 让 start agent 重新评估每条用户输入而不是回到上一个提问者；默认 `output_from` 为所有 participants，`intermediate_output_from=[...]` 可把指定 agent 静默降级为 `"intermediate"` — [Handoff](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/handoff)
- **交互性**：handoff 默认是 interactive 的。agent 每轮不一定 handoff；当它不 handoff 时，workflow 发出 `type="request_info"` 事件，payload 为 `HandoffAgentUserRequest`（包含该 agent 最近的消息）。Python 用 `HandoffAgentUserRequest.create_response(user_input)` 或 `.terminate()` 回应；`.with_autonomous_mode()`（Python 官方标注 experimental）可自动回复默认消息继续，支持 `agents` 子集、`prompts` 自定义提示、`turn_limits`（默认 50，设 0 表示响应后立即交还控制权） — [Handoff](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/handoff)
- **Handoff vs Agent-as-Tools**：Handoff 中控制权显式转移，接收 agent 完全拥有任务并拿到完整上下文，没有中心权威；Agent-as-Tools 中主 agent 始终负责，子 agent 只是工具，完成后控制权返回主 agent，主 agent 决定给子 agent 多少上下文 — [Handoff](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/handoff)
- **内部实现**：handoff 使用专用的 `HandoffAgentExecutor`（而非通用 Agent Executor），它注入 handoff tools、检测 handoff tool 调用并路由、在转发前过滤 handoff 相关的 function calls/tool results；tool 相关内容不会广播给其他 agent，只有 user/agent 消息同步；Python 的 handoff tool 名由目标 agent ID 派生，非字母数字/下划线/连字符替换为下划线，最长 64 字符，必须唯一且不与现有 tool 冲突 — [Handoff](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/handoff)
- **何时用**：多个 agent 且执行顺序未知/非确定；客服分流、升级、专家转接、fallback。

#### 2.6 Magentic orchestration

- **做什么**：基于 AutoGen 的 **Magentic-One** 模式；一个 Magentic manager 协调一组 specialized agents，根据上下文、任务进度与 agent 能力选择下一个行动者；manager 维护 shared context、跟踪进度、实时调整；适合解决方案路径未知、需要多轮推理/研究/计算的复杂开放式任务 — [Magentic](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/magentic)
- **架构**：与 Group Chat 相同，但 manager 非常强大、使用 planning 协调；若只需简单协调，官方建议用 Group Chat；官方还说明：Magentic-One 论文中 4 个高度专用 agent 针对特定任务设计，MAF 允许自定义 agents，但"it is untested how well the Magentic orchestration will perform outside of the original Magentic-One design" — [Magentic](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/magentic)
- **.NET**：`new MagenticWorkflowBuilder(managerAgent).AddParticipants([researcherAgent, coderAgent]).WithName(...).WithDescription(...).RequirePlanSignoff(false).WithMaxRounds(10).WithMaxStalls(3).WithMaxResets(2).Build();`；Magentic 类型为 experimental（示例含 `#pragma warning disable MAAIW001`）；命名空间 `Microsoft.Agents.AI.Workflows.Specialized.Magentic`；plan review 默认开启（`RequirePlanSignoff` 默认 `true`） — [Magentic](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/magentic)
- **Python**：`MagenticBuilder(participants=[...], intermediate_output_from=[...], manager_agent=manager_agent, max_round_count=10, max_stall_count=3, max_reset_count=2).build()`；`enable_plan_review=False` 为默认（需显式开启）；可定制 manager prompts，或 subclass `MagenticManagerBase`；`manager_agent` 会为每个 workflow 新建 `StandardMagenticManager` 但共享传入的 agent，`manager_agent_factory` / `manager_factory` 在每次 `build()` 时执行一次，`manager` 则跨 workflow 共享实例（官方警告：不要在并发/交错 workflow 间共享有状态的显式 `manager`，应使用 `manager_factory` 隔离状态） — [Magentic](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/magentic)
- **事件**：三个 orchestrator 里程碑——initial plan created、replanned（stall detection 或人工修改计划）、progress ledger updated（每轮一次，含 `IsRequestSatisfied`、`IsInLoop`、`IsProgressBeingMade`、`NextSpeaker`、`InstructionOrQuestion`）；Python 是单个 `MagenticOrchestratorEvent` + `event_type` 枚举（`PLAN_CREATED`、`REPLANNED`、`PROGRESS_LEDGER_UPDATED`），.NET 是三个派生类型 `MagenticPlanCreatedEvent`、`MagenticReplannedEvent`、`MagenticProgressLedgerUpdatedEvent`（均派生自 `MagenticOrchestratorEvent`） — [Magentic](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/magentic)
- **HITL plan review**：`MagenticPlanReviewRequest`（含 proposed plan、current progress ledger、`IsStalled` 标记）与 `MagenticPlanReviewResponse`；`approve()` 接受计划，`revise(feedback)` 请求 manager 重规划；Python 通过 `request_info` 事件处理，.NET 通过 `RequestInfoEvent` + checkpoint/`ResumeStreamingAsync` 处理（示例使用 `ExecutionEnvironment.InProcess_Lockstep.ToWorkflowExecutionEnvironment().WithCheckpointing(checkpointManager)` 与 `run.WatchStreamAsync(blockOnPendingRequest: false)`） — [Magentic](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/magentic)
- **执行流程**（官方 8 步）：Planning → Optional Plan Review → Agent Selection → Execution → Progress Assessment → Stall Detection（自动 replan 可选人工 review）→ Iteration → Final Synthesis；progress ledger 跟踪 request 是否满足、是否陷入循环、是否有进展，连续无进展会累加 stall counter，超过上限触发 reset + replan — [Magentic](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/magentic)
- **何时用**：复杂、开放式、路径不可预知、需要多轮研究/计算/迭代的任务；若只是简单协调，用 Group Chat；若顺序固定，用 Sequential。

#### 2.7 "更新" 的模式与版本差异

- 截至本轮抓取的官方 orchestrations 页面与 Python orchestrations README，内置模式仍是上述五种；没有检索到第六种更新的 orchestration pattern — [Workflow orchestrations](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/)；[python/packages/orchestrations README](https://github.com/microsoft/agent-framework/blob/main/python/packages/orchestrations/README.md)
- 这些模式源自 Semantic Kernel 的 agent orchestration（2025-05 devblog 宣布 Sequential/Concurrent/Group Chat/Handoff/Magentic）；Magentic 基于 AutoGen Magentic-One；Semantic Kernel 文档当时标注 Agent Orchestration "experimental stage"；MAF 现在有完整官方页面，但 .NET Magentic types 仍标 experimental（`MAAIW001`），Python handoff autonomous mode 也标 experimental — [Semantic Kernel multi-agent orchestration devblog](https://devblogs.microsoft.com/agent-framework/semantic-kernel-multi-agent-orchestration/)；[SK Agent Orchestration](https://learn.microsoft.com/en-us/semantic-kernel/frameworks/agent/agent-orchestration/)；[Magentic](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/magentic)；[Handoff](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/handoff)
- Go SDK 已文档化 Sequential/Concurrent/Group Chat 等（`agentworkflow.NewSequentialWorkflowBuilder`、`NewConcurrentWorkflowBuilder`、`NewGroupChatWorkflowBuilder`），Magentic 在 Go 中标注 "coming soon"；Handoff 在 Go 中也标注 "coming soon" — [Sequential](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/sequential)；[Concurrent](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/concurrent)；[Group Chat](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/group-chat)；[Magentic](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/magentic)；[Handoff](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/handoff)

### 推论

- 五种模式可看作"控制权归属"的光谱：Sequential（开发者固定顺序）→ Concurrent（无交互并行）→ Group Chat（中心 orchestrator 调度）→ Handoff（agent 间去中心化转交）→ Magentic（manager 规划 + 动态选择）。任务越开放，越靠右。
- Group Chat、Handoff、Magentic 的差别可概括为：Group Chat 由 manager 选择"谁发言"；Handoff 没有 manager，agent 按专长互相转交；Magentic 的 manager 为达成目标做 planning（task ledger + progress ledger）。
- .NET 与 Python 的能力大体对齐，但 Python 暴露更多 builder 级可调参数（`selection_func`、`orchestrator_agent`、`with_request_info`、`enable_plan_review` 等），.NET 更多通过子类/override（如自定义 `RoundRobinGroupChatManager`）扩展。
- 若需求只是"固定 pipeline"，Sequential orchestration 与手写 `WorkflowBuilder` 图等价；orchestration 只是预置模板。

### 空白

- 未找到各 orchestration 在 .NET 侧的完整参数表（例如 Concurrent 的自定义 aggregator 在 .NET 是否支持）；官方 .NET 页面只展示了基础用法。
- 未找到"template gallery"或 `dotnet new` 模板清单（见关键问题 6）。
- Go SDK 不在本任务重点范围，仅记录文档中出现的名称。

## 关键问题 3：Agent composition（agents as tools、nested agents/workflows、agent-as-server）

### 答案要点

MAF 提供多层组合：agent 可作为 workflow 的 participant/executor；workflow 可包装成 agent（`AsAIAgent()` / `as_agent()`）再被其他 agent 或 workflow 调用；sub-workflow 可嵌套进父 workflow；agent-as-tools 是"主 agent 保留控制权、子 agent 当工具"的模式，与 handoff 的"转移所有权"形成对比。Agent-as-server（通过 HTTP 服务暴露 agent）在本轮抓取的文档中只出现"A2A clients can invoke it over HTTP"的提法，没有专门页面，见 Gaps。

### 引用发现

- **Agents in workflows**：官方将 "Agents in workflows" 列为 composition 能力："Use agents as workflow participants and executors."；示例教程展示 agents 在 sequential pipeline 中相连并实时流式输出 — [Workflow capabilities](https://learn.microsoft.com/en-us/agent-framework/workflows/)；[Agents in Workflows](https://learn.microsoft.com/en-us/agent-framework/workflows/agents-in-workflows)
- **Agents as tools**：官方 journey 的 "Choosing the right pattern" 表：当"哪个子任务先做"由**模型**决定时用 Agents as tools（outer agent 动态路由）；由**开发者**决定时用 Workflows（图定义路径）。"Whether to involve another agent?" 同样：模型驱动委派 → agents as tools；图把 agents 连起来 → agents in workflows — [Workflows journey](https://learn.microsoft.com/en-us/agent-framework/journey/workflows)
- **Agent-as-tools vs Handoff**：agent-as-tools 中 primary agent 委派子任务，子 agent 完成后控制权回到 primary；primary 保留整体责任并管理上下文，可能只向 tool agents 提供相关信息；handoff 中接收 agent 完全接管任务并拥有完整上下文 — [Handoff](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/handoff)
- **Workflows as agents（.NET）**：`workflow.AsAIAgent(id: "content-pipeline", name: "Content Pipeline Agent", description: "...")`；参数：`id`、`name`、`description`、`executionEnvironment`（默认基于 workflow 配置为 `InProcessExecution.OffThread` 或 `InProcessExecution.Concurrent`）、`includeExceptionDetails`（默认 false）、`includeWorkflowOutputsInResponse`（默认 false）；workflow 的 start executor 必须能处理 `IEnumerable<ChatMessage>`（用 `AsAIAgent` 创建的 agent-based executor 自动满足）；session 可用 `CreateSessionAsync`、`SerializeSessionAsync` / `DeserializeSessionAsync` 持久化与恢复；HITL 请求以 `FunctionCallContent` 形式出现在 agent response 中 — [Workflows as Agents](https://learn.microsoft.com/en-us/agent-framework/workflows/as-agents)
- **Workflows as agents（Python）**：`workflow.as_agent(name="Content Pipeline Agent")`；`as_agent()` 参数只有 `name`；start executor 必须能处理 message 输入（Agent 或 agent-based executor 自动满足）；`WorkflowAgent` 运行 context-provider lifecycle hooks，provider 贡献的消息成为 workflow 输入，但 instructions/tools/chat middleware/function middleware 不会流入 workflow executors，wrapper `BaseAgent` 上的 middleware 也不执行；caller-facing response 只含 assistant messages，会过滤 system/user/tool messages 以及带内部 function-call/approval-response envelope 的 assistant messages；`AGENT_FORWARDED_EVENT_TYPES = {"output", "intermediate"}`，`"intermediate"` 映射为 `text_reasoning` 内容，`.text` 只返回 terminal `"output"`；`request_info` 转为 `WorkflowAgent.REQUEST_INFO_FUNCTION_NAME` 的 function call，可用 `WorkflowAgent.RequestInfoFunctionArgs.from_json(...)` 解析，并用 `Content.from_function_result(call_id=..., result=...)` + `workflow_agent.run(Message("tool", [function_result]))` 回复；若 `as_agent()` 未传 `context_providers`，框架默认加入 `InMemoryHistoryProvider()` 以支持多轮历史 — [Workflows as Agents](https://learn.microsoft.com/en-us/agent-framework/workflows/as-agents)
- **A2A / HTTP**：官方 journey 说明 workflow-as-agent 后，"Other agents can call it as a tool, A2A clients can invoke it over HTTP, and consumers don't need to know they're talking to a workflow at all." — [Workflows journey](https://learn.microsoft.com/en-us/agent-framework/journey/workflows)
- **Nested agents/workflows**：sub-workflow 是"workflow 作为父 workflow 的 executor"；.NET 用 `BindAsExecutor()` 或 `AsAIAgent()`，Python 用 `WorkflowExecutor`；可任意深度嵌套（示例三层：data pipeline → analysis pipeline → top-level orchestration）；workflow agent 也可再作为其他 workflow 的 participant，或作为另一个 agent 的 tool（"A workflow agent can be used as a tool by another agent"） — [Sub-Workflows](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/advanced/sub-workflows)；[Workflows as Agents](https://learn.microsoft.com/en-us/agent-framework/workflows/as-agents)
- **Python AgentExecutor 相关类型**：`AgentExecutor`、`AgentExecutorRequest`、`AgentExecutorResponse`；在 edges 示例中，start 为 `AgentExecutor` 时需传 `AgentExecutorRequest(messages=[Message(...)], should_respond=True)`；AgentExecutorResponse 含 `agent_response` 与 `full_conversation` — [Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges)；[Sequential](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/sequential)

### 推论

- "Agent" 与 "Workflow" 在 MAF 中是可互相包装的两种接口：workflow 可当 agent（对外统一 API、可被 A2A/HTTP 调用），agent 也可当 executor（进入图）。这使系统可以按"对外接口"和"内部结构"分别选择粒度。
- Agents-as-tools 与 Handoff 的选择本质是控制权与上下文所有权：需要主 agent 汇总/把关 → tools；需要专家完全接管对话 → handoff。
- `as_agent()` 的 middleware/tool 配置不会穿透 workflow 内部，这是一个容易踩坑的边界：策略必须配置在 workflow 内部的 agents/clients 上。

### 空白

- **Agent-as-server**：没有检索到专门页面或 API 名称。仅确认 workflow-as-agent 可被 A2A clients 通过 HTTP 调用（journey 页面的一句话），但 A2A server 的托管方式、端点配置、协议细节均未覆盖。
- Agents in workflows 页面只抓到了简介（顺序 pipeline + streaming），Agent Executor 的完整输入/输出契约（`advanced/agent-executor`、context modes）未抓取。
- Python `Agent` 构造有多种形态（`Agent(client=...)`、`chat_client.as_agent(...)`），官方不同页面写法不一致；本轮以页面原文为准，未做统一。

## 关键问题 4：如何在代码中构建 workflow（官方最简 C# 与 Python 示例）

### 答案要点

最小 workflow 由 `WorkflowBuilder(start_executor)` + `AddEdge/add_edge` + `Build()/build()` 组成；.NET 用 `WorkflowBuilder` 的 fluent API，Python 用 `WorkflowBuilder(start_executor=...)`。执行时 .NET 用 `InProcessExecution.RunStreamingAsync` / `RunAsync`，Python 用 `workflow.run(..., stream=True)` 或 `await workflow.run(...)`。executor 在 .NET 中通过 `[MessageHandler]`（需 `partial` 类 + source generator）声明，在 Python 中通过 `@handler`/`@executor` 声明。

### 引用发现

- **最小 C# 图构建**：

```csharp
using Microsoft.Agents.AI.Workflows;

var processor = new DataProcessor();
var validator = new Validator();
var formatter = new Formatter();

// Build workflow
WorkflowBuilder builder = new(processor); // Set starting executor
builder.AddEdge(processor, validator);
builder.AddEdge(validator, formatter);
var workflow = builder.Build();
```

  — [Builder & Execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)

- **最小 Python 图构建**：

```python
from agent_framework import WorkflowBuilder

processor = DataProcessor()
validator = Validator()
formatter = Formatter()

# Build workflow
builder = WorkflowBuilder(start_executor=processor)
builder.add_edge(processor, validator)
builder.add_edge(validator, formatter)
workflow = builder.build()
```

  — [Builder & Execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)

- **C# 运行（streaming 与非 streaming）**：

```csharp
using Microsoft.Agents.AI.Workflows;

// Streaming execution — get events as they happen
StreamingRun run = await InProcessExecution.RunStreamingAsync(workflow, inputMessage);
await foreach (WorkflowEvent evt in run.WatchStreamAsync())
{
    if (evt is ExecutorCompletedEvent executorComplete)
    {
        Console.WriteLine($"{executorComplete.ExecutorId}: {executorComplete.Data}");
    }

    if (evt is WorkflowOutputEvent outputEvt)
    {
        Console.WriteLine($"Workflow completed: {outputEvt.Data}");
    }
}

// Non-streaming execution — wait for completion
Run result = await InProcessExecution.RunAsync(workflow, inputMessage);
foreach (WorkflowEvent evt in result.NewEvents)
{
    if (evt is WorkflowOutputEvent outputEvt)
    {
        Console.WriteLine($"Final result: {outputEvt.Data}");
    }
}
```

  — [Builder & Execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)

- **Python 运行**：

```python
# Streaming execution — get events as they happen
async for event in workflow.run(input_message, stream=True):
    if event.type == "output":
        print(f"Workflow completed: {event.data}")

# Non-streaming execution — wait for completion
events = await workflow.run(input_message)
print(f"Final result: {events.get_outputs()}")
```

  — [Builder & Execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)

- **C# executor（需 `partial` + `[MessageHandler]`）**：

```csharp
internal sealed partial class UppercaseExecutor() : Executor("UppercaseExecutor")
{
    [MessageHandler]
    private ValueTask<string> HandleAsync(string message, IWorkflowContext context)
    {
        string result = message.ToUpperInvariant();
        return ValueTask.FromResult(result);
    }
}
```

  — [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors)

- **Python executor（`@handler` 或 `@executor`）**：

```python
class UpperCase(Executor):

    @handler
    async def to_upper_case(self, text: str, ctx: WorkflowContext[str]) -> None:
        await ctx.send_message(text.upper())
```

```python
@executor(id="upper_case_executor")
async def upper_case(text: str, ctx: WorkflowContext[str]) -> None:
    await ctx.send_message(text.upper())
```

  — [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors)

- **带 conditional/switch-case 的构建片段（.NET）**：

```csharp
WorkflowBuilder builder = new(spamDetectionExecutor);
builder.AddSwitch(spamDetectionExecutor, switchBuilder =>
    switchBuilder
    .AddCase(GetCondition(SpamDecision.NotSpam), emailAssistantExecutor)
    .AddCase(GetCondition(SpamDecision.Spam), handleSpamExecutor)
    .WithDefault(handleUncertainExecutor)
)
.AddEdge(emailAssistantExecutor, sendEmailExecutor)
.WithOutputFrom(handleSpamExecutor, sendEmailExecutor, handleUncertainExecutor);

var workflow = builder.Build();
```

  — [Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges)

- **依赖/包**：.NET 示例安装 `Microsoft.Agents.AI.Workflows`、`Microsoft.Agents.AI.Workflows.Generators`、`Microsoft.Agents.AI.Foundry`（均 `--prerelease`）；Python 示例要求 Python 3.11+，`pip install agent-framework-core`，orchestrations 需 `agent-framework-orchestrations`，Cosmos checkpoint 需 `agent-framework-azure-cosmos` — [Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges)；[python/packages/orchestrations README](https://github.com/microsoft/agent-framework/blob/main/python/packages/orchestrations/README.md)；[Checkpoints](https://learn.microsoft.com/en-us/agent-framework/workflows/checkpoints)

### 推论

- 官方最简示例中的 `DataProcessor`、`Validator`、`Formatter` 是占位类；真正可运行的 executor 需按 Executors 页实现 `Executor` 子类或函数式 executor。
- .NET 的 source generator 包必须直接引用，否则 `[MessageHandler]` 不会注册；这是 .NET 项目配置的常见坑。
- Python 与 .NET 的运行循环形态相似：streaming 模式消费事件迭代器，非 streaming 模式一次性拿到事件集合/输出。

### 空白

- 官方页面没有给出一个"从零可运行、完整包含 executor 定义 + builder + run"的单文件最小示例；本笔记由多个页面片段拼成。
- `TurnToken(emitEvents: true)` 只在 agent orchestration 示例中出现，普通 executor workflow 是否需要它、以及它的语义，未在已抓取页面完整说明。

## 关键问题 5：Guidance（single agent vs workflows vs orchestration patterns）

### 答案要点

官方建议先试更简单的模式：能用单个 agent 或普通函数解决，就不要上 workflow；只有当流程本身有必须保证的顺序/规则、或需要 checkpoint、HITL 等生产能力时才用 workflow。选择的核心问题是"谁决定下一步"：模型决定 → agent/agents-as-tools；开发者决定 → workflow 图。内置 orchestration patterns 则是常见多 agent 协作的预置模板。

### 引用发现

- "Before reaching for workflows, we recommend you first try simpler patterns to see if they meet your needs. They are easier to set up and debug. Workflows are most useful when you need guaranteed execution order that a single agent can't reliably provide on its own." — [Workflows journey](https://learn.microsoft.com/en-us/agent-framework/journey/workflows)
- "That's powerful for open-ended tasks where the right path depends on the conversation — but it's a liability when the process itself has rules."（指单 agent 的自主性） — [Workflows journey](https://learn.microsoft.com/en-us/agent-framework/journey/workflows)
- 适用 workflow 的示例：customer onboarding（收集信息、合规检查、开户、欢迎邮件，部分并行、部分人工审批）、analytics workflow（多源取数、合并、生成报告，中途失败可从 last checkpoint 恢复而非重来） — [Workflows journey](https://learn.microsoft.com/en-us/agent-framework/journey/workflows)
- "The intelligence spectrum"：最左端单个 agent + tools 处理一切，最灵活但最不可预测；最右端纯确定性 executor 的 workflow 等于传统 pipeline，完全可预测但没有 AI reasoning；多数真实应用在中间：workflow 定义结构，个别 executor 用 agent 提升需要 LLM 推理的步骤；每一步都可选择 agent executor、确定性 executor 或 HITL gate — [Workflows journey](https://learn.microsoft.com/en-us/agent-framework/journey/workflows)
- 选择表（官方）：哪个子任务先做 → 模型决定用 Agents as tools，开发者决定用 Workflows；是否涉及另一个 agent → 模型驱动用 Agents as tools，图连接用 Agents in workflows；何时问人 → 工具审批（reactive, per-tool）vs HITL（defined gates）；如何处理部分失败 → 工具实现里的 retry vs checkpoint 恢复 — [Workflows journey](https://learn.microsoft.com/en-us/agent-framework/journey/workflows)
- "In practice, most production systems combine both. A workflow defines the high-level process, and individual executors within that workflow use agents for the steps that benefit from LLM reasoning."；内置 orchestration patterns 是 "prebuilt workflow templates that you can use directly or customize" — [Workflows journey](https://learn.microsoft.com/en-us/agent-framework/journey/workflows)
- 官方 Overview："If you can write a function to handle the task, do that instead of using an AI agent."；其选择维度表把"单个 LLM 调用（可带 tools）"与"多个 agents 或函数必须协调"分开 — [Agent Framework overview](https://learn.microsoft.com/en-us/agent-framework/overview/)
- Orchestration 的选择：五种模式按协作形态区分；Group Chat 页面给出"何时改用其他模式"的反向指引（严格顺序 → Sequential，完全独立 → Concurrent，直接 handoff → Handoff，复杂动态规划 → Magentic） — [Group Chat](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/group-chat)

### 推论

- 决策树可归纳为：(1) 能写普通函数 → 不用 agent；(2) 单 agent + tools 够用 → 单 agent；(3) 需要固定顺序/显式 gate/checkpoint/可审计 → workflow（可把 agent 作为节点）；(4) 需要常见多 agent 协作形态 → 直接选 orchestration builder，必要时再 customize。
- "Intelligence spectrum" 表明 workflow 的价值不是替代 agent，而是把"结构"和"智能"分配到不同步骤；这也可用于解释为什么需要 HITL gate 和 deterministic executor。
- Orchestration patterns 适合模式明确、希望快速起步的场景；当拓扑或控制流需要精细定制时，退回 `WorkflowBuilder` 手写图更合适。

### 空白

- 没有找到 MAF 官方给出的"何时不用 orchestration patterns"的完整决策树；只有各页面零散建议。
- 没有找到性能/成本对比数据（例如同一任务下 single agent vs workflow 的延迟或 token 消耗）。

## 关键问题 6：官方 samples 与 template gallery

### 答案要点

官方 samples 集中在 GitHub `microsoft/agent-framework` 仓库的 `dotnet/samples/03-workflows/` 与 `python/samples/03-workflows/`，涵盖 conditional/switch-case edges、HITL、tool approval、visualization、orchestrations（sequential/concurrent/group chat/handoff/magentic）等。没有检索到官方 "template gallery" 页面或模板清单。

### 引用发现

- .NET samples（文档中直接链接的路径）：
  - `dotnet/samples/03-workflows/ConditionalEdges/01_EdgeCondition` — [Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges)
  - `dotnet/samples/03-workflows/ConditionalEdges/02_SwitchCase` — [Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges)
  - `dotnet/samples/03-workflows/HumanInTheLoop/HumanInTheLoopBasic` — [HITL](https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop)
  - `dotnet/samples/03-workflows/Agents/GroupChatToolApproval`（tool approval，也被 Sequential/Handoff 页面引用） — [HITL](https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop)；[Sequential](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/sequential)；[Handoff](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/handoff)
  - `dotnet/samples/03-workflows/Visualization` — [Visualization](https://learn.microsoft.com/en-us/agent-framework/workflows/visualization)
  - `dotnet/samples/03-workflows/Orchestration/Magentic` — [Magentic](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/magentic)
- Python samples（文档中直接链接的路径）：
  - `python/samples/03-workflows/control-flow/edge_condition.py` — [Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges)
  - `python/samples/03-workflows/human-in-the-loop/guessing_game_with_human_input.py` — [HITL](https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop)
  - `python/samples/03-workflows/human-in-the-loop/sequential_request_info.py` — [HITL](https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop)；[Sequential](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/sequential)
  - `python/samples/03-workflows/tool-approval/sequential_builder_tool_approval.py` — [HITL](https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop)；[Sequential](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/sequential)
  - `python/samples/03-workflows/orchestrations/sequential_chain_only_agent_responses.py`、`magentic_custom_prompts.py`、`group_chat_message_filtering.py` — [Sequential](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/sequential)；[Magentic](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/magentic)；[Group Chat](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/group-chat)
  - `python/samples/03-workflows/visualization/concurrent_with_visualization.py` — [Visualization](https://learn.microsoft.com/en-us/agent-framework/workflows/visualization)
  - `python/samples/03-workflows/orchestrations`（Magentic 完整示例目录） — [Magentic](https://learn.microsoft.com/en-us/agent-framework/workflows/orchestrations/magentic)
- 仓库根路径：https://github.com/microsoft/agent-framework ；Go 示例：https://github.com/microsoft/agent-framework-go （`examples/03-workflows`） — [Builder & Execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)
- 官方文档还引用了 interactive 教程：Microsoft Learn training module "Orchestrate a multi-agent solution using the Microsoft Agent Framework"（涵盖 concurrent/sequential/group chat/handoff/Magentic）与 "Introduction to AI Agent Orchestration Patterns" — [Training module](https://learn.microsoft.com/en-us/training/modules/orchestrate-semantic-kernel-multi-agent-solution/)；[Orchestration patterns training](https://learn.microsoft.com/en-us/training/modules/agent-orchestration-patterns/)
- 社区/微软博客的示例文章："Exploring Multi-Agent Workflows with Microsoft Agent Framework"（2026-08-05，Azure AI Foundry Blog / Tech Community），包含 ticket assessment（concurrent）、automated support ticket（sequential）、feature proposal review（group chat）、customer support routing（handoff）、autonomous blog drafting（magentic）等用例 — [Tech Community](https://techcommunity.microsoft.com/blog/azure-ai-foundry-blog/exploring-multi-agent-workflows-with-microsoft-agent-framework/4542512)

### 推论

- 官方 samples 目录结构按"workflow 基础能力 → agents → orchestration → visualization"组织，可作为学习路径：先 edge/HITL，再看 orchestration，最后 visualization。
- 文档中的 sample 链接是相对仓库路径，版本演进后路径可能变化；引用时最好同时给仓库根链接。

### 空白

- **Template gallery**：没有检索到 MAF 官方模板库或 `dotnet new` / `pip` 模板清单；可能存在于仓库其他位置（如 templates 目录）但本轮未确认。
- 没有找到 MAF hands-on lab / workshop 仓库的官方链接（只找到 Learn training modules 与博客示例）。
- DevUI 作为开发调试界面未在本轮来源中出现。
