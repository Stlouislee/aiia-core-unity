using System;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEditor.ProjectWindowCallback;
using UnityEngine;

namespace LiveLink.Agent.Editor
{
    /// <summary>
    /// Inspector UI for configuring downstream MCP servers used by the embedded agent.
    /// </summary>
    [CustomEditor(typeof(AgentRuntimeConfig))]
    public class AgentRuntimeConfigEditor : UnityEditor.Editor
    {
        private sealed class CreateConfigAssetAction : EndNameEditAction
        {
            public override void Action(int instanceId, string pathName, string resourceFile)
            {
                AgentRuntimeConfig asset = CreateInstance<AgentRuntimeConfig>();
                AssetDatabase.CreateAsset(asset, pathName);
                AssetDatabase.SaveAssets();
                ProjectWindowUtil.ShowCreatedAsset(asset);
            }
        }

        private SerializedProperty _agentName;
        private SerializedProperty _apiEndpoint;
        private SerializedProperty _model;
        private SerializedProperty _preferEnvironmentApiKey;
        private SerializedProperty _apiKeyEnvironmentVariable;
        private SerializedProperty _apiKey;
        private SerializedProperty _systemInstructions;
        private SerializedProperty _enableLocalLiveLinkMcp;
        private SerializedProperty _localCapabilityTransport;
        private SerializedProperty _autoStartLocalLiveLinkMcp;
        private SerializedProperty _localHttpTransportMode;
        private SerializedProperty _localConnectionTimeoutSeconds;
        private SerializedProperty _localReadinessTimeoutSeconds;
        private SerializedProperty _allowSceneMutationTools;
        private SerializedProperty _enablePersistentChatHistory;
        private SerializedProperty _chatHistoryConversationId;
        private SerializedProperty _chatHistoryStorageSubdirectory;
        private SerializedProperty _maxPersistedMessages;
        private SerializedProperty _maxHistoryFileSizeBytes;
        private SerializedProperty _externalMcpServers;
        private SerializedProperty _remoteA2AAgents;
        private SerializedProperty _a2aHostConfig;
        private bool _showExternalServers = true;
        private bool _showRemoteA2AAgents = true;

        private void OnEnable()
        {
            _agentName = serializedObject.FindProperty("_agentName");
            _apiEndpoint = serializedObject.FindProperty("_apiEndpoint");
            _model = serializedObject.FindProperty("_model");
            _preferEnvironmentApiKey = serializedObject.FindProperty("_preferEnvironmentApiKey");
            _apiKeyEnvironmentVariable = serializedObject.FindProperty("_apiKeyEnvironmentVariable");
            _apiKey = serializedObject.FindProperty("_apiKey");
            _systemInstructions = serializedObject.FindProperty("_systemInstructions");
            _enableLocalLiveLinkMcp = serializedObject.FindProperty("_enableLocalLiveLinkMcp");
            _localCapabilityTransport = serializedObject.FindProperty("_localCapabilityTransport");
            _autoStartLocalLiveLinkMcp = serializedObject.FindProperty("_autoStartLocalLiveLinkMcp");
            _localHttpTransportMode = serializedObject.FindProperty("_localHttpTransportMode");
            _localConnectionTimeoutSeconds = serializedObject.FindProperty("_localConnectionTimeoutSeconds");
            _localReadinessTimeoutSeconds = serializedObject.FindProperty("_localReadinessTimeoutSeconds");
            _allowSceneMutationTools = serializedObject.FindProperty("_allowSceneMutationTools");
            _enablePersistentChatHistory = serializedObject.FindProperty("_enablePersistentChatHistory");
            _chatHistoryConversationId = serializedObject.FindProperty("_chatHistoryConversationId");
            _chatHistoryStorageSubdirectory = serializedObject.FindProperty("_chatHistoryStorageSubdirectory");
            _maxPersistedMessages = serializedObject.FindProperty("_maxPersistedMessages");
            _maxHistoryFileSizeBytes = serializedObject.FindProperty("_maxHistoryFileSizeBytes");
            _externalMcpServers = serializedObject.FindProperty("_externalMcpServers");
            _remoteA2AAgents = serializedObject.FindProperty("_remoteA2AAgents");
            _a2aHostConfig = serializedObject.FindProperty("_a2aHostConfig");
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            DrawChatBackendSection();
            EditorGUILayout.Space(8);
            DrawAgentBehaviorSection();
            EditorGUILayout.Space(8);
            DrawLocalLiveLinkSection();
            EditorGUILayout.Space(8);
            DrawChatHistoryPersistenceSection();
            EditorGUILayout.Space(8);
            DrawExternalServersSection();
            EditorGUILayout.Space(8);
            DrawRemoteA2AAgentsSection();
            EditorGUILayout.Space(8);
            DrawA2AHostSection();

            serializedObject.ApplyModifiedProperties();
        }

        private void DrawChatBackendSection()
        {
            EditorGUILayout.LabelField("Chat Backend", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(_agentName);
            EditorGUILayout.PropertyField(_apiEndpoint, new GUIContent("API Endpoint", "Leave empty for default OpenAI. Set to a custom URL for OpenAI-compatible providers."));
            EditorGUILayout.PropertyField(_model, new GUIContent("Model", "Model identifier (e.g., gpt-4o-mini, deepseek-chat, llama-3)."));
            EditorGUILayout.PropertyField(_preferEnvironmentApiKey, new GUIContent("Prefer Environment API Key"));
            EditorGUILayout.PropertyField(_apiKeyEnvironmentVariable, new GUIContent("API Key Environment Variable"));

            if (!_preferEnvironmentApiKey.boolValue)
            {
                EditorGUILayout.HelpBox("The embedded agent will use the API key stored in this asset.", MessageType.Warning);
            }

            EditorGUILayout.PropertyField(_apiKey, new GUIContent("API Key"));

            EditorGUILayout.Space(4);
            if (GUILayout.Button("Test LLM Connection"))
            {
                RunLlmTest();
            }
        }

        private void DrawAgentBehaviorSection()
        {
            EditorGUILayout.LabelField("Agent Behavior", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(_systemInstructions);
            EditorGUILayout.PropertyField(_allowSceneMutationTools, new GUIContent("Allow Scene Mutation Tools"));
        }

        private void DrawLocalLiveLinkSection()
        {
            EditorGUILayout.LabelField("Local Unity Capabilities", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(_enableLocalLiveLinkMcp, new GUIContent("Enable Local Unity Capabilities"));

            if (_enableLocalLiveLinkMcp.boolValue)
            {
                EditorGUILayout.PropertyField(_localCapabilityTransport, new GUIContent("Local Capability Transport"));
                bool inProcess = (AgentLocalCapabilityTransport)_localCapabilityTransport.enumValueIndex == AgentLocalCapabilityTransport.InProcess;
                EditorGUILayout.HelpBox(inProcess
                    ? "InProcess invokes the same capability runtime directly. It does not start or require a local MCP HTTP server."
                    : "LocalMcp is a compatibility transport. Streamable HTTP is recommended; legacy SSE remains only for older clients.",
                    MessageType.Info);

                if (!inProcess)
                {
                    EditorGUI.indentLevel++;
                    EditorGUILayout.PropertyField(_autoStartLocalLiveLinkMcp, new GUIContent("Auto Start Local MCP"));
                    EditorGUILayout.PropertyField(_localHttpTransportMode, new GUIContent("HTTP Transport Mode"));
                    EditorGUILayout.PropertyField(_localConnectionTimeoutSeconds, new GUIContent("Connection Timeout (Seconds)"));
                    EditorGUILayout.PropertyField(_localReadinessTimeoutSeconds, new GUIContent("Readiness Timeout (Seconds)", "Maximum seconds to wait for the local MCP server health check after auto-starting."));
                    EditorGUI.indentLevel--;

                    if ((AgentMcpHttpTransportMode)_localHttpTransportMode.enumValueIndex == AgentMcpHttpTransportMode.Sse)
                    {
                        EditorGUILayout.HelpBox(
                            "SSE is kept only for backward compatibility. StreamableHttp is recommended for the built-in LiveLink MCP server.",
                            MessageType.Warning);
                    }
                }
            }
        }

        private void DrawChatHistoryPersistenceSection()
        {
            EditorGUILayout.LabelField("Chat History Persistence", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(_enablePersistentChatHistory, new GUIContent("Enable Persistent Chat History"));

            if (!_enablePersistentChatHistory.boolValue)
            {
                EditorGUILayout.HelpBox(
                    "When disabled, chat history only lives in memory for the current play session.",
                    MessageType.Info);
                return;
            }

            EditorGUI.indentLevel++;
            EditorGUILayout.PropertyField(_chatHistoryConversationId, new GUIContent("Conversation ID"));
            EditorGUILayout.PropertyField(_chatHistoryStorageSubdirectory, new GUIContent("Storage Subdirectory"));
            EditorGUILayout.PropertyField(_maxPersistedMessages, new GUIContent("Max Persisted Messages"));
            EditorGUILayout.PropertyField(_maxHistoryFileSizeBytes, new GUIContent("Max File Size (Bytes)"));
            EditorGUI.indentLevel--;

            EditorGUILayout.HelpBox(
                "History is stored as local files under Application.persistentDataPath. " +
                "Conversation ID controls which history stream is resumed across restarts.",
                MessageType.None);
        }

        private void DrawExternalServersSection()
        {
            EditorGUILayout.BeginHorizontal();
            _showExternalServers = EditorGUILayout.Foldout(_showExternalServers, "Downstream MCP Servers", true);
            GUILayout.FlexibleSpace();
            if (_showExternalServers && GUILayout.Button("Add Server", GUILayout.Width(100)))
            {
                _externalMcpServers.arraySize++;
            }
            EditorGUILayout.EndHorizontal();

            if (!_showExternalServers)
            {
                return;
            }

            if (_externalMcpServers.arraySize == 0)
            {
                EditorGUILayout.HelpBox("Add downstream MCP servers here. These servers are available only to the embedded agent and are not re-exposed through LiveLink MCP.", MessageType.Info);
                return;
            }

            for (int i = 0; i < _externalMcpServers.arraySize; i++)
            {
                SerializedProperty serverProperty = _externalMcpServers.GetArrayElementAtIndex(i);
                SerializedProperty displayName = serverProperty.FindPropertyRelative("_displayName");
                string title = string.IsNullOrWhiteSpace(displayName.stringValue)
                    ? string.Format("Server {0}", i + 1)
                    : displayName.stringValue;

                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
                DrawServer(serverProperty, i);
                EditorGUILayout.EndVertical();
                EditorGUILayout.Space(4);
            }
        }

        private void DrawServer(SerializedProperty serverProperty, int index)
        {
            SerializedProperty enabledProp = serverProperty.FindPropertyRelative("_enabled");
            SerializedProperty displayNameProp = serverProperty.FindPropertyRelative("_displayName");
            SerializedProperty transportTypeProp = serverProperty.FindPropertyRelative("_transportType");
            SerializedProperty httpTransportModeProp = serverProperty.FindPropertyRelative("_httpTransportMode");
            SerializedProperty endpointProp = serverProperty.FindPropertyRelative("_endpoint");
            SerializedProperty timeoutProp = serverProperty.FindPropertyRelative("_connectionTimeoutSeconds");
            SerializedProperty headersProp = serverProperty.FindPropertyRelative("_headers");
            SerializedProperty commandProp = serverProperty.FindPropertyRelative("_command");
            SerializedProperty argumentsProp = serverProperty.FindPropertyRelative("_arguments");
            SerializedProperty workingDirectoryProp = serverProperty.FindPropertyRelative("_workingDirectory");
            SerializedProperty envProp = serverProperty.FindPropertyRelative("_environmentVariables");
            SerializedProperty useAllowListProp = serverProperty.FindPropertyRelative("_useToolAllowList");
            SerializedProperty allowedToolsProp = serverProperty.FindPropertyRelative("_allowedTools");

            EditorGUILayout.PropertyField(enabledProp);
            EditorGUILayout.PropertyField(displayNameProp);
            EditorGUILayout.PropertyField(transportTypeProp);
            EditorGUILayout.PropertyField(timeoutProp, new GUIContent("Connection Timeout (Seconds)"));

            if ((AgentMcpTransportType)transportTypeProp.enumValueIndex == AgentMcpTransportType.Http)
            {
                EditorGUILayout.PropertyField(endpointProp);
                EditorGUILayout.PropertyField(httpTransportModeProp, new GUIContent("HTTP Transport Mode"));
                EditorGUILayout.PropertyField(headersProp, new GUIContent("Headers"), true);
            }
            else
            {
                EditorGUILayout.HelpBox("Stdio MCP servers are intended for the Unity Editor and standalone desktop players.", MessageType.Info);
                EditorGUILayout.PropertyField(commandProp);
                EditorGUILayout.PropertyField(argumentsProp, new GUIContent("Arguments"), true);
                EditorGUILayout.PropertyField(workingDirectoryProp);
                EditorGUILayout.PropertyField(envProp, new GUIContent("Environment Variables"), true);
            }

            EditorGUILayout.PropertyField(useAllowListProp, new GUIContent("Use Tool Allow List"));
            if (useAllowListProp.boolValue)
            {
                EditorGUI.indentLevel++;
                EditorGUILayout.PropertyField(allowedToolsProp, new GUIContent("Allowed Tools"), true);
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Test Connection"))
            {
                serializedObject.ApplyModifiedProperties();
                RunConnectionTest(index);
            }

            if (GUILayout.Button("Remove"))
            {
                _externalMcpServers.DeleteArrayElementAtIndex(index);
                serializedObject.ApplyModifiedProperties();
                GUIUtility.ExitGUI();
            }
            EditorGUILayout.EndHorizontal();
        }

        private void RunConnectionTest(int index)
        {
            if (index < 0 || index >= _externalMcpServers.arraySize)
            {
                return;
            }

            AgentRuntimeConfig config = (AgentRuntimeConfig)target;
            AgentExternalMcpServerConfig server = config.ExternalMcpServers[index];
            AgentMcpConnectionTestResult result = null;

            try
            {
                EditorUtility.DisplayProgressBar("Testing MCP Connection", "Connecting to configured server...", 0.5f);
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                {
                    result = AgentMcpConnectionTester.TestConnectionAsync(server, cts.Token).GetAwaiter().GetResult();
                }
            }
            catch (OperationCanceledException)
            {
                result = new AgentMcpConnectionTestResult
                {
                    Success = false,
                    DisplayName = server.DisplayName ?? "MCP Server",
                    ErrorMessage = "Connection timed out after 30 seconds."
                };
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            if (result == null)
            {
                EditorUtility.DisplayDialog("MCP Connection Test", "The connection test did not return a result.", "OK");
                return;
            }

            if (!result.Success)
            {
                EditorUtility.DisplayDialog(
                    "MCP Connection Failed",
                    string.Format("{0}\n\n{1}", result.DisplayName, result.ErrorMessage),
                    "OK");
                return;
            }

            var builder = new StringBuilder();
            builder.AppendLine(string.Format("Connected to: {0}", result.ServerName));
            if (!string.IsNullOrEmpty(result.ServerVersion))
            {
                builder.AppendLine(string.Format("Version: {0}", result.ServerVersion));
            }
            builder.AppendLine();
            builder.AppendLine("Discovered tools:");
            for (int i = 0; i < result.ToolNames.Count; i++)
            {
                builder.Append("- ");
                builder.AppendLine(result.ToolNames[i]);
            }

            EditorUtility.DisplayDialog("MCP Connection Successful", builder.ToString(), "OK");
        }

        private void RunLlmTest()
        {
            AgentRuntimeConfig config = (AgentRuntimeConfig)target;
            AgentLlmTestResult result = null;

            try
            {
                EditorUtility.DisplayProgressBar("Testing LLM", string.Format("Sending test request to {0}...", config.Model), 0.5f);
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                {
                    result = AgentLlmTester.TestConnectionAsync(config, cts.Token).GetAwaiter().GetResult();
                }
            }
            catch (OperationCanceledException)
            {
                result = new AgentLlmTestResult
                {
                    Success = false,
                    Model = config.Model,
                    ErrorMessage = "Request timed out after 30 seconds."
                };
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            if (result == null)
            {
                EditorUtility.DisplayDialog("LLM Test", "The test did not return a result.", "OK");
                return;
            }

            if (!result.Success)
            {
                EditorUtility.DisplayDialog(
                    "LLM Connection Failed",
                    string.Format("Model: {0}\n\n{1}", result.Model ?? "(not set)", result.ErrorMessage),
                    "OK");
                return;
            }

            EditorUtility.DisplayDialog(
                "LLM Connection Successful",
                string.Format("Model: {0}\nLatency: {1}ms\n\nResponse: {2}",
                    result.Model, result.LatencyMs, result.ResponseText),
                "OK");
        }

        private void DrawRemoteA2AAgentsSection()
        {
            EditorGUILayout.BeginHorizontal();
            _showRemoteA2AAgents = EditorGUILayout.Foldout(_showRemoteA2AAgents, "Remote A2A Agents", true);
            GUILayout.FlexibleSpace();
            if (_showRemoteA2AAgents && GUILayout.Button("Add Agent", GUILayout.Width(100)))
            {
                _remoteA2AAgents.arraySize++;
            }
            EditorGUILayout.EndHorizontal();

            if (!_showRemoteA2AAgents)
            {
                return;
            }

            if (_remoteA2AAgents.arraySize == 0)
            {
                EditorGUILayout.HelpBox(
                    "Add remote A2A-compliant agents (OpenClaw, Hermes, etc.) here. " +
                    "Each entry becomes a callable tool (e.g., \"ask_openclaw\") available to the embedded agent.",
                    MessageType.Info);
                return;
            }

            for (int i = 0; i < _remoteA2AAgents.arraySize; i++)
            {
                SerializedProperty agentProperty = _remoteA2AAgents.GetArrayElementAtIndex(i);
                SerializedProperty displayName = agentProperty.FindPropertyRelative("_displayName");
                string title = string.IsNullOrWhiteSpace(displayName.stringValue)
                    ? string.Format("Agent {0}", i + 1)
                    : displayName.stringValue;

                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
                DrawRemoteA2AAgent(agentProperty, i);
                EditorGUILayout.EndVertical();
                EditorGUILayout.Space(4);
            }
        }

        private void DrawRemoteA2AAgent(SerializedProperty agentProperty, int index)
        {
            EditorGUILayout.PropertyField(agentProperty.FindPropertyRelative("_enabled"));
            EditorGUILayout.PropertyField(agentProperty.FindPropertyRelative("_displayName"), new GUIContent("Display Name"));
            EditorGUILayout.PropertyField(agentProperty.FindPropertyRelative("_endpoint"));
            EditorGUILayout.PropertyField(agentProperty.FindPropertyRelative("_useAgentCardDiscovery"), new GUIContent("Auto-Discover via Agent Card"));
            EditorGUILayout.PropertyField(agentProperty.FindPropertyRelative("_connectionTimeoutSeconds"), new GUIContent("Connection Timeout (Seconds)"));
            EditorGUILayout.PropertyField(agentProperty.FindPropertyRelative("_headers"), new GUIContent("Headers"), true);
            EditorGUILayout.PropertyField(agentProperty.FindPropertyRelative("_enableStreaming"), new GUIContent("Enable Streaming"));
            EditorGUILayout.PropertyField(agentProperty.FindPropertyRelative("_delegateToolPrefix"), new GUIContent("Tool Name Prefix"));
            EditorGUILayout.PropertyField(agentProperty.FindPropertyRelative("_acceptSelfSignedCertificates"), new GUIContent("Accept Self-Signed Certificates"));

            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Remove", GUILayout.Width(80)))
            {
                _remoteA2AAgents.DeleteArrayElementAtIndex(index);
                serializedObject.ApplyModifiedProperties();
                GUIUtility.ExitGUI();
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawA2AHostSection()
        {
            EditorGUILayout.LabelField("A2A Hosting", EditorStyles.boldLabel);

            SerializedProperty enabledProp = _a2aHostConfig.FindPropertyRelative("_enabled");
            EditorGUILayout.PropertyField(enabledProp, new GUIContent("Enable A2A Hosting"));

            if (!enabledProp.boolValue)
            {
                EditorGUILayout.HelpBox(
                    "Enable A2A hosting to make this Unity agent discoverable by external A2A clients.",
                    MessageType.Info);
                return;
            }

            EditorGUI.indentLevel++;
            EditorGUILayout.PropertyField(_a2aHostConfig.FindPropertyRelative("_port"), new GUIContent("Port"));
            EditorGUILayout.PropertyField(_a2aHostConfig.FindPropertyRelative("_agentName"), new GUIContent("Agent Name"));
            EditorGUILayout.PropertyField(_a2aHostConfig.FindPropertyRelative("_agentDescription"), new GUIContent("Description"));
            EditorGUILayout.PropertyField(_a2aHostConfig.FindPropertyRelative("_agentVersion"), new GUIContent("Version"));
            EditorGUILayout.PropertyField(_a2aHostConfig.FindPropertyRelative("_enableStreaming"), new GUIContent("Enable Streaming"));
            EditorGUILayout.PropertyField(_a2aHostConfig.FindPropertyRelative("_authToken"), new GUIContent("Auth Token"));
            SerializedProperty allowExternalMutation = _a2aHostConfig.FindPropertyRelative("_allowExternalMutationTools");
            EditorGUILayout.PropertyField(allowExternalMutation, new GUIContent("Allow External Mutation Tools"));
            if (allowExternalMutation.boolValue)
            {
                EditorGUILayout.HelpBox(
                    "External A2A callers can mutate the scene only when this is enabled, the caller is authenticated, " +
                    "the embedded agent allows mutation, and the LiveLink host allows external state mutations.",
                    MessageType.Warning);
            }
            EditorGUILayout.PropertyField(_a2aHostConfig.FindPropertyRelative("_rateLimitPerMinute"), new GUIContent("Rate Limit Per Minute"));
            EditorGUILayout.PropertyField(_a2aHostConfig.FindPropertyRelative("_skills"), new GUIContent("Skills"), true);
            EditorGUI.indentLevel--;
        }

        [MenuItem("LiveLink/Create Agent Runtime Config", false, 21)]
        private static void CreateAgentRuntimeConfigAsset()
        {
            const string defaultFileName = "LiveLinkAgentRuntimeConfig.asset";
            ProjectWindowUtil.StartNameEditingIfProjectWindowExists(
                0,
                CreateInstance<CreateConfigAssetAction>(),
                "Assets/" + defaultFileName,
                EditorGUIUtility.IconContent("ScriptableObject Icon").image as Texture2D,
                null);
        }
    }
}
