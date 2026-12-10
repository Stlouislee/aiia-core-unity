# Scene Design Copilot

Proves plan, approval, apply, and undo.

1. The agent returns a `scene_plan` JSON object. It does not mutate the scene while proposing.
2. The application shows the plan and calls an approval callback.
3. Only an approved plan starts an `ActionRuntime` handle.
4. Rejecting the plan leaves the scene unchanged.
5. `cancel_action` or `ActionRuntime.Cancel` stops an in-flight apply.
6. `ScenePlanResult.Undo()` reverses applied operations. `spawn_table` undoes to `delete_table`.

Tutorial: [Scene Design Copilot](../../Documentation~/tutorials/scene-design-copilot.md). Add `SceneDesignCopilotController` from `Runtime/Samples/SceneDesignCopilot` to a GameObject alongside `EmbeddedAgentRuntime`. It uses the SDK's action runtime and preserves a plan journal, not the Unity Undo stack. The engine-free proof is `ReferenceScenarios.RunScenePlanAsync`.
