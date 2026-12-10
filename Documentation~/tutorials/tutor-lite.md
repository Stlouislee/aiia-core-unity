# Tutorial: Tutor Lite

Build a tutor that reacts to a wrong step without calling the model on every event.

## What you build

The learner mixes chemicals. The application publishes `learner.wrong_step`. A trigger admits at most a few runs. The agent returns structured feedback: assessment, feedback, highlighted objects, and the next activity.

## Steps

1. Import the package and the Tutor Lite sample.
2. Add `EmbeddedAgentRuntime` and `TutorLiteController` to one GameObject.
3. Leave the controller as the publisher. It does not call `RunAsync` for the proactive path.
4. Call `PublishWrongStep()` when the learner acts. The controller publishes the event and the binding decides whether to start a run.
5. Read `AgentResult.OutputJson`. Deserialize it with `StructuredOutput.TryDeserialize` into `ReferenceScenarios.TutorFeedback`. Do not register a submit tool.

The engine-free walkthrough is `ReferenceScenarios.RunTutorWrongStepAsync`. `RunChemistryContextAsync` shows the acid-base context that is injected under a token budget. A bulky spatial dump is dropped.

## What this does not prove

This tutorial does not start a speech model, and it does not claim a Quest or device run.
