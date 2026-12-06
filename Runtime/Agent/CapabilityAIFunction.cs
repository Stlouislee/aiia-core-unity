using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Capabilities;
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

        public override string Name => _descriptor.Id;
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
            if (string.IsNullOrWhiteSpace(principalId))
                throw new ArgumentException("A trusted principal id is required.", nameof(principalId));
            return new CallContextScope(new SessionCallContext
            {
                Origin = origin,
                PrincipalId = principalId,
                SessionId = sessionId ?? string.Empty,
                IsAuthenticated = isAuthenticated,
                AllowMutation = allowMutation
            });
        }

        protected override async ValueTask<object> InvokeCoreAsync(
            AIFunctionArguments arguments,
            CancellationToken cancellationToken)
        {
            CapabilityResult result = await _runtime.InvokeAsync(new CapabilityRequest
            {
                Id = _descriptor.Id,
                Target = _descriptor.DeviceId,
                ArgumentsJson = SerializeArguments(arguments),
                Context = CreateCallContext()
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

        private CapabilityCallContext CreateCallContext()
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
                AllowExternalSideEffects = allowMutation
            };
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
        internal static IReadOnlyList<AITool> CreateTools(
            CapabilityRuntime runtime,
            bool allowMutation,
            CancellationToken cancellationToken)
        {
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
