#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Cuvara.Hosting
{
    internal static class TaskCancellation
    {
        internal static async Task<T> AwaitAsync<T>(Task<T> task, CancellationToken ct)
        {
            await AwaitAsync((Task)task, ct).ConfigureAwait(false);
            return await task.ConfigureAwait(false);
        }

        internal static async Task AwaitAsync(Task task, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!task.IsCompleted && ct.CanBeCanceled)
            {
                var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (ct.Register(state => ((TaskCompletionSource<bool>)state!).TrySetResult(true), signal))
                {
                    if (await Task.WhenAny(task, signal.Task).ConfigureAwait(false) != task)
                    {
                        // Observe a later failure from a delegate that ignored its cancellation token.
                        _ = task.ContinueWith(completed => { _ = completed.Exception; },
                            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted |
                            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                        ct.ThrowIfCancellationRequested();
                    }
                }
            }
            ct.ThrowIfCancellationRequested();
            await task.ConfigureAwait(false);
        }
    }
}
