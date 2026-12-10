using LiveLink.Agent;
using UnityEditor;
using UnityEngine;

namespace LiveLink.EditorTools
{
    public static class HelloAgentSetupMenu
    {
        [MenuItem("LiveLink/Samples/Create Hello Agent")]
        public static void Create()
        {
            var root = new GameObject("Hello Agent");
            root.AddComponent<LiveLinkManager>();
            var runtime = root.AddComponent<EmbeddedAgentRuntime>();
            var panel = root.AddComponent<AgentChatPanel>();
            panel.SetRuntime(runtime);
            root.AddComponent<AgentPlatformLifecycle>().SetRuntime(runtime);
            Selection.activeGameObject = root;
            Debug.Log("Hello Agent created. Assign an AgentRuntimeConfig, or enable a scripted turn client for a keyless demo.");
        }
    }
}
