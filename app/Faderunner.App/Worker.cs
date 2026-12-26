using System.Collections.Concurrent;

namespace Faderunner.App;

/// <summary>
/// One multithreaded-apartment thread that runs everything: the Windows audio calls,
/// the engine and the device link. Windows requires audio session notifications to be
/// set up from such a thread, and its callbacks must never block, so callbacks only
/// queue work here.
/// </summary>
internal sealed class Worker : IDisposable
{
    private readonly BlockingCollection<Action> queue = new();
    private readonly Thread thread;
    private readonly Action<string> log;

    public Worker(Action<string> log)
    {
        this.log = log;
        thread = new Thread(Run) { IsBackground = true, Name = "mixer" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    public void Post(Action action)
    {
        try
        {
            queue.Add(action);
        }
        catch (InvalidOperationException)
        {
            // Shutting down; the work is dropped.
        }
    }

    /// <summary>Runs an action on the worker and waits for it. Never call from the worker itself.</summary>
    public void Invoke(Action action)
    {
        using var done = new ManualResetEventSlim();
        Post(() =>
        {
            try
            {
                action();
            }
            finally
            {
                done.Set();
            }
        });
        done.Wait(TimeSpan.FromSeconds(5));
    }

    private void Run()
    {
        foreach (Action action in queue.GetConsumingEnumerable())
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                log("Worker error: " + ex);
            }
        }
    }

    public void Dispose()
    {
        queue.CompleteAdding();
        thread.Join(TimeSpan.FromSeconds(2));
    }
}
