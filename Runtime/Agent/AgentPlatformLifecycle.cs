using UnityEngine;

namespace LiveLink.Agent
{
    /// <summary>
    /// Pauses an in-flight turn when the app is backgrounded. It does not claim a device was tested.
    /// </summary>
    [AddComponentMenu("LiveLink/Agent Platform Lifecycle")]
    public sealed class AgentPlatformLifecycle : MonoBehaviour
    {
        [SerializeField]
        private EmbeddedAgentRuntime _runtime;

        [SerializeField]
        private bool _cancelTurnOnPause = true;

        public int PauseCount { get; private set; }
        public int ResumeCount { get; private set; }

        public void SetRuntime(EmbeddedAgentRuntime runtime)
        {
            _runtime = runtime;
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused)
            {
                PauseCount++;
                if (_cancelTurnOnPause && _runtime != null && _runtime.IsStreaming)
                    _runtime.CancelTurn();
            }
            else
            {
                ResumeCount++;
            }
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (!hasFocus && _cancelTurnOnPause && _runtime != null && _runtime.IsStreaming)
                _runtime.CancelTurn();
        }
    }
}
