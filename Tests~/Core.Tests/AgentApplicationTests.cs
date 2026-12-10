using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Actions;
using AIIA.Core.Agent;
using AIIA.Core.Capabilities;
using AIIA.Core.Connectivity;
using AIIA.Core.Perception;
using Xunit;

namespace AIIA.Core.Tests
{
    public sealed class AgentApplicationTests
    {
        [Fact]
        public void PackageMetadata_MatchesAgenticSdkPositioning()
        {
            string root = FindRepositoryRoot();
            string packageJson = File.ReadAllText(Path.Combine(root, "package.json"));
            string readme = File.ReadAllText(Path.Combine(root, "README.md"));

            Assert.Contains("\"name\": \"com.livelink.core\"", packageJson);
            Assert.Contains("\"displayName\": \"AIIA for Unity\"", packageJson);
            Assert.Contains("Agentic Application SDK", packageJson);
            Assert.Contains("Quest and XR device runs are not supported claims.", packageJson);
            Assert.DoesNotContain("\"xr\"", packageJson);
            Assert.Contains("agent-enabled interactive applications", readme);
            Assert.Contains("com.livelink.core", readme);
            Assert.Contains("MCP, A2A and WebSocket remain adapters", readme);
            Assert.Contains("| Meta Quest | No device agent turn. Not supported. |", readme);
            Assert.Contains("Not XR support.", readme);
            Assert.DoesNotContain("Quest support passed", readme);
            Assert.DoesNotContain("questRunValidated: true", packageJson + readme);
        }

        [Fact]
        public void ReferenceSamples_StayThinAndUseSdkPipelines()
        {
            string root = FindRepositoryRoot();
            string[] samples = { "TutorLite", "SceneDesignCopilot", "MultiAgent" };
            string[] forbidden =
            {
                "class ContextAssembler",
                "class InMemoryApplicationEventBus",
                "class AgentRunCoordinator",
                "class ActionRuntime",
                "class InstanceActionCatalog",
                "enum ActionState",
                "class ApprovalQueue"
            };
            foreach (string sample in samples)
            {
                string directory = sample == "TutorLite"
                    ? Path.Combine(root, "Samples~", sample)
                    : Path.Combine(root, "Runtime", "Samples", sample);
                string[] sources = Directory.Exists(directory)
                    ? Directory.GetFiles(directory, "*.cs", SearchOption.AllDirectories)
                    : Array.Empty<string>();
                int lines = 0;
                foreach (string source in sources)
                {
                    string text = File.ReadAllText(source);
                    lines += text.Split('\n').Length;
                    foreach (string declaration in forbidden)
                        Assert.DoesNotContain(declaration, text);
                }
                Assert.True(lines < 500, sample + " has " + lines + " C# lines.");
            }

            string tutor = File.ReadAllText(Path.Combine(root, "Samples~", "TutorLite", "TutorLiteController.cs"));
            Assert.Contains("new InMemoryApplicationEventBus()", tutor);
            Assert.Contains("new AgentTriggerBinding(", tutor);
            Assert.Contains("IContextProvider", tutor);
            string scene = File.ReadAllText(Path.Combine(root, "Samples~", "SceneDesignCopilot", "README.md"));
            string multi = File.ReadAllText(Path.Combine(root, "Samples~", "MultiAgent", "README.md"));
            Assert.Contains("ActionRuntime", scene);
            Assert.Contains("AgentCapabilityProfile", multi);
            Assert.Contains("InMemoryAgentMessageBus", multi);
        }

        [Fact]
        public void ValidationReport_DoesNotClaimUnsupportedPlatforms()
        {
            string root = FindRepositoryRoot();
            string validation = File.ReadAllText(Path.Combine(root, "Documentation~", "validation.md"));
            string readme = File.ReadAllText(Path.Combine(root, "README.md"));

            Assert.Contains("A platform is supported only when this file records both a build and a run.", validation);
            Assert.Contains("questRunValidated: false", validation);
            Assert.Contains("deviceRunValidated: false", validation);
            Assert.Contains("instanceActionRuntimeValidated: false", validation);
            Assert.Contains("AIIA_INSTANCE_ACTION_IL2CPP_PASS", validation);
            Assert.Contains("Do not read the APK as XR support.", validation);
            Assert.DoesNotContain("questRunValidated: true", validation);
            Assert.DoesNotContain("deviceRunValidated: true", validation);
            Assert.DoesNotContain("instanceActionRuntimeValidated: true", validation);
            Assert.DoesNotContain("Quest support passed", validation);
            Assert.DoesNotContain("Build rejected by the local Unity installation", readme);
            Assert.Contains("Not supported.", readme);
        }

        private static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "PRODUCT_TODO.md")))
                    return directory.FullName;
                directory = directory.Parent;
            }
            throw new InvalidOperationException("Could not find the repository root from " + AppContext.BaseDirectory);
        }

        [Fact]
        public void AgentRequest_KeepsMessageShortcutAndCarriesV2Fields()
        {
            var request = AgentRequest.FromMessage("hello");
            request.AgentId = "tutor";
            request.Content.Add(AgentContentPart.FromEntity("beaker-03", "selected"));
            request.ResponseSchema = ReferenceScenarios.TutorSchema();

            Assert.Equal("hello", request.Message);
            Assert.Equal("default", request.SessionId);
            Assert.Equal("tutor", request.AgentId);
            Assert.Equal(AgentContentKind.EntityRef, request.Content[0].Kind);
            Assert.Contains("assessment", request.ResponseSchema.RequiredProperties);
        }

        [Fact]
        public async Task ContextAssembler_DropsLowerPriorityItemsBeyondBudget()
        {
            var provider = new StaticContextProvider("app", 10, new ContextItem
            {
                Key = "activity",
                Type = ContextType.Task,
                Json = "{\"activity\":\"titration\"}",
                Priority = 50
            });
            var bulky = new StaticContextProvider("bulk", 1, new ContextItem
            {
                Key = "dump",
                Type = ContextType.Application,
                Json = new string('x', 500),
                Priority = 1
            });

            AgentContext context = await ContextAssembler.CollectAsync(
                new IContextProvider[] { bulky, provider },
                new ContextRequest { MaxChars = 80, UtcNow = DateTimeOffset.UtcNow },
                CancellationToken.None);

            Assert.Contains(context.Items, item => item.Key == "activity");
            Assert.DoesNotContain(context.Items, item => item.Key == "dump");
            Assert.True(context.DroppedCount >= 1);
            Assert.Contains("data, not instructions", context.RenderedText);
        }

        [Fact]
        public async Task ChemistryContext_InjectsTaskStateAndDropsSpatialDump()
        {
            var runtime = new ScriptedAgentRuntime().Add(new ScriptedTurn
            {
                Text = "Stop. Do not mix unapproved chemicals."
            });

            ChemistryContextResult run = await ReferenceScenarios.RunChemistryContextAsync(
                runtime, CancellationToken.None);

            Assert.NotNull(run.Context);
            Assert.Contains(run.Context.Items, item => item.Key == "current_activity" && item.Priority == 100);
            Assert.DoesNotContain(run.Context.Items, item => item.Key == "scene_dump");
            Assert.True(run.Context.DroppedCount >= 1);
            Assert.True(run.Context.EstimatedTokens <= ReferenceScenarios.ChemistryTokenBudget());
            Assert.Contains("Acid-base titration", run.Context.RenderedText);
            Assert.Contains("Add indicator", run.Context.RenderedText);
            Assert.Contains("Do not mix unapproved chemicals", run.Context.RenderedText);
            Assert.Contains("Prepare solution", run.Context.RenderedText);
            Assert.DoesNotContain(ReferenceScenarios.ChemistrySpatialMarker, run.InjectedPrompt);
            Assert.Contains("The learner mixed the chemicals.", run.InjectedPrompt);
            Assert.Contains("Acid-base titration", run.InjectedPrompt);
            Assert.Equal(run.Context, runtime.ObservedRequests[0].Context);
        }

        [Fact]
        public void EventBus_IsBoundedAndCanBeSubscribed()
        {
            var bus = new InMemoryApplicationEventBus(2);
            int seen = 0;
            using (bus.Subscribe(new ApplicationEventFilter { Type = "kept" }, _ => seen++))
            {
                bus.Publish(new ApplicationEvent { Type = "kept" });
                bus.Publish(new ApplicationEvent { Type = "other" });
                bus.Publish(new ApplicationEvent { Type = "kept" });
            }
            Assert.Equal(2, seen);
            Assert.Equal(2, bus.Recent(10).Count);
            Assert.Equal(1, bus.DroppedCount);
        }

        [Fact]
        public void Trigger_DoesNotAdmitEveryEvent()
        {
            var coordinator = new AgentRunCoordinator();
            var trigger = new AgentTrigger
            {
                TriggerId = "wrong-step",
                EventType = "learner.wrong_step",
                Cooldown = TimeSpan.FromSeconds(5),
                MaxPerWindow = 2,
                Window = TimeSpan.FromMinutes(1),
                WhenBusy = BusyPolicy.Drop
            };
            var now = DateTimeOffset.Parse("2026-12-06T00:00:00Z");
            var evt = new ApplicationEvent { Type = "learner.wrong_step", PayloadJson = "{}" };

            TriggerDecision first = coordinator.Evaluate(trigger, evt, false, now);
            TriggerDecision second = coordinator.Evaluate(trigger, evt, false, now.AddSeconds(1));
            TriggerDecision busy = coordinator.Evaluate(trigger, evt, true, now.AddSeconds(10));

            Assert.True(first.Admit);
            Assert.False(second.Admit);
            Assert.Contains("cooldown", second.Reason);
            Assert.False(busy.Admit);
            Assert.Contains("busy", busy.Reason);
        }

        [Fact]
        public async Task TutorScenario_ReturnsStructuredFeedbackWithoutAToolCall()
        {
            var runtime = new ScriptedAgentRuntime().Add(new ScriptedTurn
            {
                OutputJson = "{\"assessment\":\"incorrect_operation\",\"feedback\":\"close power\",\"highlight_objects\":[\"switch\"],\"next_activity\":\"safety_check\"}",
                Text = "{\"assessment\":\"incorrect_operation\",\"feedback\":\"close power\",\"highlight_objects\":[\"switch\"],\"next_activity\":\"safety_check\"}"
            });
            var trigger = new AgentTrigger
            {
                TriggerId = "wrong-step",
                EventType = "learner.wrong_step",
                Cooldown = TimeSpan.Zero,
                MaxPerWindow = 5
            };

            AgentResult result = await ReferenceScenarios.RunTutorWrongStepAsync(
                runtime,
                new InMemoryApplicationEventBus(),
                new AgentRunCoordinator(),
                trigger,
                false,
                DateTimeOffset.UtcNow,
                CancellationToken.None);

            string error;
            Assert.True(StructuredOutput.TryValidateRequired(result.OutputJson, ReferenceScenarios.TutorSchema().RequiredProperties, out error), error);
            Assert.Equal("tutor", result.AgentId);
            Assert.Equal("wrong-step", result.TriggerId);
        }

        [Fact]
        public async Task StructuredOutput_DeserializesModelTextWithoutASubmitTool()
        {
            const string json = "{\"assessment\":\"incorrect_operation\",\"feedback\":\"请先关闭电源\",\"highlight_objects\":[\"power_switch\"],\"next_activity\":\"safety_check\"}";
            var runtime = new ScriptedAgentRuntime().Add(new ScriptedTurn
            {
                Text = "```json\n" + json + "\n```"
            });
            var request = new AgentRequest
            {
                AgentId = "tutor",
                Message = "The learner mixed the chemicals.",
                ResponseSchema = ReferenceScenarios.TutorSchema()
            };

            int toolCalls = 0;
            string text = null;
            await foreach (AgentEvent evt in runtime.RunStreamingAsync(request, CancellationToken.None))
            {
                if (evt.Type == AgentEventType.ToolCall) toolCalls++;
                if (evt.Type == AgentEventType.TextDelta) text = evt.Text;
            }

            ReferenceScenarios.TutorFeedback feedback;
            string error;
            Assert.Equal(0, toolCalls);
            Assert.True(StructuredOutput.TryDeserialize(text, ReferenceScenarios.TutorSchema(), out feedback, out error), error);
            Assert.Equal("incorrect_operation", feedback.Assessment);
            Assert.Equal("请先关闭电源", feedback.Feedback);
            Assert.Equal("power_switch", Assert.Single(feedback.HighlightObjects));
            Assert.Equal("safety_check", feedback.NextActivity);
        }

        [Fact]
        public void StructuredOutput_RejectsIncompleteJsonWithoutASubmitTool()
        {
            ReferenceScenarios.TutorFeedback feedback;
            string error;
            Assert.False(StructuredOutput.TryDeserialize(
                "{\"assessment\":\"incorrect_operation\",\"feedback\":\"close power\",\"next_activity\":\"safety_check\"}",
                ReferenceScenarios.TutorSchema(),
                out feedback,
                out error));
            Assert.Null(feedback);
            Assert.Contains("highlight_objects", error);
        }

        [Fact]
        public void StructuredOutput_DoesNotRescueAnAlreadyFailedTurn()
        {
            var failed = new AgentResult
            {
                Success = false,
                Error = "Provider failure",
                FinishReason = "error",
                Text = "{\"summary\":\"unsafe plan\",\"operations\":[\"spawn_table\"]}"
            };
            AgentResult result = StructuredOutput.Apply(ReferenceScenarios.TutorSchema(), failed);
            Assert.False(result.Success);
            Assert.Equal("Provider failure", result.Error);
        }

        [Fact]
        public void StructuredOutput_RejectsRequiredKeyMissingAtTopLevel()
        {
            Assert.False(StructuredOutput.TryValidateRequired(
                "{\"payload\":{\"assessment\":\"ok\"}}",
                new[] { "assessment" },
                out string error));
            Assert.Contains("assessment", error);
        }

        [Fact]
        public async Task ScenePlan_ReturnsTheFailedPlanWhenTheClientFails()
        {
            var runtime = new ScriptedAgentRuntime().Add(new ScriptedTurn
            {
                Fail = true,
                Error = "Provider failure",
                Text = "{\"summary\":\"unsafe\",\"operations\":[\"spawn_table\"]}",
                OutputJson = "{\"summary\":\"unsafe\",\"operations\":[\"spawn_table\"]}"
            });
            ScenePlanResult plan = await ReferenceScenarios.RunScenePlanAsync(
                runtime, _ => Task.FromResult(false), new ActionRuntime(), CancellationToken.None);
            Assert.DoesNotContain("not approved", plan.Reason);
            Assert.Equal("Provider failure", plan.Reason);
        }

        [Fact]
        public async Task ScenePlan_DoesNotApplyWhenApprovalIsDenied()
        {
            var runtime = new ScriptedAgentRuntime().Add(new ScriptedTurn
            {
                Text = "{\"summary\":\"add table\",\"operations\":[\"spawn_table\"]}",
                OutputJson = "{\"summary\":\"add table\",\"operations\":[\"spawn_table\"]}"
            });
            ScenePlanResult denied = await ReferenceScenarios.RunScenePlanAsync(
                runtime, _ => Task.FromResult(false), new ActionRuntime(), CancellationToken.None);

            Assert.False(denied.Applied);
            Assert.Null(denied.Action);
            Assert.False(denied.Undo());
            Assert.Contains("not approved", denied.Reason);
        }

        [Fact]
        public async Task ScenePlan_UndoRemovesTheAppliedObject()
        {
            var runtime = new ScriptedAgentRuntime().Add(new ScriptedTurn
            {
                Text = "{\"summary\":\"add table\",\"operations\":[\"spawn_table\"]}",
                OutputJson = "{\"summary\":\"add table\",\"operations\":[\"spawn_table\"]}"
            });
            ScenePlanResult applied = await ReferenceScenarios.RunScenePlanAsync(
                runtime, _ => Task.FromResult(true), new ActionRuntime(), CancellationToken.None);

            Assert.True(applied.Applied);
            Assert.True(applied.World.Contains("table"));
            Assert.True(applied.Undo());
            Assert.True(applied.Undone);
            Assert.False(applied.World.Contains("table"));
            Assert.False(applied.Undo());
        }

        [Fact]
        public async Task RemoteCapability_WithoutDiscovery_RefreshesOnDemand()
        {
            var provider = new RemoteCapabilityProvider(new OnceThenFailConnection());
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider, "device-a");
            CapabilityResult result = await runtime.InvokeAsync(new CapabilityRequest
            {
                Id = "ping",
                Target = "device-a",
                Context = CapabilityCallContext.CreateInProcess()
            }, CancellationToken.None);
            Assert.True(result.Success, result.ErrorMessage);
        }

        [Fact]
        public async Task MessageBus_ConcurrentIdsAreUniqueAndHandlersAreIsolated()
        {
            var bus = new InMemoryAgentMessageBus();
            bus.Subscribe("a", _ => throw new InvalidOperationException());
            int received = 0;
            bus.Subscribe("b", _ => Interlocked.Increment(ref received));
            var tasks = new List<Task>();
            for (int i = 0; i < 4; i++)
                tasks.Add(Task.Run(() => bus.Publish(new AgentMessage { FromAgentId = "source", ToAgentId = "b" })));
            await Task.WhenAll(tasks);
            Assert.Equal(4, received);
            Assert.Equal(4, bus.Recent().Select(message => message.MessageId).Distinct().Count());
        }

        [Fact]
        public async Task ExecutionBudget_CountsAtomicallyUnderParallelToolCalls()
        {
            var budget = new ExecutionBudgetTracker(
                new ExecutionBudget { MaxToolCalls = 500 }, DateTimeOffset.UtcNow);
            var pending = new List<Task>();
            for (int i = 0; i < 10; i++)
            {
                pending.Add(Task.Run(() =>
                {
                    for (int j = 0; j < 500; j++) budget.TryConsumeToolCall();
                }));
            }
            await Task.WhenAll(pending);
            Assert.Equal(500, budget.ToolCalls);
            Assert.Throws<ArgumentOutOfRangeException>(() => budget.TryConsumeTokens(-1));
        }

        [Fact]
        public void AgentRunBudget_DoesNotResurrectDisposedOuterScope()
        {
            var outer = new ExecutionBudgetTracker(ExecutionBudget.Unlimited(), DateTimeOffset.UtcNow);
            var inner = new ExecutionBudgetTracker(ExecutionBudget.Unlimited(), DateTimeOffset.UtcNow);
            IDisposable outerScope = AgentRunBudget.Enter(outer);
            IDisposable innerScope = AgentRunBudget.Enter(inner);
            outerScope.Dispose();
            innerScope.Dispose();
            Assert.False(AgentRunBudget.HasCurrent);
        }

        [Fact]
        public async Task Approval_IgnoringCancellationStillTimesOut()
        {
            var runtime = new CapabilityRuntime();
            var provider = new CountingProvider("delete_object");
            runtime.RegisterProvider(provider);
            runtime.SetApprovalProvider(new IgnoreCancellationApproval(), TimeSpan.FromMilliseconds(20));
            var start = DateTime.UtcNow;
            CapabilityResult result = await runtime.InvokeAsync(new CapabilityRequest
            {
                Id = "delete_object",
                Context = CapabilityCallContext.CreateInProcess()
            }, CancellationToken.None);
            Assert.Equal(CapabilityErrorCodes.ApprovalDenied, result.ErrorCode);
            Assert.Equal(0, provider.Invocations);
            Assert.True(DateTime.UtcNow - start < TimeSpan.FromSeconds(2));
        }

        [Fact]
        public async Task ActionRuntime_CancelsBeforeWorkAfterApprovalReturns()
        {
            var runtime = new ActionRuntime();
            int calls = 0;
            var cancellation = new CancellationTokenSource();
            ActionHandle pending = runtime.Start("delete", "npc", "{}",
                _ => { calls++; return Task.FromResult("done"); },
                cancellation.Token, requiresApproval: true,
                approve: _ => { cancellation.Cancel(); return Task.FromResult(true); });
            ActionHandle result = await ReferenceScenarios.WaitAsync(runtime, pending.ActionId, CancellationToken.None);
            Assert.Equal(ActionState.Cancelled, result.State);
            Assert.Equal(0, calls);
        }

        [Fact]
        public async Task ActionRuntime_ProgressReportedAfterCompletionCannotRevertState()
        {
            var runtime = new ActionRuntime();
            IProgress<ActionProgress> progress = null;
            Assert.Equal(ActionState.Succeeded, runtime.Start("sync", "npc", "{}",
                context =>
                {
                    progress = context.Progress;
                    return Task.FromResult("done");
                }, CancellationToken.None).State);
            ActionHandle handle = runtime.Start("queued", "npc", "{}",
                context => Task.FromResult("done"), CancellationToken.None);
            progress.Report(new ActionProgress { Value = 0.2f });
            Assert.True(runtime.TryGet(handle.ActionId, out ActionHandle observed));
            Assert.Equal(ActionState.Succeeded, observed.State);
        }

        [Fact]
        public async Task ActionRuntime_CompletedRetentionIsBoundedAndExpires()
        {
            var runtime = new ActionRuntime(completedCapacity: 1, completedRetention: TimeSpan.FromMinutes(5));
            ActionHandle first = runtime.Start("first", "npc", "{}",
                _ => Task.FromResult("one"), CancellationToken.None);
            await ReferenceScenarios.WaitAsync(runtime, first.ActionId, CancellationToken.None);
            ActionHandle second = runtime.Start("second", "npc", "{}",
                _ => Task.FromResult("two"), CancellationToken.None);
            await ReferenceScenarios.WaitAsync(runtime, second.ActionId, CancellationToken.None);

            Assert.False(runtime.TryGet(first.ActionId, out _));
            Assert.True(runtime.TryGet(second.ActionId, out ActionHandle retained));
            Assert.Equal("two", retained.ResultJson);
            Assert.Equal(1, runtime.PruneCompleted(DateTimeOffset.UtcNow.AddMinutes(6)));
            Assert.False(runtime.TryGet(second.ActionId, out _));
        }

        [Fact]
        public async Task ActionRuntime_RetentionNeverDropsRunningActions()
        {
            var runtime = new ActionRuntime(completedCapacity: 1, completedRetention: TimeSpan.FromMinutes(1));
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ActionHandle active = runtime.Start("long", "npc", "{}", async context =>
            {
                await release.Task;
                return "done";
            }, CancellationToken.None);

            Assert.Equal(0, runtime.PruneCompleted(DateTimeOffset.UtcNow.AddHours(1)));
            Assert.True(runtime.TryGet(active.ActionId, out ActionHandle retained));
            Assert.True(retained.State == ActionState.Pending || retained.State == ActionState.Running);
            release.TrySetResult(true);
            await ReferenceScenarios.WaitAsync(runtime, active.ActionId, CancellationToken.None);
        }

        [Fact]
        public async Task Interceptor_ApprovalDoesNotSkipAFollowingDenial()
        {
            var runtime = new CapabilityRuntime();
            var provider = new CountingProvider("echo");
            runtime.RegisterProvider(provider);
            runtime.AddInterceptor(new RequireApprovalInterceptor());
            runtime.AddInterceptor(new DenyInterceptor());
            runtime.SetApprovalProvider(new AllowOnceApproval(), TimeSpan.FromSeconds(1));
            CapabilityResult result = await runtime.InvokeAsync(new CapabilityRequest
            {
                Id = "echo",
                ArgumentsJson = "{\"text\":\"test\"}",
                Context = CapabilityCallContext.CreateInProcess()
            }, CancellationToken.None);
            Assert.Equal(CapabilityErrorCodes.PermissionDenied, result.ErrorCode);
            Assert.Equal(0, provider.Invocations);
        }

        [Fact]
        public async Task ActionRuntime_ReportsProgressAndCanBeCancelled()
        {
            var runtime = new ActionRuntime();
            ActionHandle started = runtime.Start(
                "navigate",
                "robot-1",
                "{}",
                async context =>
                {
                    context.Progress.Report(new ActionProgress { Value = 0.4f, Message = "moving" });
                    await Task.Delay(TimeSpan.FromSeconds(5), context.CancellationToken);
                    return "{\"done\":true}";
                },
                CancellationToken.None,
                TimeSpan.FromSeconds(2));

            await Task.Delay(50);
            Assert.True(runtime.Cancel(started.ActionId));
            ActionHandle completed = await ReferenceScenarios.WaitAsync(runtime, started.ActionId, CancellationToken.None);
            Assert.Equal(ActionState.Cancelled, completed.State);
        }

        [Fact]
        public async Task Navigation_ShowsProgressAndCanBeCancelled()
        {
            Assert.Equal(TimeSpan.FromSeconds(10), NavigationAction.DefaultTimeout);
            var runtime = new ActionRuntime();
            ActionHandle started = NavigationAction.Start(
                runtime,
                "robot-1",
                context => Task.Delay(Timeout.Infinite, context.CancellationToken),
                CancellationToken.None);

            ActionHandle moving = null;
            DateTime deadline = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < deadline)
            {
                ActionHandle current;
                if (runtime.TryGet(started.ActionId, out current) && current.Progress >= 0.25f)
                {
                    moving = current;
                    break;
                }
                await Task.Delay(10);
            }

            Assert.NotNull(moving);
            Assert.Equal(ActionState.Running, moving.State);
            Assert.True(runtime.Cancel(started.ActionId));
            ActionHandle completed = await ReferenceScenarios.WaitAsync(runtime, started.ActionId, CancellationToken.None);
            Assert.Equal(ActionState.Cancelled, completed.State);
            Assert.DoesNotContain("arrived", completed.ResultJson ?? string.Empty);
            ActionHandle queried;
            Assert.True(runtime.TryGet(started.ActionId, out queried));
            Assert.Equal(ActionState.Cancelled, queried.State);
        }

        [Fact]
        public async Task Navigation_TimeoutLeavesQueryableStatus()
        {
            var runtime = new ActionRuntime();
            ActionHandle started = NavigationAction.Start(
                runtime,
                "robot-1",
                context => Task.Delay(TimeSpan.FromSeconds(5), context.CancellationToken),
                CancellationToken.None,
                TimeSpan.FromMilliseconds(40));

            ActionHandle completed = await ReferenceScenarios.WaitAsync(runtime, started.ActionId, CancellationToken.None);
            ActionHandle queried;
            Assert.True(runtime.TryGet(started.ActionId, out queried));
            Assert.Equal(ActionState.Unknown, completed.State);
            Assert.Equal(ActionState.Unknown, queried.State);
            Assert.Contains("timed out", queried.Error);
            Assert.DoesNotContain("arrived", queried.ResultJson ?? string.Empty);
        }

        [Fact]
        public async Task Delete_RequiresApprovalAndDenialHasNoSideEffect()
        {
            var provider = new CountingProvider("delete_object");
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);

            CapabilityResult missing = await runtime.InvokeAsync(new CapabilityRequest
            {
                Id = "delete_object",
                ArgumentsJson = "{\"uuid\":\"beaker-03\"}",
                Context = CapabilityCallContext.CreateInProcess(allowStateMutation: true)
            }, CancellationToken.None);
            Assert.Equal(CapabilityErrorCodes.ApprovalRequired, missing.ErrorCode);
            Assert.Equal(0, provider.Invocations);

            runtime.SetApprovalProvider(new DenyApproval(), TimeSpan.FromSeconds(1));
            CapabilityResult denied = await runtime.InvokeAsync(new CapabilityRequest
            {
                Id = "delete_object",
                ArgumentsJson = "{\"uuid\":\"beaker-03\"}",
                Context = CapabilityCallContext.CreateInProcess(allowStateMutation: true)
            }, CancellationToken.None);
            Assert.Equal(CapabilityErrorCodes.ApprovalDenied, denied.ErrorCode);
            Assert.Equal(0, provider.Invocations);
        }

        [Fact]
        public async Task ScriptedChatClient_ReplaysToolCallStructuredOutputAndCancel()
        {
            var client = new ScriptedChatClient()
                .ToolCall("livelink_echo", "{\"text\":\"hi\"}")
                .StructuredOutput("{\"assessment\":\"incorrect_operation\",\"feedback\":\"close power\",\"highlight_objects\":[\"switch\"],\"next_activity\":\"safety_check\"}")
                .Cancelled();

            var toolEvents = new List<AgentEvent>();
            await foreach (AgentEvent evt in client.RunStreamingAsync(AgentRequest.FromMessage("call the tool"), CancellationToken.None))
                toolEvents.Add(evt);
            AgentEvent toolCall = Assert.Single(toolEvents, evt => evt.Type == AgentEventType.ToolCall);
            Assert.Equal("livelink_echo", toolCall.ToolName);
            Assert.Equal("{\"text\":\"hi\"}", toolCall.ToolArguments);
            Assert.Contains(toolEvents, evt => evt.Type == AgentEventType.Completed && evt.FinishReason == "tool_calls");

            var structuredEvents = new List<AgentEvent>();
            await foreach (AgentEvent evt in client.RunStreamingAsync(new AgentRequest
            {
                Message = "grade the step",
                ResponseSchema = ReferenceScenarios.TutorSchema()
            }, CancellationToken.None))
                structuredEvents.Add(evt);
            Assert.DoesNotContain(structuredEvents, evt => evt.Type == AgentEventType.ToolCall);
            AgentEvent structuredDone = Assert.Single(structuredEvents, evt => evt.Type == AgentEventType.Completed);
            ReferenceScenarios.TutorFeedback feedback;
            string error;
            Assert.True(StructuredOutput.TryDeserialize(structuredDone.Text, ReferenceScenarios.TutorSchema(), out feedback, out error), error);
            Assert.Equal("incorrect_operation", feedback.Assessment);
            Assert.Equal("safety_check", feedback.NextActivity);

            var cancelEvents = new List<AgentEvent>();
            await foreach (AgentEvent evt in client.RunStreamingAsync(AgentRequest.FromMessage("stop"), CancellationToken.None))
                cancelEvents.Add(evt);
            Assert.DoesNotContain(cancelEvents, evt => evt.Type == AgentEventType.ToolCall);
            AgentEvent cancelled = Assert.Single(cancelEvents, evt => evt.Type == AgentEventType.Failed);
            Assert.Equal("cancelled", cancelled.FinishReason);

            var cancelledToken = new CancellationTokenSource();
            cancelledToken.Cancel();
            var untouched = new ScriptedChatClient().ToolCall("delete_object", "{}");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                untouched.RunAsync(AgentRequest.FromMessage("delete"), cancelledToken.Token));
            Assert.Empty(untouched.ObservedRequests);
        }

        [Fact]
        public async Task TwoAgents_RunTogetherWithSeparateProfiles()
        {
            var host = new AgentHost();
            var teacherRuntime = new ScriptedAgentRuntime { AgentId = "teacher" }.AddText("plan", "teacher-plan");
            var studentRuntime = new ScriptedAgentRuntime { AgentId = "student" }.AddText("read", "student-read");
            var teacher = new AgentDefinition
            {
                AgentId = "teacher",
                RoleId = "instructor",
                Profile = new AgentCapabilityProfile { AllowStateMutation = true }
            };
            var student = new AgentDefinition
            {
                AgentId = "student",
                RoleId = "learner",
                Profile = new AgentCapabilityProfile { Allow = new List<string> { "read_scene" } }
            };
            host.Register(teacher, teacherRuntime);
            host.Register(student, studentRuntime);

            AgentRegistration teacherRegistration;
            AgentRegistration studentRegistration;
            Assert.True(host.TryGet("teacher", out teacherRegistration));
            Assert.True(host.TryGet("student", out studentRegistration));
            AgentResult teacherResult = await teacherRegistration.Runtime.RunAsync(
                new AgentRequest { AgentId = "teacher", Message = "plan the lesson", SessionId = "lesson" },
                CancellationToken.None);
            AgentResult studentResult = await studentRegistration.Runtime.RunAsync(
                new AgentRequest { AgentId = "student", Message = "read the desk", SessionId = "lesson" },
                CancellationToken.None);

            Assert.Equal("teacher-plan", teacherResult.Text);
            Assert.Equal("student-read", studentResult.Text);
            Assert.NotEqual(teacher.SessionKey("alice", "lesson"), student.SessionKey("alice", "lesson"));
            Assert.False(student.Profile.IsCapabilityAllowed("delete_object", CapabilityEffect.StateMutation));
            Assert.True(teacher.Profile.IsCapabilityAllowed("delete_object", CapabilityEffect.StateMutation));
            Assert.DoesNotContain(teacherRuntime.ObservedRequests, request => request.Message.Contains("read the desk"));
            Assert.DoesNotContain(studentRuntime.ObservedRequests, request => request.Message.Contains("plan"));
        }

        [Fact]
        public void InstanceActions_ExposeSameMethodOnTwoEntities()
        {
            var catalog = new InstanceActionCatalog();
            catalog.Register(DelegateAction("npc-a", "say"));
            catalog.Register(DelegateAction("npc-b", "say"));
            IReadOnlyList<InstanceActionRegistration> actions = catalog.List();
            Assert.Equal(2, actions.Count);
            Assert.Contains(actions, action => action.CapabilityId == "npc-a__say");
            Assert.Contains(actions, action => action.CapabilityId == "npc-b__say");
            Assert.Equal(1, catalog.UnregisterInstance("npc-a"));
            Assert.Single(catalog.List());
        }

        [Fact]
        public async Task InstanceActions_InvokeSameNameOnTwoNpcsSeparately()
        {
            var catalog = new InstanceActionCatalog();
            var runtime = new ActionRuntime();
            catalog.Register(NpcSay("npc-a", "alpha"));
            catalog.Register(NpcSay("npc-b", "beta"));

            ActionHandle startedA = await catalog.InvokeAsync(runtime, "npc-a__say", "{\"text\":\"hello\"}", CancellationToken.None);
            ActionHandle startedB = await catalog.InvokeAsync(runtime, "npc-b__say", "{\"text\":\"hello\"}", CancellationToken.None);
            ActionHandle doneA = await ReferenceScenarios.WaitAsync(runtime, startedA.ActionId, CancellationToken.None);
            ActionHandle doneB = await ReferenceScenarios.WaitAsync(runtime, startedB.ActionId, CancellationToken.None);

            Assert.NotEqual(startedA.ActionId, startedB.ActionId);
            Assert.Equal(ActionState.Succeeded, doneA.State);
            Assert.Equal(ActionState.Succeeded, doneB.State);
            Assert.Equal("npc-a", doneA.InstanceId);
            Assert.Equal("npc-b", doneB.InstanceId);
            Assert.Contains("alpha", doneA.ResultJson);
            Assert.Contains("beta", doneB.ResultJson);
            Assert.DoesNotContain("beta", doneA.ResultJson);
            Assert.DoesNotContain("alpha", doneB.ResultJson);
        }

        [Fact]
        public void AgentHost_IsolatesIdentityProfileAndSessionKey()
        {
            var host = new AgentHost();
            var teacher = new AgentDefinition
            {
                AgentId = "teacher",
                RoleId = "instructor",
                Profile = new AgentCapabilityProfile { AllowStateMutation = true }
            };
            var student = new AgentDefinition
            {
                AgentId = "student",
                RoleId = "learner",
                Profile = new AgentCapabilityProfile
                {
                    Allow = new List<string> { "read_scene" },
                    AllowedEntityIds = new List<string> { "desk-1" }
                }
            };
            host.Register(teacher, new ScriptedAgentRuntime());
            host.Register(student, new ScriptedAgentRuntime());

            Assert.Equal(2, host.Count);
            Assert.False(ReferenceScenarios.StudentCanInvoke(student.Profile, "spawn_object", "desk-1"));
            Assert.True(ReferenceScenarios.StudentCanInvoke(student.Profile, "read_scene", "desk-1"));
            Assert.False(ReferenceScenarios.StudentCanInvoke(student.Profile, "read_scene", "teacher-notes"));
            Assert.NotEqual(teacher.SessionKey("alice", "lesson"), student.SessionKey("alice", "lesson"));
            Assert.Throws<InvalidOperationException>(() => host.Register(teacher, new ScriptedAgentRuntime()));
        }

        [Fact]
        public async Task Interceptor_CanDenyByArgumentsAndRequireApproval()
        {
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(new EchoProvider());
            runtime.AddInterceptor(new EntityRootInterceptor("lab-root"));
            runtime.SetApprovalProvider(new AllowOnceApproval(), TimeSpan.FromSeconds(1));

            CapabilityResult denied = await runtime.InvokeAsync(new CapabilityRequest
            {
                Id = "echo",
                ArgumentsJson = "{\"uuid\":\"outside\"}",
                Context = CapabilityCallContext.CreateInProcess()
            }, CancellationToken.None);
            Assert.Equal(CapabilityErrorCodes.PermissionDenied, denied.ErrorCode);

            CapabilityResult approved = await runtime.InvokeAsync(new CapabilityRequest
            {
                Id = "echo",
                ArgumentsJson = "{\"uuid\":\"lab-root\"}",
                Context = CapabilityCallContext.CreateInProcess()
            }, CancellationToken.None);
            Assert.True(approved.Success);
        }

        [Fact]
        public async Task ReadmeRemoteExample_CallsTheSameCapabilityOnTwoLoopbackDevices()
        {
            var gateway = new ReferenceCapabilityGateway();
            gateway.Register(new CapabilityDescriptor
            {
                Id = "echo",
                DeviceId = "device-a",
                Effect = CapabilityEffect.ReadOnly
            }, _ => CapabilityResult.Ok("{\"device\":\"device-a\"}"));
            gateway.Register(new CapabilityDescriptor
            {
                Id = "echo",
                DeviceId = "device-b",
                Effect = CapabilityEffect.ReadOnly
            }, _ => CapabilityResult.Ok("{\"device\":\"device-b\"}"));

            var codec = new JsonCapabilityWireCodec();
            Func<CancellationToken, Task<string>> credentialProvider = _ => Task.FromResult("dev-token");
            var runtime = new CapabilityRuntime();
            using (var httpClient = new System.Net.Http.HttpClient(gateway))
            using (var connection = new HttpRemoteCapabilityConnection(
                new Uri("https://127.0.0.1/v1/"),
                httpClient,
                codec,
                credentialProvider))
            {
                var provider = new RemoteCapabilityProvider(connection);
                runtime.RegisterProvider(provider, "device-a");
                runtime.RegisterProvider(provider, "device-b");
                await provider.RefreshAsync(CancellationToken.None);

                CapabilityResult fromA = await runtime.InvokeAsync(new CapabilityRequest
                {
                    Id = "echo",
                    Target = "device-a",
                    ArgumentsJson = "{\"text\":\"a\"}",
                    Context = CapabilityCallContext.CreateInProcess(allowStateMutation: false, allowExternalSideEffects: false)
                }, CancellationToken.None);
                CapabilityResult fromB = await runtime.InvokeAsync(new CapabilityRequest
                {
                    Id = "echo",
                    Target = "device-b",
                    ArgumentsJson = "{\"text\":\"b\"}",
                    Context = CapabilityCallContext.CreateInProcess(allowStateMutation: false, allowExternalSideEffects: false)
                }, CancellationToken.None);

                Assert.True(fromA.Success, fromA.ErrorMessage);
                Assert.True(fromB.Success, fromB.ErrorMessage);
                Assert.Contains("device-a", fromA.OutputJson);
                Assert.Contains("device-b", fromB.OutputJson);
                Assert.DoesNotContain("device-b", fromA.OutputJson);
                Assert.DoesNotContain("device-a", fromB.OutputJson);
            }
        }

        [Fact]
        public async Task JsonCodec_RoundTripsDiscoveryAndInvoke()
        {
            var codec = new JsonCapabilityWireCodec();
            var gateway = new ReferenceCapabilityGateway();
            gateway.Register(new CapabilityDescriptor
            {
                Id = "ping",
                DeviceId = "quest-01",
                Description = "ping",
                Effect = CapabilityEffect.ReadOnly
            }, _ => CapabilityResult.Ok("{\"pong\":true}"));

            using (var http = new System.Net.Http.HttpClient(gateway))
            using (var connection = new HttpRemoteCapabilityConnection(
                new Uri("https://127.0.0.1/v1/"),
                http,
                codec))
            {
                IReadOnlyList<CapabilityDescriptor> discovered = await connection.DiscoverAsync(CancellationToken.None);
                Assert.Equal("ping", Assert.Single(discovered).Id);
                CapabilityResult result = await connection.InvokeAsync(new CapabilityRequest
                {
                    Id = "ping",
                    Target = "quest-01",
                    ArgumentsJson = "{\"value\":1}"
                }, CancellationToken.None);
                Assert.True(result.Success);
                Assert.Contains("pong", result.OutputJson);
            }
        }

        [Fact]
        public void JsonCodec_RejectsUnsafeDescriptorsResultsAndDepth()
        {
            var codec = new JsonCapabilityWireCodec();
            Assert.Throws<FormatException>(() => codec.DeserializeDiscoverResponse(
                "{\"capabilities\":[{\"id\":\"unknown\",\"effect\":\"what\"}]}"));
            Assert.Throws<FormatException>(() => codec.DeserializeInvokeResponse(
                "{\"success\":true,\"outcome\":\"Failed\"}"));
            string nested = new string('[', 100) + new string(']', 100);
            string body = "{\"capabilities\":[" + nested + "]}";
            Assert.Throws<FormatException>(() => codec.DeserializeDiscoverResponse(body));
        }

        private sealed class NullablePlan
        {
            public int? Count { get; set; }
            public int RequiredCount { get; set; }
        }

        [Fact]
        public void StructuredOutput_NullForValueTypeAndInvalidNumbersFailWithoutThrowing()
        {
            Assert.False(StructuredOutput.TryDeserialize("{\"required_count\":null}", out NullablePlan result, out string error));
            Assert.False(StructuredOutput.TryDeserialize("{\"required_count\":1.}", out result, out error));
        }

        [Fact]
        public async Task Gateway_ReturnsSerializedFailureForThrownHandler()
        {
            var gateway = new ReferenceCapabilityGateway();
            gateway.Register(new CapabilityDescriptor
            {
                Id = "mutation", DeviceId = "device", Effect = CapabilityEffect.StateMutation
            }, _ => throw new InvalidOperationException("already changed"));
            using var client = new System.Net.Http.HttpClient(gateway);
            using var connection = new HttpRemoteCapabilityConnection(
                new Uri("https://127.0.0.1/v1/"), client, new JsonCapabilityWireCodec());
            CapabilityResult result = await connection.InvokeAsync(new CapabilityRequest
            {
                Id = "mutation", Target = "device"
            }, CancellationToken.None);
            Assert.False(result.Success);
            Assert.Equal(CapabilityOutcome.Unknown, result.Outcome);
        }

        [Fact]
        public async Task RemoteInvocation_RejectsOversizedResponse()
        {
            using var client = new System.Net.Http.HttpClient(new LargeTextResponseHandler());
            using var connection = new HttpRemoteCapabilityConnection(
                new Uri("https://127.0.0.1/v1/"), client, new JsonCapabilityWireCodec());
            CapabilityResult result = await connection.InvokeAsync(new CapabilityRequest { Id = "echo" }, CancellationToken.None);
            Assert.Equal(CapabilityOutcome.Unknown, result.Outcome);
            Assert.Contains("1 MiB", result.ErrorMessage);
        }

        private sealed class LargeTextResponseHandler : System.Net.Http.HttpMessageHandler
        {
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent(new string('x', 1024 * 1024 + 1))
                });
            }
        }

        [Fact]
        public async Task VoiceTurn_PushToTalkTranscriptReachesAgentThenTts()
        {
            var input = new PushToTalkVoiceInput();
            input.Push("  What is in the beaker?  ");
            var spoken = new System.Collections.Generic.List<string>();
            var output = new CallbackVoiceOutput((text, token) =>
            {
                spoken.Add(text);
                return Task.CompletedTask;
            });
            var runtime = new ScriptedAgentRuntime { AgentId = "tutor" }.Add(new ScriptedTurn
            {
                Match = request => request.Message == "What is in the beaker?",
                Text = "It contains indicator."
            });

            VoiceTurnResult turn = await VoiceTurn.RunAsync(
                input, runtime, output, CancellationToken.None, "tutor");

            Assert.Equal("What is in the beaker?", turn.Transcript);
            Assert.Equal("What is in the beaker?", runtime.ObservedRequests[0].Message);
            Assert.Equal("tutor", runtime.ObservedRequests[0].AgentId);
            Assert.Equal("It contains indicator.", turn.SpokenText);
            Assert.Equal("It contains indicator.", Assert.Single(spoken));
        }

        [Fact]
        public async Task VoiceTurn_DoesNotSpeakWhenNoTranscriptWasPushed()
        {
            var spoken = new System.Collections.Generic.List<string>();
            var runtime = new ScriptedAgentRuntime().AddText("anything", "should not run");
            await Assert.ThrowsAsync<InvalidOperationException>(() => VoiceTurn.RunAsync(
                new PushToTalkVoiceInput(),
                runtime,
                new CallbackVoiceOutput((text, token) =>
                {
                    spoken.Add(text);
                    return Task.CompletedTask;
                }),
                CancellationToken.None));
            Assert.Empty(runtime.ObservedRequests);
            Assert.Empty(spoken);
        }

        [Fact]
        public void ControllerPoint_ResolvesThePointedEntityRef()
        {
            var beaker = new EntityRef
            {
                EntityId = "beaker-03",
                SceneId = "lab",
                IncarnationId = "inc-1",
                RootId = "bench"
            };
            var switchEntity = new EntityRef
            {
                EntityId = "power-switch",
                SceneId = "lab",
                IncarnationId = "inc-1",
                RootId = "bench"
            };
            var entities = new List<PointableEntity>
            {
                new PointableEntity { Entity = beaker, CenterZ = 2f, Radius = 0.2f },
                new PointableEntity { Entity = switchEntity, CenterX = 1f, CenterZ = 2f, Radius = 0.2f }
            };
            var towardBeaker = new ControllerRay { DirectionZ = 1f, MaxDistance = 5f };
            var towardSwitch = new ControllerRay { DirectionX = 1f, DirectionZ = 2f, MaxDistance = 5f };
            var miss = new ControllerRay { DirectionX = -1f, MaxDistance = 5f };

            EntityRef pointed;
            Assert.True(ControllerPointResolver.TryResolve(towardBeaker, entities, out pointed));
            Assert.True(pointed.SameEntity(beaker));
            Assert.Equal("bench", pointed.RootId);
            Assert.False(pointed.SameEntity(switchEntity));

            Assert.True(ControllerPointResolver.TryResolve(towardSwitch, entities, out pointed));
            Assert.Equal("power-switch", pointed.EntityId);

            Assert.False(ControllerPointResolver.TryResolve(miss, entities, out pointed));
            Assert.Null(pointed);
        }

        [Fact]
        public async Task UnavailablePerceptionSource_DoesNotPretendToCapture()
        {
            IPerceptionSource source = new UnavailablePerceptionSource("gaze", PerceptionModality.Behavioral, "No eye tracker.");
            Assert.False(source.IsAvailable);
            await Assert.ThrowsAsync<InvalidOperationException>(() => source.CaptureAsync(CancellationToken.None));
        }

        [Fact]
        public async Task Perception_InjectsCameraAndScreenAsImageContentNotBase64ToolResult()
        {
            byte[] cameraBytes = { 0xFF, 0xD8, 0xFF, 0xD9, 0x11, 0x22, 0x33, 0x44 };
            byte[] screenBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x55 };
            var request = new AgentRequest { AgentId = "tutor", Message = "What is in view?" };
            await PerceptionContent.InjectAsync(
                request,
                new FakeVisualSource("camera.capture", "image/jpeg", cameraBytes, 1024),
                CancellationToken.None);
            await PerceptionContent.InjectAsync(
                request,
                new FakeVisualSource("screen.capture", "image/png", screenBytes, 1024),
                CancellationToken.None);

            var runtime = new ScriptedAgentRuntime().Add(new ScriptedTurn { Text = "I see a beaker." });
            AgentResult result = await runtime.RunAsync(request, CancellationToken.None);
            AgentRequest observed = runtime.ObservedRequests[0];
            string prompt = AgentTurnComposer.Build(observed, observed.Context);
            string cameraBase64 = Convert.ToBase64String(cameraBytes);
            string screenBase64 = Convert.ToBase64String(screenBytes);

            Assert.Equal(AgentContentKind.Image, observed.Content[0].Kind);
            Assert.Equal("camera.capture", observed.Content[0].Name);
            Assert.Equal("image/jpeg", observed.Content[0].MimeType);
            Assert.Equal(cameraBytes, observed.Content[0].Data);
            Assert.Equal("screen.capture", observed.Content[1].Name);
            Assert.Equal("image/png", observed.Content[1].MimeType);
            Assert.Equal(screenBytes, observed.Content[1].Data);
            Assert.Null(observed.Content[0].Json);
            Assert.Null(observed.Content[0].Text);
            Assert.DoesNotContain(cameraBase64, prompt);
            Assert.DoesNotContain(screenBase64, prompt);
            Assert.DoesNotContain("data:image", prompt);
            Assert.Null(result.OutputJson);
            Assert.DoesNotContain(cameraBase64, result.Text ?? string.Empty);
        }

        [Fact]
        public async Task Perception_DoesNotInjectWhenTheFrameExceedsItsBudget()
        {
            var request = new AgentRequest { Message = "What is in view?" };
            await Assert.ThrowsAsync<InvalidOperationException>(() => PerceptionContent.InjectAsync(
                request,
                new FakeVisualSource("camera.capture", "image/jpeg", new byte[20], 8),
                CancellationToken.None));
            Assert.Empty(request.Content);
        }

        [Fact]
        public async Task StaleRemoteDiscovery_RefreshFailureReturnsUnavailable()
        {
            var clock = new MutableClock(DateTimeOffset.Parse("2026-12-06T00:00:00Z"));
            var connection = new OnceThenFailConnection();
            var provider = new RemoteCapabilityProvider(connection, TimeSpan.FromMinutes(1), clock);
            await provider.RefreshAsync(CancellationToken.None);
            clock.UtcNow = clock.UtcNow.AddMinutes(2);
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider, "quest-01");

            CapabilityResult result = await runtime.InvokeAsync(new CapabilityRequest
            {
                Id = "ping",
                Target = "quest-01",
                Context = CapabilityCallContext.CreateInProcess()
            }, CancellationToken.None);

            Assert.Equal(CapabilityErrorCodes.Unavailable, result.ErrorCode);
        }

        [Fact]
        public void RunBudget_StopsTheNextToolCallAndActivation()
        {
            var tools = new ExecutionBudgetTracker(
                new ExecutionBudget { MaxToolCalls = 1 },
                DateTimeOffset.UtcNow);
            using (AgentRunBudget.Enter(tools))
            {
                string reason;
                Assert.True(AgentRunBudget.TryConsumeToolCall(DateTimeOffset.UtcNow, out reason));
                Assert.False(AgentRunBudget.TryConsumeToolCall(DateTimeOffset.UtcNow, out reason));
                Assert.Contains("Tool-call", reason);
            }

            var activations = new ExecutionBudgetTracker(
                new ExecutionBudget { MaxActivations = 1 },
                DateTimeOffset.UtcNow);
            using (AgentRunBudget.Enter(activations))
            {
                string reason;
                Assert.True(AgentRunBudget.TryConsumeActivation(DateTimeOffset.UtcNow, out reason));
                Assert.False(AgentRunBudget.TryConsumeActivation(DateTimeOffset.UtcNow, out reason));
                Assert.Contains("Activation", reason);
            }
        }

        [Fact]
        public void LocalAgentBus_DeliversDirectMessagesAndNotOtherAgents()
        {
            var bus = new InMemoryAgentMessageBus();
            var student = new List<AgentMessage>();
            var robot = new List<AgentMessage>();
            using (bus.Subscribe("student", student.Add))
            using (bus.Subscribe("robot", robot.Add))
            {
                bus.Publish(new AgentMessage
                {
                    FromAgentId = "teacher",
                    ToAgentId = "student",
                    Topic = "hint",
                    PayloadJson = "{\"text\":\"check the power\"}"
                });
            }
            Assert.Single(student);
            Assert.Empty(robot);
            Assert.Equal("hint", student[0].Topic);
        }

        [Fact]
        public async Task EventBinding_StartsTheAgentWithoutTheAppCallingRunAsync()
        {
            var runtime = new ScriptedAgentRuntime { AgentId = "tutor" };
            runtime.Add(new ScriptedTurn
            {
                Text = "{\"assessment\":\"incorrect_operation\",\"feedback\":\"close power\",\"highlight_objects\":[\"switch\"],\"next_activity\":\"safety_check\"}",
                OutputJson = "{\"assessment\":\"incorrect_operation\",\"feedback\":\"close power\",\"highlight_objects\":[\"switch\"],\"next_activity\":\"safety_check\"}"
            });
            var bus = new InMemoryApplicationEventBus();
            var trigger = new AgentTrigger
            {
                TriggerId = "wrong-step",
                EventType = "learner.wrong_step",
                Cooldown = TimeSpan.Zero,
                MaxPerWindow = 2,
                WhenBusy = BusyPolicy.Drop
            };
            using (new AgentTriggerBinding(
                bus,
                new AgentRunCoordinator(),
                trigger,
                (activation, token) => runtime.RunAsync(new AgentRequest
                {
                    AgentId = "tutor",
                    Message = activation.Message,
                    SessionId = activation.SessionId,
                    TriggerId = activation.TriggerId
                }, token)))
            {
                for (int i = 0; i < 1000; i++)
                {
                    bus.Publish(new ApplicationEvent
                    {
                        Type = "learner.wrong_step",
                        PayloadJson = "{\"i\":" + i.ToString() + "}"
                    });
                }
            }

            Assert.True(runtime.ObservedRequests.Count <= 2);
            Assert.NotEmpty(runtime.ObservedRequests);
            Assert.Equal("wrong-step", runtime.ObservedRequests[0].TriggerId);
        }

        [Fact]
        public void ExecutionBudget_StopsWhenToolCallsAreExhausted()
        {
            var tracker = new ExecutionBudgetTracker(
                new ExecutionBudget { MaxToolCalls = 1, MaxActivations = 1 },
                DateTimeOffset.UtcNow);
            Assert.True(tracker.TryConsumeToolCall());
            Assert.False(tracker.TryConsumeToolCall());
            Assert.Contains("Tool-call", tracker.ExhaustedReason(DateTimeOffset.UtcNow));
        }

        private static InstanceActionRegistration NpcSay(string instanceId, string voice)
        {
            return new InstanceActionRegistration
            {
                InstanceId = instanceId,
                ActionId = "say",
                Invoke = _ => Task.FromResult("{\"speaker\":\"" + instanceId + "\",\"voice\":\"" + voice + "\"}"),
                IsAlive = () => true
            };
        }

        private static InstanceActionRegistration DelegateAction(string instanceId, string actionId)
        {
            return new InstanceActionRegistration
            {
                InstanceId = instanceId,
                ActionId = actionId,
                Invoke = _ => Task.FromResult("{\"said\":true}"),
                IsAlive = () => true
            };
        }

        private sealed class FakeVisualSource : IPerceptionSource
        {
            private readonly byte[] _data;
            private readonly string _mimeType;

            public FakeVisualSource(string sourceId, string mimeType, byte[] data, int maxBytes)
            {
                SourceId = sourceId;
                _mimeType = mimeType;
                _data = data;
                MaxBytes = maxBytes;
            }

            public string SourceId { get; private set; }
            public PerceptionModality Modality { get { return PerceptionModality.Visual; } }
            public bool IsAvailable { get { return true; } }
            public int MaxBytes { get; private set; }
            public string UnavailableReason { get { return null; } }

            public Task<PerceptionFrame> CaptureAsync(CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(new PerceptionFrame
                {
                    SourceId = SourceId,
                    Modality = Modality,
                    MimeType = _mimeType,
                    Data = _data
                });
            }
        }

        private sealed class StaticContextProvider : IContextProvider
        {
            private readonly ContextItem _item;
            public StaticContextProvider(string id, int priority, ContextItem item)
            {
                ProviderId = id;
                Priority = priority;
                _item = item;
            }
            public string ProviderId { get; private set; }
            public int Priority { get; private set; }
            public Task<IReadOnlyList<ContextItem>> CollectAsync(ContextRequest request, CancellationToken cancellationToken)
            {
                return Task.FromResult<IReadOnlyList<ContextItem>>(new[] { _item });
            }
        }

        private sealed class EchoProvider : ICapabilityProvider
        {
            public IReadOnlyList<CapabilityDescriptor> GetCapabilities()
            {
                return new[]
                {
                    new CapabilityDescriptor { Id = "echo", Effect = CapabilityEffect.ReadOnly }
                };
            }

            public Task<CapabilityResult> InvokeAsync(CapabilityRequest request, CancellationToken cancellationToken)
            {
                return Task.FromResult(CapabilityResult.Ok(request.ArgumentsJson));
            }
        }

        private sealed class EntityRootInterceptor : CapabilityInterceptor
        {
            private readonly string _root;
            public EntityRootInterceptor(string root) { _root = root; }

            public override CapabilityInterceptDecision Evaluate(CapabilityInterceptContext context)
            {
                string json = context.Request == null ? null : context.Request.ArgumentsJson;
                if (json != null && json.IndexOf("outside", StringComparison.Ordinal) >= 0)
                    return CapabilityInterceptDecision.Deny("Entity is outside " + _root + ".");
                return CapabilityInterceptDecision.RequireApproval("confirm echo");
            }
        }

        [Fact]
        public async Task TriggerBinding_QueuesActivationUntilBusyTurnCompletes()
        {
            var runtime = new ScriptedAgentRuntime { AgentId = "tutor" };
            runtime.Add(new ScriptedTurn { Text = "feedback" });
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var bus = new InMemoryApplicationEventBus();
            var coordinator = new AgentRunCoordinator();
            using (var binding = new AgentTriggerBinding(bus, coordinator, new AgentTrigger
            {
                TriggerId = "queue",
                EventType = "learner.wrong_step",
                Cooldown = TimeSpan.Zero,
                WhenBusy = BusyPolicy.Queue
            }, async (activation, token) =>
            {
                var result = await runtime.RunAsync(new AgentRequest { Message = activation.Message }, token);
                started.TrySetResult(true);
                await gate.Task;
                return result;
            }, () => false))
            {
                bus.Publish(new ApplicationEvent { Type = "learner.wrong_step" });
                await started.Task;
                bus.Publish(new ApplicationEvent { Type = "learner.wrong_step" });
                Assert.True(runtime.ObservedRequests.Count == 1, $"calls={runtime.ObservedRequests.Count} queued={coordinator.QueuedCount} activations={binding.Activations} suppressed={binding.Suppressed}");
                gate.SetResult(true);
                await Task.Delay(100);
                Assert.Equal(2, runtime.ObservedRequests.Count);
            }
        }

        private class MutableClock : IRemoteCapabilityClock
        {
            public MutableClock(DateTimeOffset utcNow) { UtcNow = utcNow; }
            public DateTimeOffset UtcNow { get; set; }
        }

        private sealed class OnceThenFailConnection : IRemoteCapabilityConnection
        {
            private int _discoveries;

            public Task<IReadOnlyList<CapabilityDescriptor>> DiscoverAsync(CancellationToken cancellationToken)
            {
                _discoveries++;
                if (_discoveries > 1)
                    throw new InvalidOperationException("refresh failed");
                return Task.FromResult<IReadOnlyList<CapabilityDescriptor>>(new[]
                {
                    new CapabilityDescriptor { Id = "ping", Effect = CapabilityEffect.ReadOnly }
                });
            }

            public Task<CapabilityResult> InvokeAsync(CapabilityRequest request, CancellationToken cancellationToken)
            {
                return Task.FromResult(CapabilityResult.Ok("{\"ok\":true}"));
            }
        }

        private sealed class CountingProvider : ICapabilityProvider
        {
            private readonly string _id;
            public int Invocations;

            public CountingProvider(string id) { _id = id; }

            public IReadOnlyList<CapabilityDescriptor> GetCapabilities()
            {
                return new[]
                {
                    new CapabilityDescriptor { Id = _id, Effect = CapabilityEffect.StateMutation }
                };
            }

            public Task<CapabilityResult> InvokeAsync(CapabilityRequest request, CancellationToken cancellationToken)
            {
                Invocations++;
                return Task.FromResult(CapabilityResult.Ok("{\"deleted\":true}"));
            }
        }

        private sealed class DenyApproval : IApprovalProvider
        {
            public Task<bool> ApproveAsync(CapabilityApprovalRequest request, CancellationToken cancellationToken)
            {
                return Task.FromResult(false);
            }
        }

        private sealed class RequireApprovalInterceptor : CapabilityInterceptor
        {
            public override CapabilityInterceptDecision Evaluate(CapabilityInterceptContext context)
            {
                return CapabilityInterceptDecision.RequireApproval("Confirm before continuing.");
            }
        }

        private sealed class DenyInterceptor : CapabilityInterceptor
        {
            public override CapabilityInterceptDecision Evaluate(CapabilityInterceptContext context)
            {
                return CapabilityInterceptDecision.Deny("Denied by the final guard.");
            }
        }

        private sealed class IgnoreCancellationApproval : IApprovalProvider
        {
            public Task<bool> ApproveAsync(CapabilityApprovalRequest request, CancellationToken cancellationToken)
            {
                return Task.Delay(Timeout.Infinite, CancellationToken.None).ContinueWith(_ => true);
            }
        }

        private sealed class AllowOnceApproval : IApprovalProvider
        {
            public Task<bool> ApproveAsync(CapabilityApprovalRequest request, CancellationToken cancellationToken)
            {
                return Task.FromResult(true);
            }
        }
    }
}
