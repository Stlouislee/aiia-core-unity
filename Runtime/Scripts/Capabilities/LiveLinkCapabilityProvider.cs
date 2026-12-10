using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Actions;
using AIIA.Core.Capabilities;
using LiveLink.Network;
using LiveLink.Tools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace LiveLink.Capabilities
{
    /// <summary>
    /// Unity capability implementation backed by the existing LiveLink execution kernel.
    /// No sockets, HTTP serialization or MCP health checks are involved in this provider.
    /// </summary>
    public sealed class LiveLinkCapabilityProvider : ICapabilityProvider
    {
        private readonly LiveLinkManager _manager;
        private readonly MCPToolHandler _executionKernel;
        private readonly LiveLinkSceneCapabilityService _sceneService;

        internal LiveLinkCapabilityProvider(LiveLinkManager manager, MCPToolHandler executionKernel)
        {
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _executionKernel = executionKernel ?? throw new ArgumentNullException(nameof(executionKernel));
            _sceneService = new LiveLinkSceneCapabilityService(manager.Scanner);
        }

        public IReadOnlyList<CapabilityDescriptor> GetCapabilities()
        {
            if (!MainThreadDispatcher.IsMainThread)
            {
                throw new InvalidOperationException(
                    "Unity capability discovery must run on the main thread. Use EmbeddedAgentRuntime's tool factory or an explicit main-thread dispatcher. Returning an empty list would hide a discovery failure as missing capabilities.");
            }
            return DiscoverOnMainThread();
        }

        public Task<CapabilityResult> InvokeAsync(
            CapabilityRequest request,
            CancellationToken cancellationToken)
        {
            if (request == null)
                return Task.FromResult(CapabilityResult.Error(
                    CapabilityErrorCodes.InvalidRequest, "Capability request is required."));

            if (!MainThreadDispatcher.IsMainThread)
            {
                return _manager.PlatformServices.Scheduler.ExecuteAsync(
                    ct => InvokeOnMainThreadAsync(request, ct), cancellationToken);
            }
            return InvokeOnMainThreadAsync(request, cancellationToken);
        }

        internal CapabilityPolicyDecision Authorize(
            CapabilityDescriptor descriptor,
            CapabilityCallContext context)
        {
            // Dynamic tools retain their existing category/tag/visibility/allow/deny policy in
            // addition to the runtime's effect policy. Built-in tools use effect permissions.
            if (_executionKernel.TryGetDynamicTool(descriptor.Id, out LiveLinkToolDescriptor dynamicTool))
            {
                LiveLinkToolConsumer consumer = context != null &&
                    context.Origin == CapabilityOrigin.InProcess
                    ? LiveLinkToolConsumer.EmbeddedAgent
                    : LiveLinkToolConsumer.External;

                if (!_manager.BuildDynamicToolExposurePolicy().IsToolVisible(dynamicTool, consumer))
                {
                    return CapabilityPolicyDecision.Deny(
                        "Capability '" + descriptor.Id + "' is unavailable for this caller.");
                }
            }
            return CapabilityPolicyDecision.Allow();
        }

        private IReadOnlyList<CapabilityDescriptor> DiscoverOnMainThread()
        {
            // Discover through both legacy trust views, then let the runtime's trusted context
            // policy select the actual list. This avoids baking a transport header into identity.
            var byId = new Dictionary<string, CapabilityDescriptor>(StringComparer.OrdinalIgnoreCase);
            DiscoverForConsumer(LiveLinkToolConsumer.External, byId);
            IReadOnlyList<LiveLinkToolDescriptor> dynamicTools = _executionKernel.GetDiscoveredDynamicTools();
            foreach (LiveLinkToolDescriptor dynamicTool in dynamicTools)
            {
                if (byId.ContainsKey(dynamicTool.Name)) continue;
                byId.Add(dynamicTool.Name, new CapabilityDescriptor
                {
                    Id = dynamicTool.Name,
                    Description = dynamicTool.Description ?? string.Empty,
                    InputSchema = dynamicTool.InputSchema?.ToString(Formatting.None)
                        ?? "{\"type\":\"object\",\"properties\":{}}",
                    Affinity = dynamicTool.RequiresMainThread ? ExecutionAffinity.MainThread : ExecutionAffinity.Any,
                    Effect = dynamicTool.IsMutation ? CapabilityEffect.StateMutation : CapabilityEffect.ReadOnly,
                    ProviderId = "unity-dynamic"
                });
            }
            IReadOnlyList<CapabilityDescriptor> sceneCapabilities = _sceneService.Describe();
            foreach (CapabilityDescriptor descriptor in sceneCapabilities)
                byId[descriptor.Id] = descriptor;
            foreach (InstanceActionRegistration action in _manager.InstanceActions.List())
            {
                byId[action.CapabilityId] = new CapabilityDescriptor
                {
                    Id = action.CapabilityId,
                    Description = action.Description ?? action.ActionId,
                    InputSchema = action.InputSchema ?? "{\"type\":\"object\",\"properties\":{}}",
                    Affinity = ExecutionAffinity.MainThread,
                    Effect = action.IsMutation ? CapabilityEffect.StateMutation : CapabilityEffect.ReadOnly,
                    ProviderId = "unity-instance-action"
                };
            }
            byId["get_action_status"] = new CapabilityDescriptor
            {
                Id = "get_action_status",
                Description = "Read the status of a previously started action by action_id.",
                InputSchema = "{\"type\":\"object\",\"properties\":{\"action_id\":{\"type\":\"string\"}},\"required\":[\"action_id\"]}",
                Effect = CapabilityEffect.ReadOnly,
                ProviderId = "unity-action-runtime"
            };
            byId["cancel_action"] = new CapabilityDescriptor
            {
                Id = "cancel_action",
                Description = "Cancel a running action by its required action_id.",
                InputSchema = "{\"type\":\"object\",\"properties\":{\"action_id\":{\"type\":\"string\"}},\"required\":[\"action_id\"]}",
                Effect = CapabilityEffect.StateMutation,
                ProviderId = "unity-action-runtime"
            };
            return new List<CapabilityDescriptor>(byId.Values);
        }

        private void DiscoverForConsumer(
            LiveLinkToolConsumer consumer,
            IDictionary<string, CapabilityDescriptor> destination)
        {
            using (LiveLinkMcpRequestContext.PushConsumer(consumer))
            {
                MCPResponse response = _executionKernel.HandleRequest(new MCPRequest
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Method = "tools/list",
                    Params = new JObject()
                });

                JObject result = response?.Result == null ? null : JObject.FromObject(response.Result);
                JArray tools = result?["tools"] as JArray;
                if (tools == null) return;

                foreach (JToken token in tools)
                {
                    string id = token["name"]?.ToString();
                    if (string.IsNullOrWhiteSpace(id) || destination.ContainsKey(id)) continue;
                    bool readOnly = token["annotations"]?["readOnlyHint"]?.Value<bool>() ?? false;
                    destination.Add(id, new CapabilityDescriptor
                    {
                        Id = id,
                        Version = "1.0",
                        Description = token["description"]?.ToString() ?? string.Empty,
                        InputSchema = (token["inputSchema"] as JObject)?.ToString(Formatting.None)
                            ?? "{\"type\":\"object\",\"properties\":{}}",
                        Affinity = ExecutionAffinity.MainThread,
                        Effect = readOnly ? CapabilityEffect.ReadOnly : CapabilityEffect.StateMutation,
                        ProviderId = "unity"
                    });
                }
            }
        }

        private async Task<CapabilityResult> InvokeOnMainThreadAsync(
            CapabilityRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CapabilityResult actionResult = TryInvokeAction(request, cancellationToken);
            if (actionResult != null) return actionResult;
            var arguments = string.IsNullOrWhiteSpace(request.ArgumentsJson)
                ? new JObject()
                : JObject.Parse(request.ArgumentsJson);
            if (string.Equals(request.Id, LiveLinkSceneCapabilityService.ReadId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(request.Id, LiveLinkSceneCapabilityService.DeltaId, StringComparison.OrdinalIgnoreCase))
            {
                return await _sceneService.InvokeAsync(request.Id, arguments, cancellationToken)
                    .ConfigureAwait(true);
            }

            CapabilityResult readResult = TryReadResource(request.Id, arguments);
            if (readResult != null) return readResult;

            if (string.Equals(request.Id, "spawn_gltf", StringComparison.OrdinalIgnoreCase))
            {
                CapabilityResult assetResult = await LiveLinkGltfCapabilityAdapter.ExecuteCapabilityAsync(
                    _manager, arguments, cancellationToken).ConfigureAwait(true);
                return _sceneService.AttachCommittedRevision(assetResult);
            }

            if (_executionKernel.TryGetDynamicTool(request.Id, out LiveLinkToolDescriptor dynamicTool))
            {
                try
                {
                    object dynamicResult = await LiveLinkToolInvoker.InvokeAsync(
                        dynamicTool, arguments, cancellationToken).ConfigureAwait(true);
                    var output = new JObject
                    {
                        ["message"] = "Dynamic tool invocation completed.",
                        ["data"] = dynamicResult == null ? JValue.CreateNull() : JToken.FromObject(dynamicResult)
                    };
                    cancellationToken.ThrowIfCancellationRequested();
                    CapabilityResult dynamicResultEnvelope = CapabilityResult.Ok(output.ToString(Formatting.None));
                    return dynamicTool.IsMutation
                        ? _sceneService.AttachCommittedRevision(dynamicResultEnvelope)
                        : dynamicResultEnvelope;
                }
                catch (Exception ex)
                {
                    MainThreadDispatcher.LogErrorSafe(
                        "[LiveLink] Dynamic capability '" + request.Id + "' failed: " + ex);
                    if (dynamicTool.IsMutation)
                        return CapabilityResult.Unknown(CapabilityErrorCodes.OutcomeUnknown,
                            "The mutation tool may have changed the scene before failing: " + ex.Message);
                    if (ex is OperationCanceledException) throw;
                    return CapabilityResult.Error(
                        CapabilityErrorCodes.ExecutionFailed,
                        ex.GetType().Name + ": " + ex.Message);
                }
            }

            CommandPacket command = MapToolToCommand(request.Id, arguments);
            if (command != null)
            {
                ResponsePacket response = _manager.ExecuteCommandInternal(command);
                var output = new JObject
                {
                    ["message"] = response.Message,
                    ["data"] = response.Data != null ? (JToken)response.Data : JValue.CreateNull()
                };
                if (!response.Success)
                {
                    if (response.OutcomeUnknown)
                        return CapabilityResult.Unknown(CapabilityErrorCodes.OutcomeUnknown, response.Message,
                            output.ToString(Formatting.None));
                    return CapabilityResult.Error(
                        CapabilityErrorCodes.ExecutionFailed,
                        response.Message,
                        output.ToString(Formatting.None));
                }

                CapabilityResult commandResult = CapabilityResult.Ok(output.ToString(Formatting.None));
                return IsSceneMutation(request.Id)
                    ? _sceneService.AttachCommittedRevision(commandResult)
                    : commandResult;
            }

            return CapabilityResult.Error(
                CapabilityErrorCodes.NotFound,
                "Capability '" + request.Id + "' is not implemented by the Unity provider.");
        }

        private CapabilityResult TryReadResource(string toolName, JObject arguments)
        {
            if (!IsReadTool(toolName)) return null;
            if (_manager.ResourceProvider == null)
                return CapabilityResult.Error(CapabilityErrorCodes.Unavailable, "Resource provider is not initialized.");

            int instanceId = GetInt(arguments, "instance_id", 0);
            string uuid = GetString(arguments, "uuid", null);
            bool needsObject = toolName == "read_object" || toolName == "read_object_components" ||
                toolName == "read_component_snapshot";
            if (needsObject)
            {
                if (!string.IsNullOrEmpty(uuid))
                {
                    GameObject target = _manager.Scanner.GetGameObjectByUUID(uuid);
                    if (target == null)
                        return CapabilityResult.Error("resource_not_found", "Object not found: " + uuid);
                    instanceId = target.GetInstanceID();
                }
                if (instanceId == 0)
                    return CapabilityResult.Error(CapabilityErrorCodes.InvalidRequest,
                        "Provide either 'uuid' or 'instance_id'");
            }

            string uri;
            string message;
            switch (toolName)
            {
                case "read_scene_info":
                    uri = "unity://scene/active";
                    message = "Read active scene information";
                    break;
                case "read_scene_hierarchy":
                    uri = "unity://scene/hierarchy?root=" + Uri.EscapeDataString(GetString(arguments, "root", "/")) +
                        "&depth=" + GetInt(arguments, "depth", 2);
                    message = "Read scene hierarchy";
                    break;
                case "read_object":
                    uri = "unity://go/" + instanceId;
                    message = "Read object metadata";
                    break;
                case "read_object_components":
                    uri = "unity://go/" + instanceId + "/components";
                    message = "Read object components";
                    break;
                case "read_component_snapshot":
                    string componentType = GetString(arguments, "component_type", null);
                    if (string.IsNullOrEmpty(componentType))
                        return CapabilityResult.Error(CapabilityErrorCodes.InvalidRequest, "component_type is required");
                    uri = "unity://component/" + instanceId + "/" + Uri.EscapeDataString(componentType);
                    message = "Read component snapshot";
                    break;
                case "read_selection":
                    uri = "unity://selection";
                    message = "Read current editor selection";
                    break;
                case "read_recent_events":
                    uri = "unity://events/recent?count=" + GetInt(arguments, "count", 50);
                    message = "Read recent scene events";
                    break;
                default:
                    return null;
            }

            object data = _manager.ResourceProvider.ReadResource(uri);
            if (data == null)
                return CapabilityResult.Error("resource_not_found", "Resource not found: " + uri);

            var output = new JObject
            {
                ["message"] = message,
                ["uri"] = uri,
                ["data"] = JToken.FromObject(data)
            };
            if (needsObject)
            {
                if (!string.IsNullOrEmpty(uuid)) output["uuid"] = uuid;
                output["instance_id"] = instanceId;
            }
            return CapabilityResult.Ok(output.ToString(Formatting.None));
        }

        private static bool IsSceneMutation(string toolName)
        {
            switch (toolName)
            {
                case "spawn_object":
                case "transform_object":
                case "delete_object":
                case "rename_object":
                case "set_parent":
                case "set_active":
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsReadTool(string toolName)
        {
            return toolName == "read_scene_info" || toolName == "read_scene_hierarchy" ||
                toolName == "read_object" || toolName == "read_object_components" ||
                toolName == "read_component_snapshot" || toolName == "read_selection" ||
                toolName == "read_recent_events";
        }

        private static CommandPacket MapToolToCommand(string toolName, JObject arguments)
        {
            string commandType;
            switch (toolName)
            {
                case "spawn_object": commandType = "spawn"; break;
                case "transform_object": commandType = "transform"; break;
                case "delete_object": commandType = "delete"; break;
                case "rename_object": commandType = "rename"; break;
                case "set_parent": commandType = "set_parent"; break;
                case "set_active": commandType = "set_active"; break;
                case "scene_dump": commandType = "scene_dump"; break;
                case "list_spawnable_objects": commandType = "list_prefabs"; break;
                case "get_view_context": commandType = "get_view_context"; break;
                default: return null;
            }
            return new CommandPacket
            {
                RequestId = Guid.NewGuid().ToString("N").Substring(0, 8),
                Type = commandType,
                Payload = arguments
            };
        }

        private static string GetString(JObject arguments, string name, string defaultValue)
        {
            return arguments?[name]?.ToString() ?? defaultValue;
        }

        private static int GetInt(JObject arguments, string name, int defaultValue)
        {
            JToken token = arguments?[name];
            if (token == null) return defaultValue;
            return int.TryParse(token.ToString(), out int value) ? value : defaultValue;
        }

        private CapabilityResult TryInvokeAction(CapabilityRequest request, CancellationToken cancellationToken)
        {
            if (string.Equals(request.Id, "get_action_status", StringComparison.OrdinalIgnoreCase))
            {
                string actionId = ReadArgument(request.ArgumentsJson, "action_id");
                ActionHandle handle;
                if (!_manager.Actions.TryGet(actionId, out handle))
                    return CapabilityResult.Error(CapabilityErrorCodes.NotFound, "Action was not found.");
                return CapabilityResult.Ok(SerializeHandle(handle));
            }
            if (string.Equals(request.Id, "cancel_action", StringComparison.OrdinalIgnoreCase))
            {
                string actionId = ReadArgument(request.ArgumentsJson, "action_id");
                bool cancelled = _manager.Actions.Cancel(actionId);
                return CapabilityResult.Ok("{\"cancelled\":" + (cancelled ? "true" : "false") + "}");
            }
            foreach (InstanceActionRegistration action in _manager.InstanceActions.List())
            {
                if (!string.Equals(action.CapabilityId, request.Id, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (action.IsAlive != null && !action.IsAlive())
                {
                    return CapabilityResult.Error(
                        CapabilityErrorCodes.Unavailable,
                        "Instance '" + action.InstanceId + "' is no longer available.");
                }
                ActionHandle handle = _manager.Actions.Start(
                    action.ActionId,
                    action.InstanceId,
                    request.ArgumentsJson,
                    action.Invoke,
                    cancellationToken);
                return CapabilityResult.Ok(SerializeHandle(handle));
            }
            return null;
        }

        private static string SerializeHandle(ActionHandle handle)
        {
            return "{\"action_id\":\"" + handle.ActionId + "\",\"state\":\"" + handle.State +
                "\",\"progress\":" + handle.Progress.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
        }

        private static string ReadArgument(string json, string name)
        {
            if (string.IsNullOrWhiteSpace(json) || string.IsNullOrWhiteSpace(name)) return null;
            try { return Newtonsoft.Json.Linq.JObject.Parse(json)[name]?.Value<string>(); }
            catch (Newtonsoft.Json.JsonException) { return null; }
        }
    }

    internal sealed class LiveLinkCapabilityExecutionPolicy : ICapabilityExecutionPolicy
    {
        private readonly LiveLinkCapabilityProvider _provider;

        internal LiveLinkCapabilityExecutionPolicy(LiveLinkCapabilityProvider provider)
        {
            _provider = provider;
        }

        public CapabilityPolicyDecision Evaluate(
            CapabilityDescriptor descriptor,
            CapabilityCallContext context)
        {
            return _provider.Authorize(descriptor, context);
        }
    }
}
