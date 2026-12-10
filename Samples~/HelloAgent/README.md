# Hello Agent

A keyless in-app chat. The automated import-and-play gate completed in 229 seconds on 2026-12-06, under 10 minutes. This sample does not require the Editor chat window.

1. Import the package.
2. Import the **Hello Agent** sample from Package Manager.
3. Add `HelloAgentBootstrap` to a GameObject that has `EmbeddedAgentRuntime` and `AgentChatPanel`. It is keyless by default.
4. Press Play. The IMGUI panel appears in the Game view.
5. Send "describe the scene". The scripted client answers without an API key.
6. Clear **Use Scripted Client** and assign an `AgentRuntimeConfig` when you want a real model.

The panel is `AgentChatPanel` and runs in a Player. It is not `EmbeddedAgentChatWindow`.
