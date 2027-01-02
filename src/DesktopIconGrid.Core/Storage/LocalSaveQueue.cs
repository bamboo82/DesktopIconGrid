using DesktopIconGrid.Core.Diagnostics;

namespace DesktopIconGrid.Core.Storage;

/// <summary>
/// Writes this PC's settings on another thread, one after another: whoever changes them waits for nothing, a slow write never lands after
/// a later one, and of several that wait only the newest is written, as each is the whole of them (review 93 X9).
/// </summary>
/// <param name="save">Writes them; false when they are not kept.</param>
/// <param name="failed">Called on the writing thread for each that was not kept.</param>
public sealed class LocalSaveQueue(Func<LocalSettings, bool> save, Action failed)
{
    private readonly Lock _gate = new();
    private LocalSettings? _next;
    private bool _isWriting;
    private Task _work = Task.CompletedTask;

    /// <summary>The last write was not kept.</summary>
    public bool HasFailed { get; private set; }

    /// <param name="settings">Not changed by anybody any more.</param>
    public void Add(LocalSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            _next = settings;
            if (!_isWriting)
            {
                _isWriting = true;
                _work = Task.Run(Write);
            }
        }
    }

    /// <summary>Waits until all is written, at the end of the program; false when it took longer.</summary>
    public bool Finish(TimeSpan atMost)
    {
        Task work;
        lock (_gate)
        {
            work = _work;
        }

        return work.Wait(atMost);
    }

    private void Write()
    {
        while (true)
        {
            LocalSettings settings;
            lock (_gate)
            {
                if (_next is not { } next)
                {
                    _isWriting = false;
                    return;
                }

                (settings, _next) = (next, null);
            }

            var isKept = false;
            try
            {
                isKept = save(settings);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppLog.Default.Error("Settings", "This PC's settings could not be saved", ex);
            }

            HasFailed = !isKept;
            if (!isKept)
            {
                failed();
            }
        }
    }
}
