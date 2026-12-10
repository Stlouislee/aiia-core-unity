using System;
using System.Collections.Generic;
using System.Text;

namespace AIIA.Core.Agent
{
    public enum AgentContentKind
    {
        Text = 0,
        Image = 1,
        Audio = 2,
        Json = 3,
        EntityRef = 4
    }

    /// <summary>
    /// One piece of model input or output. Binary payloads stay on <see cref="Data"/> so they
    /// are not forced through a tool-result JSON string.
    /// </summary>
    public sealed class AgentContentPart
    {
        public AgentContentKind Kind { get; set; }
        public string Name { get; set; }
        public string Text { get; set; }
        public string MimeType { get; set; }
        public byte[] Data { get; set; }
        public string Json { get; set; }
        public string EntityId { get; set; }

        public static AgentContentPart FromText(string text)
        {
            return new AgentContentPart { Kind = AgentContentKind.Text, Text = text ?? string.Empty };
        }

        public static AgentContentPart FromJson(string json, string name = null)
        {
            return new AgentContentPart
            {
                Kind = AgentContentKind.Json,
                Name = name,
                Json = string.IsNullOrWhiteSpace(json) ? "{}" : json,
                Text = json
            };
        }

        public static AgentContentPart FromEntity(string entityId, string name = null)
        {
            return new AgentContentPart
            {
                Kind = AgentContentKind.EntityRef,
                EntityId = entityId ?? string.Empty,
                Name = name,
                Text = entityId
            };
        }

        public static AgentContentPart FromBytes(AgentContentKind kind, string mimeType, byte[] data, string name = null)
        {
            return new AgentContentPart
            {
                Kind = kind,
                MimeType = mimeType,
                Data = data ?? Array.Empty<byte>(),
                Name = name
            };
        }
    }

    public static class AgentContentRenderer
    {
        public static string Render(IEnumerable<AgentContentPart> parts)
        {
            if (parts == null) return string.Empty;
            var builder = new StringBuilder();
            foreach (AgentContentPart part in parts)
            {
                if (part == null) continue;
                if (builder.Length > 0) builder.Append('\n');
                builder.Append('[').Append(part.Kind).Append(']');
                if (!string.IsNullOrWhiteSpace(part.Name))
                    builder.Append(' ').Append(part.Name);
                builder.Append(": ");
                if (part.Kind == AgentContentKind.Image || part.Kind == AgentContentKind.Audio)
                {
                    builder.Append(part.MimeType ?? "application/octet-stream");
                    builder.Append(" (").Append(part.Data == null ? 0 : part.Data.Length).Append(" bytes)");
                }
                else if (part.Kind == AgentContentKind.EntityRef)
                {
                    builder.Append(part.EntityId ?? string.Empty);
                }
                else if (!string.IsNullOrEmpty(part.Json))
                {
                    builder.Append(part.Json);
                }
                else
                {
                    builder.Append(part.Text ?? string.Empty);
                }
            }
            return builder.ToString();
        }
    }
}
