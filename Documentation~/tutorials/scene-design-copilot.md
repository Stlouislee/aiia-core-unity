# Tutorial: Scene Design Copilot

Build a copilot that proposes a scene change, waits for approval, applies it, and can undo it.

## What you build

The agent returns a `scene_plan` JSON object. The application shows the plan. Only an approved plan starts an action. `spawn_table` can be undone to `delete_table`.

## Steps

1. Import the package and the Scene Design Copilot sample.
2. Call `ReferenceScenarios.RunScenePlanAsync` with an approval callback and an `ActionRuntime`.
3. If the callback returns false, the result is not applied and `Undo()` does nothing.
4. If the callback returns true, wait until the action handle succeeds, then call `ScenePlanResult.Undo()`.
5. Use `cancel_action` or `ActionRuntime.Cancel` to stop an apply that is still running.

The undo record is a plan journal, not the Unity Undo stack.

## What this does not prove

This tutorial does not claim an IL2CPP device run of the applied scene.
