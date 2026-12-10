# Multi-agent simulation

Proves identity, scope, and session isolation.

Create three `EmbeddedAgentRuntime` components with ids `teacher`, `student`, and `robot`. Assign each a `AgentCapabilityProfile`. Register `AgentProfileInterceptor` on the single `LiveLinkManager`. Student allow-lists exclude teacher tools. Robot `AllowedEntityIds` contains only the robot body.

Session keys are `AgentId:PrincipalId:SessionId`. Do not share one config asset's history path across agents. Add `MultiAgentController` from `Runtime/Samples/MultiAgent` to a GameObject alongside a manager to create the three named agents.

Tutorial: [Multi-agent simulation](../../Documentation~/tutorials/multi-agent.md). Remote peers remain optional through A2A. Local coordination uses `InMemoryAgentMessageBus` or `AgentMessageBusBehaviour`. A direct message is delivered only to `ToAgentId`. An empty recipient is a broadcast. This is a mailbox, not an orchestrator.
