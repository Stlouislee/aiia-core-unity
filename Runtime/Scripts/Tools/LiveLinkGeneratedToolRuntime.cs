using System;
using Newtonsoft.Json.Linq;
using UnityEngine.Scripting;

namespace LiveLink.Tools
{
    /// <summary>
    /// Shared JSON argument binding for generated direct invocation stubs.
    /// </summary>
    /// <remarks>
    /// The generated code supplies every concrete generic instantiation used by a tool. No
    /// MethodInfo invocation or late-bound delegate construction is performed on this path.
    /// </remarks>
    [Preserve]
    public static class LiveLinkGeneratedToolRuntime
    {
        [Preserve]
        public static T BindArgument<T>(
            JObject arguments,
            string parameterName,
            bool required,
            bool hasDefaultValue,
            T defaultValue)
        {
            JObject safeArguments = arguments ?? new JObject();
            JToken token;
            if (!safeArguments.TryGetValue(parameterName, StringComparison.OrdinalIgnoreCase, out token))
            {
                if (hasDefaultValue || !required)
                {
                    return defaultValue;
                }

                throw new ArgumentException("Missing required argument: " + parameterName);
            }

            return ConvertToken<T>(token, parameterName);
        }

        private static T ConvertToken<T>(JToken token, string parameterName)
        {
            try
            {
                Type targetType = typeof(T);
                Type nonNullableTarget = Nullable.GetUnderlyingType(targetType) ?? targetType;

                if (nonNullableTarget.IsEnum)
                {
                    if (token.Type == JTokenType.String)
                    {
                        return (T)Enum.Parse(nonNullableTarget, token.ToString(), true);
                    }

                    object enumNumeric = token.ToObject(Enum.GetUnderlyingType(nonNullableTarget));
                    return (T)Enum.ToObject(nonNullableTarget, enumNumeric);
                }

                if (token == null || token.Type == JTokenType.Null)
                {
                    object defaultValue = default(T);
                    if (defaultValue == null)
                    {
                        return default(T);
                    }

                    throw new ArgumentException("null is not valid for non-nullable type " + targetType.FullName + ".");
                }

                return (T)token.ToObject(nonNullableTarget);
            }
            catch (Exception ex)
            {
                throw new ArgumentException("Invalid argument '" + parameterName + "': " + ex.Message, ex);
            }
        }
    }
}
