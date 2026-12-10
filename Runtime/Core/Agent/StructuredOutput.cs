using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace AIIA.Core.Agent
{
    public sealed class AgentResponseSchema
    {
        public string Name { get; set; } = "response";
        public string SchemaJson { get; set; } = "{}";
        public bool Strict { get; set; } = true;
        public IList<string> RequiredProperties { get; set; } = new List<string>();
    }

    public static class StructuredOutput
    {
        public static bool TryExtractJsonObject(string text, out string json)
        {
            json = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            int start = text.IndexOf('{');
            int end = text.LastIndexOf('}');
            if (start < 0 || end <= start) return false;
            json = text.Substring(start, end - start + 1);
            return true;
        }

        public static AgentResult Apply(AgentResponseSchema schema, AgentResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (!result.Success) return result;
            string json;
            if (!TryExtractJsonObject(result.OutputJson ?? result.Text, out json))
            {
                result.Success = false;
                result.Error = "Structured output was not a JSON object.";
                result.FinishReason = "invalid_schema";
                return result;
            }
            Dictionary<string, object> properties;
            if (!TryParseObject(json, out properties, out string error))
                return MarkSchemaFailure(result, json, error);
            if (schema != null && !TryValidateRequired(json, schema.RequiredProperties, out error))
                return MarkSchemaFailure(result, json, error);
            result.OutputJson = json;
            result.Success = true;
            return result;
        }

        private static AgentResult MarkSchemaFailure(AgentResult result, string json, string error)
        {
            result.Success = false;
            result.Error = error;
            result.OutputJson = json;
            result.FinishReason = "invalid_schema";
            return result;
        }

        public static bool TryDeserialize<T>(string text, out T value, out string error) where T : class, new()
        {
            return TryDeserialize(text, null, out value, out error);
        }

        /// <summary>
        /// Reads a JSON object from model text into <typeparamref name="T"/>. This does not call a tool.
        /// Property names match the JSON key or its snake_case form. This is not a JSON Schema engine.
        /// </summary>
        public static bool TryDeserialize<T>(string text, AgentResponseSchema schema, out T value, out string error)
            where T : class, new()
        {
            value = null;
            string json;
            if (!TryExtractJsonObject(text, out json))
            {
                error = "Structured output must be a JSON object.";
                return false;
            }
            if (schema != null && !TryValidateRequired(json, schema.RequiredProperties, out error))
                return false;
            Dictionary<string, object> properties;
            if (!TryParseObject(json, out properties, out error))
                return false;
            return TryBind(properties, out value, out error);
        }

        public static bool TryValidateRequired(string json, IList<string> required, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(json) || json.TrimStart().Length == 0 || json.TrimStart()[0] != '{')
            {
                error = "Structured output must be a JSON object.";
                return false;
            }
            if (required == null) return true;
            for (int i = 0; i < required.Count; i++)
            {
                string property = required[i];
                if (string.IsNullOrWhiteSpace(property)) continue;
                if (!ContainsProperty(json, property))
                {
                    error = "Missing required property '" + property + "'.";
                    return false;
                }
            }
            return true;
        }

        public static string BuildRepairPrompt(AgentResponseSchema schema, string error, string previous)
        {
            var builder = new StringBuilder();
            builder.Append("The previous answer was not valid ");
            builder.Append(schema == null || string.IsNullOrWhiteSpace(schema.Name) ? "JSON" : schema.Name);
            builder.Append(". Error: ").Append(error ?? "invalid JSON").Append(". ");
            builder.Append("Return only a JSON object");
            if (schema != null && schema.RequiredProperties != null && schema.RequiredProperties.Count > 0)
            {
                builder.Append(" with properties: ");
                for (int i = 0; i < schema.RequiredProperties.Count; i++)
                {
                    if (i > 0) builder.Append(", ");
                    builder.Append(schema.RequiredProperties[i]);
                }
            }
            builder.Append(". Previous answer: ").Append(previous ?? string.Empty);
            return builder.ToString();
        }

        public static string SchemaInstruction(AgentResponseSchema schema)
        {
            if (schema == null) return string.Empty;
            var builder = new StringBuilder();
            builder.Append("Return only JSON");
            if (!string.IsNullOrWhiteSpace(schema.Name))
                builder.Append(" named ").Append(schema.Name);
            if (schema.RequiredProperties != null && schema.RequiredProperties.Count > 0)
            {
                builder.Append(" including: ");
                for (int i = 0; i < schema.RequiredProperties.Count; i++)
                {
                    if (i > 0) builder.Append(", ");
                    builder.Append(schema.RequiredProperties[i]);
                }
            }
            if (!string.IsNullOrWhiteSpace(schema.SchemaJson) && schema.SchemaJson != "{}")
                builder.Append(". Schema: ").Append(schema.SchemaJson);
            builder.Append('.');
            return builder.ToString();
        }

        private static bool TryParseObject(string json, out Dictionary<string, object> properties, out string error, int depth = 0)
        {
            properties = new Dictionary<string, object>(StringComparer.Ordinal);
            int index = 0;
            Skip(json, ref index);
            if (index >= json.Length || json[index] != '{')
            {
                error = "Structured output must be a JSON object.";
                return false;
            }
            index++;
            Skip(json, ref index);
            if (index < json.Length && json[index] == '}')
            {
                error = null;
                return true;
            }
            while (index < json.Length)
            {
                string key;
                if (!TryReadString(json, ref index, out key, out error)) return false;
                Skip(json, ref index);
                if (index >= json.Length || json[index] != ':')
                {
                    error = "Structured output JSON could not be read.";
                    return false;
                }
                index++;
                object propertyValue;
                if (!TryReadValue(json, ref index, out propertyValue, out error, depth + 1)) return false;
                properties[key] = propertyValue;
                Skip(json, ref index);
                if (index < json.Length && json[index] == ',')
                {
                    index++;
                    Skip(json, ref index);
                    continue;
                }
                if (index < json.Length && json[index] == '}')
                {
                    error = null;
                    return true;
                }
                error = "Structured output JSON could not be read.";
                return false;
            }
            error = "Structured output JSON could not be read.";
            return false;
        }

        private static bool TryReadValue(string json, ref int index, out object value, out string error, int depth = 0)
        {
            if (depth > 64)
            {
                value = null;
                error = "Structured output exceeds 64 levels of nesting.";
                return false;
            }
            value = null;
            Skip(json, ref index);
            if (index >= json.Length)
            {
                error = "Structured output JSON could not be read.";
                return false;
            }
            char current = json[index];
            if (current == '"')
            {
                string text;
                if (!TryReadString(json, ref index, out text, out error)) return false;
                value = text;
                return true;
            }
            if (current == '{')
            {
                Dictionary<string, object> nested;
                if (!TryParseObject(json.Substring(index), out nested, out error, depth)) return false;
                int end = index;
                if (!SkipBalanced(json, ref end, '{', '}'))
                {
                    error = "Structured output JSON could not be read.";
                    return false;
                }
                index = end;
                value = nested;
                return true;
            }
            if (current == '[')
            {
                List<object> items;
                if (!TryReadArray(json, ref index, out items, out error, depth)) return false;
                value = items;
                return true;
            }
            if (current == 't' || current == 'f' || current == 'n')
            {
                if (Match(json, index, "true"))
                {
                    index += 4;
                    value = true;
                    error = null;
                    return true;
                }
                if (Match(json, index, "false"))
                {
                    index += 5;
                    value = false;
                    error = null;
                    return true;
                }
                if (Match(json, index, "null"))
                {
                    index += 4;
                    value = null;
                    error = null;
                    return true;
                }
            }
            string number;
            if (!TryReadNumber(json, ref index, out number))
            {
                error = "Structured output JSON could not be read.";
                return false;
            }
            value = number;
            error = null;
            return true;
        }

        private static bool TryReadArray(string json, ref int index, out List<object> items, out string error, int depth)
        {
            items = new List<object>();
            index++;
            Skip(json, ref index);
            if (index < json.Length && json[index] == ']')
            {
                index++;
                error = null;
                return true;
            }
            while (index < json.Length)
            {
                object item;
                if (!TryReadValue(json, ref index, out item, out error, depth)) return false;
                items.Add(item);
                Skip(json, ref index);
                if (index < json.Length && json[index] == ',')
                {
                    index++;
                    Skip(json, ref index);
                    continue;
                }
                if (index < json.Length && json[index] == ']')
                {
                    index++;
                    error = null;
                    return true;
                }
                error = "Structured output JSON could not be read.";
                return false;
            }
            error = "Structured output JSON could not be read.";
            return false;
        }

        private static bool TryReadString(string json, ref int index, out string text, out string error)
        {
            text = null;
            Skip(json, ref index);
            if (index >= json.Length || json[index] != '"')
            {
                error = "Structured output JSON could not be read.";
                return false;
            }
            index++;
            var builder = new StringBuilder();
            while (index < json.Length)
            {
                char current = json[index++];
                if (current == '"')
                {
                    text = builder.ToString();
                    error = null;
                    return true;
                }
                if (current != '\\')
                {
                    builder.Append(current);
                    continue;
                }
                if (index >= json.Length)
                {
                    error = "Structured output JSON could not be read.";
                    return false;
                }
                char escaped = json[index++];
                if (escaped == '"' || escaped == '\\' || escaped == '/') builder.Append(escaped);
                else if (escaped == 'b') builder.Append('\b');
                else if (escaped == 'f') builder.Append('\f');
                else if (escaped == 'n') builder.Append('\n');
                else if (escaped == 'r') builder.Append('\r');
                else if (escaped == 't') builder.Append('\t');
                else if (escaped == 'u' && index + 4 <= json.Length)
                {
                    int code;
                    if (!int.TryParse(json.Substring(index, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                    {
                        error = "Structured output JSON could not be read.";
                        return false;
                    }
                    builder.Append((char)code);
                    index += 4;
                }
                else
                {
                    error = "Structured output JSON could not be read.";
                    return false;
                }
            }
            error = "Structured output JSON could not be read.";
            return false;
        }

        private static bool TryReadNumber(string json, ref int index, out string number)
        {
            int start = index;
            if (index < json.Length && json[index] == '-') index++;
            int digits = index;
            while (index < json.Length && char.IsDigit(json[index])) index++;
            if (index == digits)
            {
                number = null;
                return false;
            }
            if (index < json.Length && json[index] == '.')
            {
                index++;
                if (index >= json.Length || !char.IsDigit(json[index]))
                {
                    number = null;
                    return false;
                }
                while (index < json.Length && char.IsDigit(json[index])) index++;
            }
            if (index < json.Length && (json[index] == 'e' || json[index] == 'E'))
            {
                index++;
                if (index < json.Length && (json[index] == '+' || json[index] == '-')) index++;
                if (index >= json.Length || !char.IsDigit(json[index]))
                {
                    number = null;
                    return false;
                }
                while (index < json.Length && char.IsDigit(json[index])) index++;
            }
            number = json.Substring(start, index - start);
            return true;
        }

        private static bool TryBind<T>(Dictionary<string, object> properties, out T value, out string error)
            where T : class, new()
        {
            value = new T();
            PropertyInfo[] propertiesInfo = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < propertiesInfo.Length; i++)
            {
                PropertyInfo property = propertiesInfo[i];
                if (!property.CanWrite) continue;
                object raw;
                if (!TryGetProperty(properties, property.Name, out raw)) continue;
                object converted;
                if (!TryConvert(raw, property.PropertyType, out converted, out error))
                {
                    value = null;
                    return false;
                }
                property.SetValue(value, converted);
            }
            error = null;
            return true;
        }

        private static bool TryGetProperty(Dictionary<string, object> properties, string propertyName, out object raw)
        {
            if (properties.TryGetValue(propertyName, out raw)) return true;
            if (properties.TryGetValue(ToSnakeCase(propertyName), out raw)) return true;
            return properties.TryGetValue(propertyName.ToLowerInvariant(), out raw);
        }

        private static bool TryConvert(object raw, Type type, out object converted, out string error)
        {
            converted = null;
            if (raw == null)
            {
                if (type.IsValueType && Nullable.GetUnderlyingType(type) == null)
                {
                    error = "Structured output property '" + type.Name + "' cannot be null.";
                    return false;
                }
                error = null;
                return true;
            }
            if (type == typeof(string))
            {
                converted = raw as string ?? Convert.ToString(raw, CultureInfo.InvariantCulture);
                error = null;
                return true;
            }
            if (type == typeof(bool) && raw is bool)
            {
                converted = raw;
                error = null;
                return true;
            }
            if (type == typeof(int) || type == typeof(long) || type == typeof(double))
            {
                string text = raw as string ?? Convert.ToString(raw, CultureInfo.InvariantCulture);
                if (type == typeof(int))
                {
                    int number;
                    if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
                    {
                        error = "Structured output property was not an integer.";
                        return false;
                    }
                    converted = number;
                    error = null;
                    return true;
                }
                if (type == typeof(long))
                {
                    long number;
                    if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
                    {
                        error = "Structured output property was not an integer.";
                        return false;
                    }
                    converted = number;
                    error = null;
                    return true;
                }
                double real;
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out real))
                {
                    error = "Structured output property was not a number.";
                    return false;
                }
                converted = real;
                error = null;
                return true;
            }
            if (type == typeof(List<string>) || type == typeof(IList<string>) || type == typeof(string[]))
            {
                List<string> items;
                if (!TryConvertStringList(raw, out items, out error)) return false;
                converted = type == typeof(string[]) ? (object)items.ToArray() : items;
                return true;
            }
            error = "Structured output property type '" + type.Name + "' is not supported.";
            return false;
        }

        private static bool TryConvertStringList(object raw, out List<string> items, out string error)
        {
            items = new List<string>();
            List<object> values = raw as List<object>;
            if (values == null)
            {
                error = "Structured output property was not a string array.";
                return false;
            }
            for (int i = 0; i < values.Count; i++)
            {
                string text = values[i] as string;
                if (text == null)
                {
                    error = "Structured output property was not a string array.";
                    return false;
                }
                items.Add(text);
            }
            error = null;
            return true;
        }

        private static string ToSnakeCase(string name)
        {
            var builder = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                char current = name[i];
                if (char.IsUpper(current))
                {
                    if (i > 0) builder.Append('_');
                    builder.Append(char.ToLowerInvariant(current));
                }
                else builder.Append(current);
            }
            return builder.ToString();
        }

        private static void Skip(string json, ref int index)
        {
            while (index < json.Length && char.IsWhiteSpace(json[index])) index++;
        }

        private static bool Match(string json, int index, string token)
        {
            return index + token.Length <= json.Length &&
                string.CompareOrdinal(json, index, token, 0, token.Length) == 0;
        }

        private static bool SkipBalanced(string json, ref int index, char open, char close)
        {
            if (index >= json.Length || json[index] != open) return false;
            int depth = 0;
            bool inString = false;
            while (index < json.Length)
            {
                char current = json[index++];
                if (inString)
                {
                    if (current == '\\' && index < json.Length) index++;
                    else if (current == '"') inString = false;
                    continue;
                }
                if (current == '"') inString = true;
                else if (current == open) depth++;
                else if (current == close)
                {
                    depth--;
                    if (depth == 0) return true;
                }
            }
            return false;
        }

        private static bool ContainsProperty(string json, string property)
        {
            int depth = 0;
            bool inString = false;
            bool escaped = false;
            for (int index = 0; index < json.Length; index++)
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
                    if (depth == 1)
                    {
                        int start = index++;
                        while (index < json.Length)
                        {
                            current = json[index++];
                            if (current == '\\') index++;
                            else if (current == '"') break;
                        }
                        int colon = index;
                        while (colon < json.Length && char.IsWhiteSpace(json[colon])) colon++;
                        if (colon < json.Length && json[colon] == ':' &&
                            string.Equals(json.Substring(start + 1, index - start - 2), property, StringComparison.Ordinal))
                            return true;
                    }
                    continue;
                }
                if (current == '{' || current == '[') depth++;
                else if (current == '}' || current == ']') depth--;
            }
            return false;
        }
    }
}
