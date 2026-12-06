using System;
using System.Threading;
using System.Threading.Tasks;

namespace AIIA.Core.Execution
{
    /// <summary>Abstracts main-thread and portable .NET execution.</summary>
    public interface IExecutionScheduler
    {
        Task<T> ExecuteAsync<T>(Func<T> operation, CancellationToken cancellationToken);
        Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken);
    }

    /// <summary>A scheduler for hosts without a UI/main-thread affinity.</summary>
    public sealed class DirectExecutionScheduler : IExecutionScheduler
    {
        public Task<T> ExecuteAsync<T>(Func<T> operation, CancellationToken cancellationToken)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            cancellationToken.ThrowIfCancellationRequested();
            return Task.Run(operation, cancellationToken);
        }

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> operation,
            CancellationToken cancellationToken)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            cancellationToken.ThrowIfCancellationRequested();
            return Task.Run(() => operation(cancellationToken), cancellationToken);
        }
    }
}
