using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
// using System.Net.WebSockets;
using UnityEngine;
using Newtonsoft.Json.Linq;
using LiveLink.Network;
using LiveLink.Tools;
using LiveLink.Capabilities;
using AIIA.Core.Actions;
using AIIA.Core.Capabilities;
using AIIA.Core.Platform;
using LiveLink.Platform;

namespace LiveLink
{
    /// <summary>
    /// Main manager component for Unity LiveLink.
    /// Handles WebSocket server, scene synchronization, and command processing.
    /// </summary>
    [AddComponentMenu("LiveLink/LiveLink Manager")]
    public class LiveLinkManager : MonoBehaviour
    {
        #region Inspector Fields

        [Header("Server Configuration")]
        [SerializeField]
        [Tooltip("Stable device id used when this manager registers local capabilities. Keep 'local' unless this build represents a named device.")]
        private string _deviceId = "local";

        [SerializeField]
        [Tooltip("Port number for the WebSocket server.")]
        private int _port = 8080;

        [SerializeField]
        [Tooltip("Port number for the MCP HTTP server.")]
        private int _mcpPort = 8081;

        [SerializeField]
        [Tooltip("Enable MCP HTTP server (HTTP + SSE transport).")]
        private bool _enableMCPServer = true;

        [SerializeField]
        [Tooltip("Automatically start the server when the component is enabled.")]
        private bool _autoStart = true;

        [Header("WebSocket Security")]
        [SerializeField]
        [Tooltip("Allow external WebSocket capabilities to mutate scene/application state. Off by default.")]
        private bool _allowExternalStateMutations = false;

        [SerializeField]
        [Tooltip("Allow external WebSocket capabilities to perform non-local external side effects. Off by default.")]
        private bool _allowExternalSideEffects = false;

        [SerializeField]
        [Tooltip("Development compatibility for native loopback peers without a bearer credential. Remote peers always require authentication.")]
        private bool _allowUnauthenticatedLoopbackWebSocket = true;

        [SerializeField]
        [Tooltip("Exact browser Origin allow list. Empty rejects every supplied Origin; omitted native-client Origin does not bypass authentication.")]
        private List<string> _webSocketAllowedOrigins = new List<string>();

        [Header("Sync Configuration")]
        [SerializeField]
        [Tooltip("Scope of scene objects to synchronize.")]
        private ScanScope _scope = ScanScope.WholeScene;

        [SerializeField]
        [Tooltip("Target root object when Scope is TargetObjectOnly.")]
        private Transform _targetRoot;

        [SerializeField]
        [Tooltip("Include inactive objects in synchronization.")]
        private bool _includeInactive = false;

        [SerializeField]
        [Tooltip("Sync frequency in Hz (times per second). 0 = manual only.")]
        [Range(0, 60)]
        private float _syncFrequency = 10f;

        [SerializeField]
        [Tooltip("Use delta sync to only send changed objects.")]
        private bool _useDeltaSync = true;

        [SerializeField]
        [Tooltip("Distance threshold for detecting position changes.")]
        private float _deltaThreshold = 0.001f;

        [Header("Spawning")]
        [SerializeField]
        [Tooltip("List of prefabs that can be spawned by external commands.")]
        private List<GameObject> _spawnablePrefabs = new List<GameObject>();

        [Header("Debug")]
        [SerializeField]
        [Tooltip("Log incoming and outgoing messages.")]
        private bool _debugLogging = false;

        [Header("Dynamic MCP Tools")]
        [SerializeField]
        [Tooltip("Enable annotation-based dynamic MCP tools.")]
        private bool _enableDynamicMcpTools = true;

        [SerializeField]
        [Tooltip("Optional assembly allow list for dynamic tool discovery. Empty means all non-system assemblies.")]
        private List<string> _dynamicToolAssemblyAllowList = new List<string>();

        [SerializeField]
        [Tooltip("Optional tool manifest assets for zero-intrusion external tool exposure.")]
        private List<LiveLinkToolManifestAsset> _dynamicToolManifestAssets = new List<LiveLinkToolManifestAsset>();

        [SerializeField]
        [Tooltip("Expose dynamic tools to external MCP clients.")]
        private bool _exposeDynamicToolsToExternal = true;

        [SerializeField]
        [Tooltip("Expose dynamic tools to the embedded in-app agent.")]
        private bool _exposeDynamicToolsToEmbeddedAgent = true;

        [SerializeField]
        [Tooltip("Allow mutation-classified dynamic tools for external MCP clients.")]
        private bool _allowDynamicMutationToolsForExternal = false;

        [SerializeField]
        [Tooltip("Allow mutation-classified dynamic tools for embedded in-app agent sessions.")]
        private bool _allowDynamicMutationToolsForEmbeddedAgent = true;

        [SerializeField]
        [Tooltip("Optional external dynamic tool allow list. If non-empty, only listed tools are exposed.")]
        private List<string> _dynamicExternalToolAllowList = new List<string>();

        [SerializeField]
        [Tooltip("External dynamic tool deny list.")]
        private List<string> _dynamicExternalToolDenyList = new List<string>();

        [SerializeField]
        [Tooltip("Optional embedded-agent dynamic tool allow list. If non-empty, only listed tools are exposed.")]
        private List<string> _dynamicAgentToolAllowList = new List<string>();

        [SerializeField]
        [Tooltip("Embedded-agent dynamic tool deny list.")]
        private List<string> _dynamicAgentToolDenyList = new List<string>();

        [SerializeField]
        [Tooltip("Optional category allow list for dynamic tools.")]
        private List<string> _dynamicAllowedCategories = new List<string>();

        [SerializeField]
        [Tooltip("Optional tag allow list for dynamic tools. If set, tool must match at least one tag.")]
        private List<string> _dynamicAllowedTags = new List<string>();

        [SerializeField]
        [Tooltip("Pre-computed tool cache asset. If assigned and valid, avoids runtime reflection scanning.")]
        private LiveLinkToolCacheAsset _toolCacheAsset;

        #endregion

        #region Properties

        /// <summary>
        /// Gets whether the server is currently running.
        /// </summary>
        public bool IsServerRunning => _server?.IsRunning ?? false;

        /// <summary>
        /// Gets the number of connected clients.
        /// </summary>
        public int ClientCount => _server?.ClientCount ?? 0;

        /// <summary>
        /// Gets the number of active MCP sessions.
        /// </summary>
        public int MCPClientCount => _mcpHttpServer?.ClientCount ?? 0;

        /// <summary>
        /// Sets a handler for the /chat/api endpoint. Receives (messageJson, cancellationToken)
        /// and returns an async enumerable of JSON-encoded update objects.
        /// </summary>
        private Func<string, System.Threading.CancellationToken, IAsyncEnumerable<string>> _chatStreamHandler;

        public void SetChatStreamHandler(Func<string, System.Threading.CancellationToken, IAsyncEnumerable<string>> handler)
        {
            _chatStreamHandler = handler;
            if (_mcpHttpServer != null)
            {
                _mcpHttpServer.ChatStreamHandler = handler;
            }
        }

        /// <summary>
        /// Gets whether the MCP HTTP server is running.
        /// </summary>
        public bool IsMCPServerRunning => _mcpHttpServer?.IsRunning ?? false;

        /// <summary>
        /// Gets or sets whether network payloads are written to the Unity log.
        /// </summary>
        /// <remarks>
        /// Off by default. MCP request and response bodies carry tool arguments and tool
        /// results, which may contain user data, so they are only logged when this is on.
        /// Setting it propagates to the running MCP HTTP server.
        /// </remarks>
        public bool DebugLogging
        {
            get => _debugLogging;
            set
            {
                _debugLogging = value;
                if (_mcpHttpServer != null)
                {
                    _mcpHttpServer.DebugLogging = value;
                }
            }
        }

        /// <summary>
        /// Gets or sets the MCP HTTP server port.
        /// </summary>
        public int MCPPort
        {
            get => _mcpPort;
            set => _mcpPort = value;
        }

        /// <summary>
        /// Gets the local MCP endpoint used by streamable HTTP clients.
        /// </summary>
        public string LocalMCPEndpoint => $"http://127.0.0.1:{_mcpPort}/mcp";

        /// <summary>
        /// Gets the local SSE endpoint used by MCP clients.
        /// </summary>
        public string LocalMCPSseEndpoint => $"http://127.0.0.1:{_mcpPort}/sse";

        /// <summary>
        /// Gets the local MCP POST endpoint base URI.
        /// </summary>
        public string LocalMCPHttpBaseUrl => $"http://127.0.0.1:{_mcpPort}/";

        /// <summary>
        /// Gets or sets the server port.
        /// </summary>
        public int Port
        {
            get => _port;
            set => _port = value;
        }

        /// <summary>
        /// Gets or sets the sync scope.
        /// </summary>
        public ScanScope Scope
        {
            get => _scope;
            set
            {
                _scope = value;
                if (_scanner != null) _scanner.Scope = value;
            }
        }

        /// <summary>
        /// Gets or sets the target root transform.
        /// </summary>
        public Transform TargetRoot
        {
            get => _targetRoot;
            set
            {
                _targetRoot = value;
                if (_scanner != null) _scanner.TargetRoot = value;
            }
        }

        /// <summary>
        /// Gets the scene scanner.
        /// </summary>
        public SceneScanner Scanner => _scanner;

        /// <summary>
        /// Gets the scene event tracker.
        /// </summary>
        public SceneEventTracker EventTracker => _eventTracker;

        /// <summary>
        /// Gets the MCP resource provider.
        /// </summary>
        public MCPResourceProvider ResourceProvider => _resourceProvider;

        public IPlatformServices PlatformServices { get; private set; }

        /// <summary>Transport-independent local capability discovery and execution.</summary>
        public CapabilityRuntime Capabilities => _capabilityRuntime;

        public string DeviceId
        {
            get { return string.IsNullOrWhiteSpace(_deviceId) ? "local" : _deviceId.Trim(); }
            set { _deviceId = string.IsNullOrWhiteSpace(value) ? "local" : value.Trim(); }
        }

        public InstanceActionCatalog InstanceActions { get; } = new InstanceActionCatalog();

        public ActionRuntime Actions { get; } = new ActionRuntime();

        public void AddInterceptor(ICapabilityInterceptor interceptor)
        {
            EnsureInitialized();
            _capabilityRuntime.AddInterceptor(interceptor);
        }

        public void SetApprovalProvider(IApprovalProvider provider, TimeSpan? timeout = null)
        {
            EnsureInitialized();
            _capabilityRuntime.SetApprovalProvider(provider, timeout);
        }

        /// <summary>Explicit host permission for all external scene/application mutations.</summary>
        public bool AllowExternalStateMutations
        {
            get => _allowExternalStateMutations;
            set => _allowExternalStateMutations = value;
        }

        /// <summary>Explicit host permission for capabilities classified as external side effects.</summary>
        public bool AllowExternalSideEffects
        {
            get => _allowExternalSideEffects;
            set => _allowExternalSideEffects = value;
        }

        /// <summary>
        /// Allows anonymous native development clients only when the observed peer is loopback.
        /// This is deliberately independent from bearer authentication and external mutation grants.
        /// </summary>
        public bool AllowUnauthenticatedLoopbackWebSocket
        {
            get => _allowUnauthenticatedLoopbackWebSocket;
            set
            {
                _allowUnauthenticatedLoopbackWebSocket = value;
                if (_server != null) _server.AllowUnauthenticatedLoopback = value;
            }
        }

        /// <summary>Host-injected bearer validator. The credential is never serialized into an asset.</summary>
        public Func<string, WebSocketAuthenticationResult> WebSocketCredentialValidator
        {
            get => _webSocketCredentialValidator;
            set
            {
                _webSocketCredentialValidator = value;
                if (_server != null) _server.CredentialValidator = value;
            }
        }

        /// <summary>Configures exact HTTP(S) browser origins allowed during the WS upgrade.</summary>
        public void SetWebSocketAllowedOrigins(IEnumerable<string> origins)
        {
            _webSocketAllowedOrigins.Clear();
            if (origins != null)
            {
                foreach (string origin in origins)
                {
                    if (!string.IsNullOrWhiteSpace(origin)) _webSocketAllowedOrigins.Add(origin.Trim());
                }
            }
            _server?.SetAllowedOrigins(_webSocketAllowedOrigins);
        }

        /// <summary>
        /// Per-process, unserialized proof used only by the optional LocalMcp compatibility path.
        /// It is never accepted from X-LiveLink-Consumer or exposed as a serialized asset value.
        /// </summary>
        public string LocalMcpAgentCredential
        {
            get
            {
                if (_localMcpAgentCredential == null)
                {
                    string generated = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
                    Interlocked.CompareExchange(ref _localMcpAgentCredential, generated, null);
                }
                return _localMcpAgentCredential;
            }
        }

        /// <summary>
        /// Gets whether dynamic annotation-based MCP tools are enabled.
        /// </summary>
        public bool EnableDynamicMcpTools => _enableDynamicMcpTools;

        /// <summary>
        /// Whether the embedded agent may call dynamic tools marked as mutations.
        /// </summary>
        /// <remarks>
        /// The exposure policy is rebuilt on every tools/list and tools/call, so changing this
        /// takes effect on the next request without reinitialising the agent. Host applications
        /// use it to implement a read-only mode that is enforced by tool visibility rather than
        /// by prompt instructions.
        /// </remarks>
        public bool AllowDynamicMutationToolsForEmbeddedAgent
        {
            get => _allowDynamicMutationToolsForEmbeddedAgent;
            set => _allowDynamicMutationToolsForEmbeddedAgent = value;
        }

        /// <summary>
        /// Gets the optional dynamic tool discovery assembly allow list.
        /// </summary>
        public IReadOnlyList<string> DynamicToolAssemblyAllowList => _dynamicToolAssemblyAllowList;

        /// <summary>
        /// Gets optional manifest assets that map external methods into MCP tools.
        /// </summary>
        public IReadOnlyList<LiveLinkToolManifestAsset> DynamicToolManifestAssets => _dynamicToolManifestAssets;

        /// <summary>
        /// Gets the pre-computed tool cache asset, if assigned.
        /// </summary>
        public LiveLinkToolCacheAsset ToolCacheAsset => _toolCacheAsset;

        #endregion

        #region Private Fields

        [NonSerialized]
        private string _localMcpAgentCredential;

        [NonSerialized]
        private Func<string, WebSocketAuthenticationResult> _webSocketCredentialValidator;

        private LiveLinkServer _server;
        private MCPHttpServer _mcpHttpServer;
        private SceneScanner _scanner;
        private MCPToolHandler _mcpHandler;
        private CapabilityRuntime _capabilityRuntime;
        private LiveLinkMcpProtocolAdapter _httpMcpAdapter;
        private LiveLinkMcpProtocolAdapter _webSocketMcpAdapter;
        private SceneEventTracker _eventTracker;
        private MCPResourceProvider _resourceProvider;
        private Dictionary<string, GameObject> _prefabLookup;
        private float _syncTimer = 0f;
        private float _cleanupTimer = 0f;
        private const float CLEANUP_INTERVAL = 1f;

        /// <summary>
        /// Independent backstop for transports whose adapters predate trusted host grants. Even a
        /// caller context claiming both permissions cannot exceed the current inspector configuration.
        /// </summary>
        private sealed class HostExternalCapabilityPolicy : ICapabilityExecutionPolicy
        {
            private readonly LiveLinkManager _manager;

            internal HostExternalCapabilityPolicy(LiveLinkManager manager)
            {
                _manager = manager;
            }

            public CapabilityPolicyDecision Evaluate(
                CapabilityDescriptor descriptor,
                CapabilityCallContext context)
            {
                if (descriptor == null || context == null || context.Origin == CapabilityOrigin.InProcess)
                    return CapabilityPolicyDecision.Allow();

                if (descriptor.Effect != CapabilityEffect.ReadOnly && !_manager._allowExternalStateMutations)
                {
                    return CapabilityPolicyDecision.Deny(
                        "Host configuration disables external state mutation for " + descriptor.Id + ".");
                }

                if (descriptor.Effect == CapabilityEffect.ExternalSideEffect &&
                    !_manager._allowExternalSideEffects)
                {
                    return CapabilityPolicyDecision.Deny(
                        "Host configuration disables external side effects for " + descriptor.Id + ".");
                }

                return CapabilityPolicyDecision.Allow();
            }
        }

        #endregion

        #region Unity Lifecycle

        private void Awake()
        {
            EnsureInitialized();
        }

        /// <summary>
        /// Initializes the composition root exactly once. Useful for editor tests, tooling and
        /// hosts that create the component outside Unity's normal Awake lifecycle.
        /// </summary>
        public void EnsureInitialized()
        {
            if (_capabilityRuntime != null) return;
            MainThreadDispatcher.Initialize();
            PlatformServices = new UnityPlatformServices();
            InitializePrefabLookup();
            InitializeScanner();
            InitializeEventTracker();
            _resourceProvider = new MCPResourceProvider(this, _eventTracker);
            _mcpHandler = new MCPToolHandler(this);
            var capabilityProvider = new LiveLinkCapabilityProvider(this, _mcpHandler);
            _capabilityRuntime = new CapabilityRuntime(new ICapabilityExecutionPolicy[]
            {
                new LiveLinkCapabilityExecutionPolicy(capabilityProvider),
                new HostExternalCapabilityPolicy(this)
            });
            _capabilityRuntime.RegisterProvider(capabilityProvider, DeviceId);
            _httpMcpAdapter = new LiveLinkMcpProtocolAdapter(_capabilityRuntime, _mcpHandler, CapabilityOrigin.Mcp, this);
            _webSocketMcpAdapter = new LiveLinkMcpProtocolAdapter(_capabilityRuntime, _mcpHandler, CapabilityOrigin.WebSocket, this);
        }

        private void Start()
        {
            if (_autoStart)
            {
                StartServer();
                if (_enableMCPServer)
                {
                    StartMCPServer();
                }
            }
        }

        private void Update()
        {
            // Handle sync timer
            if (_syncFrequency > 0 && IsServerRunning && ClientCount > 0)
            {
                _syncTimer += Time.deltaTime;
                float syncInterval = 1f / _syncFrequency;

                if (_syncTimer >= syncInterval)
                {
                    _syncTimer = 0f;
                    SendSync();
                }
            }

            // Periodic cleanup
            _cleanupTimer += Time.deltaTime;
            if (_cleanupTimer >= CLEANUP_INTERVAL)
            {
                _cleanupTimer = 0f;
                _scanner?.CleanupDestroyedObjects();
            }
        }

        private void OnEnable()
        {
            if (_autoStart && _server == null)
            {
                StartServer();
            }
        }

        private void OnDisable()
        {
            StopServer();
            StopMCPServer();
        }

        private void OnDestroy()
        {
            StopServer();
            StopMCPServer();
        }

        private void OnValidate()
        {
            // Keep the running MCP server in step when the Debug Logging toggle is flipped
            // in the Inspector during Play Mode.
            if (_mcpHttpServer != null)
            {
                _mcpHttpServer.DebugLogging = _debugLogging;
            }
            ApplyWebSocketSecurityConfiguration();
        }

        private void ApplyWebSocketSecurityConfiguration()
        {
            if (_server == null) return;
            _server.CredentialValidator = _webSocketCredentialValidator;
            _server.AllowUnauthenticatedLoopback = _allowUnauthenticatedLoopbackWebSocket;
            _server.SetAllowedOrigins(_webSocketAllowedOrigins);
        }

        #endregion

        #region Initialization

        private void InitializePrefabLookup()
        {
            _prefabLookup = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var prefab in _spawnablePrefabs)
            {
                if (prefab != null)
                {
                    _prefabLookup[prefab.name] = prefab;
                }
            }
        }

        private void InitializeScanner()
        {
            _scanner = new SceneScanner
            {
                Scope = _scope,
                TargetRoot = _targetRoot,
                IncludeInactive = _includeInactive,
                DeltaThreshold = _deltaThreshold
            };
        }

        private void InitializeEventTracker()
        {
            _eventTracker = gameObject.GetComponent<SceneEventTracker>();
            if (_eventTracker == null)
            {
                _eventTracker = gameObject.AddComponent<SceneEventTracker>();
            }
        }

        #endregion

        #region Server Control

        /// <summary>
        /// Starts the WebSocket server.
        /// </summary>
        public void StartServer()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            Debug.LogWarning("[LiveLink] Native WebSocket listeners are unavailable in WebGL. Use an outbound browser connection and a capability gateway.");
            return;
#else
            if (_server != null && _server.IsRunning)
            {
                Debug.LogWarning("[LiveLink] Server is already running.");
                return;
            }

            EnsureInitialized();
            _server = new LiveLinkServer();
            ApplyWebSocketSecurityConfiguration();
            _server.OnMessageReceived += HandleMessage;
            _server.OnClientConnected += OnClientConnected;
            _server.OnClientDisconnected += OnClientDisconnected;
            _server.StartServer(_port);
#endif
        }

        /// <summary>
        /// Stops the WebSocket server.
        /// </summary>
        public void StopServer()
        {
            if (_server != null)
            {
                _server.OnMessageReceived -= HandleMessage;
                _server.OnClientConnected -= OnClientConnected;
                _server.OnClientDisconnected -= OnClientDisconnected;
                _server.Dispose();
                _server = null;
            }
        }

        /// <summary>
        /// Restarts the WebSocket server.
        /// </summary>
        public void RestartServer()
        {
            StopServer();
            StartServer();
        }

        /// <summary>
        /// Starts the MCP HTTP server.
        /// </summary>
        public void StartMCPServer()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            Debug.LogWarning("[LiveLink] Native MCP listeners are unavailable in WebGL. In-process capabilities remain available; use an outbound connection for remote agents.");
            return;
#else
            if (_mcpHttpServer != null && _mcpHttpServer.IsRunning)
            {
                Debug.LogWarning("[LiveLink-MCP] HTTP server is already running.");
                return;
            }

            _mcpHttpServer = new MCPHttpServer(_httpMcpAdapter, _mcpPort)
            {
                DebugLogging = _debugLogging
            };
            _mcpHttpServer.Start();
            _mcpHttpServer.ChatStreamHandler = _chatStreamHandler;
#endif
        }

        /// <summary>
        /// Stops the MCP HTTP server.
        /// </summary>
        public void StopMCPServer()
        {
            if (_mcpHttpServer != null)
            {
                _mcpHttpServer.Dispose();
                _mcpHttpServer = null;
            }
        }

        #endregion

        #region Message Handling

        private void HandleMessage(string message, WebSocketConnection client)
        {
            if (client == null || !client.IsConnected) return;
            if (_debugLogging)
            {
                MainThreadDispatcher.Enqueue(() =>
                {
                    Debug.Log($"[LiveLink] Received: {message}");
                });
            }

            // Parse and execute on the Unity thread, while retaining the transport's trusted
            // identity and cancellation token. Client packet fields never supply this context.
            MainThreadDispatcher.EnqueueSafe(() =>
            {
                _ = ProcessCommandAsync(message, client);
            }, "ProcessCommand");
        }

        internal async Task ProcessCommandAsync(string message, WebSocketConnection client)
        {
            if (client == null || !client.IsConnected || client.ConnectionClosed.IsCancellationRequested) return;

            var mcpRequest = PacketSerializer.ParseMCPRequest(message);
            if (mcpRequest != null)
            {
                ProcessMcpRequestAsync(mcpRequest, client);
                return;
            }

            CommandPacket command;
            try
            {
                command = PacketSerializer.ParseCommand(message);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[LiveLink] Failed to parse command: {ex.Message}");
                SendResponse(client, ResponsePacket.Error($"Invalid JSON: {ex.Message}"));
                return;
            }

            if (command == null || string.IsNullOrWhiteSpace(command.Type))
            {
                SendResponse(client, ResponsePacket.Error("Invalid command format"));
                return;
            }

            string capabilityId;
            bool isSceneDump;
            bool isPing;
            if (!TryMapLegacyCommand(command.Type, out capabilityId, out isSceneDump, out isPing))
            {
                SendResponse(client, ResponsePacket.Error(
                    $"Unknown command type: {command.Type}", command.RequestId));
                return;
            }

            try
            {
                // This is the single external execution path. ExecuteCommandInternal remains only
                // the implementation used after the provider has authorized a capability request.
                CapabilityResult result = await Capabilities.InvokeAsync(new CapabilityRequest
                {
                    Id = capabilityId,
                    Target = "local",
                    ArgumentsJson = isPing
                        ? "{}"
                        : command.Payload?.ToString(Newtonsoft.Json.Formatting.None) ?? "{}",
                    Context = CreateWebSocketCapabilityContext(client)
                }, client.ConnectionClosed).ConfigureAwait(true);

                client.ConnectionClosed.ThrowIfCancellationRequested();
                if (result == null)
                {
                    SendResponse(client, ResponsePacket.Error("Capability returned no result.", command.RequestId));
                    return;
                }

                if (!result.Success)
                {
                    ResponsePacket failure = ResponsePacket.Error(result.ErrorMessage, command.RequestId);
                    failure.OutcomeUnknown = result.Outcome == AIIA.Core.Capabilities.CapabilityOutcome.Unknown;
                    SendResponse(client, failure);
                    return;
                }

                if (isPing)
                {
                    // Ping deliberately retains its original tiny response even though it passes
                    // through a real read-only capability and the same policy pipeline.
                    SendResponse(client, ResponsePacket.Ok("pong", command.RequestId));
                    return;
                }

                JObject output = ParseCapabilityOutput(result.OutputJson);
                if (isSceneDump)
                {
                    // Legacy scene_dump is the documented response-shape exception: unwrap only
                    // this capability result. No second scan and no broadcast/loopback occur.
                    SceneDumpPacket sceneDump = CreateLegacySceneDump(output?["data"] as JObject);
                    if (sceneDump == null)
                    {
                        SendResponse(client, ResponsePacket.Error("Scene capability returned an invalid dump.", command.RequestId));
                        return;
                    }
                    SendToClient(client, PacketSerializer.Serialize(sceneDump));
                    return;
                }

                SendResponse(client, ResponsePacket.Ok(
                    output?["message"]?.ToString() ?? "Success",
                    command.RequestId,
                    output?["data"] as JObject));
            }
            catch (OperationCanceledException) when (client.ConnectionClosed.IsCancellationRequested)
            {
                // A disconnected peer cannot observe a response, and queued work must not turn a
                // transport cancellation into a late success or retryable error.
            }
            catch (Exception ex)
            {
                Debug.LogError($"[LiveLink] Error processing command '{command.Type}': {ex.Message}\n{ex.StackTrace}");
                SendResponse(client, ResponsePacket.Error($"Error: {ex.Message}", command.RequestId));
            }
        }

        internal static bool TryMapLegacyCommand(
            string commandType,
            out string capabilityId,
            out bool isSceneDump,
            out bool isPing)
        {
            isSceneDump = false;
            isPing = false;
            switch ((commandType ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "spawn": capabilityId = "spawn_object"; break;
                case "transform":
                case "move": capabilityId = "transform_object"; break;
                case "delete":
                case "destroy": capabilityId = "delete_object"; break;
                case "rename": capabilityId = "rename_object"; break;
                case "set_parent":
                case "reparent": capabilityId = "set_parent"; break;
                case "set_active": capabilityId = "set_active"; break;
                case "scene_dump":
                case "get_scene":
                case "refresh":
                    capabilityId = "scene_dump";
                    isSceneDump = true;
                    break;
                case "list_prefabs": capabilityId = "list_spawnable_objects"; break;
                case "get_view_context": capabilityId = "get_view_context"; break;
                case "ping":
                    capabilityId = "read_scene_info";
                    isPing = true;
                    break;
                default: capabilityId = null; return false;
            }
            return true;
        }

        internal LiveLinkMcpProtocolAdapter GetHttpMcpProtocolAdapter()
        {
            EnsureInitialized();
            return _httpMcpAdapter;
        }

        internal CapabilityCallContext CreateExternalCapabilityContext(
            CapabilityOrigin origin,
            string sessionId,
            string principalId,
            bool isAuthenticated)
        {
            return new CapabilityCallContext
            {
                Origin = origin,
                SessionId = sessionId ?? string.Empty,
                PrincipalId = string.IsNullOrWhiteSpace(principalId) ? "anonymous" : principalId,
                IsAuthenticated = isAuthenticated,
                AllowStateMutation = _allowExternalStateMutations,
                AllowExternalSideEffects = _allowExternalSideEffects
            };
        }

        private CapabilityCallContext CreateWebSocketCapabilityContext(WebSocketConnection client)
        {
            return CreateExternalCapabilityContext(
                CapabilityOrigin.WebSocket,
                client.Id,
                client.PrincipalId,
                client.IsAuthenticated);
        }

        private static JObject ParseCapabilityOutput(string outputJson)
        {
            if (string.IsNullOrWhiteSpace(outputJson)) return null;
            try { return JObject.Parse(outputJson); }
            catch { return null; }
        }

        internal static SceneDumpPacket CreateLegacySceneDump(JObject payload)
        {
            if (payload == null) return null;
            try
            {
                return new SceneDumpPacket { Payload = payload.ToObject<SceneDumpPayload>() };
            }
            catch { return null; }
        }

        internal ResponsePacket ExecuteCommandInternal(CommandPacket command)
        {
            switch (command.Type.ToLowerInvariant())
            {
                case "spawn":
                    return HandleSpawn(command);

                case "transform":
                case "move":
                    return HandleTransform(command);

                case "delete":
                case "destroy":
                    return HandleDelete(command);

                case "rename":
                    return HandleRename(command);

                case "set_parent":
                case "reparent":
                    return HandleSetParent(command);

                case "set_active":
                    return HandleSetActive(command);

                case "scene_dump":
                case "get_scene":
                case "refresh":
                    // For internal use, we return the dump in the response data
                    var dumpPayload = command.GetPayload<RequestSceneDumpPayload>();
                    bool previousIncludeInactive = _scanner.IncludeInactive;
                    _scanner.IncludeInactive = dumpPayload?.IncludeInactive ?? previousIncludeInactive;
                    SceneDumpPacket sceneDump;
                    try { sceneDump = _scanner.ScanFullScene(); }
                    finally { _scanner.IncludeInactive = previousIncludeInactive; }
                    return ResponsePacket.Ok("Scene dump", command.RequestId, JObject.FromObject(sceneDump.Payload));

                case "list_prefabs":
                    var prefabs = GetRegisteredPrefabNames();
                    var prefabData = new JObject
                    {
                        ["prefabs"] = JArray.FromObject(prefabs),
                        ["count"] = prefabs.Count
                    };
                    return ResponsePacket.Ok("List of spawnable prefabs", command.RequestId, prefabData);

                case "get_view_context":
                    return HandleGetViewContext(command);

                default:
                    return ResponsePacket.Error($"Unknown command type: {command.Type}", command.RequestId);
            }
        }

        #endregion

        private async void ProcessMcpRequestAsync(MCPRequest request, WebSocketConnection client)
        {
            try
            {
                using var scope = LiveLinkMcpRequestContext.PushConsumer(
                    LiveLinkToolConsumer.External, CreateWebSocketCapabilityContext(client));
                var response = await _webSocketMcpAdapter.HandleRequestAsync(request, client.ConnectionClosed);
                if (response != null)
                {
                    SendToClient(client, PacketSerializer.Serialize(response));
                }
            }
            catch (OperationCanceledException) when (client.ConnectionClosed.IsCancellationRequested)
            {
                // Disconnection is transport control flow, not a protocol fault.
            }
            catch (Exception ex)
            {
                Debug.LogError($"[LiveLink-MCP] Error processing MCP request: {ex.Message}\n{ex.StackTrace}");
                var errorResponse = new MCPResponse
                {
                    Id = request?.Id,
                    Error = new MCPError { Code = -32603, Message = $"Internal error: {ex.Message}" }
                };
                SendToClient(client, PacketSerializer.Serialize(errorResponse));
            }
        }

        #region Command Handlers

        private ResponsePacket HandleSpawn(CommandPacket command, WebSocketConnection client = null)
        {
            var payload = command.GetPayload<SpawnPayload>();
            if (payload == null || string.IsNullOrEmpty(payload.PrefabKey))
            {
                return ResponsePacket.Error("Missing prefab_key", command.RequestId);
            }

            if (!_prefabLookup.TryGetValue(payload.PrefabKey, out GameObject prefab))
            {
                return ResponsePacket.Error($"Prefab not found: {payload.PrefabKey}", command.RequestId);
            }

            // Parse position
            Vector3 position = Vector3.zero;
            if (payload.Position != null && payload.Position.Length >= 3)
            {
                position = new Vector3(payload.Position[0], payload.Position[1], payload.Position[2]);
            }

            // Parse rotation
            Quaternion rotation = Quaternion.identity;
            if (payload.Rotation != null && payload.Rotation.Length >= 4)
            {
                rotation = new Quaternion(payload.Rotation[0], payload.Rotation[1], payload.Rotation[2], payload.Rotation[3]);
            }

            string uuid = payload.Id;
            if (string.IsNullOrEmpty(uuid))
            {
                do { uuid = Guid.NewGuid().ToString("N").Substring(0, 12); }
                while (_scanner.IsUuidRegistered(uuid));
            }
            else if (string.IsNullOrWhiteSpace(uuid) || _scanner.IsUuidRegistered(uuid))
            {
                return ResponsePacket.Error("Spawn UUID is blank or already registered.", command.RequestId);
            }

            GameObject spawned = null;
            try
            {
                spawned = Instantiate(prefab, position, rotation);
                if (!string.IsNullOrEmpty(payload.Name))
                    spawned.name = payload.Name;

                GameObject parent = _scanner.GetGameObjectByUUID(payload.ParentUUID);
                if (parent != null)
                    spawned.transform.SetParent(parent.transform, true);

                if (payload.Scale != null && payload.Scale.Length >= 3)
                    spawned.transform.localScale = new Vector3(payload.Scale[0], payload.Scale[1], payload.Scale[2]);

                _scanner.RegisterWithUUID(spawned, uuid);
                var notification = new ObjectSpawnedPacket
                {
                    UUID = uuid,
                    Prefab = payload.PrefabKey,
                    Object = CreateSceneObjectDTO(spawned, uuid)
                };
                var responseData = new JObject { ["uuid"] = uuid, ["name"] = spawned.name };
                string message = PacketSerializer.Serialize(notification);
                _eventTracker?.RecordObjectCreated(spawned);
                Broadcast(message);
                return ResponsePacket.Ok("Object spawned", command.RequestId, responseData);
            }
            catch (Exception ex)
            {
                if (spawned != null)
                {
                    _scanner.Unregister(spawned);
                    if (Application.isPlaying) Destroy(spawned);
                    else DestroyImmediate(spawned);
                }
                Debug.LogError($"[LiveLink] Spawn did not finish: {ex}");
                ResponsePacket response = ResponsePacket.Error(
                    "Spawn did not finish; Unity callbacks may already have run.", command.RequestId);
                response.OutcomeUnknown = true;
                return response;
            }
        }

        private ResponsePacket HandleTransform(CommandPacket command)
        {
            var payload = command.GetPayload<TransformPayload>();
            if (payload == null || string.IsNullOrEmpty(payload.UUID))
            {
                return ResponsePacket.Error("Missing uuid", command.RequestId);
            }

            var obj = _scanner.GetGameObjectByUUID(payload.UUID);
            if (obj == null)
            {
                return ResponsePacket.Error($"Object not found: {payload.UUID}", command.RequestId);
            }

            Transform transform = obj.transform;

            if (payload.Position != null && payload.Position.Length >= 3)
            {
                Vector3 newPos = new Vector3(payload.Position[0], payload.Position[1], payload.Position[2]);
                if (payload.UseLocalSpace)
                    transform.localPosition = newPos;
                else
                    transform.position = newPos;
            }

            if (payload.Rotation != null && payload.Rotation.Length >= 4)
            {
                Quaternion newRot = new Quaternion(payload.Rotation[0], payload.Rotation[1], payload.Rotation[2], payload.Rotation[3]);
                if (payload.UseLocalSpace)
                    transform.localRotation = newRot;
                else
                    transform.rotation = newRot;
            }

            if (payload.Scale != null && payload.Scale.Length >= 3)
            {
                transform.localScale = new Vector3(payload.Scale[0], payload.Scale[1], payload.Scale[2]);
            }

            // Track event
            _eventTracker?.RecordTransformChanged(obj);

            return ResponsePacket.Ok("Transform updated", command.RequestId);
        }

        private ResponsePacket HandleDelete(CommandPacket command)
        {
            var payload = command.GetPayload<DeletePayload>();
            if (payload == null || string.IsNullOrEmpty(payload.UUID))
            {
                return ResponsePacket.Error("Missing uuid", command.RequestId);
            }

            var obj = _scanner.GetGameObjectByUUID(payload.UUID);
            if (obj == null)
            {
                return ResponsePacket.Error($"Object not found: {payload.UUID}", command.RequestId);
            }

            string uuid = payload.UUID;
            _scanner.Unregister(obj);

            // Track event before destruction
            _eventTracker?.RecordObjectDestroyed(obj);

            // EditMode tests and editor tooling must not schedule a deferred Destroy,
            // which Unity rejects in edit mode and leaves the object alive for the test.
            if (Application.isPlaying)
                Destroy(obj);
            else
                DestroyImmediate(obj);

            Debug.Log($"[LiveLink] Deleted object with UUID: {uuid}");

            // Send notification
            var notification = new ObjectDestroyedPacket { UUID = uuid };
            Broadcast(PacketSerializer.Serialize(notification));

            return ResponsePacket.Ok("Object deleted", command.RequestId);
        }

        private ResponsePacket HandleRename(CommandPacket command)
        {
            var payload = command.GetPayload<RenamePayload>();
            if (payload == null || string.IsNullOrEmpty(payload.UUID))
            {
                return ResponsePacket.Error("Missing uuid", command.RequestId);
            }

            var obj = _scanner.GetGameObjectByUUID(payload.UUID);
            if (obj == null)
            {
                return ResponsePacket.Error($"Object not found: {payload.UUID}", command.RequestId);
            }

            string oldName = obj.name;
            obj.name = payload.Name ?? "Renamed Object";

            // Track event
            _eventTracker?.RecordNameChanged(obj, oldName);

            return ResponsePacket.Ok("Object renamed", command.RequestId);
        }

        private ResponsePacket HandleSetParent(CommandPacket command)
        {
            var payload = command.GetPayload<SetParentPayload>();
            if (payload == null || string.IsNullOrEmpty(payload.UUID))
            {
                return ResponsePacket.Error("Missing uuid", command.RequestId);
            }

            var obj = _scanner.GetGameObjectByUUID(payload.UUID);
            if (obj == null)
            {
                return ResponsePacket.Error($"Object not found: {payload.UUID}", command.RequestId);
            }

            Transform newParent = null;
            if (!string.IsNullOrEmpty(payload.ParentUUID))
            {
                var parentObj = _scanner.GetGameObjectByUUID(payload.ParentUUID);
                if (parentObj == null)
                {
                    return ResponsePacket.Error($"Parent not found: {payload.ParentUUID}", command.RequestId);
                }
                newParent = parentObj.transform;
            }

            Transform oldParent = obj.transform.parent;
            obj.transform.SetParent(newParent, payload.WorldPositionStays);

            // Track event
            _eventTracker?.RecordParentChanged(obj, oldParent, newParent);

            return ResponsePacket.Ok("Parent changed", command.RequestId);
        }

        private ResponsePacket HandleSetActive(CommandPacket command)
        {
            var payload = command.GetPayload<SetActivePayload>();
            if (payload == null || string.IsNullOrEmpty(payload.UUID))
            {
                return ResponsePacket.Error("Missing uuid", command.RequestId);
            }

            var obj = _scanner.GetGameObjectByUUID(payload.UUID);
            if (obj == null)
            {
                return ResponsePacket.Error($"Object not found: {payload.UUID}", command.RequestId);
            }

            obj.SetActive(payload.Active);

            // Track event
            _eventTracker?.RecordActiveChanged(obj);

            return ResponsePacket.Ok($"Object {(payload.Active ? "activated" : "deactivated")}", command.RequestId);
        }

        private ResponsePacket HandleGetViewContext(CommandPacket command)
        {
            var payload = command.GetPayload<GetViewContextPayload>();
            string cameraTag = payload?.CameraTag ?? "MainCamera";
            bool includeVisible = payload?.IncludeVisibleObjects ?? false;
            float raycastDist = payload?.RaycastDistance ?? 100f;

            // Find camera
            Camera cam = null;
            if (cameraTag == "MainCamera")
            {
                cam = Camera.main;
            }
            else
            {
                var cameras = FindSceneCameras();
                foreach (var c in cameras)
                {
                    if (c.tag == cameraTag || c.name == cameraTag)
                    {
                        cam = c;
                        break;
                    }
                }
            }

            if (cam == null)
            {
                return ResponsePacket.Error($"Camera not found with tag/name: {cameraTag}", command.RequestId);
            }

            // Build context data
            Transform camTransform = cam.transform;
            Vector3 position = camTransform.position;
            Vector3 forward = camTransform.forward;
            Vector3 right = camTransform.right;
            Vector3 up = camTransform.up;
            Quaternion rotation = camTransform.rotation;

            var contextData = new JObject
            {
                ["camera_name"] = cam.name,
                ["camera_tag"] = cam.tag,
                ["position"] = JArray.FromObject(new[] { position.x, position.y, position.z }),
                ["rotation"] = JArray.FromObject(new[] { rotation.x, rotation.y, rotation.z, rotation.w }),
                ["forward"] = JArray.FromObject(new[] { forward.x, forward.y, forward.z }),
                ["right"] = JArray.FromObject(new[] { right.x, right.y, right.z }),
                ["up"] = JArray.FromObject(new[] { up.x, up.y, up.z }),
                ["field_of_view"] = cam.fieldOfView,
                ["orthographic"] = cam.orthographic,
                ["near_clip"] = cam.nearClipPlane,
                ["far_clip"] = cam.farClipPlane
            };

            // Raycast from camera center
            Ray ray = new Ray(position, forward);
            RaycastHit hit;
            if (Physics.Raycast(ray, out hit, raycastDist))
            {
                string hitUuid = _scanner.GetOrCreateUUID(hit.collider.gameObject);
                contextData["looking_at"] = new JObject
                {
                    ["object_name"] = hit.collider.gameObject.name,
                    ["object_uuid"] = hitUuid,
                    ["hit_point"] = JArray.FromObject(new[] { hit.point.x, hit.point.y, hit.point.z }),
                    ["hit_distance"] = hit.distance,
                    ["hit_normal"] = JArray.FromObject(new[] { hit.normal.x, hit.normal.y, hit.normal.z })
                };
            }
            else
            {
                contextData["looking_at"] = null;
            }

            // Optional: include visible objects in frustum
            if (includeVisible)
            {
                var visibleObjects = new JArray();
                var allObjects = _scanner.GetSceneObjects(false);
                
                foreach (var dto in allObjects)
                {
                    var obj = _scanner.GetGameObjectByUUID(dto.UUID);
                    if (obj != null)
                    {
                        Renderer renderer = obj.GetComponent<Renderer>();
                        if (renderer != null && renderer.isVisible)
                        {
                            Plane[] planes = GeometryUtility.CalculateFrustumPlanes(cam);
                            if (GeometryUtility.TestPlanesAABB(planes, renderer.bounds))
                            {
                                visibleObjects.Add(new JObject
                                {
                                    ["uuid"] = dto.UUID,
                                    ["name"] = dto.Name,
                                    ["distance"] = Vector3.Distance(position, obj.transform.position)
                                });
                            }
                        }
                    }
                }
                
                contextData["visible_objects"] = visibleObjects;
                contextData["visible_count"] = visibleObjects.Count;
            }

            return ResponsePacket.Ok("View context", command.RequestId, contextData);
        }

        private static Camera[] FindSceneCameras()
        {
#if UNITY_2022_2_OR_NEWER
            return FindObjectsByType<Camera>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
#else
            return FindObjectsOfType<Camera>();
#endif
        }

        #endregion

        #region Sync

        /// <summary>
        /// Sends a sync update to all connected clients.
        /// </summary>
        public void SendSync()
        {
            if (!IsServerRunning || ClientCount == 0) return;

            string json;
            if (_useDeltaSync)
            {
                var syncPacket = _scanner.ScanDelta();
                if (syncPacket.Objects.Count == 0 && syncPacket.RemovedObjectIds.Count == 0) return; // No changes
                json = PacketSerializer.Serialize(syncPacket);
            }
            else
            {
                var sceneDump = _scanner.ScanFullScene();
                json = PacketSerializer.Serialize(sceneDump);
            }

            if (_debugLogging)
            {
                Debug.Log($"[LiveLink] Sending sync: {json.Length} bytes");
            }

            Broadcast(json);
        }

        /// <summary>
        /// Forces a full scene sync to all clients.
        /// </summary>
        public void ForceFullSync()
        {
            if (!IsServerRunning || ClientCount == 0) return;

            var sceneDump = _scanner.ScanFullScene();
            string json = PacketSerializer.Serialize(sceneDump);
            Broadcast(json);

            Debug.Log($"[LiveLink] Force sync: {sceneDump.Payload.ObjectCount} objects");
        }

        #endregion

        #region Helpers

        /// <summary>Sends a packet through the optional websocket transport, if running.</summary>
        public void BroadcastPacket(string message)
        {
            Broadcast(message);
        }

        private void Broadcast(string message)
        {
            if (_debugLogging)
            {
                Debug.Log($"[LiveLink] Broadcasting: {message.Substring(0, Math.Min(100, message.Length))}...");
            }
            _server?.Broadcast(message);
        }

        internal void BroadcastInternal(string message)
        {
            Broadcast(message);
        }

        private void SendToClient(WebSocketConnection client, string message)
        {
            if (client == null || !client.IsConnected || client.ConnectionClosed.IsCancellationRequested) return;
            if (_debugLogging)
            {
                Debug.Log($"[LiveLink] Sending: {message.Substring(0, Math.Min(100, message.Length))}...");
            }
            _ = _server?.SendAsync(client, message);
        }

        private void SendResponse(WebSocketConnection client, ResponsePacket response)
        {
            string json = PacketSerializer.Serialize(response);
            SendToClient(client, json);
        }

        private void OnClientConnected(WebSocketConnection client)
        {
            MainThreadDispatcher.EnqueueSafe(() =>
            {
                // Send initial scene dump to new client
                var sceneDump = _scanner.ScanFullScene();
                string json = PacketSerializer.Serialize(sceneDump);
                _ = _server?.SendAsync(client, json);
            }, "OnClientConnected");
        }

        private void OnClientDisconnected(WebSocketConnection client)
        {
            // Clean up if needed
        }

        public SceneObjectDTO CreateSceneObjectDTO(GameObject obj, string uuid)
        {
            string parentUuid = null;
            if (obj.transform.parent != null)
            {
                parentUuid = _scanner.GetOrCreateUUID(obj.transform.parent.gameObject);
            }

            return new SceneObjectDTO
            {
                UUID = uuid,
                ParentUUID = parentUuid,
                Name = obj.name,
                Active = obj.activeSelf,
                Layer = obj.layer,
                Tag = obj.tag,
                Transform = new TransformDTO
                {
                    Position = new float[] { obj.transform.position.x, obj.transform.position.y, obj.transform.position.z },
                    Rotation = new float[] { obj.transform.rotation.x, obj.transform.rotation.y, obj.transform.rotation.z, obj.transform.rotation.w },
                    Scale = new float[] { obj.transform.localScale.x, obj.transform.localScale.y, obj.transform.localScale.z }
                }
            };
        }

        #endregion

        #region Editor Support

        /// <summary>
        /// Refreshes the prefab lookup dictionary.
        /// </summary>
        public void RefreshPrefabLookup()
        {
            InitializePrefabLookup();
        }

        /// <summary>
        /// Gets a list of registered prefab names.
        /// </summary>
        public List<string> GetRegisteredPrefabNames()
        {
            if (_prefabLookup == null)
            {
                return new List<string>();
            }
            return new List<string>(_prefabLookup.Keys);
        }

        public List<string> GetInspectorMcpToolList()
        {
            var lines = new List<string>();

            IReadOnlyList<string> legacyToolNames = MCPToolHandler.GetLegacyToolNames();
            for (int i = 0; i < legacyToolNames.Count; i++)
            {
                lines.Add(legacyToolNames[i] + " [legacy]");
            }

            if (!_enableDynamicMcpTools)
            {
                lines.Sort(StringComparer.OrdinalIgnoreCase);
                return lines;
            }

            var registry = new LiveLinkToolRegistry();
            registry.Rebuild(_dynamicToolAssemblyAllowList, _dynamicToolManifestAssets, _toolCacheAsset);

            LiveLinkToolExposurePolicy policy = BuildDynamicToolExposurePolicy();
            foreach (LiveLinkToolDescriptor descriptor in registry.ToolsByName.Values)
            {
                bool visibleToExternal = policy.IsToolVisible(descriptor, LiveLinkToolConsumer.External);
                bool visibleToAgent = policy.IsToolVisible(descriptor, LiveLinkToolConsumer.EmbeddedAgent);
                if (!visibleToExternal && !visibleToAgent)
                {
                    continue;
                }

                string scope;
                if (visibleToExternal && visibleToAgent)
                {
                    scope = "agent+external";
                }
                else if (visibleToAgent)
                {
                    scope = "agent";
                }
                else
                {
                    scope = "external";
                }

                lines.Add(descriptor.Name + " [dynamic:" + scope + "]");
            }

            lines.Sort(StringComparer.OrdinalIgnoreCase);
            return lines;
        }

        internal LiveLinkToolExposurePolicy BuildDynamicToolExposurePolicy()
        {
            var policy = new LiveLinkToolExposurePolicy
            {
                EnableDynamicTools = _enableDynamicMcpTools,
                ExposeToExternal = _exposeDynamicToolsToExternal,
                ExposeToEmbeddedAgent = _exposeDynamicToolsToEmbeddedAgent,
                AllowExternalMutationTools = _allowDynamicMutationToolsForExternal,
                AllowEmbeddedAgentMutationTools = _allowDynamicMutationToolsForEmbeddedAgent
            };

            AddRange(policy.ExternalAllowList, _dynamicExternalToolAllowList);
            AddRange(policy.ExternalDenyList, _dynamicExternalToolDenyList);
            AddRange(policy.AgentAllowList, _dynamicAgentToolAllowList);
            AddRange(policy.AgentDenyList, _dynamicAgentToolDenyList);
            AddRange(policy.AllowedCategories, _dynamicAllowedCategories);
            AddRange(policy.AllowedTags, _dynamicAllowedTags);

            return policy;
        }

        private static void AddRange(HashSet<string> target, List<string> source)
        {
            if (target == null || source == null)
            {
                return;
            }

            for (int i = 0; i < source.Count; i++)
            {
                string value = source[i];
                if (!string.IsNullOrWhiteSpace(value))
                {
                    target.Add(value.Trim());
                }
            }
        }

        #endregion
    }
}
