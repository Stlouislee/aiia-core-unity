using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AIIA.Core.Capabilities;

namespace AIIA.Core.Connectivity
{
    /// <summary>
    /// Default JSON codec for <see cref="HttpRemoteCapabilityConnection"/>. Arguments are embedded
    /// as JSON, not as an escaped string.
    /// </summary>
    public sealed class JsonCapabilityWireCodec : IRemoteCapabilityWireCodec
    {
        public const string JsonMediaType = "application/json";

        public string MediaType { get { return JsonMediaType; } }

        public string SerializeInvokeRequest(CapabilityRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var builder = new StringBuilder();
            builder.Append("{\"id\":");
            PortableJson.WriteString(builder, request.Id);
            builder.Append(",\"target\":");
            PortableJson.WriteString(builder, request.Target);
            builder.Append(",\"arguments\":");
            builder.Append(string.IsNullOrWhiteSpace(request.ArgumentsJson) ? "{}" : request.ArgumentsJson);
            builder.Append(",\"timeoutMilliseconds\":").Append(request.TimeoutMilliseconds.ToString(CultureInfo.InvariantCulture));
            builder.Append(",\"requestId\":");
            PortableJson.WriteString(builder, request.RequestId);
            builder.Append(",\"idempotencyKey\":");
            PortableJson.WriteString(builder, request.IdempotencyKey);
            builder.Append('}');
            return builder.ToString();
        }

        public string SerializeDiscoverResponse(IReadOnlyList<CapabilityDescriptor> descriptors)
        {
            var builder = new StringBuilder();
            builder.Append("{\"capabilities\":[");
            if (descriptors != null)
            {
                for (int i = 0; i < descriptors.Count; i++)
                {
                    if (i > 0) builder.Append(',');
                    WriteDescriptor(builder, descriptors[i]);
                }
            }
            builder.Append("]}");
            return builder.ToString();
        }

        public string SerializeInvokeResponse(CapabilityResult result)
        {
            result = result ?? CapabilityResult.Error(CapabilityErrorCodes.ExecutionFailed, "No result.");
            var builder = new StringBuilder();
            builder.Append("{\"success\":").Append(result.Success ? "true" : "false");
            builder.Append(",\"output\":").Append(string.IsNullOrWhiteSpace(result.OutputJson) ? "null" : result.OutputJson);
            builder.Append(",\"errorCode\":");
            PortableJson.WriteString(builder, result.ErrorCode);
            builder.Append(",\"errorMessage\":");
            PortableJson.WriteString(builder, result.ErrorMessage);
            builder.Append(",\"outcome\":");
            PortableJson.WriteString(builder, result.Outcome.HasValue ? result.Outcome.Value.ToString() : null);
            builder.Append('}');
            return builder.ToString();
        }

        public IReadOnlyList<CapabilityDescriptor> DeserializeDiscoverResponse(string responseBody)
        {
            Dictionary<string, object> root = PortableJson.ParseObject(responseBody ?? "{}");
            object capabilities;
            if (!root.TryGetValue("capabilities", out capabilities))
                return Array.Empty<CapabilityDescriptor>();
            var list = capabilities as List<object>;
            if (list == null) return Array.Empty<CapabilityDescriptor>();
            var result = new List<CapabilityDescriptor>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i] as Dictionary<string, object>;
                if (item == null) continue;
                result.Add(ReadDescriptor(item));
            }
            return result;
        }

        public CapabilityResult DeserializeInvokeResponse(string responseBody)
        {
            Dictionary<string, object> root = PortableJson.ParseObject(responseBody ?? "{}");
            bool success = PortableJson.ReadBool(root, "success");
            string output = PortableJson.ReadRaw(root, "output") ?? "null";
            string code = PortableJson.ReadString(root, "errorCode");
            string message = PortableJson.ReadString(root, "errorMessage");
            string outcome = PortableJson.ReadString(root, "outcome");
            CapabilityOutcome parsed;
            CapabilityOutcome? typed = Enum.TryParse(outcome, out parsed) ? parsed : (CapabilityOutcome?)null;
            if (!string.IsNullOrEmpty(outcome) && (!Enum.TryParse(outcome, out parsed) || !Enum.IsDefined(typeof(CapabilityOutcome), parsed)))
                throw new FormatException("Invalid capability outcome: " + outcome);
            if (typed.HasValue && ((success && typed.Value != CapabilityOutcome.Succeeded) ||
                (!success && typed.Value == CapabilityOutcome.Succeeded)))
                throw new FormatException("Capability success and outcome disagree.");
            if (success)
            {
                return new CapabilityResult
                {
                    Success = true,
                    OutputJson = output,
                    Outcome = typed ?? CapabilityOutcome.Succeeded
                };
            }
            return new CapabilityResult
            {
                Success = false,
                OutputJson = output,
                ErrorCode = string.IsNullOrWhiteSpace(code) ? CapabilityErrorCodes.ExecutionFailed : code,
                ErrorMessage = message ?? string.Empty,
                Outcome = typed ?? CapabilityOutcome.Failed
            };
        }

        public CapabilityRequest DeserializeInvokeRequest(string body)
        {
            Dictionary<string, object> root = PortableJson.ParseObject(body ?? "{}");
            return new CapabilityRequest
            {
                Id = PortableJson.ReadString(root, "id"),
                Target = PortableJson.ReadString(root, "target"),
                ArgumentsJson = PortableJson.ReadRaw(root, "arguments") ?? "{}",
                TimeoutMilliseconds = PortableJson.ReadInt(root, "timeoutMilliseconds", 30000),
                RequestId = PortableJson.ReadString(root, "requestId"),
                IdempotencyKey = PortableJson.ReadString(root, "idempotencyKey")
            };
        }

        private static void WriteDescriptor(StringBuilder builder, CapabilityDescriptor descriptor)
        {
            descriptor = descriptor ?? new CapabilityDescriptor();
            builder.Append("{\"id\":");
            PortableJson.WriteString(builder, descriptor.Id);
            builder.Append(",\"version\":");
            PortableJson.WriteString(builder, descriptor.Version);
            builder.Append(",\"description\":");
            PortableJson.WriteString(builder, descriptor.Description);
            builder.Append(",\"inputSchema\":");
            PortableJson.WriteString(builder, descriptor.InputSchema);
            builder.Append(",\"outputSchema\":");
            PortableJson.WriteString(builder, descriptor.OutputSchema);
            builder.Append(",\"affinity\":");
            PortableJson.WriteString(builder, descriptor.Affinity.ToString());
            builder.Append(",\"effect\":");
            PortableJson.WriteString(builder, descriptor.Effect.ToString());
            builder.Append(",\"deviceId\":");
            PortableJson.WriteString(builder, descriptor.DeviceId);
            builder.Append(",\"providerId\":");
            PortableJson.WriteString(builder, descriptor.ProviderId);
            builder.Append('}');
        }

        private static bool TryReadEnum<T>(string text, out T value) where T : struct
        {
            if (Enum.TryParse(text, out value) && Enum.IsDefined(typeof(T), value)) return true;
            value = default(T);
            return false;
        }

        private static CapabilityDescriptor ReadDescriptor(Dictionary<string, object> item)
        {
            ExecutionAffinity affinity;
            CapabilityEffect effect;
            string affinityText = PortableJson.ReadString(item, "affinity");
            string effectText = PortableJson.ReadString(item, "effect");
            if (!TryReadEnum<ExecutionAffinity>(affinityText, out affinity) ||
                !TryReadEnum<CapabilityEffect>(effectText, out effect))
                throw new FormatException("Remote descriptor has an invalid or missing affinity/effect: " + PortableJson.ReadString(item, "id"));
            return new CapabilityDescriptor
            {
                Id = PortableJson.ReadString(item, "id"),
                Version = PortableJson.ReadString(item, "version") ?? "1.0",
                Description = PortableJson.ReadString(item, "description") ?? string.Empty,
                InputSchema = PortableJson.ReadString(item, "inputSchema") ?? "{}",
                OutputSchema = PortableJson.ReadString(item, "outputSchema") ?? "{}",
                Affinity = affinity,
                Effect = effect,
                DeviceId = PortableJson.ReadString(item, "deviceId") ?? "local",
                ProviderId = PortableJson.ReadString(item, "providerId") ?? string.Empty
            };
        }
    }

    internal static class PortableJson
    {
        public static void WriteString(StringBuilder builder, string value)
        {
            if (value == null)
            {
                builder.Append("null");
                return;
            }
            builder.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '\\': builder.Append("\\\\"); break;
                    case '"': builder.Append("\\\""); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (char.IsControl(c)) builder.Append("\\u").Append(((int)c).ToString("x4"));
                        else builder.Append(c);
                        break;
                }
            }
            builder.Append('"');
        }

        public static Dictionary<string, object> ParseObject(string json)
        {
            if (string.IsNullOrEmpty(json) || json.Length > 1024 * 1024)
                throw new FormatException("JSON input must be non-empty and no larger than 1 MiB.");
            int index = 0;
            Skip(json, ref index);
            object value = ParseValue(json, ref index);
            var obj = value as Dictionary<string, object>;
            if (obj == null) throw new FormatException("JSON object was required.");
            return obj;
        }

        public static string ReadString(Dictionary<string, object> obj, string name)
        {
            object value;
            if (obj == null || !obj.TryGetValue(name, out value) || value == null) return null;
            return value as string;
        }

        public static bool ReadBool(Dictionary<string, object> obj, string name)
        {
            object value;
            return obj != null && obj.TryGetValue(name, out value) && value is bool && (bool)value;
        }

        public static int ReadInt(Dictionary<string, object> obj, string name, int fallback)
        {
            object value;
            if (obj == null || !obj.TryGetValue(name, out value) || value == null) return fallback;
            if (value is long) return (int)(long)value;
            if (value is double) return (int)(double)value;
            return fallback;
        }

        public static string ReadRaw(Dictionary<string, object> obj, string name)
        {
            object value;
            if (obj == null || !obj.TryGetValue(name, out value) || value == null) return null;
            var raw = value as PortableRaw;
            if (raw != null) return raw.Json;
            if (value is string)
            {
                var encoded = new StringBuilder();
                WriteString(encoded, (string)value);
                return encoded.ToString();
            }
            if (value is bool) return (bool)value ? "true" : "false";
            if (value is long) return ((long)value).ToString(CultureInfo.InvariantCulture);
            if (value is double) return ((double)value).ToString(CultureInfo.InvariantCulture);
            return null;
        }

        private static object ParseValue(string json, ref int index, int depth = 0)
        {
            if (depth > 64) throw new FormatException("JSON nesting exceeds the 64-level limit.");
            Skip(json, ref index);
            if (index >= json.Length) throw new FormatException("Unexpected end of JSON.");
            char c = json[index];
            if (c == '{') return ParseObjectValue(json, ref index, depth);
            if (c == '[') return ParseArrayValue(json, ref index, depth);
            if (c == '"') return ParseString(json, ref index);
            if (c == 't' || c == 'f') return ParseBool(json, ref index);
            if (c == 'n')
            {
                Expect(json, ref index, "null");
                return null;
            }
            return ParseNumber(json, ref index);
        }

        private static Dictionary<string, object> ParseObjectValue(string json, ref int index, int depth)
        {
            var rawStart = index;
            ExpectChar(json, ref index, '{');
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            Skip(json, ref index);
            if (Peek(json, index) == '}')
            {
                index++;
                result["__raw"] = new PortableRaw(json.Substring(rawStart, index - rawStart));
                return result;
            }
            while (index < json.Length)
            {
                Skip(json, ref index);
                string name = ParseString(json, ref index);
                Skip(json, ref index);
                ExpectChar(json, ref index, ':');
                int valueStart = index;
                Skip(json, ref valueStart);
                if (name == "arguments" || name == "output")
                {
                    SkipValue(json, ref index);
                    result[name] = new PortableRaw(json.Substring(valueStart, index - valueStart).Trim());
                    Skip(json, ref index);
                    if (Peek(json, index) == ',')
                    {
                        index++;
                        continue;
                    }
                    ExpectChar(json, ref index, '}');
                    break;
                }
                object value = ParseValue(json, ref index, depth + 1);
                result[name] = value;
                Skip(json, ref index);
                if (Peek(json, index) == ',')
                {
                    index++;
                    continue;
                }
                ExpectChar(json, ref index, '}');
                break;
            }
            return result;
        }

        private static void SkipValue(string json, ref int index)
        {
            Skip(json, ref index);
            if (index >= json.Length) throw new FormatException("Unexpected end of JSON.");
            char c = json[index];
            if (c == '"')
            {
                ParseString(json, ref index);
                return;
            }
            if (c == '{' || c == '[')
            {
                char open = c;
                char close = c == '{' ? '}' : ']';
                int depth = 0;
                bool inString = false;
                bool escaped = false;
                for (; index < json.Length; index++)
                {
                    char current = json[index];
                    if (inString)
                    {
                        if (escaped) escaped = false;
                        else if (current == '\\') escaped = true;
                        else if (current == '"') inString = false;
                        continue;
                    }
                    if (current == '"')
                    {
                        inString = true;
                        continue;
                    }
                    if (current == open) depth++;
                    else if (current == close)
                    {
                        depth--;
                        if (depth == 0)
                        {
                            index++;
                            return;
                        }
                    }
                }
                throw new FormatException("Unterminated JSON value.");
            }
            while (index < json.Length && ",}]".IndexOf(json[index]) < 0)
                index++;
        }

        private static List<object> ParseArrayValue(string json, ref int index, int depth)
        {
            ExpectChar(json, ref index, '[');
            var result = new List<object>();
            Skip(json, ref index);
            if (Peek(json, index) == ']')
            {
                index++;
                return result;
            }
            while (index < json.Length)
            {
                result.Add(ParseValue(json, ref index, depth + 1));
                Skip(json, ref index);
                if (Peek(json, index) == ',')
                {
                    index++;
                    continue;
                }
                ExpectChar(json, ref index, ']');
                break;
            }
            return result;
        }

        private static string ParseString(string json, ref int index)
        {
            ExpectChar(json, ref index, '"');
            var builder = new StringBuilder();
            while (index < json.Length)
            {
                char c = json[index++];
                if (c == '"') return builder.ToString();
                if (c != '\\')
                {
                    builder.Append(c);
                    continue;
                }
                if (index >= json.Length) break;
                char escaped = json[index++];
                switch (escaped)
                {
                    case '"': builder.Append('"'); break;
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case '\\': builder.Append('\\'); break;
                    case '/': builder.Append('/'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    case 'u':
                    {
                        if (!TryReadUnicodeEscape(json, ref index, builder)) throw new FormatException("Invalid Unicode escape.");
                        break;
                    }
                    default: throw new FormatException("Invalid JSON escape sequence.");
                }
            }
            throw new FormatException("Unterminated JSON string.");
        }

        private static bool TryReadUnicodeEscape(string json, ref int index, StringBuilder builder)
        {
            int code;
            if (index + 4 > json.Length ||
                !int.TryParse(json.Substring(index, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                return false;
            index += 4;
            if (char.IsHighSurrogate((char)code))
            {
                int lowCode;
                if (index + 6 > json.Length || json[index] != '\\' || json[index + 1] != 'u' ||
                    !int.TryParse(json.Substring(index + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out lowCode) ||
                    !char.IsLowSurrogate((char)lowCode))
                    return false;
                index += 6;
                builder.Append((char)code).Append((char)lowCode);
            }
            else if (char.IsLowSurrogate((char)code)) return false;
            else builder.Append((char)code);
            return true;
        }

        private static bool ParseBool(string json, ref int index)
        {
            if (json.IndexOf("true", index, StringComparison.Ordinal) == index)
            {
                index += 4;
                return true;
            }
            Expect(json, ref index, "false");
            return false;
        }

        private static object ParseNumber(string json, ref int index)
        {
            int start = index;
            while (index < json.Length && "0123456789+-eE.".IndexOf(json[index]) >= 0)
                index++;
            string text = json.Substring(start, index - start);
            long whole;
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out whole))
                return whole;
            return double.Parse(text, CultureInfo.InvariantCulture);
        }

        private static void Skip(string json, ref int index)
        {
            while (index < json.Length && char.IsWhiteSpace(json[index])) index++;
        }

        private static char Peek(string json, int index)
        {
            return index < json.Length ? json[index] : '\0';
        }

        private static void ExpectChar(string json, ref int index, char expected)
        {
            Skip(json, ref index);
            if (index >= json.Length || json[index] != expected)
                throw new FormatException("Expected '" + expected + "' in JSON.");
            index++;
        }

        private static void Expect(string json, ref int index, string literal)
        {
            if (json.IndexOf(literal, index, StringComparison.Ordinal) != index)
                throw new FormatException("Expected '" + literal + "' in JSON.");
            index += literal.Length;
        }

        internal sealed class PortableRaw
        {
            public PortableRaw(string json) { Json = json; }
            public string Json { get; private set; }
        }
    }
}
