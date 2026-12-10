using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIIA.Core.Agent;
using AIIA.Core.Capabilities;
using LiveLink.Agent.A2A;
using UnityEngine;

namespace LiveLink.Agent
{
    public partial class EmbeddedAgentRuntime
    {
        private readonly List<IContextProvider> _contextProviders = new List<IContextProvider>();
        private readonly AgentRunCoordinator _runCoordinator = new AgentRunCoordinator();
        private int _contextMaxTokens;
        private IAgentTurnClient _turnClient;
        private ExecutionBudgetTracker _budgetTracker;
        private readonly object _budgetSync = new object();
        private IA2AAuthenticator _a2aAuthenticator;
        private IA2AHostingTransport _a2aHostingTransport;
        private EntityRef _boundEntity;
        private AgentCapabilityProfile _capabilityProfile = new AgentCapabilityProfile { AllowStateMutation = true };

        public string AgentId
        {
            get { return string.IsNullOrWhiteSpace(_agentId) ? "local-agent" : _agentId.Trim(); }
        }

        public string RoleId
        {
            get { return string.IsNullOrWhiteSpace(_roleId) ? "assistant" : _roleId.Trim(); }
        }

        public AgentCapabilityProfile CapabilityProfile
        {
            get { return _capabilityProfile; }
        }

        public void SetAgentIdentity(string agentId, string roleId = null)
        {
            if (!string.IsNullOrWhiteSpace(agentId)) _agentId = agentId.Trim();
            if (!string.IsNullOrWhiteSpace(roleId)) _roleId = roleId.Trim();
        }

        public void SetEntityBinding(EntityRef entity)
        {
            _boundEntity = entity == null ? null : entity.Clone();
        }

        public void SetCapabilityProfile(AgentCapabilityProfile profile)
        {
            _capabilityProfile = profile ?? new AgentCapabilityProfile();
        }

        public void SetTurnClient(IAgentTurnClient turnClient)
        {
            _turnClient = turnClient;
        }

        /// <summary>
        /// Turns off model startup. Scripted and sample sessions call this so Play does not require an API key.
        /// </summary>
        public void SetAutoInitialize(bool autoInitialize)
        {
            _autoInitialize = autoInitialize;
        }

        public void SetExecutionBudget(ExecutionBudget budget)
        {
            _budgetTracker = new ExecutionBudgetTracker(budget ?? ExecutionBudget.Unlimited(), DateTimeOffset.UtcNow);
        }

        public ExecutionBudgetTracker BudgetTracker
        {
            get { return EnsureBudgetTracker(); }
        }

        public void SetA2AAuthenticator(IA2AAuthenticator authenticator)
        {
            _a2aAuthenticator = authenticator;
        }

        /// <summary>Injects a transport only; principal checks and task ownership stay in A2AHostServer.</summary>
        public void SetA2AHostingTransport(IA2AHostingTransport transport)
        {
            _a2aHostingTransport = transport;
        }

        public void SetLiveLinkManager(LiveLinkManager manager)
        {
            _liveLinkManager = manager;
        }

        public void AddContextProvider(IContextProvider provider)
        {
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            _contextProviders.Add(provider);
        }

        /// <summary>Zero means the assembled context has no token cap.</summary>
        public void SetContextTokenBudget(int maxTokens)
        {
            _contextMaxTokens = maxTokens < 0 ? 0 : maxTokens;
        }

        private ContextRequest CreateContextRequest(string sessionId, string triggerId)
        {
            return new ContextRequest
            {
                AgentId = AgentId,
                SessionId = sessionId,
                TriggerId = triggerId,
                MaxTokens = _contextMaxTokens
            };
        }

        public async Task<AgentResult> ActivateAsync(AgentActivation activation, CancellationToken cancellationToken = default)
        {
            if (activation == null) throw new ArgumentNullException(nameof(activation));
            return await RunAsync(new AgentRequest
            {
                AgentId = AgentId,
                RoleId = RoleId,
                SessionId = activation.SessionId,
                TriggerId = activation.TriggerId,
                Message = activation.Message,
                Context = activation.Context,
                Policy = new AgentRunPolicy { AllowStateMutation = activation.AllowStateMutation }
            }, cancellationToken).ConfigureAwait(false);
        }

        public TriggerDecision AdmitEvent(AgentTrigger trigger, ApplicationEvent evt, DateTimeOffset utcNow)
        {
            return _runCoordinator.Evaluate(trigger, evt, IsBusy || IsStreaming, utcNow);
        }

        private async Task<AgentResult> RunTurnClientAsync(AgentRequest request, CancellationToken cancellationToken)
        {
            string sessionId = string.IsNullOrWhiteSpace(request.SessionId) ? "default" : request.SessionId.Trim();
            AgentContext context = request.Context;
            if (context == null && _contextProviders.Count > 0)
            {
                context = await ContextAssembler.CollectAsync(
                    _contextProviders,
                    CreateContextRequest(sessionId, request.TriggerId),
                    cancellationToken).ConfigureAwait(false);
            }

            string budgetDenial;
            IDisposable budgetScope;
            if (!TryBeginBudgetedTurn(out budgetDenial, out budgetScope, request.Policy))
                return StopForBudget(new AgentResult
                {
                    AgentId = AgentId,
                    SessionId = sessionId,
                    TriggerId = request.TriggerId
                }, budgetDenial);
            try
            {
                string message = BuildTurnMessage(request, context);
                AgentTurnOutput output = await _turnClient.RunAsync(new AgentTurnInput
                {
                    AgentId = AgentId,
                    SessionId = sessionId,
                    Message = message,
                    ResponseSchema = request.ResponseSchema,
                    Context = context,
                    Content = request.Content
                }, cancellationToken).ConfigureAwait(false);

                var result = new AgentResult
                {
                    Success = output != null && output.Success != false,
                    Error = output == null ? "The turn client did not provide a matching response." : output.Error,
                    AgentId = AgentId,
                    SessionId = sessionId,
                    RunId = string.IsNullOrWhiteSpace(request.RunId) ? "run-" + Guid.NewGuid().ToString("N") : request.RunId,
                    TriggerId = request.TriggerId,
                    Text = output == null ? string.Empty : output.Text ?? string.Empty,
                    OutputJson = output == null ? null : output.OutputJson,
                    FinishReason = output == null ? "stop" : output.FinishReason,
                    Usage = output == null ? null : new AgentUsage { TotalTokens = output.TotalTokens, OutputTokens = output.TotalTokens }
                };
                if (request.ResponseSchema != null)
                    result = ApplySchema(request.ResponseSchema, result);
                DateTimeOffset completedUtc = DateTimeOffset.UtcNow;
                if (result.Usage != null &&
                    !AgentRunBudget.TryConsumeTokens(result.Usage.TotalTokens, completedUtc, out budgetDenial))
                    result = StopForBudget(result, budgetDenial);
                ExecutionBudgetTracker currentBudget = AgentRunBudget.CurrentTracker;
                if (currentBudget != null && currentBudget.IsWallTimeExhausted(completedUtc))
                    result = StopForBudget(result, currentBudget.ExhaustedReason(completedUtc));
                // Exceeding a per-turn limit marks the outcome but never deletes the model's reply.
                _lastResponse = result.Text;
                if (result.Success)
                    DispatchToMainThread(() => OnResponseReceived.Invoke(result.Text ?? string.Empty));
                return result;
            }
            finally
            {
                if (budgetScope != null) budgetScope.Dispose();
            }
        }

        private static AgentResult ApplySchema(AgentResponseSchema schema, AgentResult result)
        {
            return StructuredOutput.Apply(schema, result);
        }

        private static AgentResult StopForBudget(AgentResult result, string reason)
        {
            result = result ?? new AgentResult();
            result.Success = false;
            result.FinishReason = "budget_exhausted";
            result.Error = string.IsNullOrWhiteSpace(reason) ? "Execution budget exhausted." : reason;
            return result;
        }

        private ExecutionBudgetTracker EnsureBudgetTracker()
        {
            lock (_budgetSync)
            {
                if (_budgetTracker == null)
                {
                    _budgetTracker = new ExecutionBudgetTracker(new ExecutionBudget
                    {
                        MaxToolCalls = _maxToolCalls,
                        MaxTokens = _maxTokens,
                        MaxActivations = _maxActivations,
                        MaxWallTime = _maxWallTimeSeconds > 0
                            ? TimeSpan.FromSeconds(_maxWallTimeSeconds)
                            : TimeSpan.Zero
                    }, DateTimeOffset.UtcNow);
                }
                return _budgetTracker;
            }
        }

        private bool TryBeginBudgetedTurn(out string reason, out IDisposable scope, AgentRunPolicy policy = null)
        {
            if (AgentRunBudget.HasCurrent)
            {
                reason = null;
                scope = null;
                return true;
            }
            ExecutionBudgetTracker tracker = policy == null
                ? EnsureBudgetTracker()
                : new ExecutionBudgetTracker(new ExecutionBudget
                {
                    MaxToolCalls = policy.MaxToolCalls,
                    MaxTokens = policy.MaxTokens,
                    MaxWallTime = policy.MaxWallTimeMilliseconds > 0
                        ? TimeSpan.FromMilliseconds(policy.MaxWallTimeMilliseconds)
                        : TimeSpan.Zero
                }, DateTimeOffset.UtcNow);
            scope = AgentRunBudget.Enter(tracker);
            if (!AgentRunBudget.TryConsumeActivation(DateTimeOffset.UtcNow, out reason))
            {
                scope.Dispose();
                scope = null;
                return false;
            }
            reason = null;
            return true;
        }

        private string AccountTurnTokens(int tokens)
        {
            if (tokens <= 0) return null;
            ExecutionBudgetTracker tracker = AgentRunBudget.CurrentTracker ?? _budgetTracker;
            if (tracker == null || tracker.TryConsumeTokens(tokens)) return null;
            string reason = tracker.ExhaustedReason(DateTimeOffset.UtcNow) ?? "Token budget exhausted.";
            _lastError = reason;
            Debug.LogWarning($"[LiveLink-Agent] {reason} The generated response is kept for inspection.");
            return reason;
        }

        private async Task RunScriptedTurnAsync(string message, CancellationTokenSource cts)
        {
            try
            {
                AgentResult result = await RunTurnClientAsync(new AgentRequest
                {
                    AgentId = AgentId,
                    RoleId = RoleId,
                    Message = message,
                    SessionId = "default"
                }, cts.Token).ConfigureAwait(false);
                DispatchToMainThread(() =>
                {
                    OnResponseDelta.Invoke(result.Text ?? string.Empty);
                    OnTurnEnded.Invoke(result.Success ? TurnOutcomeCompleted : TurnOutcomeFailed);
                });
            }
            catch (OperationCanceledException)
            {
                if (_turnCancelledByUser)
                    DispatchToMainThread(() => OnTurnEnded.Invoke(TurnOutcomeCancelled));
                else
                    DispatchToMainThread(() => OnTurnEnded.Invoke(TurnOutcomeFailed));
            }
            catch (Exception ex)
            {
                DispatchToMainThread(() =>
                {
                    OnError.Invoke(ex.ToString());
                    OnTurnEnded.Invoke(TurnOutcomeFailed);
                });
            }
            finally
            {
                if (ReferenceEquals(_turnCts, cts))
                    _turnCts = null;
                cts.Dispose();
            }
        }

        private static string BuildModelTurnMessage(AgentRequest request, AgentContext context)
        {
            var text = new System.Text.StringBuilder();
            if (context != null && !string.IsNullOrWhiteSpace(context.RenderedText))
                text.Append(context.RenderedText).Append("\n\n");
            else if (context != null && context.Items != null && context.Items.Count > 0)
                text.Append(ContextAssembler.Assemble(context.Items, new ContextRequest()).RenderedText).Append("\n\n");
            if (request != null && request.ResponseSchema != null)
                text.Append(StructuredOutput.SchemaInstruction(request.ResponseSchema)).Append("\n\n");
            text.Append(request == null ? string.Empty : request.Message ?? string.Empty);
            return text.ToString();
        }

        private static string BuildTurnMessage(AgentRequest request, AgentContext context)
        {
            return AgentTurnComposer.Build(request, context);
        }
    }
}
