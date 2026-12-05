using System.IO;
using DesktopIconGrid.Core.Diagnostics;

namespace DesktopIconGrid.Services;

/// <summary>
/// One folder watched for <c>*.json</c> files that come, change or go, under review 56's rules (as NeighborService's own
/// watcher): <see cref="Watch"/> is called off the dispatcher's thread, since on a share that does not answer asking
/// whether the folder is there and making the watcher can take many seconds; a folder not there yet is watched at a later
/// call; a watcher that fails is let go, so the next call makes a new one. <paramref name="changed"/> is called on the
/// watcher's thread.
/// </summary>
internal sealed class FolderWatch(string category, Action changed) : IDisposable
{
    private readonly object _lock = new();
    private FileSystemWatcher? _watcher;
    private string? _watched;
    private bool _disposed;

    /// <summary>Whether the folder exists; tests count where it is asked from.</summary>
    public Func<string, bool> FolderExists { get; set; } = Directory.Exists;

    /// <summary>The watcher standing now, if any; for tests.</summary>
    public FileSystemWatcher? Current
    {
        get
        {
            lock (_lock)
            {
                return _watcher;
            }
        }
    }

    public bool IsWatching
    {
        get
        {
            lock (_lock)
            {
                return _watched is not null;
            }
        }
    }

    /// <summary>Watches <paramref name="folder"/>, or nothing.</summary>
    public void Watch(string? folder)
    {
        FileSystemWatcher? old;
        lock (_lock)
        {
            if (string.Equals(folder, _watched, StringComparison.OrdinalIgnoreCase) && (_watcher is not null || folder is null))
            {
                return;
            }

            old = _watcher;
            _watcher = null;
            _watched = folder;
        }

        if (old is not null)
        {
            Drop(old);
        }

        if (folder is null || _disposed)
        {
            return;
        }

        try
        {
            if (!FolderExists(folder))
            {
                return; // looked for again at the next call
            }

            var watcher = new FileSystemWatcher(folder, "*.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
            };
            watcher.Created += (_, _) => changed();
            watcher.Changed += (_, _) => changed();
            watcher.Renamed += (_, _) => changed();
            watcher.Error += OnError;
            watcher.EnableRaisingEvents = true;
            lock (_lock)
            {
                if (!_disposed && _watcher is null && string.Equals(_watched, folder, StringComparison.OrdinalIgnoreCase))
                {
                    _watcher = watcher;
                    return;
                }
            }

            Drop(watcher); // ended or moved meanwhile
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            AppLog.Default.Info(category, $"The folder is looked at on a timer only: {ex.Message}");
        }
    }

    /// <summary>The watcher failed (the folder went, a share dropped): let go, and a look comes soon (review 56 N2).</summary>
    internal void OnError(object? sender, ErrorEventArgs e)
    {
        FileSystemWatcher? failed = null;
        lock (_lock)
        {
            if (ReferenceEquals(_watcher, sender))
            {
                failed = _watcher;
                _watcher = null;
            }
        }

        if (failed is not null)
        {
            AppLog.Default.Info(category, $"The folder's watcher stopped ({e.GetException().Message}); a new one is made at the next look");
            Drop(failed);
        }

        changed();
    }

    public void Dispose()
    {
        _disposed = true;
        Watch(null);
    }

    private static void Drop(FileSystemWatcher watcher)
    {
        try
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // let go either way
        }
    }
}
