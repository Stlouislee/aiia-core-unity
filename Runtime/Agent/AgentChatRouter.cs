using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;

namespace LiveLink.Agent
{
    /// <summary>Routes /chat/api for each LiveLinkManager independently.</summary>
    public static class AgentChatRouter
    {
        private sealed class RouteState
        {
            internal readonly Dictionary<string, Func<string, CancellationToken, IAsyncEnumerable<string>>> Handlers =
                new Dictionary<string, Func<string, CancellationToken, IAsyncEnumerable<string>>>(StringComparer.OrdinalIgnoreCase);
            internal string DefaultAgentId;
            internal Func<string, CancellationToken, IAsyncEnumerable<string>> Handler;
        }

        private static readonly ConditionalWeakTable<LiveLinkManager, RouteState> States =
            new ConditionalWeakTable<LiveLinkManager, RouteState>();

        public static void Register(
            LiveLinkManager manager,
            string agentId,
            Func<string, CancellationToken, IAsyncEnumerable<string>> handler)
        {
            if (manager == null || handler == null || string.IsNullOrWhiteSpace(agentId)) return;
            lock (States)
            {
                RouteState state = States.GetValue(manager, _ => new RouteState());
                state.Handlers[agentId] = handler;
                state.DefaultAgentId = agentId;
                if (state.Handler == null)
                {
                    state.Handler = state.Route;
                    // Buffer the callback in the manager until its listener has been created.
                    manager.SetChatStreamHandler(state.Handler);
                }
            }
        }

        public static void Unregister(LiveLinkManager manager, string agentId)
        {
            if (manager == null) return;
            lock (States)
            {
                if (!States.TryGetValue(manager, out RouteState state)) return;
                state.Handlers.Remove(agentId ?? string.Empty);
                if (state.Handlers.Count == 0)
                {
                    manager.SetChatStreamHandler(null);
                    state.Handler = null;
                }
                if (!string.Equals(state.DefaultAgentId, agentId, StringComparison.OrdinalIgnoreCase)) return;
                state.DefaultAgentId = null;
                using (var iterator = state.Handlers.Keys.GetEnumerator())
                {
                    if (iterator.MoveNext()) state.DefaultAgentId = iterator.Current;
                }
            }
        }

        private static IAsyncEnumerable<string> Route(
            this RouteState state,
            string messageJson,
            CancellationToken cancellationToken)
        {
            string agentId;
            try
            {
                JsonElement parsed = JsonSerializer.Deserialize<JsonElement>(messageJson ?? "{}");
                if (parsed.ValueKind == JsonValueKind.Object &&
                    parsed.TryGetProperty("agentId", out JsonElement id) &&
                    id.ValueKind == JsonValueKind.String)
                    agentId = id.GetString();
                else
                    agentId = state.DefaultAgentId;
            }
            catch (JsonException)
            {
                return Error("Invalid chat request JSON.");
            }

            Func<string, CancellationToken, IAsyncEnumerable<string>> handler;
            lock (States) state.Handlers.TryGetValue(agentId ?? string.Empty, out handler);
            return handler == null ? Error("No agent is registered for chat.") : handler(messageJson, cancellationToken);
        }

        private static async IAsyncEnumerable<string> Error(string message)
        {
            yield return JsonSerializer.Serialize(new { error = message });
            await System.Threading.Tasks.Task.CompletedTask;
        }
    }
}
