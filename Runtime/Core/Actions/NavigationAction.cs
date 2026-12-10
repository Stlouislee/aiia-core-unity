using System;
using System.Threading;
using System.Threading.Tasks;

namespace AIIA.Core.Actions
{
    /// <summary>
    /// A long-running navigate action. The default timeout is 10 seconds.
    /// Progress can be queried while it runs. Cancel and timeout leave a queryable handle.
    /// </summary>
    public static class NavigationAction
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

        public static ActionHandle Start(
            ActionRuntime runtime,
            string instanceId,
            Func<ActionExecutionContext, Task> move,
            CancellationToken cancellationToken,
            TimeSpan? timeout = null)
        {
            if (runtime == null) throw new ArgumentNullException(nameof(runtime));
            return runtime.Start(
                "navigate",
                instanceId,
                "{}",
                async context =>
                {
                    context.Progress.Report(new ActionProgress { Value = 0.25f, Message = "moving" });
                    if (move != null)
                        await move(context).ConfigureAwait(false);
                    context.CancellationToken.ThrowIfCancellationRequested();
                    return "{\"arrived\":true}";
                },
                cancellationToken,
                timeout ?? DefaultTimeout);
        }
    }
}
