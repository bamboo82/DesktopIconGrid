using System.IO;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Windows.Threading;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Services;

/// <summary>
/// Each PC's card in the sync place (0.18.0 plan 42 WP1): this PC's name and network addresses for its other PCs to see,
/// and theirs for this one. Nothing listens and nothing is fetched from the web: the addresses are shown, not used.
/// This PC's card is written at start once sync is set up, when the place or this PC's name changes, and 5 s after the
/// last change of the network's addresses, and only when the name or the addresses differ from the card there (no
/// heartbeat). The others' cards are read once a minute and, on a sync folder, 2 s after the folder says one changed.
/// Through Google Drive a failed look waits 1, 2, 5, then 15 minutes, as the inbox's does.
/// </summary>
public sealed class NeighborService : IDisposable
{
    /// <summary>How long after the last address change this PC's card is looked at again: a network coming up changes several.</summary>
    internal static TimeSpan AddressQuiet { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long the folder's change notices are gathered before one look: a card written in parts is one change.</summary>
    internal static TimeSpan FolderQuiet { get; set; } = TimeSpan.FromSeconds(2);

    private readonly SyncService _sync;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _minute;
    private readonly DispatcherTimer _addressesSettle;
    private readonly DispatcherTimer _folderSettle;
    private readonly InboxBackOff _backOff = new();
    private readonly NeighborBook _book = new();
    private readonly NeighborSharing _sharing = new();
    private FileSystemWatcher? _watcher;
    private string? _watched;
    private DriveNeighbors? _drive;
    private string? _driveFor;
    private readonly List<string> _forgetAfterLook = [];
    private IReadOnlyList<NeighborCard> _cards = [];
    private bool _busy;
    private bool _lookAgain;
    private bool _started;
    private bool _disposed;

    public NeighborService(SyncService sync, Dispatcher dispatcher)
    {
        _sync = sync;
        _dispatcher = dispatcher;
        _minute = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => Look(), dispatcher);
        _minute.Stop();
        _addressesSettle = new DispatcherTimer(AddressQuiet, DispatcherPriority.Background, (timer, _) => Settled((DispatcherTimer)timer!), dispatcher);
        _addressesSettle.Stop();
        _folderSettle = new DispatcherTimer(FolderQuiet, DispatcherPriority.Background, (timer, _) => Settled((DispatcherTimer)timer!), dispatcher);
        _folderSettle.Stop();
    }

    /// <summary>The other PCs' cards changed (one came, went, or says something new); raised on the dispatcher's thread.</summary>
    public event EventHandler? CardsChanged;

    /// <summary>The other PCs' cards as last read, by name; none while no sync place is set up.</summary>
    /// <remarks>A copy taken on the dispatcher's thread after each look: the book itself is filled on a worker.</remarks>
    public IReadOnlyList<NeighborCard> Cards => _cards;

    /// <summary>The card of the PC <paramref name="id"/>, when it is among <see cref="Cards"/>.</summary>
    public NeighborCard? Find(string? id) =>
        id is null ? null : _cards.FirstOrDefault(card => string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a sync folder or a Google Drive sign-in is set up, so that there is a place for the cards.</summary>
    public bool HasPlace => Place() is not null;

    /// <summary>This PC's card as it would be written now: its id, its name and its addresses at this moment.</summary>
    public NeighborCard ThisPc() =>
        NeighborCards.Make(_sync.Settings.DeviceId, _sync.Settings.DeviceName, NeighborAddresses.OfThisPc(), DateTimeOffset.UtcNow, Version);

    /// <summary>The owner's switch: this PC's card is in the sync place. This PC's setting, in <c>sync.json</c>.</summary>
    public bool ShareSetting
    {
        get => _sync.Settings.ShareNeighbors;
        set
        {
            if (_sync.Settings.ShareNeighbors != value)
            {
                _sync.Settings.ShareNeighbors = value;
                _sync.SaveSettings();
                AppLog.Default.Info("Neighbors", value ? "This PC shows itself to the other PCs again" : "This PC no longer shows itself to the other PCs: its card is taken away");
                Nudge();
            }
        }
    }

    /// <summary>
    /// Something this service depends on may have changed (the sync place, this PC's name, the switch), or the user asked
    /// to look again: a look now, and one that waits after Drive's failures is due again.
    /// </summary>
    public void Nudge()
    {
        if (!_started || _disposed)
        {
            return;
        }

        _backOff.Reset();
        _dispatcher.InvokeAsync(Look, DispatcherPriority.Background);
    }

    /// <summary>One PC dropped from what this PC shows at once, until its card is read again.</summary>
    public void Forget(string id)
    {
        var left = _cards.Where(card => !string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase)).ToList();
        if (_busy)
        {
            _forgetAfterLook.Add(id); // the book is being filled on a worker: dropped there when the look ends
        }
        else
        {
            _book.Forget(id);
        }

        if (left.Count != _cards.Count)
        {
            _cards = left;
            CardsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        NetworkChange.NetworkAddressChanged += OnAddressChanged;
        _minute.Start();
        Look();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        _minute.Stop();
        _addressesSettle.Stop();
        _folderSettle.Stop();
        Watch(null);
    }

    private static string? Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3);

    /// <summary>On a thread of the network's: the look waits until the addresses have been quiet a while.</summary>
    private void OnAddressChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(() => Restart(_addressesSettle), DispatcherPriority.Background);

    private void OnFolderChanged(object sender, FileSystemEventArgs e) => _dispatcher.InvokeAsync(() => Restart(_folderSettle), DispatcherPriority.Background);

    private void OnFolderError(object sender, ErrorEventArgs e) => _dispatcher.InvokeAsync(() => Restart(_folderSettle), DispatcherPriority.Background);

    private void Restart(DispatcherTimer timer)
    {
        if (_disposed)
        {
            return;
        }

        timer.Stop();
        timer.Start();
    }

    private void Settled(DispatcherTimer timer)
    {
        timer.Stop();
        if (timer == _addressesSettle)
        {
            _backOff.Reset(); // a network that came back: Drive is tried at once
        }

        Look();
    }

    /// <summary>The sync folder's, or Drive's while signed in and not on a folder (kept while the account stays); else none.</summary>
    internal INeighborPlace? Place()
    {
        var settings = _sync.Settings;
        if (!FolderInbox.IsDeviceId(settings.DeviceId))
        {
            return null;
        }

        if (_sync.UsesFolder && settings.SyncFolder is { } folder)
        {
            return new FolderNeighbors(folder);
        }

        if (!_sync.UsesFolder && _sync.IsGoogleConnected && _sync.Files is { } files)
        {
            if (_drive is null || !string.Equals(_driveFor, settings.AccountEmail, StringComparison.OrdinalIgnoreCase))
            {
                _drive = new DriveNeighbors(files, settings.AccountEmail);
                _driveFor = settings.AccountEmail;
            }

            return _drive;
        }

        return null;
    }

    /// <summary>The look: this PC's card written or taken away, then the others' read. Never more than one at a time.</summary>
    private async void Look()
    {
        if (_disposed)
        {
            return;
        }

        if (_busy)
        {
            _lookAgain = true; // a change while a look runs: looked at again when it ends
            return;
        }

        var place = Place();
        Watch((place as FolderNeighbors)?.Folder);
        if (place is null)
        {
            _book.Clear();
            if (_cards.Count > 0)
            {
                _cards = [];
                CardsChanged?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        if (place is DriveNeighbors && !_backOff.IsDue(DateTime.UtcNow))
        {
            return;
        }

        _busy = true;
        var started = DateTime.UtcNow;
        var ownId = _sync.Settings.DeviceId;
        var share = _sync.Settings.ShareNeighbors;
        var wanted = share ? ThisPc() : null;
        try
        {
            var changed = await Task.Run(async () =>
            {
                if (wanted is not null)
                {
                    if (await _sharing.ShareAsync(place, wanted, CancellationToken.None).ConfigureAwait(false))
                    {
                        AppLog.Default.Info("Neighbors", $"This PC's card says \"{wanted.Name}\" with {wanted.Addresses.Count} address(es)");
                    }
                }
                else if (await _sharing.WithdrawAsync(place, ownId, CancellationToken.None).ConfigureAwait(false))
                {
                    AppLog.Default.Info("Neighbors", "This PC's card is taken away");
                }

                return await _book.RefreshAsync(place, ownId, CancellationToken.None).ConfigureAwait(false);
            });
            _backOff.Reset();
            foreach (var id in _forgetAfterLook)
            {
                changed |= _book.Forget(id);
            }

            _forgetAfterLook.Clear();
            if (changed && !_disposed)
            {
                _cards = _book.Cards;
                CardsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // async void: nothing may escape to the dispatcher. Tried again at the next look.
            if (place is DriveNeighbors)
            {
                if (_backOff.Failed(started))
                {
                    AppLog.Default.Warning("Neighbors", $"The cards on Google Drive could not be looked at: {ex.Message}");
                }
            }
            else
            {
                AppLog.Default.Warning("Neighbors", $"The cards in the sync folder could not be looked at: {ex.Message}");
            }
        }
        finally
        {
            _busy = false;
            if (_lookAgain && !_disposed)
            {
                _lookAgain = false;
                Look();
            }
        }
    }

    /// <summary>
    /// Watches the sync folder's <c>neighbors</c> folder for cards that come, change or go; the minute's look stays as the
    /// safety net (a share does not always report). A folder that is not there yet is watched once a card made it.
    /// </summary>
    /// <param name="folder">The cards' folder itself (<see cref="FolderNeighbors.Folder"/>), or none.</param>
    private void Watch(string? folder)
    {
        if (string.Equals(folder, _watched, StringComparison.OrdinalIgnoreCase) && (_watcher is not null || folder is null))
        {
            return;
        }

        if (_watcher is { } old)
        {
            old.EnableRaisingEvents = false;
            old.Dispose();
            _watcher = null;
        }

        _watched = folder;
        if (folder is null || _disposed)
        {
            return;
        }

        try
        {
            if (!Directory.Exists(folder))
            {
                return; // looked for again at the next look
            }

            var watcher = new FileSystemWatcher(folder, "*.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
            };
            watcher.Created += OnFolderChanged;
            watcher.Changed += OnFolderChanged;
            watcher.Deleted += OnFolderChanged;
            watcher.Renamed += OnFolderChanged;
            watcher.Error += OnFolderError;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            AppLog.Default.Info("Neighbors", $"The sync folder's cards are looked at once a minute only: {ex.Message}");
        }
    }
}
