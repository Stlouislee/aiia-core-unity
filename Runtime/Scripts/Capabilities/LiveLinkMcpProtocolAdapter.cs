using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
using LiveLink.Network;
using Newtonsoft.Json.Linq;

namespace LiveLink.Capabilities
{
    /// <summary>MCP is an adapter over capability contracts, not a local execution dependency.</summary>
    public sealed class LiveLinkMcpProtocolAdapter
    {
        private readonly CapabilityRuntime _runtime;
        private readonly MCPToolHandler _legacyHandler;
        private readonly CapabilityOrigin _origin;
        private readonly LiveLinkManager _manager;

        internal LiveLinkMcpProtocolAdapter(
            CapabilityRuntime runtime,
            MCPToolHandler legacyHandler,
            CapabilityOrigin origin,
            LiveLinkManager manager = null)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            _legacyHandler = legacyHandler ?? throw new ArgumentNullException(nameof(legacyHandler));
            _origin = origin;
            _manager = manager;
        }

        internal string LocalMcpAgentCredential => _manager?.LocalMcpAgentCredential;

        public MCPResponse HandleRequest(MCPRequest request)
        {
            if (request != null && request.Method == "tools/call" && MainThreadDispatcher.IsMainThread)
            {
                // Reject before starting work: returning an error after launching an async tool
                // would invite retries while the original mutation continues in the background.
                return new MCPResponse
                {
                    Id = request.Id,
                    Error = new MCPError
                    {
                        Code = -32603,
                        Message = "Tool invocation requires HandleRequestAsync when called on the Unity main thread."
                    }
                };
            }

            Task<MCPResponse> pending = HandleRequestAsync(request);
            if (MainThreadDispatcher.IsMainThread && !pending.IsCompleted)
            {
                // Do not block Update while the operation itself needs a subsequent main-thread
                // continuation. Async transports always use HandleRequestAsync.
                return new MCPResponse
                {
                    Id = request.Id,
                    Error = new MCPError
                    {
                        Code = -32603,
                        Message = "An asynchronous tool was requested through the synchronous facade; use HandleRequestAsync."
                    }
                };
            }
            return pending.GetAwaiter().GetResult();
        }

        public async Task<MCPResponse> HandleRequestAsync(
            MCPRequest request,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (request == null) return null;
            if (request.Method == "tools/list") return ListTools(request.Id);
            if (request.Method == "tools/call") return await CallToolAsync(request, cancellationToken).ConfigureAwait(true);
            return await _legacyHandler.HandleRequestAsync(request).ConfigureAwait(true);
        }

        private MCPResponse ListTools(object id)
        {
            var tools = new List<object>();
            IReadOnlyList<CapabilityDescriptor> descriptors = _runtime.ListCapabilities(CreateContext());
            for (int i = 0; i < descriptors.Count; i++)
            {
                CapabilityDescriptor descriptor = descriptors[i];
                JObject schema;
                try { schema = JObject.Parse(descriptor.InputSchema ?? "{}"); }
                catch { schema = new JObject { ["type"] = "object", ["properties"] = new JObject() }; }
                bool isMutation = descriptor.Effect != CapabilityEffect.ReadOnly;
                tools.Add(new
                {
                    name = descriptor.Id,
                    description = descriptor.Description,
                    inputSchema = schema,
                    annotations = new
                    {
                        readOnlyHint = !isMutation,
                        destructiveHint = isMutation && IsDestructive(descriptor.Id)
                    }
                });
            }
            return new MCPResponse { Id = id, Result = new { tools } };
        }

        private async Task<MCPResponse> CallToolAsync(MCPRequest request, CancellationToken cancellationToken)
        {
            string toolName = request.Params?["name"]?.ToString();
            JObject arguments = request.Params?["arguments"] as JObject;
            if (string.IsNullOrWhiteSpace(toolName) || toolName == "spawn_gltf" && request.Params?["arguments"] is JArray)
            {
                return new MCPResponse
                {
                    Id = request.Id,
                    Error = new MCPError { Code = -32602, Message = "Tool name and object arguments are required." }
                };
            }

            CapabilityResult result = await _runtime.InvokeAsync(new CapabilityRequest
            {
                Id = toolName,
                Target = "local",
                ArgumentsJson = arguments?.ToString(Newtonsoft.Json.Formatting.None) ?? "{}",
                Context = CreateContext()
            }, cancellationToken).ConfigureAwait(true);

            if (!result.Success &&
                (result.ErrorCode == CapabilityErrorCodes.NotFound || result.ErrorCode == "resource_not_found" ||
                 result.ErrorCode == CapabilityErrorCodes.InvalidRequest))
            {
                // An unknown tools/call name is invalid params, not an unknown JSON-RPC
                // method. Resource misses retain their separate server-error code.
                int code = result.ErrorCode == "resource_not_found" ? -32004 : -32602;
                return new MCPResponse
                {
                    Id = request.Id,
                    Error = new MCPError { Code = code, Message = result.ErrorMessage }
                };
            }

            JToken output = null;
            try { output = string.IsNullOrWhiteSpace(result.OutputJson) ? null : JToken.Parse(result.OutputJson); }
            catch { }
            JObject outputObject = output as JObject;
            if (result.Success && outputObject?["content"] != null)
            {
                return new MCPResponse { Id = request.Id, Result = output };
            }

            string message = result.Success
                ? (outputObject?["message"] != null
                    ? "Successfully executed " + toolName + ": " + outputObject["message"].ToString()
                    : "Successfully executed " + toolName + ".")
                : "Error executing " + toolName + ": " + result.ErrorMessage;
            JToken data = outputObject?["data"] ?? output;
            return new MCPResponse
            {
                Id = request.Id,
                Result = new
                {
                    content = new[]
                    {
                        new { type = "text", text = message },
                        new { type = "text", text = "Data: " + (data?.ToString(Newtonsoft.Json.Formatting.Indented) ?? "null") }
                    },
                    isError = !result.Success,
                    _meta = result.Outcome == CapabilityOutcome.Unknown
                        ? new Dictionary<string, string> { ["aiia/outcome"] = "unknown" }
                        : null
                }
            };
        }

        private CapabilityCallContext CreateContext()
        {
            CapabilityCallContext trusted = Tools.LiveLinkMcpRequestContext.CurrentTrustedContext;
            string principal = _origin == CapabilityOrigin.Mcp ? "mcp-client" : "websocket-client";
            return trusted ?? _manager?.CreateExternalCapabilityContext(_origin, null, principal, false)
                ?? new CapabilityCallContext { Origin = _origin, PrincipalId = principal };
        }

        private static bool IsDestructive(string id)
        {
            switch (id)
            {
                case "spawn_object":
                case "spawn_gltf":
                    return false;
                default:
                    return !string.Equals(id, "scene_dump", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(id, "list_spawnable_objects", StringComparison.OrdinalIgnoreCase) &&
                        !id.StartsWith("read_", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(id, "get_view_context", StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
