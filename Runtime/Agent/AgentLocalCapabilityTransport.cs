namespace LiveLink.Agent
{
    /// <summary>Selects how the embedded agent reaches capabilities in the same Unity process.</summary>
    public enum AgentLocalCapabilityTransport
    {
        /// <summary>Direct provider invocation; no listener, HTTP client or health check.</summary>
        InProcess = 0,

        /// <summary>Compatibility mode through the loopback LiveLink MCP server.</summary>
        LocalMcp = 1
    }
}
