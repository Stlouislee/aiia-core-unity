using System;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Agent;
using LiveLink.Agent;
using UnityEngine;

public sealed class AIIAAndroidAgentTurnSmoke : MonoBehaviour
{
    private async void Start()
    {
#if UNITY_ANDROID && ENABLE_IL2CPP && !UNITY_EDITOR
        string runId = null;
        try
        {
            using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
                runId = intent.Call<string>("getStringExtra", "aiia_smoke_run_id");

            if (!Guid.TryParseExact(runId, "N", out _))
                throw new InvalidOperationException("Missing validation run ID in the Android launch intent.");

            await RunTurnAsync(runId);
            Debug.Log("AIIA_ANDROID_AGENT_TURN_PASS: run=" + runId);
        }
        catch (Exception error)
        {
            Debug.LogError("AIIA_ANDROID_AGENT_TURN_FAIL: run=" + runId + " " + error);
        }
#else
        await Task.CompletedTask;
#endif
    }

    private static async Task RunTurnAsync(string runId)
    {
        const string expectedReply = "The scene has a ground plane and a camera.";
        var host = new GameObject("Scripted Android agent");
        host.SetActive(false);
        var runtime = host.AddComponent<EmbeddedAgentRuntime>();
        runtime.SetAutoInitialize(false);
        runtime.SetAgentIdentity("android-smoke", "assistant");
        var client = new ScriptedAgentTurnClient().WhenContains("describe the scene", expectedReply);
        runtime.SetTurnClient(client);
        host.SetActive(true);

        try
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                AgentResult result = await ((IAgentRuntime)runtime).RunAsync(new AgentRequest
                {
                    AgentId = "android-smoke",
                    SessionId = "device-validation",
                    RunId = runId,
                    Message = "describe the scene"
                }, timeout.Token);

                if (!result.Success || result.Text != expectedReply || result.RunId != runId ||
                    result.AgentId != "android-smoke" || result.SessionId != "device-validation" ||
                    client.Observed.Count != 1)
                    throw new InvalidOperationException("Unexpected scripted agent result: " + result.Error);
            }
        }
        finally
        {
            Destroy(host);
        }
    }
}
