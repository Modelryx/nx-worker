
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Modelryx.NX.Adapter;

/// <summary>
/// Synchronization context that pumps asynchronous continuations
/// on the adapter's original NX thread.
/// NXOpen operations must execute on this thread.
/// </summary>
internal sealed class NxMainThreadContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)>
        _callbacks = new();

    private readonly object _queueLock = new();

    private readonly int _threadId =
        Environment.CurrentManagedThreadId;

    private bool _completed;
    private bool _disposed;

    public override void Post(SendOrPostCallback callback, object? state)
    {
        ArgumentNullException.ThrowIfNull(callback);

        lock (_queueLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_completed)
                throw new InvalidOperationException(
                    "The NX main-thread callback queue has completed.");

            _callbacks.Add((callback, state));
        }
    }

    public override void Send(SendOrPostCallback callback, object? state)
    {
        ArgumentNullException.ThrowIfNull(callback);

        if (Environment.CurrentManagedThreadId == _threadId)
        {
            callback(state);
            return;
        }

        using var completed = new ManualResetEventSlim();
        ExceptionDispatchInfo? error = null;

        Post(_ =>
        {
            try
            {
                callback(state);
            }
            catch (Exception exception)
            {
                error = ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
                completed.Set();
            }
        }, null);

        completed.Wait();
        error?.Throw();
    }

    public override SynchronizationContext CreateCopy() => this;

    /// <summary>
    /// Executes an asynchronous operation while pumping its
    /// continuations on the calling thread.
    /// </summary>
    public static T Run<T>(Func<Task<T>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        if (Current is NxMainThreadContext)
            throw new InvalidOperationException(
                "Nested NX main-thread execution is not supported.");

        var previous = Current;
        var context = new NxMainThreadContext();

        try
        {
            SetSynchronizationContext(context);

            var task = operation()
                ?? throw new InvalidOperationException(
                    "The operation returned a null task.");

            _ = task.ContinueWith(
                static (_, state) =>
                    ((NxMainThreadContext)state!).CompleteQueue(),
                context,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            ExceptionDispatchInfo? callbackError = null;

            foreach (var (callback, state) in
                     context._callbacks.GetConsumingEnumerable())
            {
                try
                {
                    callback(state);
                }
                catch (Exception exception)
                {
                    callbackError ??=
                        ExceptionDispatchInfo.Capture(exception);
                }
            }

            // Preserve the original operation exception and stack trace.
            var result = task.GetAwaiter().GetResult();

            // Propagate unexpected callback failures after draining the queue.
            callbackError?.Throw();

            return result;
        }
        finally
        {
            SetSynchronizationContext(previous);
            context.Dispose();
        }
    }

    private void CompleteQueue()
    {
        lock (_queueLock)
        {
            if (_completed || _disposed)
                return;

            _completed = true;
            _callbacks.CompleteAdding();
        }
    }

    public void Dispose()
    {
        lock (_queueLock)
        {
            if (_disposed)
                return;

            _disposed = true;

            if (!_completed)
            {
                _completed = true;
                _callbacks.CompleteAdding();
            }

            _callbacks.Dispose();
        }
    }
}
