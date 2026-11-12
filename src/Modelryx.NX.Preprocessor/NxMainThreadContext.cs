using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Modelryx.NX.Preprocessor;

// NXOpen calls must remain on the process's initial thread, including after async file I/O.
internal sealed class NxMainThreadContext : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _callbacks = new();
    private readonly int _threadId = Environment.CurrentManagedThreadId;

    public override void Post(SendOrPostCallback callback, object? state) => _callbacks.Add((callback, state));
    public override SynchronizationContext CreateCopy() => this;

    public override void Send(SendOrPostCallback callback, object? state)
    {
        if (Environment.CurrentManagedThreadId == _threadId) { callback(state); return; }
        using var completed = new ManualResetEventSlim();
        ExceptionDispatchInfo? error = null;
        Post(_ =>
        {
            try { callback(state); }
            catch (Exception exception) { error = ExceptionDispatchInfo.Capture(exception); }
            finally { completed.Set(); }
        }, null);
        completed.Wait();
        error?.Throw();
    }

    public static T Run<T>(Func<Task<T>> operation)
    {
        var previous = Current;
        var context = new NxMainThreadContext();
        SetSynchronizationContext(context);
        try
        {
            var task = operation();
            _ = task.ContinueWith(_ => context._callbacks.CompleteAdding(),
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            foreach (var (callback, state) in context._callbacks.GetConsumingEnumerable()) callback(state);
            return task.GetAwaiter().GetResult();
        }
        finally
        {
            SetSynchronizationContext(previous);
            context._callbacks.Dispose();
        }
    }
}

