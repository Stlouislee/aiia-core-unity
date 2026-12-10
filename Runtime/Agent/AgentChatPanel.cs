using System.Collections.Generic;
using UnityEngine;

namespace LiveLink.Agent
{
    /// <summary>
    /// Player-safe chat panel. It uses IMGUI so the sample does not require uGUI or UI Toolkit.
    /// </summary>
    [AddComponentMenu("LiveLink/Agent Chat Panel")]
    public sealed class AgentChatPanel : MonoBehaviour
    {
        [SerializeField]
        private EmbeddedAgentRuntime _runtime;

        [SerializeField]
        private bool _visible = true;

        private readonly List<string> _lines = new List<string>();
        private string _draft = string.Empty;
        private Vector2 _scroll;
        private EmbeddedAgentRuntime _subscribedRuntime;

        public void SetRuntime(EmbeddedAgentRuntime runtime)
        {
            Unsubscribe();
            _runtime = runtime;
            if (enabled) Subscribe();
        }

        private void OnEnable() { Subscribe(); }

        private void OnDisable() { Unsubscribe(); }

        private void OnDestroy() { Unsubscribe(); }

        private void Subscribe()
        {
            if (_subscribedRuntime == _runtime) return;
            _subscribedRuntime = _runtime;
            if (_subscribedRuntime == null) return;
            _subscribedRuntime.OnResponseReceived.AddListener(OnResponse);
            _subscribedRuntime.OnError.AddListener(OnError);
        }

        private void Unsubscribe()
        {
            if (_subscribedRuntime == null) return;
            _subscribedRuntime.OnResponseReceived.RemoveListener(OnResponse);
            _subscribedRuntime.OnError.RemoveListener(OnError);
            _subscribedRuntime = null;
        }

        private void OnResponse(string text)
        {
            _lines.Add("agent: " + text);
        }

        private void OnError(string text)
        {
            _lines.Add("error: " + text);
        }

        private void OnGUI()
        {
            if (!_visible || _runtime == null) return;
            GUILayout.BeginArea(new Rect(12, 12, 420, 280), GUI.skin.box);
            GUILayout.Label("AIIA Agent Chat — " + _runtime.AgentId);
            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(180));
            for (int i = 0; i < _lines.Count; i++)
                GUILayout.Label(_lines[i]);
            GUILayout.EndScrollView();
            GUILayout.BeginHorizontal();
            _draft = GUILayout.TextField(_draft, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Send", GUILayout.Width(72)) && !string.IsNullOrWhiteSpace(_draft))
            {
                string message = _draft.Trim();
                _draft = string.Empty;
                _lines.Add("you: " + message);
                _runtime.StartTurn(message);
            }
            if (_runtime.IsStreaming && GUILayout.Button("Stop", GUILayout.Width(72)))
                _runtime.CancelTurn();
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }
    }
}
