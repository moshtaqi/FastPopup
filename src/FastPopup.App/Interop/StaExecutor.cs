using System.Collections.Concurrent;

namespace FastPopup.App.Interop;

/// <summary>
/// A long-lived single-threaded apartment worker.
///
/// Clipboard and UI Automation calls both require an STA thread, and capture involves waiting for
/// another process to respond. Doing that on the WPF dispatcher would freeze the overlay for the
/// length of every capture, so all of it runs here instead and the result comes back as a task.
/// </summary>
internal sealed class StaExecutor : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;

    public StaExecutor(string name)
    {
        _thread = new Thread(Pump)
        {
            Name = name,
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
        };

        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    private void Pump()
    {
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            try
            {
                work();
            }
            catch
            {
                // Each queued item reports its own failure through its TaskCompletionSource.
                // Nothing may escape here, or the worker thread would die silently.
            }
        }
    }

    public Task<T> RunAsync<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (_queue.IsAddingCompleted)
        {
            completion.SetException(new ObjectDisposedException(nameof(StaExecutor)));
            return completion.Task;
        }

        _queue.Add(() =>
        {
            try
            {
                completion.SetResult(work());
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });

        return completion.Task;
    }

    public Task RunAsync(Action work) => RunAsync(() =>
    {
        work();
        return true;
    });

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(2));
        _queue.Dispose();
    }
}
