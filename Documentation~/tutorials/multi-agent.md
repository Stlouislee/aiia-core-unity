# Tutorial: Multi-agent simulation

Build three agents that share one capability runtime without sharing identity, tools, or mail.

## What you build

Teacher, student, and robot each have an agent id, a capability profile, and a session key. A direct message reaches only the named recipient.

## Steps

1. Import the package and the Multi-agent Simulation sample.
2. Create three `EmbeddedAgentRuntime` components with ids `teacher`, `student`, and `robot`.
3. Give the student a profile that rejects teacher-only capabilities and entities.
4. Register `AgentProfileInterceptor` on the single `LiveLinkManager`.
5. Send a directed message through `InMemoryAgentMessageBus` or `AgentMessageBusBehaviour`. An empty recipient is a broadcast. A named recipient is not delivered to the other agents.
6. Keep history paths separate. A non-default agent id prefixes its history file.

Remote peers are optional. This mailbox does not start runs by itself.

## What this does not prove

This tutorial does not claim a PlayMode scene or a device run of the three agents.
