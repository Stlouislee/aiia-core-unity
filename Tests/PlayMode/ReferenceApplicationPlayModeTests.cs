using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
using AIIA.Core.Actions;
using AIIA.Core.Agent;
using AIIA.Core.Capabilities;
using LiveLink;
using LiveLink.Agent;
using LiveLink.Samples;
using NUnit.Framework;
using UnityEngine;

namespace LiveLink.PlayMode.Tests
{
    public sealed class ReferenceApplicationPlayModeTests
    {
        [Test]
        public void ProfileInterceptor_UnknownAgentIsDenied()
        {
            var interceptor = new AgentProfileInterceptor(_ => null);
            CapabilityInterceptDecision decision = interceptor.Evaluate(new CapabilityInterceptContext
            {
                Descriptor = new CapabilityDescriptor { Id = "read", Effect = CapabilityEffect.ReadOnly },
                CallContext = new CapabilityCallContext { AgentId = "misspelled" }
            });
            Assert.AreEqual(CapabilityInterceptKind.Deny, decision.Kind);
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator SceneDesignCopilot_RejectsWithoutChangeAndApprovedApplyCanBeUndone()
        {
            var host = new GameObject("Scene Design Copilot");
            host.SetActive(false);
            host.AddComponent<LiveLinkManager>();
            var runtime = host.AddComponent<EmbeddedAgentRuntime>();
            runtime.SetAutoInitialize(false);
            runtime.SetTurnClient(new ScriptedAgentTurnClient().WhenContains(
                "table", "{\"summary\":\"one table\",\"operations\":[\"spawn_table\"]}"));
            var controller = host.AddComponent<SceneDesignCopilotController>();
            var existing = new GameObject("copilot-table");
            try
            {
                host.SetActive(true);
                Assert.IsNotNull(runtime.LiveLinkManager);

                bool proposed = false;
                Task<bool> proposal = controller.ProposeAsync();
                yield return WaitUntilComplete(proposal);
                proposed = proposal.Result;
                Assert.IsTrue(proposed);
                Task<ActionHandle> denied = controller.ApproveAndApplyAsync(false);
                yield return WaitUntilComplete(denied);
                Assert.IsNull(denied.Result);
                Assert.AreEqual(1, CountCopilotObjects());

                Task<ActionHandle> applied = controller.ApproveAndApplyAsync(true);
                yield return WaitUntilComplete(applied);
                Assert.AreEqual(ActionState.Succeeded, applied.Result.State);
                Assert.AreEqual(2, CountCopilotObjects());
                controller.Undo();
                yield return null;
                Assert.AreEqual(1, CountCopilotObjects());
                Assert.IsNotNull(existing.gameObject);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(existing);
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        private static int CountCopilotObjects()
        {
            int count = 0;
            foreach (GameObject candidate in UnityEngine.Object.FindObjectsByType<GameObject>(FindObjectsSortMode.None))
                if (candidate.name == "copilot-table") count++;
            return count;
        }

        private static IEnumerator WaitUntilComplete(Task task)
        {
            float deadline = Time.realtimeSinceStartup + 5f;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline)
                yield return null;
            Assert.IsTrue(task.IsCompleted, "Unity sample operation did not complete.");
            Assert.IsNull(task.Exception, task.Exception?.ToString());
        }

        [Test]
        public async Task EmbeddedSessionScope_ReadOnlyDeniesUnityMutationWithNoObject()
        {
            var host = new GameObject("read-only capability policy");
            host.SetActive(false);
            var manager = host.AddComponent<LiveLinkManager>();
            host.SetActive(true);
            manager.EnsureInitialized();
            try
            {
                var adapter = typeof(EmbeddedAgentRuntime).Assembly;
                var factory = adapter.GetType("LiveLink.Agent.CapabilityToolFactory")
                    .GetMethod("CreateTools", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                var tools = (IReadOnlyList<Microsoft.Extensions.AI.AITool>)factory.Invoke(null, new object[]
                {
                    manager.Capabilities, true, CancellationToken.None
                });
                Microsoft.Extensions.AI.AIFunction create = null;
                string toolNames = string.Empty;
                foreach (var tool in tools)
                {
                    if (tool.Name == "livelink_create_empty_object") create = (Microsoft.Extensions.AI.AIFunction)tool;
                    toolNames += tool.Name + ";";
                }
                Assert.IsNotNull(create, "Tools=" + toolNames + "; main=" + LiveLink.MainThreadDispatcher.IsMainThread);

                var scopeFactory = adapter.GetType("LiveLink.Agent.CapabilityAIFunction");
                System.Reflection.MethodInfo begin = null;
                foreach (var method in scopeFactory.GetMethods(System.Reflection.BindingFlags.Static |
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                {
                    if (method.Name == "BeginSessionScope" && method.GetParameters().Length == 10) begin = method;
                }
                Assert.IsNotNull(begin);
                using (var scope = (IDisposable)begin.Invoke(null, new object[]
                {
                    CapabilityOrigin.InProcess, "test-reader", "default", true, false, "student", "reader", true, null, null
                }))
                {
                    object output = await create.InvokeAsync(new Microsoft.Extensions.AI.AIFunctionArguments
                    {
                        ["name"] = "forbidden-copilot-object"
                    }, CancellationToken.None);
                    string error = GetJsonString(output, "code");
                    Assert.IsTrue(GetJsonBool(output, "isError"));
                    Assert.AreEqual(CapabilityErrorCodes.PermissionDenied, error);
                }
                Assert.IsNull(GameObject.Find("forbidden-copilot-object"));
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator ThreadPoolToolDiscoveryAndInvocation_ReturnToUnityMainThread()
        {
            var host = new GameObject("thread-pool capability tools");
            host.SetActive(false);
            var manager = host.AddComponent<LiveLinkManager>();
            host.SetActive(true);
            manager.EnsureInitialized();
            try
            {
                var adapter = typeof(EmbeddedAgentRuntime).Assembly;
                var factory = adapter.GetType("LiveLink.Agent.CapabilityToolFactory")
                    .GetMethod("CreateToolsAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                Assert.IsNotNull(factory);
                Task<IReadOnlyList<Microsoft.Extensions.AI.AITool>> discovered = Task.Run(() =>
                    (Task<IReadOnlyList<Microsoft.Extensions.AI.AITool>>)factory.Invoke(null, new object[]
                    {
                        manager.Capabilities, true, CancellationToken.None
                    }));
                yield return WaitUntilComplete(discovered);
                Microsoft.Extensions.AI.AIFunction create = null;
                foreach (var tool in discovered.Result)
                    if (tool.Name == "livelink_create_empty_object")
                        create = (Microsoft.Extensions.AI.AIFunction)tool;
                Assert.IsNotNull(create, "Thread-pool discovery returned no Unity create-object tool.");

                Task<object> invoked = Task.Run(async () => await create.InvokeAsync(
                    new Microsoft.Extensions.AI.AIFunctionArguments
                    {
                        ["name"] = "thread-pool-created-object"
                    }, CancellationToken.None));
                yield return WaitUntilComplete(invoked);
                Assert.IsFalse(GetJsonBool(invoked.Result, "isError"));
                Assert.IsNotNull(GameObject.Find("thread-pool-created-object"));
            }
            finally
            {
                var created = GameObject.Find("thread-pool-created-object");
                if (created != null) UnityEngine.Object.DestroyImmediate(created);
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        [Test]
        public async Task EntityArguments_ReachTheProductionProfileGateForDenyAndAllow()
        {
            var host = new GameObject("entity profile capability tools");
            host.SetActive(false);
            var manager = host.AddComponent<LiveLinkManager>();
            host.SetActive(true);
            manager.EnsureInitialized();
            try
            {
                var adapter = typeof(EmbeddedAgentRuntime).Assembly;
                var factory = adapter.GetType("LiveLink.Agent.CapabilityToolFactory")
                    .GetMethod("CreateTools", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                var tools = (IReadOnlyList<Microsoft.Extensions.AI.AITool>)factory.Invoke(null, new object[]
                {
                    manager.Capabilities, true, CancellationToken.None
                });
                Microsoft.Extensions.AI.AIFunction create = null;
                foreach (var tool in tools)
                    if (tool.Name == "livelink_create_empty_object")
                        create = (Microsoft.Extensions.AI.AIFunction)tool;
                Assert.IsNotNull(create);

                System.Reflection.MethodInfo begin = null;
                foreach (var method in adapter.GetType("LiveLink.Agent.CapabilityAIFunction")
                    .GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public |
                        System.Reflection.BindingFlags.NonPublic))
                {
                    if (method.Name == "BeginSessionScope" && method.GetParameters().Length == 10) begin = method;
                }
                Assert.IsNotNull(begin);
                var profile = new AgentCapabilityProfile
                {
                    Allow = new[] { "livelink_create_empty_object" },
                    AllowStateMutation = true,
                    AllowedEntityIds = new[] { "robot-body" }
                };
                object[] scopeArguments =
                {
                    CapabilityOrigin.InProcess, "entity-tester", "default", true, true,
                    "robot", "operator", true, profile, null
                };
                using ((IDisposable)begin.Invoke(null, scopeArguments))
                {
                    object denied = await create.InvokeAsync(new Microsoft.Extensions.AI.AIFunctionArguments
                    {
                        ["name"] = "entity-denied-object",
                        ["uuid"] = "teacher-desk"
                    }, CancellationToken.None);
                    Assert.IsTrue(GetJsonBool(denied, "isError"));
                    Assert.AreEqual(CapabilityErrorCodes.PermissionDenied, GetJsonString(denied, "code"));
                }
                Assert.IsNull(GameObject.Find("entity-denied-object"));

                using ((IDisposable)begin.Invoke(null, scopeArguments))
                {
                    object allowed = await create.InvokeAsync(new Microsoft.Extensions.AI.AIFunctionArguments
                    {
                        ["name"] = "entity-allowed-object",
                        ["uuid"] = "robot-body"
                    }, CancellationToken.None);
                    Assert.IsFalse(GetJsonBool(allowed, "isError"), allowed.ToString());
                }
                Assert.IsNotNull(GameObject.Find("entity-allowed-object"));
            }
            finally
            {
                foreach (string name in new[] { "entity-denied-object", "entity-allowed-object" })
                {
                    var created = GameObject.Find(name);
                    if (created != null) UnityEngine.Object.DestroyImmediate(created);
                }
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        private static object GetJsonProperty(object json, string name)
        {
            return json.GetType().GetMethod("GetProperty", new[] { typeof(string) })
                .Invoke(json, new object[] { name });
        }

        private static string GetJsonString(object json, string name)
        {
            object property = GetJsonProperty(json, name);
            return (string)property.GetType().GetMethod("GetString", Type.EmptyTypes).Invoke(property, null);
        }

        private static bool GetJsonBool(object json, string name)
        {
            // Successful tool payloads are returned directly and need no synthetic error envelope.
            var arguments = new object[] { name, null };
            bool found = (bool)json.GetType().GetMethod("TryGetProperty", new[]
            {
                typeof(string), json.GetType().MakeByRefType()
            }).Invoke(json, arguments);
            if (!found) return false;
            return (bool)arguments[1].GetType().GetMethod("GetBoolean", Type.EmptyTypes)
                .Invoke(arguments[1], null);
        }

        [Test]
        public async Task CustomTurnClient_SupportsUnattendedStringStreaming()
        {
            GameObject host = CreateRuntime(out EmbeddedAgentRuntime runtime,
                "stream-reply");
            try
            {
                var updates = new List<string>();
                await foreach (Microsoft.Agents.AI.AgentResponseUpdate update in runtime.RunStreamingAsync(
                    "respond to the next message", CancellationToken.None))
                    updates.Add(update.Text);
                Assert.That(updates, Does.Contain("stream-reply"));
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [Test]
        public void ChatRouter_UnregisterRemovesHandlerButNotTheOtherManagers()
        {
            GameObject firstHost = new GameObject("first manager");
            GameObject secondHost = new GameObject("second manager");
            firstHost.SetActive(false);
            secondHost.SetActive(false);
            try
            {
                var first = firstHost.AddComponent<LiveLinkManager>();
                var second = secondHost.AddComponent<LiveLinkManager>();
                AgentChatRouter.Register(first, "first-agent", (_, __) => ChatText("first"));
                AgentChatRouter.Register(second, "second-agent", (_, __) => ChatText("second"));
                AgentChatRouter.Unregister(first, "FIRST-AGENT");
                Assert.IsNull(ChatStreamHandler(first));
                Assert.IsNotNull(ChatStreamHandler(second));
                AgentChatRouter.Register(first, "replacement-agent", (_, __) => ChatText("replacement"));
                Assert.IsNotNull(ChatStreamHandler(first));
                AgentChatRouter.Unregister(first, "replacement-agent");
                AgentChatRouter.Unregister(second, "second-agent");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(firstHost);
                UnityEngine.Object.DestroyImmediate(secondHost);
            }
        }

        private static async System.Collections.Generic.IAsyncEnumerable<string> ChatText(string value)
        {
            yield return value;
            await Task.CompletedTask;
        }

        private static Func<string, CancellationToken, System.Collections.Generic.IAsyncEnumerable<string>> ChatStreamHandler(LiveLinkManager manager)
        {
            return (Func<string, CancellationToken, System.Collections.Generic.IAsyncEnumerable<string>>)
                typeof(LiveLinkManager).GetField("_chatStreamHandler",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(manager);
        }

        private static GameObject CreateRuntime(out EmbeddedAgentRuntime runtime, string response)
        {
            var host = new GameObject("scripted streaming");
            host.SetActive(false);
            runtime = host.AddComponent<EmbeddedAgentRuntime>();
            runtime.SetAutoInitialize(false);
            runtime.SetAgentIdentity("streaming", "assistant");
            runtime.SetTurnClient(new ScriptedAgentTurnClient().WhenContains("next message", response));
            host.SetActive(true);
            return host;
        }

        [Test]
        public async Task MultiAgent_RegistersThreeAgentsAndOnlyTheRobotReceivesDirectMessage()
        {
            var host = new GameObject("Three agents");
            host.SetActive(false);
            var controller = host.AddComponent<MultiAgentController>();
            host.SetActive(true);
            try
            {
                Assert.AreEqual(3, controller.Host.Count);
                controller.SendOnlyToRobot();
                Assert.IsTrue(controller.LastRobotMessage.Contains("wave"));
                AgentResult student = await controller.ReadAsStudentAsync();
                Assert.AreEqual("student-read", student.Text);
                Assert.AreEqual("student", student.AgentId);
            }
            finally
            {
                host.SetActive(false);
                foreach (AgentRegistration registration in controller.Host.List())
                    UnityEngine.Object.DestroyImmediate((registration.Runtime as EmbeddedAgentRuntime).gameObject);
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        [Test]
        public async Task ScriptedTurnClient_PreservesSchemaFailure()
        {
            var host = new GameObject("Microsoft schema guard");
            host.SetActive(false);
            var runtime = host.AddComponent<EmbeddedAgentRuntime>();
            runtime.SetAutoInitialize(false);
            runtime.SetTurnClient(new ScriptedAgentTurnClient().WhenContains("anything", "{\"unrelated\":1}"));
            host.SetActive(true);
            try
            {
                AgentResult result = await ((IAgentRuntime)runtime).RunAsync(new AgentRequest
                {
                    Message = "anything",
                    ResponseSchema = new AgentResponseSchema
                    {
                        RequiredProperties = { "required_value" }
                    }
                }, CancellationToken.None);
                Assert.IsFalse(result.Success);
                Assert.That(result.Error, Does.Contain("required_value"));
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        private sealed class TokenTurnClient : IAgentTurnClient
        {
            public int Calls { get; private set; }

            public Task<AgentTurnOutput> RunAsync(AgentTurnInput input, CancellationToken cancellationToken)
            {
                Calls++;
                return Task.FromResult(new AgentTurnOutput
                {
                    Text = "The English reply remains available after the budget is exhausted.",
                    OutputJson = "{\"summary\":\"preserved\"}",
                    TotalTokens = 9
                });
            }
        }

        [Test]
        public async Task PerTurnTokenBudget_PreservesReplyAndResetsForTheNextRequest()
        {
            var host = new GameObject("per-request execution budget");
            host.SetActive(false);
            host.AddComponent<LiveLinkManager>();
            var runtime = host.AddComponent<EmbeddedAgentRuntime>();
            var client = new TokenTurnClient();
            runtime.SetAutoInitialize(false);
            runtime.SetTurnClient(client);
            host.SetActive(true);
            try
            {
                IAgentRuntime agent = runtime;
                for (int turn = 0; turn < 2; turn++)
                {
                    AgentResult result = await agent.RunAsync(new AgentRequest
                    {
                        Message = "Return the complete explanation",
                        Policy = new AgentRunPolicy { MaxTokens = 4 }
                    }, CancellationToken.None);
                    Assert.IsFalse(result.Success);
                    Assert.AreEqual("budget_exhausted", result.FinishReason);
                    Assert.AreEqual("Token budget exhausted.", result.Error);
                    Assert.AreEqual("The English reply remains available after the budget is exhausted.", result.Text);
                    Assert.AreEqual("{\"summary\":\"preserved\"}", result.OutputJson);
                    Assert.AreEqual(9, result.Usage.TotalTokens);
                }
                Assert.AreEqual(2, client.Calls, "A request policy must not consume the next request's token budget.");
            }
            finally { UnityEngine.Object.DestroyImmediate(host); }
        }

        [Test]
        public void ProfileInterceptor_DeniesRestrictedEntityAndCapability()
        {
            var interceptor = new AgentProfileInterceptor(_ => new AgentCapabilityProfile
            {
                Allow = new[] { "delete_object" },
                AllowStateMutation = true,
                AllowedEntityIds = new[] { "robot-body" }
            });
            var context = new CapabilityInterceptContext
            {
                Descriptor = new CapabilityDescriptor { Id = "delete_object", Effect = CapabilityEffect.StateMutation },
                CallContext = new CapabilityCallContext
                {
                    AgentId = "robot",
                    Entity = new EntityRef { EntityId = "teacher-desk" }
                }
            };
            Assert.AreEqual(CapabilityInterceptKind.Deny, interceptor.Evaluate(context).Kind);
        }
    }
}
