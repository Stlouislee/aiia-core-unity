using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using UnityEngine;

[assembly: InternalsVisibleTo("LiveLink.Unity.Tests")]

namespace LiveLink.Agent
{
    /// <summary>
    /// Creates MCP client connections used by the embedded agent runtime.
    /// </summary>
    internal static class AgentMcpClientFactory
    {
        private sealed class LocalMcpRequestHandler : DelegatingHandler
        {
            private readonly Uri _endpoint;
            private readonly bool _allowMutation;

            public LocalMcpRequestHandler(Uri endpoint, bool allowMutation)
                : base(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
            {
                _endpoint = endpoint;
                _allowMutation = allowMutation;
            }

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.RequestUri.GetLeftPart(UriPartial.Authority) !=
                    _endpoint.GetLeftPart(UriPartial.Authority))
                    throw new HttpRequestException("LocalMcp cannot send credentials to another endpoint.");

                CapabilityAIFunction.SessionCallContext session = CapabilityAIFunction.CurrentSession;
                if (request.Method == HttpMethod.Post)
                {
                    request.Headers.Add("X-AIIA-Allow-Mutation",
                        _allowMutation && (session == null || session.AllowMutation) ? "true" : "false");
                    if (session != null)
                    {
                        request.Headers.Add("X-AIIA-Origin",
                            session.Origin == AIIA.Core.Capabilities.CapabilityOrigin.A2A ? "a2a" : "in-process");
                        request.Headers.Add("X-AIIA-Principal", EncodeMetadata(session.PrincipalId));
                        request.Headers.Add("X-AIIA-Session-Id", EncodeMetadata(session.SessionId));
                        request.Headers.Add("X-AIIA-Agent-Id", EncodeMetadata(session.AgentId));
                        request.Headers.Add("X-AIIA-Role-Id", EncodeMetadata(session.RoleId));
                        request.Headers.Add("X-AIIA-Allow-External-Side-Effects",
                            session.AllowMutation && session.AllowExternalSideEffects ? "true" : "false");
                        if (!session.IsAuthenticated) request.Headers.Add("X-AIIA-Anonymous", "true");
                    }
                    else
                    {
                        request.Headers.Add("X-AIIA-Allow-External-Side-Effects",
                            _allowMutation ? "true" : "false");
                    }
                }
                return base.SendAsync(request, cancellationToken);
            }

            private static string EncodeMetadata(string value) =>
                Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? string.Empty));
        }

        internal static Task<McpClient> CreateLocalClientAsync(
            string endpoint,
            AgentMcpHttpTransportMode transportMode,
            float timeoutSeconds,
            CancellationToken cancellationToken,
            string localAgentCredential,
            bool allowMutation)
        {
            return CreateHttpClientAsync(
                "LiveLink MCP", endpoint, transportMode, null, timeoutSeconds, cancellationToken,
                localAgentCredential, allowMutation);
        }

        internal static Task<McpClient> CreateExternalClientAsync(AgentExternalMcpServerConfig config, CancellationToken cancellationToken)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));

            if (config.TransportType == AgentMcpTransportType.Http)
            {
                return CreateHttpClientAsync(
                    config.DisplayName,
                    config.Endpoint,
                    config.HttpTransportMode,
                    config.Headers,
                    config.ConnectionTimeoutSeconds,
                    cancellationToken);
            }

            return CreateStdioClientAsync(config, cancellationToken);
        }

        public static async Task<AgentMcpConnectionTestResult> TestConnectionAsync(AgentExternalMcpServerConfig config, CancellationToken cancellationToken)
        {
            var result = new AgentMcpConnectionTestResult
            {
                DisplayName = config != null ? config.DisplayName : "External MCP Server"
            };

            if (config == null)
            {
                result.ErrorMessage = "Missing server configuration.";
                return result;
            }

            McpClient client = null;
            try
            {
                client = await CreateExternalClientAsync(config, cancellationToken).ConfigureAwait(false);
                result.Success = true;
                result.ServerName = client.ServerInfo.Name;
                result.ServerVersion = client.ServerInfo.Version;
                result.ToolNames = (await client.ListToolsAsync().ConfigureAwait(false))
                    .Cast<AITool>()
                    .Select(tool => tool.Name)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = ex.Message;
            }
            finally
            {
                if (client != null)
                    await client.DisposeAsync().ConfigureAwait(false);
            }

            return result;
        }

        private static async Task<McpClient> CreateHttpClientAsync(
            string displayName,
            string endpoint,
            AgentMcpHttpTransportMode transportMode,
            IReadOnlyList<AgentNamedValue> headers,
            float timeoutSeconds,
            CancellationToken cancellationToken,
            string localAgentCredential = null,
            bool allowLocalMutation = false)
        {
            if (string.IsNullOrWhiteSpace(endpoint))
                throw new InvalidOperationException("HTTP MCP endpoint is required.");

            Debug.Log(string.Format(
                "[LiveLink-Agent] Creating HTTP MCP client '{0}' -> {1} ({2}, timeout={3:0.##}s)",
                string.IsNullOrWhiteSpace(displayName) ? "MCP HTTP" : displayName,
                endpoint,
                transportMode,
                Math.Max(1f, timeoutSeconds)));

            Dictionary<string, string> additionalHeaders = ToDictionary(headers);
            Uri address = new Uri(endpoint, UriKind.Absolute);
            if (localAgentCredential != null)
            {
                if (!address.IsLoopback || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
                    throw new InvalidOperationException("LocalMcp credentials require a loopback HTTP endpoint.");
                additionalHeaders["X-LiveLink-Agent-Credential"] = localAgentCredential;
            }

            var options = new HttpClientTransportOptions
            {
                Name = string.IsNullOrWhiteSpace(displayName) ? "MCP HTTP" : displayName,
                Endpoint = address,
                TransportMode = ConvertHttpTransportMode(transportMode),
                ConnectionTimeout = TimeSpan.FromSeconds(Math.Max(1f, timeoutSeconds)),
                AdditionalHeaders = additionalHeaders
            };
            var transport = localAgentCredential == null
                ? new HttpClientTransport(options)
                : new HttpClientTransport(options, new HttpClient(new LocalMcpRequestHandler(address, allowLocalMutation)),
                    ownsHttpClient: true);
            try
            {
                return await McpClient.CreateAsync(transport, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await transport.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        private static Task<McpClient> CreateStdioClientAsync(AgentExternalMcpServerConfig config, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(config.Command))
                throw new InvalidOperationException("Stdio MCP command is required.");

            if (!SupportsStdioTransport())
                throw new PlatformNotSupportedException("Stdio MCP servers are supported only in the Unity Editor or on standalone desktop players.");

            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = string.IsNullOrWhiteSpace(config.DisplayName) ? "MCP Stdio" : config.DisplayName,
                Command = config.Command,
                Arguments = new List<string>(config.Arguments),
                WorkingDirectory = string.IsNullOrWhiteSpace(config.WorkingDirectory) ? null : config.WorkingDirectory,
                EnvironmentVariables = ToNullableDictionary(config.EnvironmentVariables)
            });

            return McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
        }

        private static bool SupportsStdioTransport()
        {
#if UNITY_EDITOR
            return true;
#else
            RuntimePlatform platform = Application.platform;
            return platform == RuntimePlatform.WindowsPlayer ||
                   platform == RuntimePlatform.OSXPlayer ||
                   platform == RuntimePlatform.LinuxPlayer;
#endif
        }

        private static HttpTransportMode ConvertHttpTransportMode(AgentMcpHttpTransportMode transportMode)
        {
            switch (transportMode)
            {
                case AgentMcpHttpTransportMode.StreamableHttp:
                    return HttpTransportMode.StreamableHttp;
                case AgentMcpHttpTransportMode.Sse:
                    return HttpTransportMode.Sse;
                default:
                    return HttpTransportMode.AutoDetect;
            }
        }

        private static Dictionary<string, string> ToDictionary(IReadOnlyList<AgentNamedValue> values)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (values == null)
                return result;

            for (int i = 0; i < values.Count; i++)
            {
                AgentNamedValue value = values[i];
                if (value == null || string.IsNullOrWhiteSpace(value.Name))
                    continue;

                result[value.Name] = value.Value ?? string.Empty;
            }

            return result;
        }

        private static Dictionary<string, string> ToNullableDictionary(IReadOnlyList<AgentNamedValue> values)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (values == null)
                return result;

            for (int i = 0; i < values.Count; i++)
            {
                AgentNamedValue value = values[i];
                if (value == null || string.IsNullOrWhiteSpace(value.Name))
                    continue;

                result[value.Name] = value.Value;
            }

            return result;
        }
    }
}
