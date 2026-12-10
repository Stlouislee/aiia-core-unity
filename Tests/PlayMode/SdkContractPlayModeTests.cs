using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Agent;
using AIIA.Core.Capabilities;
using LiveLink.Agent;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace LiveLink.PlayMode.Tests
{
    public sealed class SdkContractPlayModeTests
    {
        [Test]
        public async Task Context_InjectsHighPriorityItemAndDropsTheDump()
        {
            var taskItem = new ContextItem
            {
                Key = "activity",
                Type = ContextType.Task,
                Json = "{\"activity\":\"acid-base titration\"}",
                Priority = 100
            };
            var dump = new ContextItem
            {
                Key = "dump",
                Type = ContextType.Spatial,
                Json = new string('x', 400) + "SPATIAL_ONLY",
                Priority = 1
            };
            int budget = ContextAssembler.EstimateTokens(ContextAssembler.RenderHeader)
                + ContextAssembler.EstimateItemTokens(taskItem) + 4;
            GameObject host = CreateRuntime("tutor", out EmbeddedAgentRuntime runtime, out ScriptedAgentTurnClient client);
            runtime.SetContextTokenBudget(budget);
            runtime.AddContextProvider(new FixedProvider("lesson", 100, taskItem));
            runtime.AddContextProvider(new FixedProvider("scene", 1, dump));

            AgentResult result = await ((IAgentRuntime)runtime).RunAsync(new AgentRequest
            {
                AgentId = "tutor",
                Message = "what happened"
            }, CancellationToken.None);

            Assert.IsTrue(result.Success, result.Error);
            Assert.AreEqual(1, client.Observed.Count);
            Assert.That(client.Observed[0].Message, Does.Contain("acid-base titration"));
            Assert.That(client.Observed[0].Message, Does.Not.Contain("SPATIAL_ONLY"));
            Object.DestroyImmediate(host);
        }

        [Test]
        public void Trigger_DoesNotStartARunForEveryEvent()
        {
            var runtime = new ScriptedAgentRuntime { AgentId = "tutor" };
            runtime.Add(new ScriptedTurn { Text = "feedback" });
            var bus = new InMemoryApplicationEventBus();
            using (new AgentTriggerBinding(
                bus,
                new AgentRunCoordinator(),
                new AgentTrigger
                {
                    TriggerId = "wrong-step",
                    EventType = "learner.wrong_step",
                    Cooldown = System.TimeSpan.Zero,
                    MaxPerWindow = 1
                },
                (activation, token) => runtime.RunAsync(new AgentRequest
                {
                    AgentId = "tutor",
                    Message = activation.Message,
                    TriggerId = activation.TriggerId
                }, token)))
            {
                for (int i = 0; i < 5; i++)
                    bus.Publish(new ApplicationEvent { Type = "learner.wrong_step" });
            }

            Assert.AreEqual(1, runtime.ObservedRequests.Count);
            Assert.AreEqual("wrong-step", runtime.ObservedRequests[0].TriggerId);
        }

        [Test]
        public async Task StructuredOutput_DeserializesWithoutASubmitTool()
        {
            GameObject host = CreateRuntime("tutor", out EmbeddedAgentRuntime runtime, out ScriptedAgentTurnClient client);
            client.WhenContains("grade", "{\"assessment\":\"ok\",\"feedback\":\"stop\",\"highlight_objects\":[\"switch\"],\"next_activity\":\"check\"}");
            AgentResult result = await ((IAgentRuntime)runtime).RunAsync(new AgentRequest
            {
                Message = "grade the step",
                ResponseSchema = ReferenceScenarios.TutorSchema()
            }, CancellationToken.None);

            ReferenceScenarios.TutorFeedback feedback;
            string error;
            Assert.IsTrue(StructuredOutput.TryDeserialize(result.OutputJson, ReferenceScenarios.TutorSchema(), out feedback, out error), error);
            Assert.AreEqual("ok", feedback.Assessment);
            Assert.AreEqual("switch", feedback.HighlightObjects[0]);
            Object.DestroyImmediate(host);
        }

        [Test]
        public async Task Approval_DenialDoesNotInvokeDelete()
        {
            var provider = new CountingProvider();
            var runtime = new CapabilityRuntime();
            runtime.RegisterProvider(provider);
            runtime.SetApprovalProvider(new DenyApproval(), System.TimeSpan.FromSeconds(1));

            CapabilityResult denied = await runtime.InvokeAsync(new CapabilityRequest
            {
                Id = "delete_object",
                ArgumentsJson = "{\"uuid\":\"beaker-03\"}",
                Context = CapabilityCallContext.CreateInProcess(allowStateMutation: true, allowExternalSideEffects: false)
            }, CancellationToken.None);

            Assert.AreEqual(CapabilityErrorCodes.ApprovalDenied, denied.ErrorCode);
            Assert.AreEqual(0, provider.Invocations);
        }

        [Test]
        public async Task MultiAgent_IsolationKeepsTurnsSeparate()
        {
            GameObject teacherHost = CreateRuntime("teacher", out EmbeddedAgentRuntime teacher, out ScriptedAgentTurnClient teacherClient);
            GameObject studentHost = CreateRuntime("student", out EmbeddedAgentRuntime student, out ScriptedAgentTurnClient studentClient);
            teacherClient.WhenContains("plan", "teacher-plan");
            studentClient.WhenContains("read", "student-read");

            AgentResult teacherResult = await ((IAgentRuntime)teacher).RunAsync(
                new AgentRequest { AgentId = "teacher", Message = "plan the lesson" }, CancellationToken.None);
            AgentResult studentResult = await ((IAgentRuntime)student).RunAsync(
                new AgentRequest { AgentId = "student", Message = "read the desk" }, CancellationToken.None);

            Assert.AreEqual("teacher-plan", teacherResult.Text);
            Assert.AreEqual("student-read", studentResult.Text);
            Assert.AreEqual("teacher", teacherResult.AgentId);
            Assert.AreEqual("student", studentResult.AgentId);
            Assert.That(teacherClient.Observed[0].Message, Does.Not.Contain("read the desk"));
            Assert.That(studentClient.Observed[0].Message, Does.Not.Contain("plan the lesson"));
            Object.DestroyImmediate(teacherHost);
            Object.DestroyImmediate(studentHost);
        }

        [UnityTest]
        public IEnumerator Lifecycle_PauseCancelsTheActiveTurnAndResumeDoesNotRestartIt()
        {
            GameObject host = CreateRuntime("mobile", out EmbeddedAgentRuntime runtime, out _);
            var client = new CancellableTurnClient();
            runtime.SetTurnClient(client);
            host.AddComponent<AgentPlatformLifecycle>().SetRuntime(runtime);
            var outcomes = new List<string>();
            runtime.OnTurnEnded.AddListener(outcomes.Add);

            try
            {
                runtime.StartTurn("first turn");
                float deadline = Time.realtimeSinceStartup + 5f;
                while (client.Calls == 0 && Time.realtimeSinceStartup < deadline)
                    yield return null;
                Assert.AreEqual(1, client.Calls);

                host.SendMessage("OnApplicationPause", true);
                deadline = Time.realtimeSinceStartup + 5f;
                while ((outcomes.Count == 0 || runtime.IsStreaming) && Time.realtimeSinceStartup < deadline)
                    yield return null;
                Assert.That(outcomes, Is.EqualTo(new[] { EmbeddedAgentRuntime.TurnOutcomeCancelled }));
                Assert.IsFalse(runtime.IsStreaming);

                host.SendMessage("OnApplicationPause", false);
                host.SendMessage("OnApplicationFocus", true);
                yield return null;
                Assert.IsFalse(runtime.IsStreaming);
                Assert.AreEqual(1, client.Calls);

                runtime.StartTurn("next turn");
                deadline = Time.realtimeSinceStartup + 5f;
                while ((outcomes.Count < 2 || runtime.IsStreaming) && Time.realtimeSinceStartup < deadline)
                    yield return null;
                Assert.That(outcomes, Is.EqualTo(new[]
                {
                    EmbeddedAgentRuntime.TurnOutcomeCancelled,
                    EmbeddedAgentRuntime.TurnOutcomeCompleted
                }));
                Assert.AreEqual(2, client.Calls);
            }
            finally
            {
                runtime.CancelTurn();
                Object.Destroy(host);
            }
        }

        private static GameObject CreateRuntime(string agentId, out EmbeddedAgentRuntime runtime, out ScriptedAgentTurnClient client)
        {
            var host = new GameObject(agentId);
            host.SetActive(false);
            runtime = host.AddComponent<EmbeddedAgentRuntime>();
            runtime.SetAutoInitialize(false);
            runtime.SetAgentIdentity(agentId, "assistant");
            client = new ScriptedAgentTurnClient();
            runtime.SetTurnClient(client);
            host.SetActive(true);
            return host;
        }

        private sealed class CancellableTurnClient : IAgentTurnClient
        {
            private int _calls;
            public int Calls => Volatile.Read(ref _calls);

            public async Task<AgentTurnOutput> RunAsync(AgentTurnInput input, CancellationToken cancellationToken)
            {
                if (Interlocked.Increment(ref _calls) == 1)
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                return new AgentTurnOutput { Text = "ready" };
            }
        }

        private sealed class FixedProvider : IContextProvider
        {
            private readonly ContextItem _item;
            public FixedProvider(string id, int priority, ContextItem item)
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

        private sealed class CountingProvider : ICapabilityProvider
        {
            public int Invocations;

            public IReadOnlyList<CapabilityDescriptor> GetCapabilities()
            {
                return new[] { new CapabilityDescriptor { Id = "delete_object", Effect = CapabilityEffect.StateMutation } };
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
    }
}
