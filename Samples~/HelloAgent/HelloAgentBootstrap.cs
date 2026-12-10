using LiveLink.Agent;
using UnityEngine;

namespace LiveLink.Samples
{
    public sealed class HelloAgentBootstrap : MonoBehaviour
    {
        [SerializeField]
        private EmbeddedAgentRuntime _runtime;

        [SerializeField]
        private AgentChatPanel _panel;

        [SerializeField]
        private bool _useScriptedClient = true;

        private void Awake()
        {
            if (_runtime == null)
                _runtime = GetComponent<EmbeddedAgentRuntime>();
            if (_panel == null)
                _panel = GetComponent<AgentChatPanel>();
            if (_panel != null)
                _panel.SetRuntime(_runtime);
            if (_useScriptedClient && _runtime != null)
            {
                _runtime.SetAutoInitialize(false);
                _runtime.SetTurnClient(new ScriptedAgentTurnClient()
                    .WhenContains("scene", "The scene has a ground plane and a camera."));
            }
        }
    }
}
