using System;
using System.ClientModel;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using LiveLink.Agent.A2A;
using ModelContextProtocol.Client;
using OpenAI;
using AIIA.Core.Agent;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Serialization;

namespace LiveLink.Agent
{
    /// <summary>
    /// Hosts Microsoft Agent Framework inside the Unity application.
    /// Same-process Unity capabilities are consumed directly by default; localhost MCP is
    /// an optional compatibility transport and downstream MCP servers remain supported.
    /// </summary>
    [AddComponentMenu("LiveLink/Embedded Agent Runtime")]
    public partial class EmbeddedAgentRuntime : MonoBehaviour, IAgentRuntime
    {
        private const string DefaultSessionId = "default";
        private const string A2ASessionPrefix = "a2a:";
        private const int SessionDrainTimeoutSeconds = 30;
        private const int DefaultLocalServerReadinessTimeoutSeconds = 10;
        private const int LocalServerReadinessPollIntervalMs = 100;
        private const int ToolDiscoveryTimeoutSeconds = 15;
        private const int AgentSessionInitializationTimeoutSeconds = 30;

        /// <summary><see cref="OnTurnEnded"/> payload: the turn ran to completion.</summary>
        public const string TurnOutcomeCompleted = "completed";

        /// <summary><see cref="OnTurnEnded"/> payload: the turn was cancelled via <see cref="CancelTurn"/>.</summary>
        public const string TurnOutcomeCancelled = "cancelled";

        /// <summary><see cref="OnTurnEnded"/> payload: the turn threw; details were reported through <see cref="OnError"/>.</summary>
        public const string TurnOutcomeFailed = "failed";

        [Serializable]
        public sealed class AgentTextEvent : UnityEvent<string>
        {
        }

        [Serializable]
        public sealed class AgentToolCallEvent : UnityEvent<string, string>
        {
        }

        [SerializeField]
        private AgentRuntimeConfig _config;

        [SerializeField]
        private LiveLinkManager _liveLinkManager;

        [SerializeField]
        [Tooltip("Stable identity for this agent. Used by context, policy, audit and chat routing.")]
        private string _agentId = "local-agent";

        [SerializeField]
        private string _roleId = "assistant";

        [SerializeField]
        [Tooltip("Maximum tool calls for this agent. 0 means unlimited.")]
        private int _maxToolCalls;

        [SerializeField]
        [Tooltip("Maximum total tokens for this agent. 0 means unlimited.")]
        private int _maxTokens;

        [SerializeField]
        [Tooltip("Maximum agent activations. 0 means unlimited.")]
        private int _maxActivations;

        [SerializeField]
        [Tooltip("Maximum wall-clock seconds for the budget window. 0 means unlimited.")]
        private float _maxWallTimeSeconds;

        [SerializeField]
        private bool _autoInitialize = true;

        [SerializeField]
        private bool _createSessionOnInitialize = true;

        [SerializeField]
        private bool _persistAcrossScenes = true;

        [SerializeField]
        [Tooltip("Seconds a StartTurn turn may run before it is abandoned. 0 disables the timeout. " +
                 "Without this a hung LLM request leaves the UI waiting forever with no feedback.")]
        private int _turnTimeoutSeconds = 120;

        [Header("Events")]
        [FormerlySerializedAs("_onResponseReceived")]
        public AgentTextEvent OnResponseReceived = new AgentTextEvent();

        [FormerlySerializedAs("_onError")]
        public AgentTextEvent OnError = new AgentTextEvent();

        [FormerlySerializedAs("_onStatusChanged")]
        public AgentTextEvent OnStatusChanged = new AgentTextEvent();

        public AgentToolCallEvent OnToolCall = new AgentToolCallEvent();

        /// <summary>Fired for each incremental text chunk during a <see cref="StartTurn"/> turn.</summary>
        public AgentTextEvent OnResponseDelta = new AgentTextEvent();

        /// <summary>Fired when a tool returns during a <see cref="StartTurn"/> turn. Payload: tool name, serialized result.</summary>
        public AgentToolCallEvent OnToolResult = new AgentToolCallEvent();

        /// <summary>
        /// Fired once at the end of every <see cref="StartTurn"/> turn, whatever the outcome.
        /// Payload is <see cref="TurnOutcomeCompleted"/>, <see cref="TurnOutcomeCancelled"/> or <see cref="TurnOutcomeFailed"/>.
        /// </summary>
        public AgentTextEvent OnTurnEnded = new AgentTextEvent();

        /// <summary>Fired when an MCP server connection is lost.</summary>
        public AgentTextEvent OnConnectionLost = new AgentTextEvent();

        /// <summary>Fired when an MCP server connection is restored after reconnection.</summary>
        public AgentTextEvent OnConnectionRestored = new AgentTextEvent();

        private readonly SemaphoreSlim _initializationLock = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, AgentSessionEntry> _agentSessions =
            new Dictionary<string, AgentSessionEntry>(StringComparer.Ordinal);
        private readonly List<ConnectedMcpServer> _connectedServers = new List<ConnectedMcpServer>();
        private readonly List<ConnectedA2AAgent> _connectedA2AAgents = new List<ConnectedA2AAgent>();
        private readonly List<string> _availableToolNames = new List<string>();

        private AIAgent _agent;
        private ChatHistoryProvider _chatHistoryProvider;
        private CancellationTokenSource _sessionLifetimeCts = new CancellationTokenSource();
        private int _sessionGeneration;
        private A2AHostServer _a2aHostServer;
        private CancellationTokenSource _heartbeatCts;
        private volatile CancellationTokenSource _turnCts;
        private volatile bool _turnCancelledByUser;
        private volatile bool _isInitialized;
        private int _activeRunCount;
        private string _status = "Idle";
        private string _lastResponse;
        private AgentResponse _lastAgentResponse;
        private string _lastError;

        /// <summary>
        /// Microsoft-backed session state. Entries and locks are generation-scoped: shutdown can
        /// invalidate an entry without nulling an AIAgent that an in-flight turn is still using.
        /// </summary>
        private sealed class AgentSessionEntry
        {
            public AIAgent Agent;
            public AgentSession Session;
            public readonly SemaphoreSlim RunLock = new SemaphoreSlim(1, 1);
            public CancellationToken LifetimeToken;
            public int Generation;
            public string TrustedPrincipalId;
            public string TrustedContextId;
            public bool PrincipalIsAuthenticated;
            public bool AllowA2AMutation;
        }

        private sealed class ConnectedMcpServer
        {
            public string DisplayName;
            public bool IsLocal;
            public McpClient Client;
            public List<AITool> Tools = new List<AITool>();
            public List<string> ToolNames = new List<string>();
            public string ServerInstructions;
            public string ServerName;
            public string ServerVersion;
            public AgentExternalMcpServerConfig ExternalConfig; // stored for reconnection
        }

        private sealed class ConnectedA2AAgent
        {
            public string DisplayName;
            public A2AClient Client;
            public A2AAgentCard AgentCard;
            public A2AAgentToolWrapper Tool;
        }

        public AgentRuntimeConfig Config => _config;
        public LiveLinkManager LiveLinkManager => _liveLinkManager;
        public bool IsInitialized => _isInitialized;
        public bool IsBusy => Volatile.Read(ref _activeRunCount) != 0;

        /// <summary>True while a <see cref="StartTurn"/> turn is in flight.</summary>
        public bool IsStreaming => _turnCts != null;
        public string Status => _status;
        public string LastResponse => _lastResponse;
        public AgentResponse LastAgentResponse => _lastAgentResponse;
        public string LastError => _lastError;
        public int ConnectedServerCount => _connectedServers.Count;
        public IReadOnlyList<string> AvailableToolNames => _availableToolNames.AsReadOnly();

        private void Awake()
        {
            MainThreadDispatcher.Initialize();

            if (_persistAcrossScenes)
            {
                DontDestroyOnLoad(gameObject);
            }
        }

        private void Start()
        {
            if (_autoInitialize)
            {
                RunBackgroundTask(() => InitializeWithRetryAsync());
            }
        }

        private void OnDestroy()
        {
            if (_liveLinkManager != null)
                AgentChatRouter.Unregister(_liveLinkManager, AgentId);
            _ = ShutdownAsync();
        }

        public void InitializeRuntime()
        {
            RunBackgroundTask(() => InitializeWithRetryAsync());
        }

        public void ReinitializeRuntime()
        {
            RunBackgroundTask(() => ReinitializeAsync());
        }

        public async Task ReinitializeAsync()
        {
            await ShutdownAsync().ConfigureAwait(false);
            await InitializeWithRetryAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Initialize with exponential backoff retry. Retries up to <paramref name="maxRetries"/> times.
        /// </summary>
        private async Task InitializeWithRetryAsync(int maxRetries = 3)
        {
            for (int attempt = 0; attempt < maxRetries; attempt++)
            {
                try
                {
                    await InitializeAsync().ConfigureAwait(false);
                    return; // Success
                }
                catch (Exception ex) when (attempt < maxRetries - 1)
                {
                    int delayMs = 1000 * (1 << attempt); // 1s, 2s, 4s
                    SetStatus(string.Format("Initialization attempt {0} failed: {1}. Retrying in {2}ms...",
                        attempt + 1, ex.Message, delayMs));

                    await Task.Delay(delayMs).ConfigureAwait(false);
                }
            }
        }

        public async Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            await _initializationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (!_isInitialized && _agentSessions.Count != 0)
            {
                _initializationLock.Release();
                throw new InvalidOperationException(
                    "A previous shutdown did not finish draining agent sessions. Call ShutdownAsync again before reinitializing.");
            }

            try
            {
                if (_isInitialized)
                {
                    return;
                }

                if (_config == null)
                {
                    throw new InvalidOperationException("EmbeddedAgentRuntime is missing an AgentRuntimeConfig.");
                }

                SetStatus("Initializing agent runtime...");
                _lastError = string.Empty;
                _sessionLifetimeCts?.Dispose();
                _sessionLifetimeCts = new CancellationTokenSource();
                _sessionGeneration++;

                string apiKey = _config.ResolveApiKey();
                if (string.IsNullOrWhiteSpace(apiKey))
                {
                    throw new InvalidOperationException(
                        "No API key was configured. Set one on the AgentRuntimeConfig asset, call SetApiKey() at runtime, or provide it through the configured environment variable.");
                }

                await ResolveLiveLinkManagerReferenceAsync(cancellationToken).ConfigureAwait(false);
                _connectedServers.Clear();
                _availableToolNames.Clear();

                if (_config.EnableLocalLiveLinkMcp)
                {
                    bool inProcess = _config.LocalCapabilityTransport == AgentLocalCapabilityTransport.InProcess;
                    SetStatus(inProcess ? "Discovering in-process Unity capabilities..." : "Connecting to local LiveLink MCP...");
                    _connectedServers.Add(await ConnectLocalLiveLinkServerAsync(cancellationToken).ConfigureAwait(false));
                    SetStatus(inProcess ? "In-process Unity capabilities ready." : "Local LiveLink MCP connected.");
                }

                var warnings = new List<string>();
                IReadOnlyList<AgentExternalMcpServerConfig> externalConfigs = _config.ExternalMcpServers;
                for (int i = 0; i < externalConfigs.Count; i++)
                {
                    AgentExternalMcpServerConfig serverConfig = externalConfigs[i];
                    if (serverConfig == null || !serverConfig.Enabled)
                    {
                        continue;
                    }

                    try
                    {
                        SetStatus(string.Format("Connecting external MCP: {0}...", serverConfig.DisplayName));
                        ConnectedMcpServer connectedServer = await ConnectExternalServerAsync(serverConfig, cancellationToken).ConfigureAwait(false);
                        _connectedServers.Add(connectedServer);
                        SetStatus(string.Format("Connected external MCP: {0}", serverConfig.DisplayName));
                    }
                    catch (Exception ex)
                    {
                        warnings.Add(string.Format("Failed to connect MCP server '{0}': {1}", serverConfig.DisplayName, ex.Message));
                    }
                }

                // Connect to remote A2A agents (OpenClaw, Hermes, etc.)
                if (_config.RemoteA2AAgents != null)
                {
                    for (int i = 0; i < _config.RemoteA2AAgents.Count; i++)
                    {
                        AgentA2ARemoteConfig a2aConfig = _config.RemoteA2AAgents[i];
                        if (a2aConfig == null || !a2aConfig.Enabled)
                        {
                            continue;
                        }

                        try
                        {
                            SetStatus(string.Format("Connecting A2A agent: {0}...", a2aConfig.DisplayName));
                            ConnectedA2AAgent connected = await ConnectA2AAgentAsync(a2aConfig, cancellationToken)
                                .ConfigureAwait(false);
                            _connectedA2AAgents.Add(connected);
                            SetStatus(string.Format("Connected A2A agent: {0}", a2aConfig.DisplayName));
                        }
                        catch (Exception ex)
                        {
                            warnings.Add(string.Format("Failed to connect A2A agent '{0}': {1}",
                                a2aConfig.DisplayName, ex.Message));
                        }
                    }
                }

                SetStatus("Preparing agent tools...");
                List<AITool> tools = BuildToolList(warnings);
                string instructions = BuildInstructions(warnings);

                SetStatus("Creating chat client...");
                OpenAIClient openAiClient;
                string endpoint = _config.ApiEndpoint;
                if (!string.IsNullOrWhiteSpace(endpoint))
                {
                    var options = new OpenAIClientOptions { Endpoint = new System.Uri(endpoint) };
                    openAiClient = new OpenAIClient(new ApiKeyCredential(apiKey), options);
                }
                else
                {
                    openAiClient = new OpenAIClient(new ApiKeyCredential(apiKey));
                }

#pragma warning disable OPENAI001
                IChatClient chatClient = openAiClient.GetChatClient(_config.Model).AsIChatClient();
#pragma warning restore OPENAI001

                _chatHistoryProvider = null;
                if (_config.EnablePersistentChatHistory)
                {
                    string historyPath = ResolveChatHistoryStoragePath(_config.ChatHistoryStorageSubdirectory);
                    _chatHistoryProvider = new FileChatHistoryProvider(
                        historyPath,
                        _config.ChatHistoryConversationId,
                        _config.MaxPersistedMessages,
                        _config.MaxHistoryFileSizeBytes);
                }

                SetStatus("Creating embedded agent...");
                _agent = chatClient.AsAIAgent(new ChatClientAgentOptions
                {
                    Name = string.IsNullOrWhiteSpace(_config.AgentName) ? "LiveLink Agent" : _config.AgentName,
                    ChatOptions = new ChatOptions
                    {
                        Instructions = instructions,
                        Tools = tools
                    },
                    ChatHistoryProvider = _chatHistoryProvider
                });

                if (_createSessionOnInitialize)
                {
                    SetStatus("Creating agent session...");
                    AgentSession session = await WithTimeout(
                        _agent.CreateSessionAsync().AsTask(),
                        TimeSpan.FromSeconds(AgentSessionInitializationTimeoutSeconds),
                        "Timed out while creating the embedded agent session. Check model connectivity and API key configuration.")
                        .ConfigureAwait(false);
                    AssociateSessionHistory(session, DefaultSessionId);
                    _agentSessions.Add(DefaultSessionId, CreateSessionEntry(session));
                }

                // Start A2A host server if configured.
                if (_config.A2AHostConfig != null && _config.A2AHostConfig.Enabled)
                {
                    try
                    {
                        SetStatus("Starting A2A host server...");
                        _a2aHostServer = new A2AHostServer(
                            _config.A2AHostConfig,
                            async (request, ct) => new A2ATurnResponse
                            {
                                Text = await SendMessageAsync(
                                    request.Text,
                                    BuildA2ASessionId(request),
                                    ct,
                                    request,
                                    CreateContentFromA2AParts(request.Parts)),
                                State = A2ATaskState.Completed
                            },
                            authenticator: _a2aAuthenticator,
                            transport: _a2aHostingTransport);
                        _a2aHostServer.Start();
                    }
                    catch (Exception ex)
                    {
                        warnings.Add(string.Format("Failed to start A2A host server: {0}", ex.Message));
                    }
                }

                _isInitialized = true;

                // Register web chat handler on the local MCP server.
                RegisterChatHandler();

                // Start MCP connection heartbeat.
                StartMcpHeartbeat();

                SetStatus(string.Format("Ready. Connected {0} MCP server(s), {1} A2A agent(s).",
                    _connectedServers.Count, _connectedA2AAgents.Count));
            }
            catch (Exception ex)
            {
                _lastError = ex.ToString();
                Debug.LogError(string.Format("[LiveLink-Agent] Initialization failed: {0}", _lastError));
                SetStatus("Agent initialization failed.");
                string initializationError = _lastError;
                DispatchToMainThread(() => OnError.Invoke(initializationError));
                await DisposeConnectionsAsync().ConfigureAwait(false);
                _agent = null;
                _chatHistoryProvider = null;
                _agentSessions.Clear();
                throw;
            }
            finally
            {
                _initializationLock.Release();
            }
        }

        public void ResetSession()
        {
            _ = ResetSessionAsync();
        }

        public Task ResetSessionAsync()
        {
            return ResetSessionAsync(DefaultSessionId, CancellationToken.None);
        }

        /// <summary>Resets only the named session, waiting for its current turn to finish.</summary>
        public async Task ResetSessionAsync(
            string sessionId,
            CancellationToken cancellationToken = default)
        {
            string normalizedSessionId = NormalizeSessionId(sessionId);
            await _initializationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_agent == null)
                {
                    return;
                }

                AgentSessionEntry entry = GetOrCreateSessionEntry(normalizedSessionId);
                await WaitForSessionLockAsync(entry.RunLock, cancellationToken).ConfigureAwait(false);
                try
                {
                    AgentSession session = await entry.Agent.CreateSessionAsync().ConfigureAwait(false);
                    AssociateSessionHistory(session, normalizedSessionId);
                    entry.Session = session;
                }
                finally
                {
                    entry.RunLock.Release();
                }
            }
            finally
            {
                _initializationLock.Release();
            }

            SetStatus("Agent session reset: " + normalizedSessionId);
        }

        public void SubmitMessage(string message)
        {
            _ = SendMessageAsync(message);
        }

        public new void SendMessage(string message)
        {
            SubmitMessage(message);
        }

        /// <summary>
        /// Runs the agent with the given message and returns a structured <see cref="AgentResponse"/>
        /// containing all messages, tool calls, usage information, and finish reason.
        /// </summary>
        /// <remarks>
        /// This is the primary API for interacting with the agent. It returns the full
        /// <see cref="AgentResponse"/> from the Microsoft Agent Framework, giving callers
        /// access to intermediate steps (<see cref="AgentResponse.Messages"/>), token usage
        /// (<see cref="AgentResponse.Usage"/>), and finish reason (<see cref="AgentResponse.FinishReason"/>).
        /// </remarks>
        public async Task<AgentResponse> RunAsync(string message, CancellationToken cancellationToken = default)
        {
            if (_turnClient != null)
            {
                AgentResult result = await RunAsync(new AgentRequest
                {
                    Message = message ?? string.Empty,
                    AgentId = AgentId,
                    SessionId = DefaultSessionId
                }, cancellationToken).ConfigureAwait(false);
                return new AgentResponse(new ChatMessage(ChatRole.Assistant, result.Text ?? string.Empty))
                {
                    AgentId = result.AgentId
                };
            }
            return await RunMicrosoftAsync(message, DefaultSessionId, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Runs a request through the AIIA-owned API without exposing framework types.</summary>
        public async Task<AgentResult> RunAsync(
            AgentRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (_turnClient != null)
                return await RunTurnClientAsync(request, cancellationToken).ConfigureAwait(false);
            string sessionId = NormalizeSessionId(request.SessionId);
            string message = request.Message;
            if (request.Context != null || request.ResponseSchema != null || _contextProviders.Count > 0)
            {
                AgentContext context = request.Context ?? await ContextAssembler.CollectAsync(
                    _contextProviders,
                    CreateContextRequest(sessionId, request.TriggerId),
                    cancellationToken).ConfigureAwait(false);
                message = BuildModelTurnMessage(request, context);
            }

            string budgetDenial = null;
            try
            {
                AgentResponse response = await RunMicrosoftAsync(
                    message, sessionId, cancellationToken, policy: request.Policy,
                    requestContent: request.Content, onBudgetExhausted: reason => budgetDenial = reason).ConfigureAwait(false);
                AgentResult result = new AgentResult
                {
                    Success = true,
                    AgentId = AgentId,
                    SessionId = sessionId,
                    RunId = string.IsNullOrWhiteSpace(request.RunId) ? "run-" + Guid.NewGuid().ToString("N") : request.RunId,
                    TriggerId = request.TriggerId,
                    Text = response?.Text ?? string.Empty,
                    Usage = response?.Usage == null ? null : new AIIA.Core.Agent.AgentUsage
                    {
                        InputTokens = (int)(response.Usage.InputTokenCount ?? 0),
                        OutputTokens = (int)(response.Usage.OutputTokenCount ?? 0),
                        TotalTokens = (int)(response.Usage.TotalTokenCount ?? 0)
                    },
                    FinishReason = response?.FinishReason?.ToString()
                };
                if (request.ResponseSchema != null)
                    result = ApplySchema(request.ResponseSchema, result);
                if (!string.IsNullOrWhiteSpace(budgetDenial)) result = StopForBudget(result, budgetDenial);
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new AgentResult
                {
                    Success = false,
                    SessionId = sessionId,
                    Error = ex.ToString()
                };
            }
        }

        private async Task<AgentResponse> RunMicrosoftAsync(
            string message,
            string sessionId,
            CancellationToken cancellationToken,
            A2ARequestContext a2aContext = null,
            AgentRunPolicy policy = null,
            IList<AgentContentPart> requestContent = null,
            Action<string> onBudgetExhausted = null)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                throw new ArgumentException("Message cannot be empty.", nameof(message));
            }

            string budgetDenial;
            IDisposable budgetScope;
            if (!TryBeginBudgetedTurn(out budgetDenial, out budgetScope, policy))
                throw new InvalidOperationException(budgetDenial);
            try
            {
            string normalizedSessionId = NormalizeSessionId(sessionId);
            AgentSessionEntry entry = await GetSessionEntryForRunAsync(
                normalizedSessionId, cancellationToken, a2aContext).ConfigureAwait(false);
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, entry.LifetimeToken))
            {
                await entry.RunLock.WaitAsync(linkedCts.Token).ConfigureAwait(false);
                try
                {
                    Interlocked.Increment(ref _activeRunCount);
                    ThrowIfSessionEntryIsStale(entry);
                    SetStatus("Running agent session: " + normalizedSessionId);
                    using IDisposable toolCallScope = CreateCapabilitySessionScope(entry, normalizedSessionId, policy);

                    if (entry.Session == null)
                    {
                        AgentSession session = await entry.Agent.CreateSessionAsync().ConfigureAwait(false);
                        AssociateSessionHistory(session, normalizedSessionId);
                        entry.Session = session;
                    }

                    AgentResponse response = await entry.Agent.RunAsync(
                        CreateFrameworkMessage(message, requestContent), entry.Session, cancellationToken: linkedCts.Token).ConfigureAwait(false);
                    _lastAgentResponse = response;
                    _lastResponse = response?.Text ?? string.Empty;
                    string budgetExceeded = AccountTurnTokens(response == null || response.Usage == null
                        ? 0
                        : (int)(response.Usage.TotalTokenCount ?? 0));
                    ExecutionBudgetTracker currentBudget = AgentRunBudget.CurrentTracker;
                    if (currentBudget != null && currentBudget.IsWallTimeExhausted(DateTimeOffset.UtcNow))
                        budgetExceeded = currentBudget.ExhaustedReason(DateTimeOffset.UtcNow);
                    if (!string.IsNullOrWhiteSpace(budgetExceeded)) onBudgetExhausted?.Invoke(budgetExceeded);

                    SetStatus("Response received.");
                    string completedResponse = _lastResponse;
                    DispatchToMainThread(() => OnResponseReceived.Invoke(completedResponse));
                    return response;
                }
                catch (Exception ex)
                {
                    _lastError = ex.ToString();
                    Debug.LogError(string.Format("[LiveLink-Agent] Request failed: {0}", _lastError));
                    SetStatus("Agent request failed.");
                    string requestError = _lastError;
                    DispatchToMainThread(() => OnError.Invoke(requestError));
                    throw;
                }
                finally
                {
                    Interlocked.Decrement(ref _activeRunCount);
                    entry.RunLock.Release();
                }
            }
            }
            finally
            {
                if (budgetScope != null) budgetScope.Dispose();
            }
        }

        private static ChatMessage CreateFrameworkMessage(string message, IList<AgentContentPart> parts)
        {
            var content = new List<AIContent> { new TextContent(message ?? string.Empty) };
            if (parts != null)
            {
                foreach (AgentContentPart part in parts)
                {
                    if (part == null) continue;
                    if (part.Kind == AgentContentKind.Image || part.Kind == AgentContentKind.Audio)
                    {
                        content.Add(new DataContent(part.Data ?? Array.Empty<byte>(),
                            string.IsNullOrWhiteSpace(part.MimeType) ? "application/octet-stream" : part.MimeType));
                    }
                    else if (part.Kind == AgentContentKind.EntityRef)
                    {
                        content.Add(new TextContent("Entity: " + part.EntityId));
                    }
                    else if (!string.IsNullOrWhiteSpace(part.Text ?? part.Json))
                    {
                        content.Add(new TextContent(part.Text ?? part.Json));
                    }
                }
            }
            return new ChatMessage(ChatRole.User, content);
        }

        /// <summary>
        /// Runs the agent with streaming enabled, yielding <see cref="AgentResponseUpdate"/>
        /// chunks as they are produced. Each update may contain text, function calls,
        /// function results, or other content types.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Streaming updates are typed — inspect <see cref="AgentResponseUpdate.Contents"/>
        /// to distinguish between <see cref="TextContent"/>, <see cref="FunctionCallContent"/>,
        /// and <see cref="FunctionResultContent"/>.
        /// </para>
        /// <para>
        /// The caller must consume the full stream. Partial consumption may leave the agent
        /// in an inconsistent state.
        /// </para>
        /// <para>
        /// Any failure raised while the stream is running — an authentication rejection, a rate
        /// limit, an unknown model name, a tool that threw — is recorded in <see cref="LastError"/>,
        /// logged, reported through <see cref="OnError"/> and then rethrown to the caller.
        /// <see cref="OperationCanceledException"/> is the one exception: it is rethrown untouched
        /// so the caller can tell a user cancellation from a timeout.
        /// </para>
        /// </remarks>
        public async IAsyncEnumerable<AgentResponseUpdate> RunStreamingAsync(
            string message,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (_turnClient == null)
            {
                await foreach (AgentResponseUpdate update in RunMicrosoftStreamingAsync(
                    message, DefaultSessionId, null, null, cancellationToken))
                    yield return update;
                yield break;
            }

            await foreach (AgentEvent evt in RunStreamingAsync(
                AgentRequest.FromMessage(message, DefaultSessionId), cancellationToken))
            {
                if (evt.Type == AgentEventType.TextDelta && !string.IsNullOrEmpty(evt.Text))
                    yield return new AgentResponseUpdate(ChatRole.Assistant, evt.Text);
            }
        }

        private async IAsyncEnumerable<AgentResponseUpdate> RunMicrosoftStreamingAsync(
            string message,
            string sessionId,
            AgentRunPolicy policy,
            IList<AgentContentPart> requestContent = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                throw new ArgumentException("Message cannot be empty.", nameof(message));
            }

            string streamBudgetDenial;
            IDisposable streamBudgetScope;
            if (!TryBeginBudgetedTurn(out streamBudgetDenial, out streamBudgetScope))
                throw new InvalidOperationException(streamBudgetDenial);
            try
            {
            string normalizedSessionId = NormalizeSessionId(sessionId);
            AgentSessionEntry entry = await GetSessionEntryForRunAsync(
                normalizedSessionId, cancellationToken).ConfigureAwait(false);
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, entry.LifetimeToken))
            {
                await entry.RunLock.WaitAsync(linkedCts.Token).ConfigureAwait(false);
                try
                {
                    Interlocked.Increment(ref _activeRunCount);
                    SetStatus("Streaming agent session: " + normalizedSessionId);
                    using IDisposable toolCallScope = CreateCapabilitySessionScope(entry, normalizedSessionId, policy);

                    // C# forbids 'yield return' inside a try block with a catch clause, so the stream
                    // is driven through its enumerator by hand: every step that can throw is wrapped,
                    // and only the yield itself sits outside the guarded region.
                    IAsyncEnumerator<AgentResponseUpdate> updates;
                    try
                    {
                        ThrowIfSessionEntryIsStale(entry);
                        if (entry.Session == null)
                        {
                            AgentSession session = await entry.Agent.CreateSessionAsync().ConfigureAwait(false);
                            AssociateSessionHistory(session, normalizedSessionId);
                            entry.Session = session;
                        }

                        updates = entry.Agent
                            .RunStreamingAsync(CreateFrameworkMessage(message, requestContent), entry.Session, cancellationToken: linkedCts.Token)
                            .GetAsyncEnumerator(linkedCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        ReportStreamingFailure(ex);
                        throw;
                    }

                    var sb = new StringBuilder();
                    int streamedTokens = 0;
                    try
                    {
                        while (true)
                        {
                            AgentResponseUpdate update;
                            try
                            {
                                if (!await updates.MoveNextAsync().ConfigureAwait(false))
                                {
                                    break;
                                }

                                linkedCts.Token.ThrowIfCancellationRequested();
                                update = updates.Current;

                                // Accumulate text for LastResponse.
                                if (update.Text != null)
                                {
                                    sb.Append(update.Text);
                                }

                                // Fire OnToolCall for function call content.
                                foreach (var content in update.Contents ?? System.Array.Empty<AIContent>())
                                {
                                    if (content is FunctionCallContent fcc)
                                    {
                                        string toolName = fcc.Name ?? "(unknown)";
                                        string toolArgs = fcc.Arguments != null
                                            ? System.Text.Json.JsonSerializer.Serialize(fcc.Arguments)
                                            : "{}";
                                        DispatchToMainThread(() => OnToolCall.Invoke(toolName, toolArgs));
                                    }
                                    else if (content is UsageContent usage && usage.Details != null)
                                    {
                                        streamedTokens += (int)(usage.Details.TotalTokenCount ?? 0);
                                    }
                                }
                            }
                            catch (OperationCanceledException)
                            {
                                // User cancel and turn timeout are told apart by the caller; leave
                                // LastError and OnError alone so that distinction survives.
                                throw;
                            }
                            catch (Exception ex)
                            {
                                ReportStreamingFailure(ex);
                                throw;
                            }

                            yield return update;
                        }
                    }
                    finally
                    {
                        await updates.DisposeAsync().ConfigureAwait(false);
                    }

                    _lastResponse = sb.ToString();
                    AccountTurnTokens(streamedTokens);
                    SetStatus("Response received.");
                    string completedResponse = _lastResponse;
                    DispatchToMainThread(() => OnResponseReceived.Invoke(completedResponse));
                }
                finally
                {
                    Interlocked.Decrement(ref _activeRunCount);
                    entry.RunLock.Release();
                }
            }
            }
            finally
            {
                if (streamBudgetScope != null) streamBudgetScope.Dispose();
            }
        }

        /// <summary>Streams framework-neutral deltas and tool events for one isolated session.</summary>
        public async IAsyncEnumerable<AgentEvent> RunStreamingAsync(
            AgentRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (_turnClient != null)
            {
                AgentResult scripted = await RunTurnClientAsync(request, cancellationToken).ConfigureAwait(false);
                yield return new AgentEvent
                {
                    Type = scripted.Success ? AgentEventType.TextDelta : AgentEventType.Failed,
                    SessionId = scripted.SessionId,
                    RunId = scripted.RunId,
                    Text = scripted.Text,
                    FinishReason = scripted.FinishReason,
                    Usage = scripted.Usage
                };
                yield return new AgentEvent
                {
                    Type = scripted.Success ? AgentEventType.Completed : AgentEventType.Failed,
                    SessionId = scripted.SessionId,
                    RunId = scripted.RunId,
                    Text = scripted.Success ? scripted.Text : scripted.Error,
                    FinishReason = scripted.FinishReason,
                    Usage = scripted.Usage
                };
                yield break;
            }
            string sessionId = NormalizeSessionId(request.SessionId);
            string message = request.Message;
            if (request.Context != null || request.ResponseSchema != null || _contextProviders.Count > 0)
            {
                AgentContext context = request.Context ?? await ContextAssembler.CollectAsync(
                    _contextProviders, CreateContextRequest(sessionId, request.TriggerId), cancellationToken);
                message = BuildModelTurnMessage(request, context);
            }
            IAsyncEnumerator<AgentResponseUpdate> updates = null;
            Exception initializationFailure = null;
            try
            {
                updates = RunMicrosoftStreamingAsync(message, sessionId, request.Policy, request.Content, cancellationToken)
                    .GetAsyncEnumerator(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                initializationFailure = ex;
            }

            if (initializationFailure != null)
            {
                yield return new AgentEvent
                {
                    Type = AgentEventType.Failed,
                    SessionId = sessionId,
                    Text = initializationFailure.ToString()
                };
                yield break;
            }

            var responseText = new StringBuilder();
            var toolNamesByCallId = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                while (true)
                {
                    AgentResponseUpdate update = null;
                    Exception failure = null;
                    bool completed = false;
                    try
                    {
                        if (await updates.MoveNextAsync().ConfigureAwait(false))
                        {
                            update = updates.Current;
                        }
                        else
                        {
                            completed = true;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }

                    if (failure != null)
                    {
                        yield return new AgentEvent
                        {
                            Type = AgentEventType.Failed,
                            SessionId = sessionId,
                            Text = failure.ToString()
                        };
                        yield break;
                    }

                    if (completed)
                    {
                        AgentEvent completion = new AgentEvent
                        {
                            Type = AgentEventType.Completed,
                            SessionId = sessionId,
                            Text = responseText.ToString()
                        };
                        if (request.ResponseSchema != null)
                        {
                            AgentResult structured = StructuredOutput.Apply(request.ResponseSchema,
                                new AgentResult { Success = true, Text = responseText.ToString() });
                            if (!structured.Success)
                            {
                                completion.Type = AgentEventType.Failed;
                                completion.Text = structured.Error;
                                completion.FinishReason = structured.FinishReason;
                            }
                        }
                        yield return completion;
                        yield break;
                    }

                    if (!string.IsNullOrEmpty(update?.Text))
                    {
                        responseText.Append(update.Text);
                        yield return new AgentEvent
                        {
                            Type = AgentEventType.TextDelta,
                            SessionId = sessionId,
                            Text = update.Text
                        };
                    }

                    foreach (AIContent content in update?.Contents ?? System.Array.Empty<AIContent>())
                    {
                        if (content is FunctionCallContent call)
                        {
                            string toolName = call.Name ?? "(unknown)";
                            if (!string.IsNullOrEmpty(call.CallId))
                            {
                                toolNamesByCallId[call.CallId] = toolName;
                            }

                            yield return new AgentEvent
                            {
                                Type = AgentEventType.ToolCall,
                                SessionId = sessionId,
                                ToolName = toolName,
                                ToolArguments = call.Arguments != null
                                    ? JsonSerializer.Serialize(call.Arguments)
                                    : "{}"
                            };
                        }
                        else if (content is FunctionResultContent result)
                        {
                            string toolName;
                            if (result.CallId == null
                                || !toolNamesByCallId.TryGetValue(result.CallId, out toolName))
                            {
                                toolName = "(unknown)";
                            }

                            yield return new AgentEvent
                            {
                                Type = AgentEventType.ToolResult,
                                SessionId = sessionId,
                                ToolName = toolName,
                                Text = DescribeToolResult(result)
                            };
                        }
                    }
                }
            }
            finally
            {
                await updates.DisposeAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Records, logs and publishes a streaming failure before it is rethrown.
        /// </summary>
        private void ReportStreamingFailure(Exception exception)
        {
            _lastError = exception.ToString();

            // The stream is pumped on a thread-pool thread; logging from there can crash IL2CPP
            // players (Quest), so the log call is marshalled to the main thread.
            MainThreadDispatcher.LogErrorSafe(string.Format("[LiveLink-Agent] Streaming request failed: {0}", _lastError));
            SetStatus("Agent request failed.");
            string errorMessage = _lastError;
            DispatchToMainThread(() => OnError.Invoke(errorMessage));
        }

        private static string NormalizeSessionId(string sessionId)
        {
            return string.IsNullOrWhiteSpace(sessionId) ? DefaultSessionId : sessionId.Trim();
        }

        private static string BuildA2ASessionId(A2ARequestContext request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return A2ASessionPrefix
                + "principal:" + HashSessionComponent(request.Principal.Id)
                + ":context:" + HashSessionComponent(request.ContextId);
        }

        private static string HashSessionComponent(string value)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? string.Empty));
                var builder = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) builder.Append(hash[i].ToString("x2"));
                return builder.ToString();
            }
        }

        private IDisposable CreateCapabilitySessionScope(
            AgentSessionEntry entry,
            string sessionId,
            AgentRunPolicy policy = null)
        {
            bool a2a = entry.TrustedPrincipalId != null;
            return CapabilityAIFunction.BeginSessionScope(
                a2a ? AIIA.Core.Capabilities.CapabilityOrigin.A2A : AIIA.Core.Capabilities.CapabilityOrigin.InProcess,
                a2a ? entry.TrustedPrincipalId : "embedded-agent",
                sessionId,
                a2a ? entry.PrincipalIsAuthenticated : true,
                a2a ? entry.AllowA2AMutation && (policy?.AllowStateMutation ?? true) : (policy?.AllowStateMutation ?? true),
                AgentId,
                _roleId,
                policy?.AllowExternalSideEffects ?? (policy?.AllowStateMutation ?? true),
                _capabilityProfile,
                _boundEntity);
        }

        private static void ValidateA2ABinding(AgentSessionEntry entry, A2ARequestContext request)
        {
            if (request == null) return;
            if (!string.Equals(entry.TrustedPrincipalId, request.Principal.Id, StringComparison.Ordinal)
                || !string.Equals(entry.TrustedContextId, request.ContextId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The A2A session is bound to a different principal or context.");
            }
        }

        /// <summary>Creates an entry for the current agent generation. Caller holds _initializationLock.</summary>
        private AgentSessionEntry CreateSessionEntry(AgentSession session)
        {
            return new AgentSessionEntry
            {
                Agent = _agent,
                Session = session,
                Generation = _sessionGeneration,
                LifetimeToken = _sessionLifetimeCts.Token
            };
        }

        /// <summary>Gets or creates an entry. Caller holds _initializationLock.</summary>
        private AgentSessionEntry GetOrCreateSessionEntry(
            string sessionId,
            A2ARequestContext a2aContext = null)
        {
            if (_agentSessions.TryGetValue(sessionId, out AgentSessionEntry entry))
            {
                ValidateA2ABinding(entry, a2aContext);
                return entry;
            }

            entry = CreateSessionEntry(null);
            if (a2aContext != null)
            {
                entry.TrustedPrincipalId = a2aContext.Principal.Id;
                entry.TrustedContextId = a2aContext.ContextId;
                entry.PrincipalIsAuthenticated = a2aContext.Principal.IsAuthenticated;
                entry.AllowA2AMutation = entry.PrincipalIsAuthenticated &&
                    _config.A2AHostConfig.AllowExternalMutationTools;
            }
            _agentSessions.Add(sessionId, entry);
            return entry;
        }

        private async Task<AgentSessionEntry> GetSessionEntryForRunAsync(
            string sessionId,
            CancellationToken cancellationToken,
            A2ARequestContext a2aContext = null)
        {
            if (!_isInitialized)
            {
                await InitializeAsync(cancellationToken).ConfigureAwait(false);
            }

            await _initializationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!_isInitialized || _agent == null)
                {
                    throw new InvalidOperationException("The embedded agent runtime is shutting down or is not initialized.");
                }

                return GetOrCreateSessionEntry(sessionId, a2aContext);
            }
            finally
            {
                _initializationLock.Release();
            }
        }

        private void AssociateSessionHistory(AgentSession session, string sessionId)
        {
            if (_chatHistoryProvider == null)
            {
                return;
            }

            if (_chatHistoryProvider is FileChatHistoryProvider fileProvider)
            {
                string scopedSessionId = string.Equals(AgentId, "local-agent", StringComparison.Ordinal)
                    ? sessionId
                    : AgentId + ":" + sessionId;
                fileProvider.SetConversationId(session, scopedSessionId);
                return;
            }

            if (!string.Equals(sessionId, DefaultSessionId, StringComparison.Ordinal))
            {
                throw new NotSupportedException(
                    "The configured chat history provider cannot prove SessionId isolation. " +
                    "Disable persistent history for isolated sessions or use FileChatHistoryProvider.");
            }
        }

        private void ThrowIfSessionEntryIsStale(AgentSessionEntry entry)
        {
            if (_isInitialized
                && entry.Generation == _sessionGeneration
                && ReferenceEquals(_agent, entry.Agent))
            {
                return;
            }

            if (entry.LifetimeToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(entry.LifetimeToken);
            }

            throw new InvalidOperationException("The agent session belongs to a previous runtime generation.");
        }

        private static async Task WaitForSessionLockAsync(
            SemaphoreSlim sessionLock,
            CancellationToken cancellationToken)
        {
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(SessionDrainTimeoutSeconds));
                try
                {
                    await sessionLock.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                    when (!cancellationToken.IsCancellationRequested && timeoutCts.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        "Timed out waiting for an agent session turn to finish. The session was left unchanged.");
                }
            }
        }

        /// <summary>
        /// Sends a message and returns the aggregated text response.
        /// Convenience wrapper around <see cref="RunAsync"/> for backward compatibility.
        /// </summary>
        public async Task<string> SendMessageAsync(string message, CancellationToken cancellationToken = default)
        {
            AgentResponse response = await RunAsync(message, cancellationToken).ConfigureAwait(false);
            return response.Text;
        }

        private static IList<AgentContentPart> CreateContentFromA2AParts(IReadOnlyList<A2APart> parts)
        {
            var content = new List<AgentContentPart>();
            if (parts == null) return content;
            foreach (A2APart part in parts)
            {
                if (part.Kind == PartKind.Text) content.Add(AgentContentPart.FromText(part.Text));
                else if (part.Kind == PartKind.Data)
                    content.Add(AgentContentPart.FromJson(part.Data is System.Text.Json.JsonElement json
                        ? json.GetRawText() : JsonSerializer.Serialize(part.Data)));
                else if (part.Raw != null)
                {
                    AgentContentKind kind = part.MediaType != null && part.MediaType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
                        ? AgentContentKind.Audio : AgentContentKind.Image;
                    content.Add(AgentContentPart.FromBytes(kind, part.MediaType ?? "application/octet-stream", part.Raw, part.Filename));
                }
                else if (part.Url != null)
                {
                    content.Add(AgentContentPart.FromJson(JsonSerializer.Serialize(new
                    {
                        url = part.Url, mediaType = part.MediaType, filename = part.Filename
                    }), part.Filename));
                }
            }
            return content;
        }

        private async Task<string> SendMessageAsync(
            string message,
            string sessionId,
            CancellationToken cancellationToken,
            A2ARequestContext a2aContext = null,
            IList<AgentContentPart> requestContent = null)
        {
            AgentResponse response = await RunMicrosoftAsync(message, sessionId, cancellationToken, a2aContext, requestContent: requestContent)
                .ConfigureAwait(false);
            return response.Text;
        }

        /// <summary>
        /// Runs a streaming turn and reports progress through UnityEvents only.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is the entry point for in-application UI. Unlike <see cref="RunStreamingAsync"/>,
        /// it exposes no Microsoft Agent Framework types, so callers in the default Unity
        /// assembly can drive the agent without referencing the framework assemblies.
        /// </para>
        /// <para>
        /// The turn reports through <see cref="OnResponseDelta"/> (incremental text),
        /// <see cref="OnToolCall"/> / <see cref="OnToolResult"/> (tool activity),
        /// <see cref="OnResponseReceived"/> (final text) and <see cref="OnTurnEnded"/>
        /// (always fired, with the outcome). All events are raised on the Unity main thread.
        /// </para>
        /// <para>
        /// Only one turn runs at a time. Starting a turn while <see cref="IsStreaming"/>
        /// is true is ignored — call <see cref="CancelTurn"/> first.
        /// </para>
        /// </remarks>
        public void StartTurn(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            if (IsStreaming)
            {
                Debug.LogWarning("[LiveLink-Agent] A turn is already streaming; ignoring StartTurn.");
                return;
            }

            var cts = new CancellationTokenSource();
            if (_turnTimeoutSeconds > 0)
            {
                cts.CancelAfter(TimeSpan.FromSeconds(_turnTimeoutSeconds));
            }

            _turnCancelledByUser = false;
            _turnCts = cts;
            if (_turnClient != null)
            {
                RunBackgroundTask(() => RunScriptedTurnAsync(message, cts));
                return;
            }
            RunBackgroundTask(() => RunTurnAsync(message, cts.Token));
        }

        /// <summary>
        /// Cancels the turn started by <see cref="StartTurn"/>. Safe to call when idle.
        /// </summary>
        public void CancelTurn()
        {
            CancellationTokenSource cts = _turnCts;
            if (cts == null)
            {
                return;
            }

            _turnCancelledByUser = true;

            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Turn already finished and disposed its source.
            }
        }

        private async Task RunTurnAsync(string message, CancellationToken cancellationToken)
        {
            string outcome = TurnOutcomeCompleted;

            // Function results only carry a call id, so remember the name each id was called with
            // to give the UI something human-readable to display.
            var toolNamesByCallId = new Dictionary<string, string>();

            try
            {
                await foreach (AgentResponseUpdate update in RunStreamingAsync(message, cancellationToken).ConfigureAwait(false))
                {
                    string delta = update.Text;
                    if (!string.IsNullOrEmpty(delta))
                    {
                        DispatchToMainThread(() => OnResponseDelta.Invoke(delta));
                    }

                    foreach (AIContent content in update.Contents ?? System.Array.Empty<AIContent>())
                    {
                        if (content is FunctionCallContent call && !string.IsNullOrEmpty(call.CallId))
                        {
                            toolNamesByCallId[call.CallId] = call.Name ?? "(unknown)";
                            continue;
                        }

                        if (content is FunctionResultContent result)
                        {
                            string toolResult = DescribeToolResult(result);
                            string toolName;
                            if (result.CallId == null || !toolNamesByCallId.TryGetValue(result.CallId, out toolName))
                            {
                                toolName = "(unknown)";
                            }

                            DispatchToMainThread(() => OnToolResult.Invoke(toolName, toolResult));
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (_turnCancelledByUser)
                {
                    outcome = TurnOutcomeCancelled;
                    SetStatus("Turn cancelled.");
                }
                else
                {
                    // The token only trips on its own when the timeout fires.
                    outcome = TurnOutcomeFailed;
                    _lastError = string.Format(
                        "Agent turn produced no response within {0}s. The chat backend at '{1}' may be unreachable, or the model name may be wrong.",
                        _turnTimeoutSeconds,
                        _config != null ? _config.ApiEndpoint : "(no config)");
                    MainThreadDispatcher.LogErrorSafe("[LiveLink-Agent] " + _lastError);
                    SetStatus("Agent turn timed out.");
                    string timeoutMessage = _lastError;
                    DispatchToMainThread(() => OnError.Invoke(timeoutMessage));
                }
            }
            catch (Exception)
            {
                // RunStreamingAsync (and InitializeAsync beneath it) records LastError, logs the
                // failure, sets the status and fires OnError before rethrowing, so there is
                // nothing left to report here beyond the outcome.
                outcome = TurnOutcomeFailed;
            }
            finally
            {
                CancellationTokenSource cts = _turnCts;
                _turnCts = null;
                cts?.Dispose();

                string finalOutcome = outcome;
                DispatchToMainThread(() => OnTurnEnded.Invoke(finalOutcome));
            }
        }

        private static string DescribeToolResult(FunctionResultContent result)
        {
            object value = result.Result;
            if (value == null)
            {
                return string.Empty;
            }

            if (value is string text)
            {
                return text;
            }

            try
            {
                return JsonSerializer.Serialize(value);
            }
            catch (Exception)
            {
                return value.ToString();
            }
        }

        public async Task ShutdownAsync(CancellationToken cancellationToken = default)
        {
            CancelTurn();
            StopMcpHeartbeat();

            await _initializationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // Invalidate the generation before draining. Runs that captured an entry can still
                // finish with their AIAgent, but no successor turn may start on that entry.
                _isInitialized = false;
                _sessionGeneration++;
                try { _sessionLifetimeCts?.Cancel(); } catch (ObjectDisposedException) { }
                _agent = null;
                _chatHistoryProvider = null;
                _availableToolNames.Clear();

                // Stop A2A host server before waiting for callbacks it may have started.
                if (_a2aHostServer != null)
                {
                    try { _a2aHostServer.Dispose(); } catch { }
                    _a2aHostServer = null;
                }

                var drainTasks = new List<Task>(_agentSessions.Count);
                foreach (KeyValuePair<string, AgentSessionEntry> pair in _agentSessions)
                {
                    drainTasks.Add(WaitAndReleaseSessionLockAsync(pair.Value, cancellationToken));
                }
                await Task.WhenAll(drainTasks).ConfigureAwait(false);

                foreach (KeyValuePair<string, AgentSessionEntry> pair in _agentSessions)
                {
                    pair.Value.RunLock.Dispose();
                }
                _agentSessions.Clear();

                await DisposeConnectionsAsync().ConfigureAwait(false);
                SetStatus("Stopped.");
            }
            finally
            {
                _initializationLock.Release();
            }
        }

        private static async Task WaitAndReleaseSessionLockAsync(
            AgentSessionEntry entry,
            CancellationToken cancellationToken)
        {
            bool lockTaken = false;
            try
            {
                await WaitForSessionLockAsync(entry.RunLock, cancellationToken).ConfigureAwait(false);
                lockTaken = true;
            }
            finally
            {
                if (lockTaken)
                {
                    entry.RunLock.Release();
                }
            }
        }

        private async Task<ConnectedA2AAgent> ConnectA2AAgentAsync(AgentA2ARemoteConfig config, CancellationToken cancellationToken)
        {
            Uri endpoint = new Uri(config.Endpoint);
            Dictionary<string, string> headers = config.GetHeadersDictionary();

            // Create a custom handler that accepts self-signed certs if configured.
            HttpMessageHandler certHandler = config.AcceptSelfSignedCertificates
                ? A2AClient.CreateHandlerWithCertificateValidation((_, _, _, _) => true)
                : null;

            A2AAgentCard card = null;
            if (config.UseAgentCardDiscovery)
            {
                SetStatus(string.Format("Discovering A2A agent card: {0}...", config.DisplayName));
                card = await A2AClient.GetAgentCardAsync(
                        endpoint, headers, config.ConnectionTimeoutSeconds, certHandler)
                    .ConfigureAwait(false);
            }

            Uri agentEndpoint = A2AClient.SelectJsonRpcEndpoint(endpoint, card);

            // Pass the cert handler to the client so it applies to all requests.
            var client = certHandler != null
                ? new A2AClient(agentEndpoint, certHandler, headers, config.ConnectionTimeoutSeconds)
                : new A2AClient(agentEndpoint, headers, config.ConnectionTimeoutSeconds);

            try
            {
                var tool = new A2AAgentToolWrapper(
                    config.DisplayName, client, card, config.EnableStreaming, EmitToolCall,
                    toolNamePrefix: config.DelegateToolPrefix);

                return new ConnectedA2AAgent
                {
                    DisplayName = config.DisplayName,
                    Client = client,
                    AgentCard = card,
                    Tool = tool
                };
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        private async Task<ConnectedMcpServer> ConnectLocalLiveLinkServerAsync(CancellationToken cancellationToken)
        {
            if (_liveLinkManager == null)
            {
                throw new InvalidOperationException("No LiveLinkManager was found. Assign one to the EmbeddedAgentRuntime or place a LiveLinkManager in the scene.");
            }

            if (_config.LocalCapabilityTransport == AgentLocalCapabilityTransport.InProcess)
            {
                var connected = new ConnectedMcpServer
                {
                    DisplayName = "Unity Capabilities (In-Process)",
                    IsLocal = true,
                    Client = null,
                    ServerName = "AIIA Unity Capability Provider",
                    ServerVersion = "1.0"
                };
                IReadOnlyList<AITool> tools = await CapabilityToolFactory.CreateToolsAsync(
                    _liveLinkManager.Capabilities,
                    _config.AllowSceneMutationTools,
                    cancellationToken);
                foreach (AITool tool in tools)
                {
                    connected.Tools.Add(WrapToolForEvent(tool));
                    connected.ToolNames.Add(tool.Name);
                }
                connected.ToolNames.Sort(StringComparer.OrdinalIgnoreCase);
                return connected;
            }

            if (_config.AutoStartLocalLiveLinkMcp && !_liveLinkManager.IsMCPServerRunning)
            {
                DispatchToMainThread(_liveLinkManager.StartMCPServer);
                await WaitForLocalServerAsync(cancellationToken).ConfigureAwait(false);
            }

            if (!_liveLinkManager.IsMCPServerRunning)
            {
                throw new InvalidOperationException("The local LiveLink MCP server is not running.");
            }

            SetStatus("Waiting for local LiveLink MCP readiness...");
            await WaitForLocalServerReadinessAsync(cancellationToken).ConfigureAwait(false);

            AgentMcpHttpTransportMode localTransportMode = GetEffectiveLocalTransportMode();
            string localEndpoint = GetLocalEndpoint(localTransportMode);
            float localTimeoutSeconds = GetEffectiveLocalConnectionTimeoutSeconds();
            McpClient client = await AgentMcpClientFactory.CreateLocalClientAsync(
                localEndpoint,
                localTransportMode,
                localTimeoutSeconds,
                cancellationToken,
                _liveLinkManager.LocalMcpAgentCredential,
                _config.AllowSceneMutationTools).ConfigureAwait(false);

            return await CreateConnectedServerAsync("LiveLink MCP", true, client, null).ConfigureAwait(false);
        }

        private async Task<ConnectedMcpServer> ConnectExternalServerAsync(AgentExternalMcpServerConfig config, CancellationToken cancellationToken)
        {
            McpClient client = await AgentMcpClientFactory.CreateExternalClientAsync(config, cancellationToken).ConfigureAwait(false);
            return await CreateConnectedServerAsync(config.DisplayName, false, client, config).ConfigureAwait(false);
        }

        private async Task<ConnectedMcpServer> CreateConnectedServerAsync(string displayName, bool isLocal, McpClient client, AgentExternalMcpServerConfig config)
        {
            var connectedServer = new ConnectedMcpServer
            {
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? "MCP Server" : displayName,
                IsLocal = isLocal,
                Client = client,
                ServerInstructions = client.ServerInstructions,
                ServerName = client.ServerInfo.Name,
                ServerVersion = client.ServerInfo.Version,
                ExternalConfig = config
            };

            IList<McpClientTool> discoveredTools = await WithTimeout(
                client.ListToolsAsync(cancellationToken: CancellationToken.None).AsTask(),
                TimeSpan.FromSeconds(ToolDiscoveryTimeoutSeconds),
                string.Format("Timed out while listing tools from MCP server '{0}'.", connectedServer.DisplayName))
                .ConfigureAwait(false);

            foreach (AITool tool in discoveredTools.Cast<AITool>())
            {
                if (isLocal && !_config.AllowSceneMutationTools && AgentToolNames.IsSceneMutationTool(tool.Name))
                {
                    continue;
                }

                if (!isLocal && config != null && !config.IsToolAllowed(tool.Name))
                {
                    continue;
                }

                connectedServer.Tools.Add(WrapToolForEvent(tool, mayHaveExternalEffects: !isLocal));
                connectedServer.ToolNames.Add(tool.Name);
            }

            connectedServer.ToolNames.Sort(StringComparer.OrdinalIgnoreCase);
            return connectedServer;
        }

        private List<AITool> BuildToolList(List<string> warnings)
        {
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var tools = new List<AITool>();

            for (int i = 0; i < _connectedServers.Count; i++)
            {
                ConnectedMcpServer server = _connectedServers[i];
                for (int toolIndex = 0; toolIndex < server.Tools.Count; toolIndex++)
                {
                    AITool tool = server.Tools[toolIndex];
                    if (tool == null)
                    {
                        continue;
                    }

                    if (!seenNames.Add(tool.Name))
                    {
                        warnings.Add(string.Format(
                            "Skipped duplicate tool '{0}' from server '{1}'.",
                            tool.Name,
                            server.DisplayName));
                        continue;
                    }

                    tools.Add(tool);
                    _availableToolNames.Add(tool.Name);
                }
            }

            // Add A2A remote agent tools.
            for (int i = 0; i < _connectedA2AAgents.Count; i++)
            {
                ConnectedA2AAgent agent = _connectedA2AAgents[i];
                if (agent.Tool != null && seenNames.Add(agent.Tool.Name))
                {
                    tools.Add(new ToolCallNotifyingFunction(agent.Tool, null, mayHaveExternalEffects: true));
                    _availableToolNames.Add(agent.Tool.Name);
                }
                else if (agent.Tool != null)
                {
                    warnings.Add(string.Format(
                        "Skipped duplicate A2A tool '{0}' from agent '{1}'.",
                        agent.Tool.Name, agent.DisplayName));
                }
            }

            _availableToolNames.Sort(StringComparer.OrdinalIgnoreCase);
            return tools;
        }

        private string BuildInstructions(List<string> warnings)
        {
            var builder = new StringBuilder();

            if (!string.IsNullOrWhiteSpace(_config.SystemInstructions))
            {
                builder.AppendLine(_config.SystemInstructions.Trim());
                builder.AppendLine();
            }

            if (_config.EnableLocalLiveLinkMcp)
            {
                builder.AppendLine("The local Unity capability provider exposes the current scene and scene-editing tools through the configured local transport.");
                builder.AppendLine("Use those first-party tools to inspect the scene before making assumptions.");
                if (!_config.AllowSceneMutationTools)
                {
                    builder.AppendLine("Scene mutation tools are disabled for this session.");
                }
                builder.AppendLine();
            }

            if (_connectedServers.Count > 0)
            {
                builder.AppendLine("Connected MCP servers:");
                for (int i = 0; i < _connectedServers.Count; i++)
                {
                    ConnectedMcpServer server = _connectedServers[i];
                    builder.Append("- ");
                    builder.Append(server.DisplayName);
                    if (!string.IsNullOrWhiteSpace(server.ServerName))
                    {
                        builder.Append(" [");
                        builder.Append(server.ServerName);
                        if (!string.IsNullOrWhiteSpace(server.ServerVersion))
                        {
                            builder.Append(" ");
                            builder.Append(server.ServerVersion);
                        }
                        builder.Append("]");
                    }
                    builder.AppendLine();

                    if (!string.IsNullOrWhiteSpace(server.ServerInstructions))
                    {
                        builder.AppendLine(server.ServerInstructions.Trim());
                    }
                }

                builder.AppendLine();
            }

            if (_connectedA2AAgents.Count > 0)
            {
                builder.AppendLine("Connected remote A2A agents (use their delegate tools to ask questions or assign tasks):");
                for (int i = 0; i < _connectedA2AAgents.Count; i++)
                {
                    ConnectedA2AAgent agent = _connectedA2AAgents[i];
                    builder.Append("- ");
                    builder.Append(agent.DisplayName);
                    if (agent.AgentCard != null)
                    {
                        if (!string.IsNullOrWhiteSpace(agent.AgentCard.Version))
                        {
                            builder.Append(" v");
                            builder.Append(agent.AgentCard.Version);
                        }
                        if (!string.IsNullOrWhiteSpace(agent.AgentCard.Description))
                        {
                            builder.Append(" — ");
                            builder.AppendLine(agent.AgentCard.Description.Trim());
                        }
                        else
                        {
                            builder.AppendLine();
                        }

                        if (agent.AgentCard.Skills != null && agent.AgentCard.Skills.Count > 0)
                        {
                            builder.AppendLine("  Skills:");
                            for (int s = 0; s < agent.AgentCard.Skills.Count; s++)
                            {
                                A2ASkill skill = agent.AgentCard.Skills[s];
                                builder.Append("    - ");
                                builder.Append(skill.Name);
                                if (!string.IsNullOrWhiteSpace(skill.Description))
                                {
                                    builder.Append(": ");
                                    builder.Append(skill.Description);
                                }
                                builder.AppendLine();
                            }
                        }
                    }
                    else
                    {
                        builder.AppendLine();
                    }
                }

                builder.AppendLine();
            }

            if (warnings != null && warnings.Count > 0)
            {
                builder.AppendLine("Connection notes:");
                for (int i = 0; i < warnings.Count; i++)
                {
                    builder.Append("- ");
                    builder.AppendLine(warnings[i]);
                }
            }

            return builder.ToString().Trim();
        }

        private async Task ResolveLiveLinkManagerReferenceAsync(CancellationToken cancellationToken)
        {
            if (_liveLinkManager != null)
            {
                return;
            }

            var tcs = new TaskCompletionSource<LiveLinkManager>(TaskCreationOptions.RunContinuationsAsynchronously);
            DispatchToMainThread(() =>
            {
                try
                {
                    tcs.TrySetResult(FindLiveLinkManagerInScene());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });

            using (cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken)))
            {
                _liveLinkManager = await tcs.Task.ConfigureAwait(false);
            }
        }

        private static LiveLinkManager FindLiveLinkManagerInScene()
        {
#if UNITY_2022_2_OR_NEWER
            return FindAnyObjectByType<LiveLinkManager>();
#else
            return FindObjectOfType<LiveLinkManager>();
#endif
        }

        private async Task WaitForLocalServerAsync(CancellationToken cancellationToken)
        {
            const int maxAttempts = 30;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (_liveLinkManager != null && _liveLinkManager.IsMCPServerRunning)
                {
                    return;
                }

                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }

            throw new TimeoutException("Timed out waiting for the local LiveLink MCP server to start.");
        }

        private async Task WaitForLocalServerReadinessAsync(CancellationToken cancellationToken)
        {
            Uri healthUri = BuildLocalHealthUri();
            float readinessTimeout = _config != null ? _config.LocalReadinessTimeoutSeconds : DefaultLocalServerReadinessTimeoutSeconds;
            DateTime deadlineUtc = DateTime.UtcNow.AddSeconds(readinessTimeout);
            Exception lastException = null;

            while (DateTime.UtcNow < deadlineUtc)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    if (await ProbeLocalServerHealthAsync(healthUri).ConfigureAwait(false))
                    {
                        Debug.Log($"[LiveLink-Agent] Local LiveLink MCP is healthy: {healthUri}");
                        return;
                    }
                }
                catch (Exception ex)
                {
                    lastException = ex;
                }

                await Task.Delay(LocalServerReadinessPollIntervalMs, cancellationToken).ConfigureAwait(false);
            }

            if (lastException != null)
            {
                throw new TimeoutException(
                    $"Local LiveLink MCP did not become healthy within {readinessTimeout} seconds ({healthUri}). Last error: {lastException.Message}",
                    lastException);
            }

            throw new TimeoutException(
                $"Local LiveLink MCP did not become healthy within {readinessTimeout} seconds ({healthUri}).");
        }

        private Uri BuildLocalHealthUri()
        {
            Uri sseUri = new Uri(_liveLinkManager.LocalMCPHttpBaseUrl);
            var builder = new UriBuilder(sseUri)
            {
                Path = "/health",
                Query = string.Empty
            };
            return builder.Uri;
        }

        private string GetLocalEndpoint(AgentMcpHttpTransportMode transportMode)
        {
            return transportMode == AgentMcpHttpTransportMode.Sse
                ? _liveLinkManager.LocalMCPSseEndpoint
                : _liveLinkManager.LocalMCPEndpoint;
        }

        private static string ResolveChatHistoryStoragePath(string configuredSubdirectory)
        {
            string basePath = Application.persistentDataPath;
            string relativePath = string.IsNullOrWhiteSpace(configuredSubdirectory)
                ? Path.Combine("LiveLink", "AgentHistory")
                : configuredSubdirectory.Trim();

            relativePath = relativePath.Replace('\\', '/');
            string[] segments = relativePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            string combined = basePath;
            for (int i = 0; i < segments.Length; i++)
            {
                string segment = segments[i].Trim();
                if (segment.Length == 0 || segment == "." || segment == "..")
                {
                    continue;
                }

                combined = Path.Combine(combined, segment);
            }

            return combined;
        }

        private AgentMcpHttpTransportMode GetEffectiveLocalTransportMode()
        {
            if (_config.LocalHttpTransportMode == AgentMcpHttpTransportMode.Sse)
            {
                string message =
                    "[LiveLink-Agent] SSE transport selected in Inspector but silently overridden to StreamableHttp. " +
                    "The legacy SSE transport is fragile with the current MCP C# SDK inside Unity. " +
                    "Please change the 'Local HTTP Transport' field to 'StreamableHttp' in the AgentRuntimeConfig Inspector to suppress this warning.";

                Debug.LogWarning(message);
                SetStatus("Warning: SSE overridden to StreamableHttp (see console).");

                return AgentMcpHttpTransportMode.StreamableHttp;
            }

            return _config.LocalHttpTransportMode;
        }

        /// <summary>
        /// Shared HttpClient for health probes and lightweight HTTP calls.
        /// Static to avoid socket exhaustion. Cross-platform safe (works on Android/iOS/WebGL IL2CPP).
        /// Uses default handler — no platform-specific HttpClientHandler configuration.
        /// </summary>
        private static readonly HttpClient s_healthProbeClient = new HttpClient
        {
            Timeout = TimeSpan.FromMilliseconds(500)
        };

        private static async Task<bool> ProbeLocalServerHealthAsync(Uri healthUri)
        {
            try
            {
                using (HttpResponseMessage response = await s_healthProbeClient.GetAsync(healthUri).ConfigureAwait(false))
                {
                    return (int)response.StatusCode >= 200 && (int)response.StatusCode < 300;
                }
            }
            catch
            {
                return false;
            }
        }

        private float GetEffectiveLocalConnectionTimeoutSeconds()
        {
            float configuredTimeout = Mathf.Max(1f, _config.LocalConnectionTimeoutSeconds);

#if UNITY_EDITOR
            float effectiveTimeout = Mathf.Clamp(configuredTimeout, 3f, 5f);
            if (!Mathf.Approximately(effectiveTimeout, configuredTimeout))
            {
                Debug.Log(
                    $"[LiveLink-Agent] Clamping local MCP connection timeout from {configuredTimeout:0.##}s to {effectiveTimeout:0.##}s in the Unity Editor for faster debugging.");
            }
            return effectiveTimeout;
#else
            return configuredTimeout;
#endif
        }

        // ──────────────────────── Web Chat ────────────────────────

        private void RegisterChatHandler()
        {
            if (_liveLinkManager == null) return;
            AgentChatRouter.Register(_liveLinkManager, AgentId, (messageJson, ct) => HandleChatStreamAsync(messageJson, ct));
        }

        private async IAsyncEnumerable<string> HandleChatStreamAsync(
            string messageJson,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            string userMessage;
            string parseError = null;
            try
            {
                var parsed = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(messageJson);
                userMessage = parsed.GetProperty("message").GetString();
            }
            catch (Exception ex)
            {
                parseError = ex.Message;
                userMessage = null;
            }

            if (parseError != null)
            {
                yield return System.Text.Json.JsonSerializer.Serialize(new { error = "Invalid request. Expected JSON with 'message' field." });
                yield break;
            }

            if (string.IsNullOrWhiteSpace(userMessage))
            {
                yield return System.Text.Json.JsonSerializer.Serialize(new { error = "Message cannot be empty." });
                yield break;
            }

            await foreach (AgentResponseUpdate update in RunStreamingAsync(userMessage, cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var obj = new System.Collections.Generic.Dictionary<string, object>();

                if (update.Text != null)
                    obj["text"] = update.Text;

                if (update.FinishReason.HasValue)
                    obj["finishReason"] = update.FinishReason.Value.ToString();

                if (update.Contents != null)
                {
                    var contents = new System.Collections.Generic.List<object>();
                    foreach (var content in update.Contents)
                    {
                        if (content is FunctionCallContent fcc)
                        {
                            contents.Add(new { type = "FunctionCall", name = fcc.Name, callId = fcc.CallId });
                        }
                        else if (content is FunctionResultContent frc)
                        {
                            contents.Add(new { type = "FunctionResult", callId = frc.CallId, result = frc.Result?.ToString() });
                        }
                        else if (content is UsageContent uc)
                        {
                            contents.Add(new { type = "Usage", inputTokens = uc.Details?.InputTokenCount ?? 0, outputTokens = uc.Details?.OutputTokenCount ?? 0 });
                        }
                    }
                    if (contents.Count > 0)
                        obj["contents"] = contents;
                }

                yield return System.Text.Json.JsonSerializer.Serialize(obj);
            }
        }

        // ──────────────────────── MCP Heartbeat & Reconnection ────────────────────────

        private void StartMcpHeartbeat()
        {
            StopMcpHeartbeat();
            _heartbeatCts = new CancellationTokenSource();
            _ = McpHeartbeatLoopAsync(_heartbeatCts.Token);
        }

        private void StopMcpHeartbeat()
        {
            if (_heartbeatCts != null)
            {
                try { _heartbeatCts.Cancel(); } catch { }
                _heartbeatCts.Dispose();
                _heartbeatCts = null;
            }
        }

        /// <summary>
        /// Periodically health-checks connected MCP servers. On failure, attempts reconnection.
        /// Runs every 30 seconds. Only checks external (non-local) servers since local servers
        /// are managed by the LiveLinkManager lifecycle.
        /// </summary>
        private async Task McpHeartbeatLoopAsync(CancellationToken ct)
        {
            const int heartbeatIntervalMs = 30000;
            const int maxReconnectAttempts = 3;

            while (!ct.IsCancellationRequested && _isInitialized)
            {
                try
                {
                    await Task.Delay(heartbeatIntervalMs, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }

                if (!_isInitialized) break;

                // Snapshot the server list.
                List<ConnectedMcpServer> servers;
                lock (_connectedServers)
                {
                    servers = new List<ConnectedMcpServer>(_connectedServers);
                }

                foreach (ConnectedMcpServer server in servers)
                {
                    if (server.IsLocal || server.Client == null) continue;

                    try
                    {
                        // Lightweight health check — list tools.
                        await server.Client.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        DispatchToMainThread(() => OnConnectionLost.Invoke(
                            string.Format("MCP server '{0}' connection lost: {1}", server.DisplayName, ex.Message)));

                        // Attempt reconnection.
                        bool restored = false;
                        if (server.ExternalConfig != null)
                        {
                            for (int attempt = 0; attempt < maxReconnectAttempts && !ct.IsCancellationRequested; attempt++)
                            {
                                try
                                {
                                    int delayMs = 1000 * (1 << attempt);
                                    await Task.Delay(delayMs, ct).ConfigureAwait(false);

                                    // Re-create the MCP client from stored config.
                                    McpClient newClient = await AgentMcpClientFactory.CreateExternalClientAsync(
                                        server.ExternalConfig, ct).ConfigureAwait(false);

                                    if (newClient != null)
                                    {
                                        server.Client = newClient;
                                        restored = true;
                                        DispatchToMainThread(() => OnConnectionRestored.Invoke(
                                            string.Format("MCP server '{0}' reconnected.", server.DisplayName)));
                                        break;
                                    }
                                }
                                catch (OperationCanceledException) { throw; }
                                catch { }
                            }
                        }

                        if (!restored)
                        {
                            DispatchToMainThread(() => OnConnectionLost.Invoke(
                                string.Format("MCP server '{0}' reconnection failed after {1} attempts.",
                                    server.DisplayName, maxReconnectAttempts)));
                        }
                    }
                }
            }
        }

        private async Task DisposeConnectionsAsync()
        {
            // Dispose A2A clients.
            for (int i = _connectedA2AAgents.Count - 1; i >= 0; i--)
            {
                ConnectedA2AAgent agent = _connectedA2AAgents[i];
                if (agent?.Client != null)
                {
                    try
                    {
                        agent.Client.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning(string.Format("[LiveLink-Agent] Failed to dispose A2A client '{0}': {1}",
                            agent.DisplayName, ex.Message));
                    }
                }
            }

            _connectedA2AAgents.Clear();

            // Dispose MCP clients.
            for (int i = _connectedServers.Count - 1; i >= 0; i--)
            {
                ConnectedMcpServer server = _connectedServers[i];
                if (server != null && server.Client != null)
                {
                    try
                    {
                        await server.Client.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning(string.Format("[LiveLink-Agent] Failed to dispose MCP client '{0}': {1}", server.DisplayName, ex.Message));
                    }
                }
            }

            _connectedServers.Clear();
        }

        private void SetStatus(string status)
        {
            _status = status;
            string statusSnapshot = status;
            DispatchToMainThread(() => OnStatusChanged.Invoke(statusSnapshot));
        }

        private AITool WrapToolForEvent(AITool tool, bool mayHaveExternalEffects = false)
        {
            if (tool is AIFunction function)
            {
                return new ToolCallNotifyingFunction(function, EmitToolCall, mayHaveExternalEffects);
            }

            return tool;
        }

        private void EmitToolCall(string toolName, string jsonParameters)
        {
            string safeToolName = string.IsNullOrWhiteSpace(toolName) ? "unknown_tool" : toolName;
            string safeJson = string.IsNullOrWhiteSpace(jsonParameters) ? "{}" : jsonParameters;
            DispatchToMainThread(() => OnToolCall.Invoke(safeToolName, safeJson));
        }

        private sealed class ToolCallNotifyingFunction : DelegatingAIFunction
        {
            private readonly Action<string, string> _onInvoked;
            private readonly bool _mayHaveExternalEffects;

            internal ToolCallNotifyingFunction(AIFunction innerFunction, Action<string, string> onInvoked,
                bool mayHaveExternalEffects)
                : base(innerFunction)
            {
                _onInvoked = onInvoked;
                _mayHaveExternalEffects = mayHaveExternalEffects;
            }

            protected override ValueTask<object> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
            {
                if (_mayHaveExternalEffects && CapabilityAIFunction.CurrentSession is { AllowMutation: false })
                {
                    return new ValueTask<object>(new
                    {
                        isError = true,
                        code = AIIA.Core.Capabilities.CapabilityErrorCodes.PermissionDenied,
                        error = "External tools are disabled for this A2A turn."
                    });
                }
                _onInvoked?.Invoke(Name, SerializeArguments(arguments));
                return base.InvokeCoreAsync(arguments, cancellationToken);
            }

            private static string SerializeArguments(AIFunctionArguments arguments)
            {
                if (arguments == null || arguments.Count == 0)
                {
                    return "{}";
                }

                var payload = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object> entry in arguments)
                {
                    payload[entry.Key] = entry.Value;
                }

                try
                {
                    return JsonSerializer.Serialize(payload);
                }
                catch
                {
                    try
                    {
                        var fallback = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (KeyValuePair<string, object> entry in payload)
                        {
                            fallback[entry.Key] = entry.Value != null ? entry.Value.ToString() : "null";
                        }

                        return JsonSerializer.Serialize(fallback);
                    }
                    catch
                    {
                        return "{}";
                    }
                }
            }
        }

        private static void DispatchToMainThread(Action action)
        {
            if (action == null)
            {
                return;
            }

            if (MainThreadDispatcher.IsMainThread)
            {
                action();
                return;
            }

            try
            {
                MainThreadDispatcher.Enqueue(action);
            }
            catch (Exception ex)
            {
                Debug.LogError(string.Format("[LiveLink-Agent] Failed to enqueue main-thread action: {0}", ex));
            }
        }

        private void RunBackgroundTask(Func<Task> taskFactory)
        {
            if (taskFactory == null)
            {
                return;
            }

            _ = RunBackgroundTaskInternal(taskFactory);
        }

        private async Task RunBackgroundTaskInternal(Func<Task> taskFactory)
        {
            try
            {
                await taskFactory().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.LogError(string.Format("[LiveLink-Agent] Background task failed: {0}", ex));
            }
        }

        private static async Task<T> WithTimeout<T>(Task<T> task, TimeSpan timeout, string timeoutMessage)
        {
            if (task == null)
            {
                throw new ArgumentNullException(nameof(task));
            }

            Task completedTask = await Task.WhenAny(task, Task.Delay(timeout)).ConfigureAwait(false);
            if (completedTask != task)
            {
                throw new TimeoutException(timeoutMessage);
            }

            return await task.ConfigureAwait(false);
        }
    }
}
