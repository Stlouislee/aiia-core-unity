# AIIA 工程化、性能、兼容矩阵与生产 readiness（截至 2026-12-06）

## .NET tests + Unity Editor smoke 是否足够，Unity Test Runner license 失败应如何正确曝光？

### Takeaway

**不足以作为生产发布证据；当前总体判断是“工程化原型有良好回归基础，但尚不具备可重复、强制执行的发布验证闭环”。** `.NET` 测试覆盖了可移植契约，Editor smoke 覆盖了少量真实 Unity/HTTP 行为，但官方 Test Runner 没有成功运行，且 Unity CI 仅手动触发、没有 Player/IL2CPP/设备矩阵。License 失败应显示为 **`BLOCKED / INFRA_FAILURE / 0 tests executed`**，阻止合并或发布，绝不能计为通过、跳过或 neutral。

### Cited Findings

- 自动 CI 的 `.NET` 任务只在 `main` push/PR 和手动触发时运行于 `ubuntu-latest`，使用 `8.0.x`，依次 restore/build/test 两个项目；它没有 Unity、生成物、覆盖率、测试结果 artifact 或发布包验证步骤。[CI 配置](../../.github/workflows/syntax-check.yml)
- `Core.Tests` 编译的是实际 `Runtime/Core/**/*.cs`，不引用 Unity；`A2A.Tests` 只链接 A2A、少量 Agent/Core 文件，并未编译 `EmbeddedAgentRuntime`、Unity dispatcher、Editor discovery/code generator 或 vendored MAF 运行栈。因此 211 个测试即使全部通过，也不能外推到这些未装载组件。[Core.Tests.csproj](../../Tests~/Core.Tests/Core.Tests.csproj)、[A2A.Tests.csproj](../../Tests~/A2A.Tests/A2A.Tests.csproj)
- `A2A.Tests` 编译使用 `Microsoft.Extensions.AI.Abstractions 9.10.2`，而生产 vendored DLL 的只读文件元数据为 `10.5.0`；测试既没有验证同一编译引用，也没有验证生产 DLL 闭包。[测试引用](../../Tests~/A2A.Tests/A2A.Tests.csproj)、[生产 DLL](../../Runtime/Plugins/AgentFramework/Microsoft.Extensions.AI.Abstractions.dll)
- Unity package 测试放在 `Tests/Editor` 且 `.asmdef` 带 `UNITY_INCLUDE_TESTS`，消费者验证脚本也通过 `testables` 启用包测试，符合 Unity 对包测试和外部包 `testables` 的推荐布局。[测试 asmdef](../../Tests/Editor/LiveLink.Unity.Tests.asmdef)、[Validate-Unity.ps1](../../Scripts~/Validate-Unity.ps1)、[Unity：Add tests to your package](https://docs.unity3d.com/Manual/cus-tests.html)
- 唯一 Unity workflow 是 `workflow_dispatch`、self-hosted、默认 Unity `6000.2.14f1`，不会在 PR 上运行；没有 license preflight、Unity 版本 matrix、PlayMode、Player build 或设备任务。[unity-validation.yml](../../.github/workflows/unity-validation.yml)
- 验证文档记录的是 `.NET` 77+134=211 通过、Unity 6000.2.14 包导入/编译通过、2 个内置例子的代码生成与编译，以及 **11 个通过自定义 Editor 入口执行的行为 smoke**；这不是官方 Test Runner 的成功记录，也不能把该历史记录当成本次工作树被独立重跑。[validation.md](../../Documentation~/validation.md)
- 同一文档诚实记录官方 `-runTests` 返回 198、`No valid Unity Editor license found`，并在测试前中止且没有 XML；文档将其归为 license/environment block，而不是测试通过。[validation.md](../../Documentation~/validation.md)
- `Validate-Unity.ps1` 已在 `-runTests` 后检查“退出码非零 **或** XML 不存在”并抛错，这比只看 Unity exit code 更稳健；但默认项目目录可复用，脚本没有清理旧 XML、解析 NUnit 失败数或核对实际执行用例数。[Validate-Unity.ps1](../../Scripts~/Validate-Unity.ps1)
- Unity 官方定义 `-runTests`、`-testPlatform` 与 NUnit XML `-testResults`，并明确说明各 Unity 组件并没有统一的 exit code 语义，应结合错误和堆栈判断原因。[Unity Test Framework：Running tests from the command line](https://docs.unity3d.com/Packages/com.unity.test-framework@1.4/manual/reference-command-line.html)
- GitHub required status checks 接受 `successful`、`skipped` 或 `neutral` 为满足条件；因此把 license 失败映射为 skipped/neutral，再设为 required check，仍可能允许合并。[GitHub：About protected branches](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-protected-branches/about-protected-branches)
- 项目自身明确未验证桌面 Player、Android/Quest/iOS IL2CPP、WebGL、visionOS、多设备断线重连，以及实际 glTF 模型导入；Editor 编译并不是 Player smoke。[validation.md](../../Documentation~/validation.md)

### Inferences

- **P0：建立不可绕过的测试状态机。** 每个变更至少产生 `DOTNET_PASSED`、`UNITY_IMPORT_PASSED`、`UNITY_TEST_PASSED` 三类独立事实。`LICENSE_BLOCKED`、runner 不存在、Unity 启动失败、超时、0 tests、XML 缺失/陈旧都属于 red 的 `INFRA_FAILURE`；测试执行且 NUnit 有失败属于 `TEST_FAILURE`。日志和测试摘要可区分二者，但 required check 的合并/发布结论都必须失败。
- **P0：不要把 manual smoke 作为官方测试替代品。** 自定义 smoke 可保留为辅助诊断，但发布 gate 必须运行官方 EditMode/PlayMode。每个 run 使用新的临时项目/结果文件名，运行前删除旧结果，保持 artifact `if: always()`，解析 XML 的 `total/failed/skipped` 并断言期望 suite 被发现、`total > 0`、`failed == 0`；缺失必要日志或 XML 应为 error，而不是仅 artifact warning。当前脚本的“非零或无 XML 即失败”基础是正确的，没有理由放宽。[Validate-Unity.ps1](../../Scripts~/Validate-Unity.ps1)、[Unity 命令行文档](https://docs.unity3d.com/Packages/com.unity.test-framework@1.4/manual/reference-command-line.html)
- **P0：补齐验证层次，而不是只追求测试数量。** PR 必跑 portable tests、Unity 最低支持版本和当前支持版本的 import + EditMode/PlayMode；nightly 跑多 OS Editor、dependency combinations、codegen/reload 与稳定性 soak；发布候选必须在每个公开宣称的 Player/backend/device 组合上跑安装、启动、真实 loopback、tool invocation、shutdown/reload smoke。Orleans 官方也区分 mock 单测与实际多 silo `InProcessTestCluster`/`TestCluster`，并提醒 mock 难以覆盖调度和序列化，AIIA 同样不能只靠复制算法的测试证明网络/生命周期可靠。[Orleans：Unit testing](https://learn.microsoft.com/en-us/dotnet/orleans/implementation/testing)
- **P1：保留快速可移植套件，但修正“验证同一份代码”的语义。** JSON、capability address、scheduler-independent policy 等放在 `.NET`；Unity SynchronizationContext、serialization、asset import、managed stripping、generic instantiation、socket lifecycle 放在 Unity；MAF provider contract 使用与生产完全相同的 DLL，并通过可替换 chat client 做无云端费用的确定性测试，另设少量带凭据的 staging canary，避免真实 LLM 随机性进入 PR gate。[现有项目边界](../../Tests~/A2A.Tests/A2A.Tests.csproj)、[Microsoft 单测最佳实践](https://learn.microsoft.com/en-us/dotnet/core/testing/unit-testing-best-practices)
- **P1：把 build/restore 也纳入可重复性。** `8.0.x` 是 SDK 通道选择，不是 exact SDK pin；应以 `global.json` 固定 SDK，给测试应用提交 `packages.lock.json` 并在 CI `dotnet restore --locked-mode`。NuGet 官方说明 locked mode 会精确恢复 lock 文件或在依赖定义改变时失败。[当前 CI](../../.github/workflows/syntax-check.yml)、[NuGet：Locking dependencies](https://learn.microsoft.com/en-us/nuget/consume-packages/package-references-in-project-files#locking-dependencies)

### Gaps

- 未检查 GitHub 实际 branch protection/ruleset、历史 CI run 和 self-hosted runner/license 配置，故无法判断线上是否已有 YAML 之外的 gate；就仓库内证据而言，Unity workflow 不是 PR gate。[workflow 证据](../../.github/workflows/unity-validation.yml)
- 没有覆盖率、历史 flaky rate、最长运行时长、失败 XML 或许可证错误日志原始文件；211/11 只是仓库内验证报告的声明，本次按“只读工作树”要求没有重跑测试。[validation.md](../../Documentation~/validation.md)
- 本次没有找到 Unity 官方把退出码 198 普遍定义为 license failure 的资料；应把它视为本次环境日志中的具体观察，而不是跨版本硬编码的唯一识别规则。统一做法仍以非零、无 XML 和日志诊断为准。[Unity 命令行文档](https://docs.unity3d.com/Packages/com.unity.test-framework@1.4/manual/reference-command-line.html)

## AOT generated source、版本/staleness、assembly reload 与 global registration 能否扩展？

### Takeaway

方向正确：稳定排序、typed direct invoker、`[Preserve]` 和 registration snapshot 为 AOT 打下了基础；但**目前是“单生成器、单输出文件、单固定 key”的实现，不是可证明可扩展的模块化代码生成系统**。生成失败可继续 Build、hash/staleness 不完整、global registration 缺少 owner/reset，以及 JSON binder 仍有反射，使其不能宣称 IL2CPP production-ready。

### Cited Findings

- 生成器只接受 public static、可公开引用的方法，拒绝 open generic/ref/out 等不支持形态，并按 assembly full name、type、method、metadata token 排序；生成 typed `Task<object>` direct invoker，在 `BeforeSceneLoad` 注册，避免调用层的 `MethodInfo.Invoke`。这些是合理的 AOT 降反射设计。[LiveLinkToolCodeGenerator.cs](../../Editor/Tools/LiveLinkToolCodeGenerator.cs)、[LiveLinkGeneratedToolRuntime.cs](../../Runtime/Scripts/Tools/LiveLinkGeneratedToolRuntime.cs)
- 但整个生成器只有一个 `Assets/LiveLink/Generated/LiveLinkGeneratedTools.g.cs`、一个 `LiveLinkGeneratedTools` 类名和一个常量 `LiveLink.Tools.LiveLinkGeneratedTools` key；现有输出结构并没有 per-assembly class/key。[LiveLinkToolCodeGenerator.cs](../../Editor/Tools/LiveLinkToolCodeGenerator.cs)
- Registration API 虽注释称多个 generated source units 可共存，实现只是 process-global `Dictionary<string,List<...>>`，同一 key 覆盖，且无 unregister、generation owner、reload reset 或 snapshot version；`GetRegisteredTools` 按 dictionary value 顺序拼接，却未显式排序。[LiveLinkGeneratedToolRegistration.cs](../../Runtime/Scripts/Tools/LiveLinkGeneratedToolRegistration.cs)
- Runtime registry 在 IL2CPP 只使用 generated registration；如果没有 generated tools 仅输出 warning。Editor/non-IL2CPP 会用 cache/reflection 补齐 generated 未覆盖的方法。[LiveLinkToolRegistry.cs](../../Runtime/Scripts/Tools/LiveLinkToolRegistry.cs)
- Cache builder 和 code generator 各自对 `AppDomain.CurrentDomain.GetAssemblies()` 做 assembly/type/method/attribute 扫描，一次 rebuild 反射扫描两遍；build 前执行 rebuild，Editor `[InitializeOnLoad]` 在 cache stale 时延迟执行 rebuild。[LiveLinkToolCacheBuilder.cs](../../Editor/Tools/LiveLinkToolCacheBuilder.cs)、[LiveLinkToolCodeGenerator.cs](../../Editor/Tools/LiveLinkToolCodeGenerator.cs)
- Cache 的“assembly hash”实际主要是 DLL `LastWriteTimeUtc.Ticks`，无内容 SHA、generator ABI、package version、target backend、scripting defines 或 parameter schema version；当被记录 assembly 当前未加载时，`IsStale` 直接 `continue`，不会判 stale。[LiveLinkToolCacheAsset.cs](../../Runtime/Scripts/Tools/LiveLinkToolCacheAsset.cs)
- Generated source 本身只标注 generator 名称，没有对应 cache hash、generator schema/version、输入 assembly hashes 或 build target stamp；cache 有效也不会自动证明 `.g.cs` 存在且与新 generator ABI 相符。[生成文件头](../../Editor/Tools/LiveLinkToolCodeGenerator.cs)、[cache 检查](../../Runtime/Scripts/Tools/LiveLinkToolCacheAsset.cs)
- 代码生成异常被捕获并记录 Error 后保留 cache/reflection fallback，随后 rebuild 仍继续 `SaveAssets/Refresh` 并打印成功；`OnPreprocessBuild` 也没有检查生成数量、缺失工具或 stale generated source 并使 build 失败。对 generated-only IL2CPP 来说，这允许“构建成功但工具缺失”的晚期故障。[LiveLinkToolCacheBuilder.cs](../../Editor/Tools/LiveLinkToolCacheBuilder.cs)、[LiveLinkToolRegistry.cs](../../Runtime/Scripts/Tools/LiveLinkToolRegistry.cs)
- `WriteSource` 用 `File.WriteAllText` 直接覆盖并进行同步 import，有相同文本 short-circuit，但没有临时文件 + 原子替换、写入后 hash 验证或独立产出 manifest；源文件写入消费者 `Assets` 会导致 project mutation 和 assembly reload。[LiveLinkToolCodeGenerator.cs](../../Editor/Tools/LiveLinkToolCodeGenerator.cs)
- Typed call 并不等于全路径无反射：每个参数仍进入 `LiveLinkGeneratedToolRuntime.BindArgument<T>`，复杂 token 使用 `JToken.ToObject(nonNullableTarget)`，enum 使用 `Enum.Parse`；因此 POCO/嵌套集合/自定义 converter 的 AOT stripping 仍需单独验证。[LiveLinkGeneratedToolRuntime.cs](../../Runtime/Scripts/Tools/LiveLinkGeneratedToolRuntime.cs)
- `link.xml` 对 AIIA、MAF、MCP、OpenAI、System.Text.Json 等多个 assembly 使用 `preserve="all"`，但没有覆盖任意用户 DTO 的明确生成规则；同时 broad preserve 使构建体积和冷启动优化效果必须实测，不能只看“编译成功”。[link.xml](../../Runtime/link.xml)
- 现有验证只记录两个内置工具的 invoker 生成与编译，明确未执行 Android/Quest/iOS IL2CPP Player/device 测试。[validation.md](../../Documentation~/validation.md)

### Inferences

- **P0：将 codegen 变成明确、可失败的 build contract。** 输出 manifest 至少包含 `generatorAbiVersion`、package version、Unity version/build target/backend、API compatibility level、defines、输入 assembly identity+SHA-256、生成文件 SHA-256、发现并生成/跳过工具及结构化原因。目标为 IL2CPP 时，任何预期工具缺失、输入 assembly 缺失、partial `ReflectionTypeLoadException` 未处理、unsupported method 或 generator exception 都应在构建前失败；不能生成后仍打印整体 success。[当前 best-effort 行为](../../Editor/Tools/LiveLinkToolCacheBuilder.cs)
- **P0：一次 discovery、两类产物。** 让共享 scanner 产出不可变 metadata model，再由 cache serializer 和 C# emitter 分别消费，避免两次全量 AppDomain 扫描和 cache/emitter 规则漂移。Editor 自动扫描应基于 `CompilationPipeline` 的明确 player assemblies/asmdef references 和用户 allowlist，而不是只依赖 `System/Microsoft/Unity` 名称排除；cold import、编译完成和 build preflight 各执行一次有边界的校验。[当前双扫描](../../Editor/Tools/LiveLinkToolCacheBuilder.cs)、[Unity 2020.3 asmdef/CompilationPipeline 说明](https://docs.unity3d.com/2020.3/Documentation/Manual/ScriptCompilationAssemblyDefinitionFiles.html)
- **P1：模块化 registration 设计。** 以 asmdef GUID + generator ABI 作为稳定 registration key，以 `<key>` 派生唯一 class/file 名；descriptor 用 assembly/type/完整方法签名作为 method identity，工具名冲突按 ordinal-ignore-case 在 build 时失败。Registry 读取按 key 排序的 immutable snapshot，而不是依赖 dictionary 遍历顺序。每个 runtime generation 持有 registration lease 或在 `SubsystemRegistration` 重置测试/播放状态，覆盖 domain reload 开、关两种路径，避免禁止 domain reload 后残留已删除工具。[当前固定 key/global dictionary](../../Editor/Tools/LiveLinkToolCodeGenerator.cs)、[LiveLinkGeneratedToolRegistration.cs](../../Runtime/Scripts/Tools/LiveLinkGeneratedToolRegistration.cs)
- **P1：可靠的落盘/reload 流程。** 先完整生成所有 source+manifest 到临时目录，比较内容与 input fingerprint，无变化则不 import；有变化时同目录临时文件写入、flush/hash、原子替换，再统一 `AssetDatabase.Refresh`。随后必须等待编译成功并执行 generated-vs-reflection differential tests，不能把 `File.WriteAllText + synchronous import` 自身当验证。[当前写入流程](../../Editor/Tools/LiveLinkToolCodeGenerator.cs)
- **建议的确定性 codegen 测试集**：
  1. 同一输入重复两次、不同 assembly 加载顺序、不同编译顺序产生 byte-identical source 与 manifest；第二次无文件mtime/import变化。[当前排序与 short-circuit 可支撑这一目标](../../Editor/Tools/LiveLinkToolCodeGenerator.cs)
  2. tool 新增、删除、改名、改参数/default/schema、跨 assembly 移动、generator 升级、defines/backend 变化都使 fingerprint 失效；删除 artifact、截断 artifact、任意篡改均 fail closed。[当前 timestamp 检查不足以覆盖这些语义](../../Runtime/Scripts/Tools/LiveLinkToolCacheAsset.cs)
  3. 两个 asmdef 同名工具、大小写变体、继承/重载、generic、private/internal、ref/out、 unsupported default value 都有稳定的 diagnostics 和位置，结果不依赖 AppDomain 顺序。[生成器限制与排序](../../Editor/Tools/LiveLinkToolCodeGenerator.cs)
  4. 连续 assembly reload、Editor 重启、Play Mode domain reload enabled/disabled、scene reload、shutdown/reinitialize 后 registration 数量精确、无 ghost tool、无 duplicate bootstrap；两个生成器版本并存时必须拒绝未知 ABI，而不是静默混用。[global registration 现状](../../Runtime/Scripts/Tools/LiveLinkGeneratedToolRegistration.cs)
  5. generated typed path 与 reflection path 对同步、Task/ValueTask、exception/cancellation、main-thread affinity 的 schema/result/error 做 differential；对 enum、nullable、POCO、nested list/dictionary、custom converter 做 IL2CPP highest stripping 实机执行。[binder 现状](../../Runtime/Scripts/Tools/LiveLinkGeneratedToolRuntime.cs)
- **性能验证不是微优化附带项。** 建立含 10/100/500 个 assemblies、10/1k/10k 个 types、0/100/1k 个 tools 的合成 fixture，记录 cold import、no-op reload、changed reload、build preflight 的 wall time、GC alloc、generated bytes、binary size 和 runtime registry cold-start。`.NET` 逻辑 microbenchmark 与 Player 性能必须分开；Unity 官方 Performance Testing package 可在 Editor 和 built players 采集 profiler markers/custom metrics 并保存配置元数据。[Unity Performance Testing package](https://docs.unity3d.com/Packages/com.unity.test-framework.performance@3.1/manual/index.html)

### Gaps

- 工作树没有上述合成 fixture、generated golden files、input manifest、generator ABI compatibility tests 或 codegen 性能数据；仅凭当前实现无法给出可接受的大型项目扫描时延或内存上限。[Editor/Tools 代码](../../Editor/Tools/LiveLinkToolCacheBuilder.cs)
- 尚不知道 vendored Newtonsoft 在每种消费 DTO 上实际保留了哪些构造函数/字段/属性，也没有各 stripping level 的 binary-size 对比；因此“direct invoker 无调用反射”成立，但“任意支持参数都 AOT-safe”尚无证据。[binder](../../Runtime/Scripts/Tools/LiveLinkGeneratedToolRuntime.cs)、[link.xml](../../Runtime/link.xml)
- 未实际观察 domain reload 开启/关闭的 static 行为或生成文件竞争；相关风险是由 process-global mutable registration 和无 owner/reset 的实现推导，必须通过专门 Editor/PlayMode 测试证实并固定预期语义。[registration 实现](../../Runtime/Scripts/Tools/LiveLinkGeneratedToolRegistration.cs)

## 应有哪些 deterministic latency、load、queue、backpressure、multi-session tests？

### Takeaway

应把测试分成两层：**逻辑时间下完全可重复的行为/故障测试**，以及**固定硬件上的统计性能/ soak 测试**。当前已有 timeout/cancel/queue-capacity 基础，但还需要证明 in-flight 限制、frame budget、会话公平性、重连/重试真实生产循环，以及 shutdown/reinitialize 的竞态；不能依赖几秒 wall-clock sleep 或照抄生产算法的 helper 代替。

### Cited Findings

- `MainThreadDispatcher` 的 `MaxPendingOperations` 只限制尚未 dequeue 的 `_pendingCount`；`Update` dequeue 后就减计数，async operation 被放进 `RunningWork`，没有 `MaxRunningOperations`。因此 pending queue 有界不代表总 in-flight work 有界。[MainThreadDispatcher.cs](../../Runtime/Scripts/MainThreadDispatcher.cs)
- 每帧最多启动 100 个 operation；time budget 是在 `work.Execute()` 后检查，而且明确允许至少一个 operation。它限制本帧同步启动成本，不是 long synchronous operation 的抢占式 deadline，也不限制已启动 async work 数量。[MainThreadDispatcher.cs](../../Runtime/Scripts/MainThreadDispatcher.cs)
- 当前 Editor dispatcher 测试只有 cancel-before-frame、destroy running awaitable、queue capacity=1 三个用例，没有 frame budget、并发 producer、running work 上限、顺序/公平性、积压排空时间或 allocation 测试。[MainThreadDispatcherTests.cs](../../Tests/Editor/MainThreadDispatcherTests.cs)
- Agent session dictionary 没有容量/eviction 上限，每个 session 有独立 `SemaphoreSlim(1,1)`；同 session 串行，不同 session 可并行，waiters 本身没有独立 queue cap。[EmbeddedAgentRuntime.cs](../../Runtime/Agent/EmbeddedAgentRuntime.cs)
- Session reset 会在 30 秒等待后报 `TimeoutException`；shutdown 使 generation/lifetime 失效并等待每 session drain，再 dispose locks/connections，这些是应重点做竞态测试的正确设计 seam。[EmbeddedAgentRuntime.cs](../../Runtime/Agent/EmbeddedAgentRuntime.cs)
- `StartTurn` 是另一个单全局 streaming facade，忙碌时直接忽略新 turn；`_lastResponse`、`_lastAgentResponse` 和不带 session id 的 `OnResponseReceived` 是跨 session 共享状态。Neutral `AgentEvent`/`AgentResult` 才携带 SessionId。[EmbeddedAgentRuntime.cs](../../Runtime/Agent/EmbeddedAgentRuntime.cs)、[AgentContracts.cs](../../Runtime/Core/Agent/AgentContracts.cs)
- 初始化 retry 使用无 linked shutdown token 的 `Task.Delay(1s/2s)`；MCP heartbeat 每 30 秒执行，重连 1s/2s/4s，没有统一 per-target circuit breaker 或 retry budget。[EmbeddedAgentRuntime.cs](../../Runtime/Agent/EmbeddedAgentRuntime.cs)
- `ResilienceTests` 文件自己声明因 MonoBehaviour 重依赖而测试“extractable logic patterns”，其 `RetryAsync` 和 `SimulateHeartbeatAsync` 是测试 helper 中复制的算法，且 backoff timing 用 `DateTime.UtcNow` 加宽阈值；它不能直接证明运行时 heartbeat lock、dispose、事件或 cancellation 正确。[ResilienceTests.cs](../../Tests~/A2A.Tests/ResilienceTests.cs)
- `CapabilityRuntime` 的真实 timeout 测试已经覆盖 provider 忽略 cancellation 时不等待 provider 完成，但使用真实 `Task.Delay(10s)` 和 `Stopwatch` 做 promptness 断言，尚不是完全虚拟时间的边界竞态测试。[CapabilityRuntimeTests.cs](../../Tests~/Core.Tests/CapabilityRuntimeTests.cs)、[CapabilityRuntime.cs](../../Runtime/Core/Capabilities/CapabilityRuntime.cs)
- `RemoteCapabilityProvider.RefreshAsync` 在 await 返回后直接替换 `_capabilities`，没有 refresh sequence/lease；两次并发 refresh 的完成顺序就是 cache 顺序，较慢旧响应可能后写。[RemoteCapabilityProvider.cs](../../Runtime/Core/Connectivity/RemoteCapabilityProvider.cs)
- `TimeProvider` 为 .NET Standard 2.0 提供 Bcl 包，`FakeTimeProvider` 支持手动推进时间，并可用于 `Task.Delay/CancellationTokenSource/WaitAsync`；AIIA 可注入时间抽象，而不是依赖真实 sleep。[Microsoft：TimeProvider overview](https://learn.microsoft.com/en-us/dotnet/standard/datetime/timeprovider-overview)
- Dapr 将 timeout、retry、circuit breaker 组合成按 target 生效的 resiliency policy；Orleans 提供多 silo in-process cluster，并支持动态 stop/start silo 做更接近生产的生命周期测试。这些是可借鉴的可靠性分层，不要求 AIIA 引入 Dapr/Orleans。[Dapr：Resiliency overview](https://docs.dapr.io/operations/resiliency/resiliency-overview/)、[Orleans：Unit testing](https://learn.microsoft.com/en-us/dotnet/orleans/implementation/testing)

### Inferences

- **先让时间、调度与 I/O 可注入。** 为 retry、timeout、heartbeat 和 deadline 引入统一 clock/timer；为 transport 引入手动完成的 fake connection；为 Unity 引入显式 `StepFrame(frameTime)` 测试驱动。测试以 `TaskCompletionSource` 决定“请求开始/完成/断线/取消”的精确先后，并虚拟推进到 deadline 前 1 tick、恰好 deadline、后 1 tick。`FakeTimeProvider` 可作为 .NET 参考实现，Unity 帧测试仍需 Unity SynchronizationContext 与实际 Player smoke 兜底。[TimeProvider 文档](https://learn.microsoft.com/en-us/dotnet/standard/datetime/timeprovider-overview)
- **Deadline/cancellation 组合矩阵。** 每个 local capability、remote capability、agent turn 和 session creation 均覆盖：开始前取消、queued 时取消、刚开始时取消、await 中取消、结果完成同 tick 取消、provider 忽略 token、timeout 后 late success/fault；断言错误类型、事件恰好一次、无 late write、`Task` fault 被观察、资源和 timer 被释放、shutdown 后无工作泄漏。当前真实 Stopwatch 测试应保留少量 smoke，但主契约应由虚拟时间驱动。[CapabilityRuntime 现状](../../Runtime/Core/Capabilities/CapabilityRuntime.cs)
- **Queue/backpressure 的确定性 load schedule。** 用固定 trace `{arrivalTick, sessionId, workKind, completionGate}` 代替随机压测：
  - N 个 producer 同时争抢 capacity=C，恰好 C 个进入 pending、其余得到同一种显式 `QueueFull/Busy` 结果，pending 不变负、不丢 waiter、不接受 shutdown 后的 work。[当前 TryQueue 语义](../../Runtime/Scripts/MainThreadDispatcher.cs)
  - 一个同步 operation 超过 frame budget 仍完成一次 progress，但下一 work 不启动；`MaxOperationsPerFrame` 与时间 budget 的先后条件完全固定。[当前 Update 语义](../../Runtime/Scripts/MainThreadDispatcher.cs)
  - 启动 C 个永不完成的 async works 后继续提交，明确当前设计 pending 可降至 0 而 RunningWork 继续增长。生产版另加独立 `MaxInFlight`、`MaxWaitingPerSession` 和 per-session/global fairness，测试 noisy neighbor 不能饿死其他 session，overload rejection 不能表现为无界 Task 等待。[当前 RunningWork 与 session wait 语义](../../Runtime/Scripts/MainThreadDispatcher.cs)、[EmbeddedAgentRuntime.cs](../../Runtime/Agent/EmbeddedAgentRuntime.cs)
  - ClearQueue、OnDestroy、consumer cancel、producer cancel 与 Update 同时发生；每个 waiter 终态恰好一次，queue/running/timer/event 计数归零。[当前 destroy 测试](../../Tests/Editor/MainThreadDispatcherTests.cs)
- **Multi-session 必测契约。** 同 session 多请求严格不重叠并按既定顺序完成；不同 session 可真正并发且 history/tool result/event 不串线；`session/A/a/A ` 的 trim/case 语义锁定；长 session 数量达到上限时明确 LRU/显式拒绝策略；一个 session timeout/cancel/reset 不影响另一个；A2A 缺失 context 每次生成独立 namespace，同 context 重连不会误开新 history。[当前 session 与 A2A namespace 逻辑](../../Runtime/Agent/EmbeddedAgentRuntime.cs)
- **Lifecycle 竞态。** 在 run lock acquired/waiting、stream first/middle/last delta、file history flush、MCP reconnecting、A2A callback、session create 等每个 suspension point 注入 Reset/Shutdown/Reinitialize/Destroy；验证 generation-old success/failure 不能覆盖新 runtime 的 LastResponse/status、旧 session lock 不会释放新 lock、所有 connection/enumerator 被 dispose。[shutdown generation 设计](../../Runtime/Agent/EmbeddedAgentRuntime.cs)
- **Remote discovery 与重连。** 两个 refresh 以逆序完成，必须仅 newest generation 可提交 cache；refresh failure/返回 null 时须明确保留 last-known-good 还是清空，不能由异常路径偶然决定。disconnect→timeout→reconnect、auth expires→401、DNS/socket refusal、429/5xx、partial SSE、retry shutdown 均直接驱动生产 loop，断言 attempt schedule、jitter bounds、总 deadline、retry budget、old/new client 只 dispose 一次、OnLost/OnRestored 恰好一次。[RemoteCapabilityProvider.cs](../../Runtime/Core/Connectivity/RemoteCapabilityProvider.cs)、[真实 heartbeat](../../Runtime/Agent/EmbeddedAgentRuntime.cs)
- **可靠性策略要按操作语义区分。** 参考 Dapr 把 timeout/retry/circuit breaker 按 target 组合，但 agent/tool mutation 不能因超时盲目重放；应要求 idempotency key 或仅对 discover/read/connect 等可重试操作自动 retry，并设置最大总耗时与并发 retry budget。对这些策略的测试必须调用生产 resiliency component，而不是复制 `RetryAsync`。[Dapr resiliency](https://docs.dapr.io/operations/resiliency/resiliency-overview/)、[测试 helper 的局限](../../Tests~/A2A.Tests/ResilienceTests.cs)
- **性能层保持统计和硬件语境。** 在固定 Unity/player/backend/hardware 上记录 p50/p95/p99 end-to-end latency、queue wait、time-to-first-delta、throughput、accepted/rejected、pending/running/session 数、frame time、GC alloc、socket/task 数和 reconnect storm 恢复时间；执行 burst、稳定负载、noisy-neighbor、slow consumer、long soak 和 reconnect storm。性能 gate 用基线分布/版本回归而非一次 wall-clock 阈值；Unity Performance Testing package 可保存测量和配置元数据。[Unity Performance Testing package](https://docs.unity3d.com/Packages/com.unity.test-framework.performance@3.1/manual/index.html)

### Gaps

- 仓库没有找到正式 SLO：目标设备、帧率、允许主线程 ms、期望 RPS/session 数、stream first-token budget、恢复时间和最大 memory/binary size 均未定义，因此不能负责任地给出“50ms/1k sessions”等数值门槛。[validation.md](../../Documentation~/validation.md)
- 真实多设备断线/重连、distributed orchestration 选型仍是未验证项；Orleans 式多节点 harness 只能作为行为类比，不代表现有 AIIA 已有集群实现。[validation.md](../../Documentation~/validation.md)、[Orleans testing](https://learn.microsoft.com/en-us/dotnet/orleans/implementation/testing)
- 多 session 共享持久化 history 的并发文件 I/O、崩溃恢复和磁盘满/损坏行为未在本次范围中形成已执行测试证据；需要补充 fault-injection 与跨进程互斥测试。[EmbeddedAgentRuntime.cs](../../Runtime/Agent/EmbeddedAgentRuntime.cs)

## Unity 2020.3 declared compatibility 与 modern MAF vendored DLL 是否可信？

### Takeaway

**不可信，且应作为发布 P0 阻断。** 不是因为“用了新版本 DLL 就一定不兼容”——MAF 1.3.0 官方确有 .NET Standard 2.0 target——而是当前源码使用 Unity 2020.3 官方不支持的 asynchronous streams，同时 vendored DLL 低于 MAF 官方 nuspec 所列多个最低依赖版本，并且唯一记录的成功导入是 Unity 6000.2.14，不是 2020.3 或任何 IL2CPP Player。

### Cited Findings

- `package.json` 声明版本 `1.4.0`、最低 Unity `2020.3.0f1`，UPM dependencies 只有 Newtonsoft.Json 3.0.2 和 Physics module；package manifest 不会描述 `Runtime/Plugins/AgentFramework` 中 vendored NuGet DLL 的依赖闭包。[package.json](../../package.json)、[AgentFramework 目录](../../Runtime/Plugins/AgentFramework/)
- Unity 2020.3 官方 C# 文档列出 C# 8.0，但明确把 **Asynchronous streams** 和 **Asynchronous disposable** 列为 unsupported features。[Unity 2020.3：C# compiler](https://docs.unity3d.com/2020.3/Documentation/Manual/CSharpCompiler.html)
- 当前 Core public API `IAgentRuntime.RunStreamingAsync` 返回 `IAsyncEnumerable<AgentEvent>`，`EmbeddedAgentRuntime` 则大量使用 `IAsyncEnumerable`、`IAsyncEnumerator`、`DisposeAsync`、`await foreach`。这直接越过上述声明最低版本的官方支持边界。[AgentContracts.cs](../../Runtime/Core/Agent/AgentContracts.cs)、[EmbeddedAgentRuntime.cs](../../Runtime/Agent/EmbeddedAgentRuntime.cs)
- NuGet 官方 MAF 1.3.0 页面显示 Microsoft.Agents.AI 同时提供 .NET 8.0、.NET Standard 2.0、.NET Framework 4.7.2 targets；这说明“现代 MAF 库”并非天然不可能进入 Unity，但 .NET Standard 声明并不替代 Unity compiler/runtime/IL2CPP 的兼容验证。[NuGet：Microsoft.Agents.AI 1.3.0](https://www.nuget.org/packages/Microsoft.Agents.AI/1.3.0)
- 对本地 DLL 用 `AssemblyName.GetAssemblyName` 与 `FileVersionInfo` 只读检查，vendored MAF 是 1.3.0；Microsoft.Extensions.AI/Abstractions 是 10.5.0，Bcl.AsyncInterfaces/Bcl.Memory 是 10.0.3，System.Text.Json/System.Threading.Channels/System.Diagnostics.DiagnosticSource 是 10.0.3。[MAF DLL](../../Runtime/Plugins/AgentFramework/Microsoft.Agents.AI.dll)、[Bcl.AsyncInterfaces DLL](../../Runtime/Plugins/AgentFramework/Microsoft.Bcl.AsyncInterfaces.dll)、[Bcl.Memory DLL](../../Runtime/Plugins/AgentFramework/Microsoft.Bcl.Memory.dll)、[System.Text.Json DLL](../../Runtime/Plugins/AgentFramework/System.Text.Json.dll)
- 同一 NuGet 官方 MAF 1.3.0 的 .NET Standard 2.0 dependency group 要求 Bcl.AsyncInterfaces ≥10.0.6、Bcl.Memory ≥10.0.5、DependencyInjection/Logging.Abstractions ≥10.0.6、System.Text.Json/Channels/DiagnosticSource ≥10.0.6、VectorData.Abstractions ≥9.7.0。工作树对应多个 10.0.3 文件及 VectorData 旧文件与这个最低闭包不一致，不能用 MAF assembly version 仍为 1.3.0 来掩盖。[NuGet MAF dependencies](https://www.nuget.org/packages/Microsoft.Agents.AI/1.3.0#dependencies-body-tab)、[vendor DLL 目录](../../Runtime/Plugins/AgentFramework/)
- 插件 `.meta` 普遍 `Any: enabled: 1`，例如 MAF 和 System.Text.Json 对 Any Platform/Editor 开启、仅显式关闭 Windows Store Apps；这不是按 Unity version、scripting backend 或 device 条件筛选的依赖交付。[MAF dll.meta](../../Runtime/Plugins/AgentFramework/Microsoft.Agents.AI.dll.meta)、[System.Text.Json dll.meta](../../Runtime/Plugins/AgentFramework/System.Text.Json.dll.meta)
- 真实验证记录仅称 Unity `6000.2.14f1` package import 与编译通过；Unity 2020.3、Mono/IL2CPP Player、Android/Quest/iOS 均未验证。[validation.md](../../Documentation~/validation.md)
- glTF adapter 的 `versionDefines` expression 是 `6.1.0`。Unity 官方定义单个无括号版本是 **`x >= 6.1.0`**，而不是精确等于；因此当前写法会对未验证的未来 7.x/8.x 自动开启 `LIVELINK_GLTFAST`。[LiveLink.Gltf.asmdef](../../Runtime/Gltf/LiveLink.Gltf.asmdef)、[Unity 2020.3：Version Define expressions](https://docs.unity3d.com/2020.3/Documentation/Manual/ScriptCompilationAssemblyDefinitionFiles.html#version-define-expressions)
- UPM manifest 的 `unity` 只是作者声明的最低版本；`dependencies` 是 package 名到具体版本，UPM 本身在该 map 中不支持 range syntax。错误的 `unity` 声明不是 Package Manager 给出的实测认证。[Unity：Package manifest reference](https://docs.unity3d.com/Manual/upm-manifestPkg.html)
- 本地公开 Machine-wide `link.xml` 对多个大型第三方 assembly `preserve="all"`，所以 managed-code stripping 的体积收益和复杂 DTO 保留情况需要另行量化，不能把 link.xml 存在视为 AOT correctness/performance 证明。[link.xml](../../Runtime/link.xml)

### Inferences

- **P0：立即纠正支持声明，二选一。** 要么撤回/隔离 asynchronous-stream API，在 2020.3 支持范围内提供可编译替代并实际跑完整矩阵；要么把 `unity` 提升到“实际通过验证的最老 Unity 版本”，并发布迁移说明。不能凭 Unity 6000.2 编译成功推断 2020.3，也不应在未测试前猜一个 2021.3/2022.3 数字。[Unity 2020.3 支持边界](https://docs.unity3d.com/2020.3/Documentation/Manual/CSharpCompiler.html)、[当前源码](../../Runtime/Core/Agent/AgentContracts.cs)
- **P0：重建可复现 vendor pipeline，而不是手工挑 DLL。** 在受控 NuGet restore 中选择 MAF 1.3.0 的 netstandard2.0 asset（若该 TFM 通过 Unity 验证），生成完整 dependency graph、lock file、原 nupkg/每 DLL SHA-256、TFM、来源 URL、license/notice 和 SBOM；CI 比较 vendored bytes 与 lock 并检查官方 minimum dependency closure，版本不一致立即失败。Microsoft/NuGet 建议识别直接与传递依赖、跟踪 license/vulnerability，并使用 lock 文件内容 hash 保持可重复性。[NuGet security best practices](https://learn.microsoft.com/en-us/nuget/concepts/security-best-practices)、[NuGet locking](https://learn.microsoft.com/en-us/nuget/consume-packages/package-references-in-project-files#locking-dependencies)
- **P0：测试必须引用生产同版二进制。** 新增单独 `RuntimeCompatibility.Tests`，从实际 vendor manifest 引用 MAF/MEAI/MCP/OpenAI 同一版本，至少装载并执行 agent creation、streaming、tool wrapper、MCP dispose、serialization；不能继续仅以 MEAI.Abstractions 9.10.2 测 10.5.0 生产适配层。[A2A.Tests.csproj](../../Tests~/A2A.Tests/A2A.Tests.csproj)
- **建议最小兼容矩阵。** 每个公开支持的 Unity 最低版本+最新 LTS/Unity 6 版本都验证 clean consumer 的 resolve/import/compile/PlayMode；每个公开支持的 Player 则验证 OS × backend × architecture × API compatibility × managed stripping。至少包括 desktop Mono/IL2CPP（若平台支持）、Android ARM64 IL2CPP、目标 Quest 设备、iOS device；WebGL/visionOS 在传输和依赖未实现/未验证前明确标为 unsupported。每项保存 exact Unity build、UPM lock、PlayerSettings、API compatibility、IL2CPP settings、DLL hash list、NUnit XML、Player log。[当前未验证清单](../../Documentation~/validation.md)
- **AOT 专项用例不能只用两个 primitive 示例。** 加入 generic Task/ValueTask、exceptions/cancellation、large payload、enum/nullable/POCO/nested collections、MAF streaming/dispose、MCP/A2A connect-reconnect、scene reload 和 shutdown，在各 stripping level 实际执行，并记录 binary size、cold-start 和 GC；Editor 路径与 non-IL2CPP reflection fallback 不算 AOT 证据。[生成 binder](../../Runtime/Scripts/Tools/LiveLinkGeneratedToolRuntime.cs)、[Unity perf testing](https://docs.unity3d.com/Packages/com.unity.test-framework.performance@3.1/manual/index.html)
- **可选依赖使用已验证 compiler constraint。** glTF 若只支持 6.x，应把 shorthand 改为类似 `[6.1.0,7.0.0)` 并测 6.1.0 与已支持上界；未来 major 单独验证/适配，而不是自动启用。UPM 的 required dependencies map 仍使用精确版本，optional integration 通过独立 package/asmdef + define constraints/versionDefines 实现。[Unity Version Defines](https://docs.unity3d.com/2020.3/Documentation/Manual/ScriptCompilationAssemblyDefinitionFiles.html#version-define-expressions)、[Unity manifest](https://docs.unity3d.com/Manual/upm-manifestPkg.html)

### Gaps

- 只读文件版本检查没有完整证明每个 DLL 来自 nupkg 的哪个 `lib/{TFM}`、是否带有效签名、原始 hash 和传递依赖来源；当前 vendor 目录也未提供这些 provenance 文件，因此应在可信 rebuild pipeline 中补齐，而非事后从文件版本猜测。[vendor 目录](../../Runtime/Plugins/AgentFramework/)
- 没有实际 Unity 2020.3 编译日志，故不能声称每一种 2020.3 patch/API profile 都会以同一个错误失败；准确结论是**当前代码不再符合官方支持的特征边界，项目也未提供最低版本验证**。[Unity C# 文档](https://docs.unity3d.com/2020.3/Documentation/Manual/CSharpCompiler.html)
- 本次没有完成已知 CVE/license compliance 审计，不能把依赖版本不匹配直接写成安全漏洞；它是可构建性、可支持性和供应链可重复性问题。漏洞与许可证必须基于准确 inventory/SBOM 另查。[NuGet security guidance](https://learn.microsoft.com/en-us/nuget/concepts/security-best-practices)
- NuGet 的 netstandard2.0 compatible 标签不是 Unity 官方支持承诺；MAF 的 reflection、network、 threading、crypto、async disposable 在 Unity/IL2CPP 各平台的实际差异仍需逐项运行。[NuGet MAF frameworks](https://www.nuget.org/packages/Microsoft.Agents.AI/1.3.0#supportedframeworks-body-tab)

## 版本控制、生产平台/包管理及 runtime SDK public API 演进应采用什么行业实践？

### Takeaway

采用严格 SemVer、不可变发布 artifact、按功能拆分 UPM packages、精确且可复现的依赖闭包，以及以 AIIA-owned contracts 为稳定主 API、MAF 为可替换 adapter。**当前 `1.4.0` 与 changelog 自己标出的 breaking changes 不一致；若这些变更已形成对外发布内容，应在发版前恢复兼容或改为 2.0.0，而不是作为普通 minor 发布。**

### Cited Findings

- 当前 manifest 是 `1.4.0`，但 changelog 的对应内容仍处于 `[Unreleased]`，最新列出的正式版本是 `[1.3.0] - 2026-05-05`；本次审阅的 git 工作树也有大量未提交变更，故它应被视为 release candidate 快照，而不是已发布 1.4.0 的不可变证据。[package.json](../../package.json)、[CHANGELOG.md](../../CHANGELOG.md)
- Changelog 明确把默认本地 transport 改为 `InProcess`，并把 reference-type 无默认值参数从 optional 改为 required 的项目标为 **“Breaking (tool authors)”**，要求用户重建 cache。[CHANGELOG.md](../../CHANGELOG.md)
- SemVer 2.0 规定 1.x 以后不兼容 public API 变化必须提升 MAJOR，向后兼容功能才提升 MINOR；已版本化 package 内容不得原地修改。对外行为的 documented breaking change 不能仅因方法签名未变就自然归为 minor。[Semantic Versioning 2.0.0](https://semver.org/spec/v2.0.0.html)
- `AIIA.Core` 已有 framework-neutral `AgentRequest/AgentResult/AgentEvent/IAgentRuntime`，是很好的稳定 seam；但同一 `EmbeddedAgentRuntime` 仍公开返回 MAF `AgentResponse`/`AgentResponseUpdate` 的 overload 和 `LastAgentResponse`。[AgentContracts.cs](../../Runtime/Core/Agent/AgentContracts.cs)、[EmbeddedAgentRuntime.cs](../../Runtime/Agent/EmbeddedAgentRuntime.cs)
- API 文档仍把 MAF `RunAsync(string)` 称为 **Primary API**，把 `SendMessageAsync` 称为兼容 wrapper；而 neutral `IAgentRuntime` 是另一套 public surface。发布前必须确定哪个是稳定主契约，并对 exception、result、stream completion、session id 和 cancellation 给出一致规范。[EmbeddedAgentRuntime-API.md](../../Documentation~/EmbeddedAgentRuntime-API.md)、[AgentContracts.cs](../../Runtime/Core/Agent/AgentContracts.cs)
- Neutral non-streaming API 对 caller cancellation 重新抛出、其他异常变成 `AgentResult.Success=false`；MAF overload 则记录事件后继续 throw。两类语义可以并存，但必须明确写入版本化 public contract，避免后续“统一行为”意外构成 breaking change。[EmbeddedAgentRuntime.cs](../../Runtime/Agent/EmbeddedAgentRuntime.cs)
- MAF public surface 还意味着消费者离不开大量 vendored DLL，而 `LiveLink.AgentRuntime.asmdef` `autoReferenced=true`、`overrideReferences=true` 列出整套 MAF/MEAI/MCP/OpenAI/System DLL；这削弱了 AIIA-owned neutral abstraction 的依赖隔离效果。[LiveLink.AgentRuntime.asmdef](../../Runtime/Agent/LiveLink.AgentRuntime.asmdef)
- glTF adapter 已展示较合理的独立 asmdef 模式：只有 `LIVELINK_GLTFAST` 成立才编译 references `glTFast` 的扩展，核心包无需强制依赖 glTFast；但其版本约束范围仍需收窄到验证过的 major。[LiveLink.Gltf.asmdef](../../Runtime/Gltf/LiveLink.Gltf.asmdef)、[validation.md](../../Documentation~/validation.md)
- Unity 的 assembly define constraints 可决定 assembly 是否编译/引用；Version Defines 可按 package version range 设置符号。这是 optional integration 的官方机制，但 UPM required dependency map 仍只接受具体 SemVer 版本。[Unity 2020.3：Assembly Definition properties](https://docs.unity3d.com/2020.3/Documentation/Manual/class-AssemblyDefinitionImporter.html)、[Unity：Package manifest reference](https://docs.unity3d.com/Manual/upm-manifestPkg.html)
- Unity scoped registries 用于发布和消费组织内部/自定义包，是比仓库内无 provenance DLL 或 mutable 分支更适合生产分发的基础设施。[Unity：Scoped registries](https://docs.unity3d.com/Manual/upm-scoped.html)
- 当前自动 CI 只 build/test 源码链接测试项目，手动 Unity workflow 只 import/generate/EditMode；没有从 immutable tag 打包 `.tgz`、清洁消费者按 registry/tarball 安装、签名校验、provenance attachment、release evidence 或 rollback channel。[syntax-check.yml](../../.github/workflows/syntax-check.yml)、[unity-validation.yml](../../.github/workflows/unity-validation.yml)

### Inferences

- **P0：在 tag 前解决版本号。** 若保持 changelog 中的 breaking transport/参数行为，建议下一版采用 `2.0.0-rc.1` 验证、最终 `2.0.0`；若一定要发 1.4.0，则恢复旧默认与输入契约，把 breaking 部分延迟到 2.x，并用 `[Obsolete]`/迁移指南先经历一个兼容 minor。由于当前 1.4 仍在 Unreleased，应在发布前改号，而不是修改已发布版本。[CHANGELOG.md](../../CHANGELOG.md)、[SemVer](https://semver.org/spec/v2.0.0.html)
- **P0：声明真正受支持的 public API。** 建议 `IAgentRuntime` + neutral request/result/event 成为稳定 primary；`RunAsync(string)→AgentResponse`、MAF streaming、`LastAgentResponse` 标为 framework-specific advanced/legacy surface，放入 MAF adapter 文档并在 major 边界逐步迁移。对 neutral 与 MAF 两套 API 分别定义 sync/stream cancellation、timeout、partial consumption、error details、session persistence 和 Unity main-thread event 规则。[当前 dual API](../../Runtime/Agent/EmbeddedAgentRuntime.cs)
- **P1：按依赖和变更速率拆包。** 可采用 `com.livelink.core`（capabilities/contracts/轻量 transports）、独立的 `com.livelink.agent-framework`（MAF DLL 与 embedded agent）、独立 provider/transport 和现有 glTF adapter；核心消费者不应为不用 embedded LLM 的场景强制携带整套 MAF DLL。UPM required dependencies 用精确版本，optional feature 由消费者显式安装扩展包，再用 asmdef constraints/version ranges 编译适配层。[Unity dependencies/define constraints](https://docs.unity3d.com/2020.3/Documentation/Manual/class-AssemblyDefinitionImporter.html)、[当前 AgentRuntime DLL 列表](../../Runtime/Agent/LiveLink.AgentRuntime.asmdef)
- **P1：生产发行物必须不可变且可回溯。** SemVer git tag → 构建 signed package `.tgz` → 在 scoped registry 发布同一 artifact；记录 commit、CI run、Unity/.NET toolchains、UPM/NuGet lock、vendor hashes、SBOM/licenses、test XML/Player logs 和 checksums。开发可用 git dependency，但生产应固定 tag/commit 或 immutable registry version，不能跟 mutable branch。Unity 提供 scoped registry 分发机制，SemVer 禁止同版本原地改内容。[Unity scoped registries](https://docs.unity3d.com/Manual/upm-scoped.html)、[SemVer rule 3](https://semver.org/spec/v2.0.0.html)
- **P1：把升级/回滚当兼容测试，而非文档附录。** CI 对上一正式 UPM release 执行 API surface diff，编译同一份 consumer sample 对 old/new；再执行 old→new 升级、scene/asset/cache 迁移、new→old 支持的回滚边界。对 deprecated API 至少保留一个 minor 的过渡文档与警告；对 codegen ABI、persistent history、protocol version 和 package dependency changes 加专门 compatibility tests。[SemVer deprecation guidance](https://semver.org/spec/v2.0.0.html)、[CHANGELOG cache migration](../../CHANGELOG.md)
- **建议发布准入顺序**：先修最低 Unity 声明和 vendored dependency closure，再让 required Unity license-enabled matrix 变绿；随后修 generated-code fail-closed、跑 IL2CPP/设备与 multi-session/load/soak；最后冻结 public API/版本号、生成可回溯 SBOM/签名 tarball，并用 registry clean-consumer 验证后发布。任何 red 或因 license 未执行的 required 项都不能由手动 smoke 或 skipped status 豁免。[本文前述本地证据](../../Documentation~/validation.md)、[GitHub required checks](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-protected-branches/about-protected-branches)

### Gaps

- 无法从仓库判断外部用户是否已依赖当前未发布工作树或 MAF `RunAsync` 的具体行为，也没有正式 public API adoption/deprecation telemetry；SemVer 判断应以已发布 1.3.0 的 public contract 为基线做一次真实 API diff，而不是只看 changelog。[CHANGELOG.md](../../CHANGELOG.md)、[SemVer public API 要求](https://semver.org/spec/v2.0.0.html)
- 未找到当前 scoped registry、包签名基础设施、正式发布 runbook、支持/EOL policy 或实际 release artifacts，因此不能确认这些是“未配置”还是仅未入库；仓库内证据只能说明 CI 尚未形成完整发布链。[workflows](../../.github/workflows/unity-validation.yml)
- 拆包边界仍需用真实消费场景验证：哪些 transport/provider 必须随 core、MAF adapter 如何公开 advanced API、多个扩展共享 DLL 时 UPM 如何去重，均应先出 dependency diagram 与升级 prototype，避免把现有 DLL 冲突简单转移到多个包。[当前 assembly references](../../Runtime/Agent/LiveLink.AgentRuntime.asmdef)
