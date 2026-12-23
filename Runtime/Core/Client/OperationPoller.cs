#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Cuvara.Hosting
{
    public sealed class OperationPoller
    {
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;

        public OperationPoller(Func<TimeSpan, CancellationToken, Task>? delay = null)
        {
            _delay = delay ?? Task.Delay;
        }

        public async Task<TOperation> WaitForCompletionAsync<TOperation>(
            Func<CancellationToken, Task<TOperation>> getOperation, Func<TOperation, bool> isTerminal,
            TimeSpan pollInterval, TimeSpan timeout, CancellationToken ct = default)
        {
            if (getOperation == null) throw new ArgumentNullException(nameof(getOperation));
            if (isTerminal == null) throw new ArgumentNullException(nameof(isTerminal));
            if (pollInterval < TimeSpan.Zero || pollInterval.TotalMilliseconds > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(pollInterval));
            if (timeout == TimeSpan.Zero)
            {
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException("Operation polling timed out.");
            }
            HostingClientOptions.ValidateTimeout(timeout, nameof(timeout));
            ct.ThrowIfCancellationRequested();
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (timeout != Timeout.InfiniteTimeSpan) lifetime.CancelAfter(timeout);
            try
            {
                while (true)
                {
                    lifetime.Token.ThrowIfCancellationRequested();
                    TOperation operation = await TaskCancellation.AwaitAsync(
                        getOperation(lifetime.Token), lifetime.Token).ConfigureAwait(false);
                    bool terminal = isTerminal(operation);
                    lifetime.Token.ThrowIfCancellationRequested();
                    if (terminal) return operation;
                    await TaskCancellation.AwaitAsync(_delay(pollInterval, lifetime.Token), lifetime.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException("Operation polling was canceled.", ct);
                if (lifetime.IsCancellationRequested) throw new TimeoutException("Operation polling timed out.");
                throw new OperationCanceledException("Operation polling was canceled.");
            }
        }
    }
}
