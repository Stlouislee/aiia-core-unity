using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Actions;
using AIIA.Core.Capabilities;

namespace AIIA.Core.Agent
{
    /// <summary>
    /// Engine-free walkthroughs of the three reference applications. Unity samples call the same types.
    /// </summary>
    public static class ReferenceScenarios
    {
        public static async Task<AgentResult> RunTutorWrongStepAsync(
            IAgentRuntime runtime,
            IApplicationEventBus bus,
            AgentRunCoordinator coordinator,
            AgentTrigger trigger,
            bool agentBusy,
            DateTimeOffset utcNow,
            CancellationToken cancellationToken)
        {
            if (runtime == null) throw new ArgumentNullException(nameof(runtime));
            var evt = new ApplicationEvent
            {
                Type = "learner.wrong_step",
                Source = "tutor",
                EntityId = "beaker-03",
                Severity = "warning",
                PayloadJson = "{\"expected\":\"close_power\",\"actual\":\"mix_chemicals\"}"
            };
            if (bus != null) bus.Publish(evt);
            TriggerDecision decision = coordinator.Evaluate(trigger, evt, agentBusy, utcNow);
            if (!decision.Admit)
            {
                return new AgentResult
                {
                    Success = true,
                    Text = string.Empty,
                    FinishReason = "suppressed",
                    Error = decision.Reason
                };
            }

            var context = new AgentContext
            {
                Items = new List<ContextItem>
                {
                    new ContextItem
                    {
                        Key = "current_activity",
                        Type = ContextType.Task,
                        Json = "{\"activity\":\"acid-base titration\",\"step\":\"add indicator\",\"progress\":0.4}",
                        Priority = 100
                    }
                }
            };
            context.RenderedText = ContextAssembler.Assemble(context.Items, new ContextRequest()).RenderedText;
            return await runtime.RunAsync(new AgentRequest
            {
                AgentId = "tutor",
                SessionId = decision.Activation.SessionId,
                TriggerId = decision.Activation.TriggerId,
                Message = decision.Activation.Message,
                Context = context,
                ResponseSchema = TutorSchema()
            }, cancellationToken).ConfigureAwait(false);
        }

        public const string ChemistryActivityJson =
            "{\"current_activity\":\"Acid-base titration\",\"current_step\":\"Add indicator\",\"learner_progress\":0.4,\"selected_equipment\":\"Beaker_03\",\"completed_steps\":[\"Prepare solution\"],\"active_constraints\":[\"Do not mix unapproved chemicals\"]}";

        public const string ChemistrySpatialMarker = "SPATIAL_ONLY";

        public static int ChemistryTokenBudget()
        {
            return ContextAssembler.EstimateTokens(ContextAssembler.RenderHeader)
                + ContextAssembler.EstimateItemTokens(ChemistryTaskItem())
                + 4;
        }

        public static async Task<AgentContext> CollectChemistryContextAsync(CancellationToken cancellationToken)
        {
            return await ContextAssembler.CollectAsync(
                new IContextProvider[] { new ChemistrySpatialProvider(), new ChemistryTaskProvider() },
                new ContextRequest
                {
                    AgentId = "tutor",
                    MaxTokens = ChemistryTokenBudget(),
                    UtcNow = DateTimeOffset.UtcNow
                },
                cancellationToken).ConfigureAwait(false);
        }

        public static async Task<ChemistryContextResult> RunChemistryContextAsync(
            IAgentRuntime runtime,
            CancellationToken cancellationToken)
        {
            if (runtime == null) throw new ArgumentNullException(nameof(runtime));
            AgentContext context = await CollectChemistryContextAsync(cancellationToken).ConfigureAwait(false);
            var request = new AgentRequest
            {
                AgentId = "tutor",
                Message = "The learner mixed the chemicals.",
                Context = context,
                ResponseSchema = TutorSchema()
            };
            AgentResult result = await runtime.RunAsync(request, cancellationToken).ConfigureAwait(false);
            return new ChemistryContextResult
            {
                Context = context,
                InjectedPrompt = AgentTurnComposer.Build(request, context),
                Result = result
            };
        }

        private static ContextItem ChemistryTaskItem()
        {
            return new ContextItem
            {
                Key = "current_activity",
                Type = ContextType.Task,
                Json = ChemistryActivityJson
            };
        }

        private sealed class ChemistryTaskProvider : IContextProvider
        {
            public string ProviderId { get { return "lesson"; } }
            public int Priority { get { return 100; } }

            public Task<IReadOnlyList<ContextItem>> CollectAsync(
                ContextRequest request,
                CancellationToken cancellationToken)
            {
                IReadOnlyList<ContextItem> items = new[] { ChemistryTaskItem() };
                return Task.FromResult(items);
            }
        }

        private sealed class ChemistrySpatialProvider : IContextProvider
        {
            public string ProviderId { get { return "scene"; } }
            public int Priority { get { return 1; } }

            public Task<IReadOnlyList<ContextItem>> CollectAsync(
                ContextRequest request,
                CancellationToken cancellationToken)
            {
                var builder = new StringBuilder();
                builder.Append("{\"frames\":[");
                for (int i = 0; i < 40; i++)
                {
                    if (i > 0) builder.Append(',');
                    builder.Append("{\"object\":\"Beaker_03\",\"position\":[1.2,0.8,3.1],\"active\":true,\"marker\":\"")
                        .Append(ChemistrySpatialMarker)
                        .Append("\"}");
                }
                builder.Append("]}");
                IReadOnlyList<ContextItem> items = new[]
                {
                    new ContextItem
                    {
                        Key = "scene_dump",
                        Type = ContextType.Spatial,
                        Json = builder.ToString()
                    }
                };
                return Task.FromResult(items);
            }
        }

        public sealed class TutorFeedback
        {
            public string Assessment { get; set; }
            public string Feedback { get; set; }
            public List<string> HighlightObjects { get; set; }
            public string NextActivity { get; set; }
        }

        public static AgentResponseSchema TutorSchema()
        {
            return new AgentResponseSchema
            {
                Name = "tutor_feedback",
                RequiredProperties = new List<string> { "assessment", "feedback", "highlight_objects", "next_activity" },
                SchemaJson = "{\"type\":\"object\",\"required\":[\"assessment\",\"feedback\",\"highlight_objects\",\"next_activity\"]}"
            };
        }

        public static async Task<ScenePlanResult> RunScenePlanAsync(
            IAgentRuntime runtime,
            Func<CancellationToken, Task<bool>> approve,
            ActionRuntime actions,
            CancellationToken cancellationToken)
        {
            AgentResult plan = await runtime.RunAsync(new AgentRequest
            {
                AgentId = "scene-designer",
                Message = "Propose a small room layout.",
                ResponseSchema = new AgentResponseSchema
                {
                    Name = "scene_plan",
                    RequiredProperties = new List<string> { "summary", "operations" }
                }
            }, cancellationToken).ConfigureAwait(false);

            if (!plan.Success)
            {
                return new ScenePlanResult
                {
                    Plan = plan,
                    Applied = false,
                    Reason = string.IsNullOrWhiteSpace(plan.Error) ? "The agent failed to propose a plan." : plan.Error
                };
            }
            if (actions == null) throw new ArgumentNullException(nameof(actions));
            bool approved = approve != null && await approve(cancellationToken).ConfigureAwait(false);
            if (!approved)
            {
                return new ScenePlanResult { Plan = plan, Applied = false, Reason = "Plan was not approved." };
            }

            var world = new ScenePlanWorld();
            ActionHandle handle = actions.Start(
                "apply_plan",
                "scene",
                plan.OutputJson ?? plan.Text,
                async context =>
                {
                    context.Progress.Report(new ActionProgress { Value = 0.5f, Message = "applying" });
                    try
                    {
                        foreach (string operation in ScenePlanWorld.ReadOperations(plan.OutputJson ?? plan.Text))
                        {
                            context.CancellationToken.ThrowIfCancellationRequested();
                            world.Apply(operation);
                        }
                        await Task.Delay(20, context.CancellationToken).ConfigureAwait(false);
                        context.Progress.Report(new ActionProgress { Value = 1f, Message = "applied" });
                        return world.ToJson();
                    }
                    catch
                    {
                        // The plan is the unit of application approval. Do not leave a partial plan
                        // hidden behind a failed action whose World can no longer be inspected.
                        while (world.Undo()) { }
                        throw;
                    }
                },
                cancellationToken);
            ActionHandle completed = await WaitAsync(actions, handle.ActionId, cancellationToken).ConfigureAwait(false);
            return new ScenePlanResult
            {
                Plan = plan,
                Applied = completed.State == ActionState.Succeeded,
                Action = completed,
                Reason = completed.Error,
                World = completed.State == ActionState.Succeeded ? world : null
            };
        }

        public static bool StudentCanInvoke(AgentCapabilityProfile student, string capabilityId, string entityId)
        {
            if (student == null) return false;
            return student.IsCapabilityAllowed(capabilityId, CapabilityEffect.ReadOnly)
                && student.IsEntityAllowed(entityId);
        }

        public static async Task<ActionHandle> WaitAsync(
            ActionRuntime runtime,
            string actionId,
            CancellationToken cancellationToken)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ActionHandle handle;
                if (!runtime.TryGet(actionId, out handle))
                    throw new InvalidOperationException("Action '" + actionId + "' was not found.");
                if (handle.State == ActionState.Succeeded ||
                    handle.State == ActionState.Failed ||
                    handle.State == ActionState.Cancelled ||
                    handle.State == ActionState.Unknown)
                    return handle;
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public sealed class ChemistryContextResult
    {
        public AgentContext Context { get; set; }
        public string InjectedPrompt { get; set; }
        public AgentResult Result { get; set; }
    }

    public sealed class ScenePlanResult
    {
        public AgentResult Plan { get; set; }
        public bool Applied { get; set; }
        public bool Undone { get; set; }
        public string Reason { get; set; }
        public ActionHandle Action { get; set; }
        public ScenePlanWorld World { get; set; }

        public bool Undo()
        {
            if (!Applied || Undone || World == null) return false;
            bool undone = false;
            while (World.Undo()) undone = true;
            if (undone) Undone = true;
            return undone;
        }
    }

    /// <summary>
    /// Records scene-plan operations and their inverses. spawn_table undoes to delete_table.
    /// This is the plan journal, not a Unity Undo stack.
    /// </summary>
    public sealed class ScenePlanWorld
    {
        private readonly Dictionary<string, bool> _present =
            new Dictionary<string, bool>(StringComparer.Ordinal);
        private readonly Stack<string> _inverses = new Stack<string>();

        public bool Contains(string id)
        {
            bool present;
            return _present.TryGetValue(id ?? string.Empty, out present) && present;
        }

        public void Apply(string operation)
        {
            Apply(operation, true);
        }

        public bool Undo()
        {
            if (_inverses.Count == 0) return false;
            Apply(_inverses.Pop(), false);
            return true;
        }

        public string ToJson()
        {
            var builder = new StringBuilder();
            builder.Append("{\"objects\":[");
            bool first = true;
            foreach (KeyValuePair<string, bool> entry in _present)
            {
                if (!entry.Value) continue;
                if (!first) builder.Append(',');
                first = false;
                builder.Append('"').Append(entry.Key).Append('"');
            }
            builder.Append("]}");
            return builder.ToString();
        }

        public static IList<string> ReadOperations(string json)
        {
            var operations = new List<string>();
            if (string.IsNullOrWhiteSpace(json)) return operations;
            int marker = json.IndexOf("\"operations\"", StringComparison.Ordinal);
            if (marker < 0) return operations;
            int open = json.IndexOf('[', marker);
            int close = open < 0 ? -1 : json.IndexOf(']', open);
            if (open < 0 || close < 0) return operations;
            string body = json.Substring(open + 1, close - open - 1);
            int index = 0;
            while (index < body.Length)
            {
                int quote = body.IndexOf('"', index);
                if (quote < 0) break;
                int end = body.IndexOf('"', quote + 1);
                if (end < 0) break;
                operations.Add(body.Substring(quote + 1, end - quote - 1));
                index = end + 1;
            }
            return operations;
        }

        private void Apply(string operation, bool recordInverse)
        {
            if (string.IsNullOrWhiteSpace(operation))
                throw new ArgumentException("A scene operation is required.", nameof(operation));
            if (operation.StartsWith("spawn_", StringComparison.Ordinal))
            {
                string id = operation.Substring("spawn_".Length);
                _present[id] = true;
                if (recordInverse) _inverses.Push("delete_" + id);
                return;
            }
            if (operation.StartsWith("delete_", StringComparison.Ordinal))
            {
                string id = operation.Substring("delete_".Length);
                _present[id] = false;
                if (recordInverse) _inverses.Push("spawn_" + id);
                return;
            }
            throw new ArgumentException("Unsupported scene operation '" + operation + "'.", nameof(operation));
        }
    }
}
