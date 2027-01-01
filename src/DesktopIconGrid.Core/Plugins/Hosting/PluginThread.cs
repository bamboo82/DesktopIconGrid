using System.Collections.Concurrent;

namespace DesktopIconGrid.Core.Plugins.Hosting;

/// <summary>The one thread a plugin is called on. What its calls await goes on here too.</summary>
internal sealed class PluginThread : SynchronizationContext
{
    private readonly BlockingCollection<Action> _work = [];
    private readonly Action<Exception> _failed;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _hasEnded = new();

    /// <param name="failed">Gets what a call threw; the next one is made all the same.</param>
    public PluginThread(Action<Exception> failed)
    {
        _failed = failed;
        _thread = new Thread(Run) { IsBackground = true, Name = "Plugin" };
        _thread.Start();
    }

    public void Do(Action work)
    {
        try
        {
            _work.Add(work);
        }
        catch (InvalidOperationException)
        {
            // Finished: nothing is called any more.
        }
    }

    /// <summary>Takes no more work and waits for what is there; false when that takes longer.</summary>
    public bool Finish(TimeSpan wait)
    {
        _work.CompleteAdding();
        return _thread.Join(wait);
    }

    public override void Post(SendOrPostCallback d, object? state) => Do(() => d(state));

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (Thread.CurrentThread == _thread)
        {
            d(state);
            return;
        }

        var done = new ManualResetEventSlim(); // not disposed: the work may come to it after this stopped waiting
        Do(() =>
        {
            try
            {
                d(state);
            }
            finally
            {
                done.Set();
            }
        });
        WaitHandle.WaitAny([done.WaitHandle, _hasEnded.WaitHandle]); // finished, nothing of it will be done any more
    }

    public override SynchronizationContext CreateCopy() => this;

    private void Run()
    {
        SetSynchronizationContext(this);
        foreach (var work in _work.GetConsumingEnumerable())
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                _failed(ex);
            }
        }

        _hasEnded.Set();
    }
}
