using System.Collections;
using System.Threading;
using AIIA.Core.Agent;
using LiveLink.Agent;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace LiveLink.PlayMode.Tests
{
    public sealed class HelloAgentPlayModeTests
    {
        [UnityTest]
        public IEnumerator ScriptedTurn_ReturnsResponseWithoutAnApiKey()
        {
            var host = new GameObject("Hello Agent");
            host.SetActive(false);
            EmbeddedAgentRuntime runtime = host.AddComponent<EmbeddedAgentRuntime>();
            AgentChatPanel panel = host.AddComponent<AgentChatPanel>();
            runtime.SetAutoInitialize(false);
            runtime.SetAgentIdentity("hello", "assistant");
            runtime.SetTurnClient(new ScriptedAgentTurnClient()
                .WhenContains("scene", "The scene has a camera."));
            host.SetActive(true);
            panel.SetRuntime(runtime);

            IAgentRuntime agent = runtime;
            var task = agent.RunAsync(new AgentRequest
            {
                AgentId = "hello",
                Message = "describe the scene"
            }, CancellationToken.None);
            float deadline = Time.realtimeSinceStartup + 5f;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline)
                yield return null;

            Assert.IsTrue(task.IsCompleted, "Scripted turn did not finish.");
            Assert.IsNull(task.Exception);
            Assert.IsTrue(task.Result.Success, task.Result.Error);
            Assert.AreEqual("hello", task.Result.AgentId);
            Assert.AreEqual("The scene has a camera.", task.Result.Text);

            Object.Destroy(host);
        }

        [UnityTest]
        public IEnumerator RunAsyncString_StillReturnsTheScriptedResponse()
        {
            var host = new GameObject("Hello Agent");
            host.SetActive(false);
            EmbeddedAgentRuntime runtime = host.AddComponent<EmbeddedAgentRuntime>();
            runtime.SetAutoInitialize(false);
            runtime.SetAgentIdentity("hello", "assistant");
            runtime.SetTurnClient(new ScriptedAgentTurnClient()
                .WhenContains("scene", "The scene has a camera."));
            host.SetActive(true);

            var task = runtime.RunAsync("describe the scene");
            float deadline = Time.realtimeSinceStartup + 5f;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline)
                yield return null;

            Assert.IsTrue(task.IsCompleted, "RunAsync(string) did not finish.");
            Assert.IsNull(task.Exception);
            Assert.AreEqual("The scene has a camera.", task.Result.Text);
            Assert.AreEqual("hello", task.Result.AgentId);
            Object.Destroy(host);
        }
    }
}
