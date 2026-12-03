using System.Collections.Concurrent;

namespace Nexer.Terminal.Tests;

/// <summary>
/// Runs an async test body on the calling thread with a single-threaded <see cref="SynchronizationContext"/>, so every
/// <c>await</c> resumes on the thread that owns the <see cref="Nexer.Ui.Application"/> (as it does under
/// <c>Application.RunAsync</c>). Without it, <c>UiDriver.Pump()</c> after an <c>await</c> would run on a pool thread.
/// </summary>
internal static class UiThread
{
    public static void Run(Func<Task> body)
    {
        var previous = SynchronizationContext.Current;
        using var context = new QueueContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var task = body();
            task.ContinueWith(_ => context.Complete(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            context.Drain();
            task.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private sealed class QueueContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = [];

        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                queue.Add((d, state));
            }
            catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
            {
                // Late continuation after the test finished; nothing is waiting for it.
            }
        }

        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

        public void Drain()
        {
            foreach (var (callback, state) in queue.GetConsumingEnumerable()) callback(state);
        }

        public void Complete() => queue.CompleteAdding();

        public void Dispose() => queue.Dispose();
    }
}
