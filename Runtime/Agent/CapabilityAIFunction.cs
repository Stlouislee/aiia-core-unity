using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Agent;
using AIIA.Core.Capabilities;
using LiveLink;
using Microsoft.Extensions.AI;

namespace LiveLink.Agent
{
    /// <summary>Projects a capability descriptor as a Microsoft Agent Framework tool.</summary>
    internal sealed class CapabilityAIFunction : AIFunction
    {
        internal sealed class SessionCallContext
        {
            public CapabilityOrigin Origin;
            public string PrincipalId;
            public string SessionId;
            public bool IsAuthenticated;
            public bool AllowMutation;
            public bool AllowExternalSideEffects;
            public AgentCapabilityProfile Profile;
            public EntityRef BoundEntity;
            public string AgentId;
            public string RoleId;
        }

        private sealed class CallContextScope : IDisposable
        {
            private readonly SessionCallContext _previous;
            private bool _disposed;

            public CallContextScope(SessionCallContext context)
            {
                _previous = s_sessionContext.Value;
                s_sessionContext.Value = context;
            }

            public void Dispose()
            {
                if (_disposed) return;
                s_sessionContext.Value = _previous;
                _disposed = true;
            }
        }

        private static readonly AsyncLocal<SessionCallContext> s_sessionContext =
            new AsyncLocal<SessionCallContext>();

        internal static SessionCallContext CurrentSession => s_sessionContext.Value;

        private readonly CapabilityRuntime _runtime;
        private readonly CapabilityDescriptor _descriptor;
        private readonly bool _allowMutation;
        private readonly JsonElement _schema;

        public override string Name => BuildToolName(_descriptor);

        internal static string BuildToolName(CapabilityDescriptor descriptor)
        {
            if (descriptor == null || string.IsNullOrWhiteSpace(descriptor.Id))
                return string.Empty;
            if (string.IsNullOrWhiteSpace(descriptor.DeviceId) ||
                string.Equals(descriptor.DeviceId, "local", StringComparison.OrdinalIgnoreCase))
                return descriptor.Id;
            return SanitizeToolToken(descriptor.DeviceId) + "__" + descriptor.Id;
        }

        private static string SanitizeToolToken(string value)
        {
            var builder = new System.Text.StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                builder.Append(char.IsLetterOrDigit(c) ? c : '_');
            }
            return builder.ToString();
        }
        public override string Description => _descriptor.Description;
        public override JsonElement JsonSchema => _schema;

        internal CapabilityAIFunction(
            CapabilityRuntime runtime,
            CapabilityDescriptor descriptor,
            bool allowMutation)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
            _allowMutation = allowMutation;
            _schema = JsonSerializer.Deserialize<JsonElement>(
                string.IsNullOrWhiteSpace(descriptor.InputSchema)
                    ? "{\"type\":\"object\",\"properties\":{}}"
                    : descriptor.InputSchema);
        }

        internal static IDisposable BeginSessionScope(
            CapabilityOrigin origin,
            string principalId,
            string sessionId,
            bool isAuthenticated,
            bool allowMutation)
        {
            return BeginSessionScope(origin, principalId, sessionId, isAuthenticated, allowMutation, null, null);
        }

        internal static IDisposable BeginSessionScope(
            CapabilityOrigin origin,
            string principalId,
            string sessionId,
            bool isAuthenticated,
            bool allowMutation,
            string agentId,
            string roleId,
            bool allowExternalSideEffects = true,
            AgentCapabilityProfile profile = null,
            EntityRef boundEntity = null)
        {
            if (string.IsNullOrWhiteSpace(principalId))
                throw new ArgumentException("A trusted principal id is required.", nameof(principalId));
            return new CallContextScope(new SessionCallContext
            {
                Origin = origin,
                PrincipalId = principalId,
                SessionId = sessionId ?? string.Empty,
                IsAuthenticated = isAuthenticated,
                AllowMutation = allowMutation,
                AllowExternalSideEffects = allowExternalSideEffects,
                Profile = profile,
                BoundEntity = boundEntity == null ? null : boundEntity.Clone(),
                AgentId = agentId,
                RoleId = roleId
            });
        }

        protected override async ValueTask<object> InvokeCoreAsync(
            AIFunctionArguments arguments,
            CancellationToken cancellationToken)
        {
            if (!MainThreadDispatcher.IsMainThread)
            {
                return await MainThreadDispatcher.ExecuteAsync(
                    async ct => await InvokeCoreOnAnyThreadAsync(arguments, ct).ConfigureAwait(false),
                    cancellationToken).ConfigureAwait(false);
            }
            return await InvokeCoreOnAnyThreadAsync(arguments, cancellationToken).ConfigureAwait(false);
        }

        private async ValueTask<object> InvokeCoreOnAnyThreadAsync(
            AIFunctionArguments arguments,
            CancellationToken cancellationToken)
        {
            SessionCallContext session = s_sessionContext.Value;
            if (session != null && session.Profile != null &&
                !session.Profile.IsCapabilityAllowed(_descriptor.Id, _descriptor.Effect))
            {
                return JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(new
                {
                    isError = true,
                    error = "Agent profile denied capability '" + _descriptor.Id + "'.",
                    code = CapabilityErrorCodes.PermissionDenied
                }));
            }
            CapabilityCallContext callContext = CreateCallContext(arguments);
            if (session != null && session.Profile != null && callContext.Entity != null &&
                !session.Profile.IsEntityAllowed(callContext.Entity.EntityId))
            {
                return JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(new
                {
                    isError = true,
                    error = "Agent profile denied entity '" + callContext.Entity.EntityId + "'.",
                    code = CapabilityErrorCodes.PermissionDenied
                }));
            }
            string budgetReason;
            if (!AgentRunBudget.TryConsumeToolCall(DateTimeOffset.UtcNow, out budgetReason))
            {
                return JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(new
                {
                    isError = true,
                    error = budgetReason,
                    code = "budget_exhausted"
                }));
            }

            CapabilityResult result = await _runtime.InvokeAsync(new CapabilityRequest
            {
                Id = _descriptor.Id,
                Target = _descriptor.DeviceId,
                ArgumentsJson = SerializeArguments(arguments),
                Context = callContext
            }, cancellationToken).ConfigureAwait(false);

            // A successful JSON payload must never hide an invocation failure. In particular,
            // tools commonly put a partly valid payload in OutputJson before reporting an error.
            if (result.Success && !string.IsNullOrWhiteSpace(result.OutputJson))
            {
                try
                {
                    JsonElement output = JsonSerializer.Deserialize<JsonElement>(result.OutputJson);
                    if (output.ValueKind != JsonValueKind.Null && output.ValueKind != JsonValueKind.Undefined)
                        return output;
                }
                catch (JsonException) { }
            }

            return JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(new
            {
                isError = !result.Success,
                error = result.ErrorMessage ?? string.Empty,
                outcome = result.Outcome?.ToString().ToLowerInvariant(),
                code = !result.Success && string.IsNullOrWhiteSpace(result.ErrorCode)
                    ? CapabilityErrorCodes.ExecutionFailed
                    : result.ErrorCode
            }));
        }

        private CapabilityCallContext CreateCallContext(AIFunctionArguments arguments)
        {
            SessionCallContext session = s_sessionContext.Value;
            if (session == null)
            {
                return CapabilityCallContext.CreateInProcess(
                    allowStateMutation: _allowMutation,
                    allowExternalSideEffects: _allowMutation);
            }

            bool allowMutation = _allowMutation && session.AllowMutation;
            return new CapabilityCallContext
            {
                Origin = session.Origin,
                PrincipalId = session.PrincipalId,
                SessionId = session.SessionId,
                IsAuthenticated = session.IsAuthenticated,
                AllowStateMutation = allowMutation,
                AllowExternalSideEffects = allowMutation && session.AllowExternalSideEffects,
                AgentId = session.AgentId,
                RoleId = session.RoleId,
                Entity = ResolveTargetEntity(arguments, session)
            };
        }

        private static EntityRef ResolveTargetEntity(AIFunctionArguments arguments, SessionCallContext session)
        {
            string target = null;
            if (arguments != null)
            {
                string[] names = { "uuid", "entityId", "entity_id", "target", "targetId", "targetEntityId", "id", "entity" };
                foreach (string name in names)
                {
                    foreach (KeyValuePair<string, object> entry in arguments)
                    {
                        if (!entry.Key.Equals(name, StringComparison.OrdinalIgnoreCase) || entry.Value == null) continue;
                        if (entry.Value is JsonElement element)
                        {
                            if (element.ValueKind == JsonValueKind.String) target = element.GetString();
                        }
                        else
                        {
                            string candidate = entry.Value as string;
                            if (!string.IsNullOrWhiteSpace(candidate)) target = candidate;
                        }
                        if (!string.IsNullOrWhiteSpace(target)) break;
                    }
                    if (!string.IsNullOrWhiteSpace(target)) break;
                }
            }
            if (!string.IsNullOrWhiteSpace(target))
                return new EntityRef { EntityId = target, RootId = session.BoundEntity?.RootId };
            return session.BoundEntity == null ? null : session.BoundEntity.Clone();
        }

        private static string SerializeArguments(AIFunctionArguments arguments)
        {
            if (arguments == null || arguments.Count == 0) return "{}";
            var payload = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object> entry in arguments)
                payload[entry.Key] = entry.Value;
            return JsonSerializer.Serialize(payload);
        }
    }

    internal static class CapabilityToolFactory
    {
        internal static async Task<IReadOnlyList<AITool>> CreateToolsAsync(
            CapabilityRuntime runtime,
            bool allowMutation,
            CancellationToken cancellationToken)
        {
            if (!MainThreadDispatcher.IsMainThread)
            {
                return await MainThreadDispatcher.ExecuteAsync(
                    ct => Task.FromResult(CreateTools(runtime, allowMutation, ct)),
                    cancellationToken).ConfigureAwait(false);
            }
            return CreateTools(runtime, allowMutation, cancellationToken);
        }

        private static IReadOnlyList<AITool> CreateTools(
            CapabilityRuntime runtime,
            bool allowMutation,
            CancellationToken cancellationToken)
        {
            if (!MainThreadDispatcher.IsMainThread)
                throw new InvalidOperationException("Unity capability discovery must run on the main thread.");
            cancellationToken.ThrowIfCancellationRequested();
            var context = CapabilityCallContext.CreateInProcess(
                allowStateMutation: allowMutation,
                allowExternalSideEffects: allowMutation);
            IReadOnlyList<CapabilityDescriptor> descriptors = runtime.ListCapabilities(context);
            var tools = new List<AITool>(descriptors.Count);
            for (int i = 0; i < descriptors.Count; i++)
                tools.Add(new CapabilityAIFunction(runtime, descriptors[i], allowMutation));
            cancellationToken.ThrowIfCancellationRequested();
            return tools;
        }
    }
}
