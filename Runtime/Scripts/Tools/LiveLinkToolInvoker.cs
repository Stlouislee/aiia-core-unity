using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace LiveLink.Tools
{
    public static class LiveLinkToolInvoker
    {
        /// <summary>
        /// Binds the supplied MCP arguments to the tool method and invokes it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Exceptions thrown by the tool body propagate to the caller unchanged: a synchronous
        /// tool's <see cref="TargetInvocationException"/> wrapper is unwrapped and the original
        /// exception is rethrown with its stack trace preserved, so the message that reaches the
        /// model describes the actual failure rather than "Exception has been thrown by the
        /// target of an invocation."
        /// </para>
        /// <para>
        /// When <see cref="LiveLinkToolDescriptor.RequiresMainThread"/> is set, the whole
        /// invocation is main-thread affine: the method is entered on the Unity main thread and
        /// the invoker's own continuations are resumed on the captured Unity synchronization
        /// context, so an <c>async</c> tool may keep touching the Unity API after an
        /// <c>await</c>. The one case the package cannot control is a tool that calls
        /// <c>ConfigureAwait(false)</c> inside its own body — that explicitly opts out of the
        /// context and lands the remainder of the tool on the thread pool.
        /// </para>
        /// </remarks>
        public static Task<object> InvokeAsync(LiveLinkToolDescriptor descriptor, JObject arguments)
        {
            return InvokeAsync(descriptor, arguments, CancellationToken.None);
        }

        public static async Task<object> InvokeAsync(
            LiveLinkToolDescriptor descriptor,
            JObject arguments,
            CancellationToken cancellationToken)
        {
            if (descriptor == null)
            {
                throw new ArgumentNullException(nameof(descriptor));
            }

            cancellationToken.ThrowIfCancellationRequested();
            bool requiresMainThread = descriptor.RequiresMainThread;
            object[] parameters = descriptor.DirectInvoker == null
                ? BindParameters(descriptor, arguments)
                : null;

            if (requiresMainThread && !MainThreadDispatcher.IsMainThread)
            {
                return await MainThreadDispatcher.ExecuteAsync(
                    ct => InvokeOnMainThreadAsync(descriptor, arguments, parameters, ct),
                    cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return await InvokeCoreAsync(
                descriptor,
                arguments,
                parameters,
                requiresMainThread,
                cancellationToken).ConfigureAwait(requiresMainThread);
        }

        private static object[] BindParameters(LiveLinkToolDescriptor descriptor, JObject arguments)
        {
            var bound = new object[descriptor.Parameters.Count];
            JObject safeArguments = arguments ?? new JObject();

            for (int i = 0; i < descriptor.Parameters.Count; i++)
            {
                LiveLinkToolParameterDescriptor parameter = descriptor.Parameters[i];
                JToken token;

                if (!safeArguments.TryGetValue(parameter.Name, StringComparison.OrdinalIgnoreCase, out token))
                {
                    if (parameter.HasDefaultValue)
                    {
                        bound[i] = parameter.DefaultValue;
                        continue;
                    }

                    if (parameter.Required)
                    {
                        throw new ArgumentException("Missing required argument: " + parameter.Name);
                    }

                    bound[i] = GetDefault(parameter.ParameterType);
                    continue;
                }

                bound[i] = ConvertToken(token, parameter.ParameterType, parameter.Name);
            }

            return bound;
        }

        private static object ConvertToken(JToken token, Type targetType, string parameterName)
        {
            try
            {
                Type nonNullableTarget = Nullable.GetUnderlyingType(targetType) ?? targetType;

                if (nonNullableTarget.IsEnum)
                {
                    if (token.Type == JTokenType.String)
                    {
                        return Enum.Parse(nonNullableTarget, token.ToString(), true);
                    }

                    object enumNumeric = token.ToObject(Enum.GetUnderlyingType(nonNullableTarget));
                    return Enum.ToObject(nonNullableTarget, enumNumeric);
                }

                if (token.Type == JTokenType.Null)
                {
                    return null;
                }

                return token.ToObject(nonNullableTarget);
            }
            catch (Exception ex)
            {
                throw new ArgumentException("Invalid argument '" + parameterName + "': " + ex.Message, ex);
            }
        }

        private static object GetDefault(Type type)
        {
            if (!type.IsValueType)
            {
                return null;
            }

            return Activator.CreateInstance(type);
        }

        private static async Task<object> InvokeOnMainThreadAsync(
            LiveLinkToolDescriptor descriptor,
            JObject arguments,
            object[] parameters,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The dispatcher runs this callback from Update(), so the Unity synchronization
            // context is current here. It must be preserved for the whole invocation, or an
            // async tool that declared RequiresMainThread resumes on the thread pool.
            return await InvokeCoreAsync(
                descriptor,
                arguments,
                parameters,
                true,
                cancellationToken).ConfigureAwait(true);
        }

        private static async Task<object> InvokeCoreAsync(
            LiveLinkToolDescriptor descriptor,
            JObject arguments,
            object[] parameters,
            bool continueOnCapturedContext,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (descriptor.DirectInvoker != null)
            {
                // Generated stubs perform their own typed JSON binding. Keep this await on the
                // current context for main-thread tools, and give the stub the original token so
                // it can observe cancellation before, during and after its asynchronous work.
                Task<object> directTask = descriptor.DirectInvoker(arguments, cancellationToken);
                if (directTask == null)
                {
                    throw new InvalidOperationException(
                        "The direct invoker for tool '" + descriptor.Name + "' returned a null Task.");
                }

                object directResult = await directTask.ConfigureAwait(continueOnCapturedContext);
                cancellationToken.ThrowIfCancellationRequested();
                return directResult;
            }

            MethodInfo method = descriptor.Method;
            if (method == null)
            {
                throw new InvalidOperationException(
                    "Tool '" + descriptor.Name + "' has neither a direct invoker nor a resolvable method.");
            }

            object returnValue;
            try
            {
                returnValue = method.Invoke(descriptor.TargetInstance, parameters);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                // Reflection wraps everything a synchronous tool throws in a TargetInvocationException
                // whose message is "Exception has been thrown by the target of an invocation." Rethrow
                // the original so the model and the log both see the real failure.
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw; // Unreachable; keeps the compiler happy about definite assignment.
            }

            if (returnValue == null)
            {
                return null;
            }

            if (returnValue is Task task)
            {
                await task.ConfigureAwait(continueOnCapturedContext);

                Type taskType = task.GetType();
                if (taskType.IsGenericType)
                {
                    PropertyInfo resultProperty = taskType.GetProperty("Result");
                    if (resultProperty != null)
                    {
                        return resultProperty.GetValue(task, null);
                    }
                }

                return null;
            }

            return returnValue;
        }
    }
}
