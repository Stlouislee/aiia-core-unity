using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Agent;
using AIIA.Core.Capabilities;
using LiveLink.Agent;
using UnityEngine;

namespace LiveLink.Samples
{
    /// <summary>Three identities on one runtime host, one profile interceptor and one local mailbox.</summary>
    public sealed class MultiAgentController : MonoBehaviour
    {
        [SerializeField] private LiveLinkManager _manager;
        [SerializeField] private AgentMessageBusBehaviour _messages;
        private readonly AgentHost _host = new AgentHost();
        private readonly Dictionary<string, AgentCapabilityProfile> _profiles =
            new Dictionary<string, AgentCapabilityProfile>(System.StringComparer.OrdinalIgnoreCase);
        private AgentRegistration _student;
        private bool _busy;
        private readonly List<GameObject> _ownedAgents = new List<GameObject>();
        private System.IDisposable _robotSubscription;

        public AgentHost Host => _host;
        public string LastStudentAnswer { get; private set; }
        public string LastRobotMessage { get; private set; }

        private void Awake()
        {
            if (_manager == null) _manager = GetComponent<LiveLinkManager>();
            if (_messages == null) _messages = GetComponent<AgentMessageBusBehaviour>();
            if (_manager == null) _manager = gameObject.AddComponent<LiveLinkManager>();
            if (_messages == null) _messages = gameObject.AddComponent<AgentMessageBusBehaviour>();
            RegisterAgents();
            _manager.AddInterceptor(new AgentProfileInterceptor(id =>
                id != null && _profiles.ContainsKey(id) ? _profiles[id] : null));
            _robotSubscription = _messages.Bus.Subscribe("robot", message => LastRobotMessage = message.PayloadJson);
        }

        private void RegisterAgents()
        {
            foreach (string id in new[] { "teacher", "student", "robot" })
            {
                var definition = new AgentDefinition
                {
                    AgentId = id,
                    RoleId = id == "teacher" ? "instructor" : id == "student" ? "learner" : "actuator",
                    Profile = new AgentCapabilityProfile
                    {
                        Allow = new List<string> { "read_scene_info" },
                        AllowStateMutation = false,
                        AllowedEntityIds = id == "robot"
                            ? new List<string> { "robot-body" } : new List<string>()
                    }
                };
                _profiles[id] = definition.Profile;
                var runtime = CreateAgent(definition.AgentId);
                _host.Register(definition, runtime);
                if (id == "student") _student = new AgentRegistration { Definition = definition, Runtime = runtime };
            }
        }

        private EmbeddedAgentRuntime CreateAgent(string id)
        {
            var host = new GameObject("Agent-" + id);
            host.transform.SetParent(transform, false);
            _ownedAgents.Add(host);
            var runtime = host.AddComponent<EmbeddedAgentRuntime>();
            runtime.SetAutoInitialize(false);
            runtime.SetLiveLinkManager(_manager);
            runtime.SetAgentIdentity(id, id);
            runtime.SetCapabilityProfile(_profiles[id]);
            runtime.SetTurnClient(new ScriptedAgentTurnClient().WhenContains("read", id + "-read"));
            return runtime;
        }

        public async Task<AgentResult> ReadAsStudentAsync(CancellationToken cancellationToken = default)
        {
            if (_busy || _student == null) return null;
            _busy = true;
            try
            {
                AgentResult result = await _student.Runtime.RunAsync(new AgentRequest
                {
                    AgentId = "student", Message = "read the desk", SessionId = "shared-lesson"
                }, cancellationToken);
                LastStudentAnswer = result.Text;
                return result;
            }
            finally { _busy = false; }
        }

        public void SendOnlyToRobot()
        {
            _messages.Publish("teacher", "robot", "command", "{\"command\":\"wave\"}");
        }

        private void OnDestroy()
        {
            _robotSubscription?.Dispose();
            _robotSubscription = null;
            foreach (GameObject agentHost in _ownedAgents)
            {
                if (agentHost != null)
                {
                    var runtime = agentHost.GetComponent<EmbeddedAgentRuntime>();
                    AgentRegistration registration;
                    if (runtime != null && _host.TryGet(runtime.AgentId, out registration))
                        _host.Unregister(runtime.AgentId);
                    Destroy(agentHost);
                }
            }
            _ownedAgents.Clear();
        }

        private void OnGUI()
        {
            GUILayout.Label(_host.Count + " agents share one LiveLinkManager.");
            if (GUILayout.Button("Student: read the desk")) _ = ReadAsStudentAsync();
            if (GUILayout.Button("Message robot")) SendOnlyToRobot();
            if (LastStudentAnswer != null) GUILayout.Label("Student: " + LastStudentAnswer);
            if (LastRobotMessage != null) GUILayout.Label("Robot: " + LastRobotMessage);
        }
    }
}
