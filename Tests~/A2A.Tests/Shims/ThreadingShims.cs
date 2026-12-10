using System.Threading;
using System.Threading.Tasks;

namespace LiveLink
{
    // A2A.Tests links selected Unity sources without Unity DLLs. This test double
    // covers only the in-process thread path, not a Unity/Quest/Player runtime.
    internal static class MainThreadDispatcher
    {
        internal static bool IsMainThread => true;

        internal static Task<T> ExecuteAsync<T>(
            System.Func<CancellationToken, Task<T>> operation,
            CancellationToken cancellationToken)
        {
            return operation(cancellationToken);
        }
    }
}
