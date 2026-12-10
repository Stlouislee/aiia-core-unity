using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Actions;
using AIIA.Core.Agent;
using AIIA.Core.Capabilities;
using LiveLink;
using LiveLink.Agent;
using UnityEngine;

namespace LiveLink.Samples
{
    /// <summary>Unity-side plan/approval/apply/undo walkthrough, not an editor window.</summary>
    public sealed class SceneDesignCopilotController : MonoBehaviour
    {
        [SerializeField] private EmbeddedAgentRuntime _runtime;
        [SerializeField] private LiveLinkManager _manager;

        private ScenePlan _plan;
        private readonly List<GameObject> _spawned = new List<GameObject>();
        private string _status = "Import the sample, then propose a plan.";
        private bool _busy;

        private void Awake()
        {
            if (_manager == null) _manager = GetComponent<LiveLinkManager>();
            if (_runtime == null) _runtime = GetComponent<EmbeddedAgentRuntime>();
            if (_manager == null) _manager = gameObject.AddComponent<LiveLinkManager>();
            if (_runtime != null)
            {
                _runtime.SetLiveLinkManager(_manager);
                _runtime.SetAgentIdentity("scene-designer", "copilot");
            }
        }


        public async Task<bool> ProposeAsync(CancellationToken cancellationToken = default)
        {
            if (_busy || _runtime == null) return false;
            _busy = true;
            try
            {
                AgentResult result = await ((IAgentRuntime)_runtime).RunAsync(new AgentRequest
                {
                    AgentId = "scene-designer",
                    Message = "Propose a room with one table.",
                    ResponseSchema = new AgentResponseSchema
                    {
                        Name = "scene_plan",
                        RequiredProperties = new List<string> { "summary", "operations" }
                    }
                }, cancellationToken);
                if (!result.Success)
                {
                    _status = result.Error ?? "The agent did not produce a plan.";
                    return false;
                }
                if (!StructuredOutput.TryDeserialize(result.OutputJson ?? result.Text, out _plan, out string error))
                {
                    _status = error;
                    return false;
                }
                _status = "Approve \"" + _plan.Summary + "\" before applying it.";
                return true;
            }
            finally { _busy = false; }
        }

        /// <summary>Application approval is required here; no agent call can approve itself.</summary>
        public async Task<ActionHandle> ApproveAndApplyAsync(bool approved, CancellationToken cancellationToken = default)
        {
            if (!approved || _plan == null || _plan.Operations == null || _plan.Operations.Count == 0) return null;
            if (_busy) return null;
            foreach (string operation in _plan.Operations)
            {
                if (!operation.StartsWith("spawn_", StringComparison.Ordinal))
                    throw new InvalidOperationException("Unsupported plan operation: " + operation);
            }
            _busy = true;
            var operationText = string.Join(";", _plan.Operations);
            try
            {
                ActionHandle pending = _manager.Actions.Start(
                    "apply_plan", "scene", operationText, ExecuteOperationAsync, cancellationToken);
                ActionHandle result = await ReferenceScenarios.WaitAsync(
                    _manager.Actions, pending.ActionId, cancellationToken);
                _status = result.State == ActionState.Succeeded
                    ? "Applied " + _spawned.Count + " object(s)." : result.Error;
                return result;
            }
            finally { _busy = false; }
        }

        public void Undo()
        {
            // This is the plan journal. Every spawned object is authored only after approval.
            foreach (GameObject created in _spawned)
            {
                if (created != null) Destroy(created);
            }
            _spawned.Clear();
            _status = "Undone.";
        }

        private async Task<string> ExecuteOperationAsync(ActionExecutionContext context)
        {
            // Marshal the Unity edit through the same CapabilityRuntime as other callers.
            foreach (string operation in context.ArgumentsJson.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                string objectName = operation.Substring("spawn_".Length);
                var arguments = new JObjectArguments("name", "copilot-" + objectName);
                CapabilityResult spawned = await _manager.Capabilities.InvokeAsync(new CapabilityRequest
                {
                    Id = "livelink_create_empty_object",
                    ArgumentsJson = arguments.Json,
                    Context = CapabilityCallContext.CreateInProcess(allowStateMutation: true, allowExternalSideEffects: false)
                }, context.CancellationToken);
                if (!spawned.Success) throw new InvalidOperationException(spawned.ErrorMessage);
                var output = Newtonsoft.Json.Linq.JObject.Parse(spawned.OutputJson);
                int instanceId = output["data"]?["instance_id"]?.ToObject<int>() ?? 0;
                GameObject created = null;
                foreach (GameObject candidate in UnityEngine.Object.FindObjectsByType<GameObject>(FindObjectsSortMode.None))
                {
                    if (candidate.GetInstanceID() == instanceId) { created = candidate; break; }
                }
                if (instanceId == 0 || created == null)
                    throw new InvalidOperationException("Unity did not return the created instance id.");
                _spawned.Add(created);
            }
            return "{\"applied\":true}";
        }

        private sealed class ScenePlan
        {
            public string Summary { get; set; }
            public List<string> Operations { get; set; }
        }

        private sealed class JObjectArguments
        {
            public JObjectArguments(string key, string value)
            {
                Json = new Newtonsoft.Json.Linq.JObject { [key] = value }.ToString(Newtonsoft.Json.Formatting.None);
            }
            public readonly string Json;
        }

        private void OnGUI()
        {
            GUILayout.Label(_status);
            GUI.enabled = !_busy;
            if (GUILayout.Button("Propose")) _ = ProposeAsync();
            GUI.enabled = _plan != null && !_busy;
            if (GUILayout.Button("Approve and apply")) _ = ApproveAndApplyAsync(true);
            if (GUILayout.Button("Undo")) Undo();
            GUI.enabled = true;
        }
    }
}
