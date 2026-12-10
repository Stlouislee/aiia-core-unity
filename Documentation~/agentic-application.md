# Agentic application SDK

AIIA connects agent intelligence to application functionality. It does not replace either one.

## Concepts

| Concept | What the application declares | What the SDK does |
|---|---|---|
| Agent | Id, role, instructions, binding scope | `AgentDefinition`, `AgentHost`, `EmbeddedAgentRuntime.AgentId` |
| Context | Activity, user, task, constraints | `IContextProvider` collected per run, not stored as a static prompt |
| Event | Domain events such as `learner.wrong_step` | `IApplicationEventBus` plus `AgentRunCoordinator` |
| Action | Instance methods and long-running operations | `InstanceActionCatalog` and `ActionRuntime` |
| Entity | The object an agent may see or touch | `EntityRef` and `AgentCapabilityProfile` |
| Governance | Who may call what, and what needs approval | `ICapabilityInterceptor`, `IApprovalProvider` |

`CapabilityRuntime` remains the action substrate. Perception, context and events are not capabilities that the model must remember to call.

## Minimal turn

```csharp
await runtime.RunAsync(new AgentRequest
{
    AgentId = "tutor",
    Message = "The learner mixed the chemicals.",
    Context = context,
    ResponseSchema = ReferenceScenarios.TutorSchema()
}, cancellationToken);
```

`RunAsync(string)` remains the compatibility entry point and still returns `AgentResponse`. A configured turn client handles that call. Without one, it uses the Microsoft backend. New `AgentRequest` fields are optional.

## Triggers

An event does not call a model. `AgentRunCoordinator` applies match, cooldown, window and busy policy first. Only an admitted `AgentActivation` starts a run. Event-driven runs default to read-only.

## Actions

`LiveLinkManager.InstanceActions.Register` binds a delegate to an instance id. The capability id is `{instanceId}__{actionId}`. Invocation returns an action handle immediately. Poll `get_action_status` or cancel with `cancel_action`. Reflection is not the IL2CPP path.

## Approval

```csharp
manager.AddInterceptor(new RequireApprovalInterceptor());
manager.SetApprovalProvider(approval, TimeSpan.FromSeconds(30));
```

No provider means `approval_required` and no side effect. A timeout or rejection is `approval_denied`.

## Samples

Import `Hello Agent`, `Tutor Lite`, `Scene Design Copilot` or `Multi-agent Simulation` from Package Manager. Tutorials: [Tutor Lite](tutorials/tutor-lite.md), [Scene Design Copilot](tutorials/scene-design-copilot.md), [Multi-agent](tutorials/multi-agent.md). The engine-free proofs live in `AIIA.Core.Agent.ReferenceScenarios` and are covered by `AgentApplicationTests`.

## Budget and local messages

`EmbeddedAgentRuntime.SetExecutionBudget` installs an `ExecutionBudgetTracker` for that agent. Each `RunAsync`, streaming turn and scripted turn consumes one activation. In-process tool calls consume a tool-call slot through `AgentRunBudget`. Token totals from the model response are counted after the turn. Exhaustion stops the turn with `budget_exhausted` or `InvalidOperationException`. A zero limit means unlimited, so existing configs do not change.

`AgentMessageBusBehaviour` is the in-process mailbox. It does not start runs by itself.

## Not in this package

ASR/TTS models, a general workflow engine, a policy DSL, a production Gateway, and a device fleet. Voice adapters accept an external transcriber. `ReferenceCapabilityGateway` is a loopback fixture.
