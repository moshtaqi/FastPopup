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

    /// <summary>
    /// Pauses while still answering other programs. Use this instead of <see cref="Thread.Sleep(int)"/>.
    ///
    /// Putting the user's clipboard back makes this thread the clipboard's owner, and Windows asks the
    /// owner's permission, synchronously, before anyone else may copy. A sleeping thread cannot answer,
    /// so the application being copied from froze for exactly as long as we waited for it, and every
    /// second lookup failed. <see cref="Thread.Join(TimeSpan)"/> keeps answering on an STA thread.
    /// </summary>
    public static void Wait(TimeSpan time) => Thread.CurrentThread.Join(time);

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
