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
public sealed class NeighborService : IDisposable, INeighbors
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
    private readonly object _watchLock = new();
    private FileSystemWatcher? _watcher;
    private string? _watched;
    private DriveNeighbors? _drive;
    private string? _driveFor;
    private readonly List<string> _forgetAfterLook = [];
    private readonly List<TaskCompletionSource> _waiting = [];
    private IReadOnlyList<NeighborCard> _cards = [];
    private bool _busy;
    private bool _hasRead;
    private bool _lookFailed;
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

    /// <summary>A PC came online or went offline over the direct connection (0.19.0); raised on the dispatcher's thread.</summary>
    public event EventHandler? OnlineChanged;

    /// <summary>The direct connection, once the app made it (0.19.0 plan 44 WP3).</summary>
    public DirectService? Direct { get; private set; }

    /// <summary>The PC <paramref name="id"/> is online over the direct connection.</summary>
    public bool IsOnline(string? id) => Direct?.IsOnline(id) ?? false;

    public bool DirectIsOn => Direct?.IsOn ?? false;

    /// <summary>The direct connection whose <em>Online</em> this service passes on.</summary>
    public void UseDirect(DirectService direct)
    {
        Direct = direct;
        direct.OnlineChanged += (_, _) => OnlineChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The other PCs' cards as last read, by name; none while no sync place is set up.</summary>
    /// <remarks>A copy taken on the dispatcher's thread after each look: the book itself is filled on a worker.</remarks>
    public IReadOnlyList<NeighborCard> Cards => _cards;

    /// <summary>The card of the PC <paramref name="id"/>, when it is among <see cref="Cards"/>.</summary>
    public NeighborCard? Find(string? id) =>
        id is null ? null : _cards.FirstOrDefault(card => string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a sync folder or a Google Drive sign-in is set up, so that there is a place for the cards.</summary>
    public bool HasPlace => Place() is not null;

    /// <summary>A look has ended since the start: until then no PC is said to be missing from Neighbors (WP3).</summary>
    public bool HasRead => _hasRead;

    /// <summary>This PC's card as it would be written now: its id, its name, its addresses and whether it receives at this moment.</summary>
    public NeighborCard ThisPc() =>
        NeighborCards.Make(_sync.Settings.DeviceId, _sync.Settings.DeviceName, NeighborAddresses.OfThisPc(), DateTimeOffset.UtcNow, Version, Receives());

    /// <summary>
    /// Whether this PC takes files now, for its card (0.20.0 plan 51 WP3): what the direct inbox's rule says, which any
    /// thread may ask; set once the inbox exists, and the inbox's <c>ReceivingChanged</c> nudges a look. None leaves it out.
    /// </summary>
    public Func<bool?> Receives { get; set; } = () => null;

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

    /// <summary>
    /// Reads the cards again now (the map's ↻, plan 42 WP2); done when that look ended, or at once when there is no place or
    /// Drive waits after a failure (a refresh resets the wait, so it is tried).
    /// </summary>
    public Task RefreshAsync()
    {
        if (!_started || _disposed)
        {
            return Task.CompletedTask;
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting.Add(done);
        Nudge();
        return done.Task;
    }

    /// <summary>This PC's card as it would be written now, made on a worker (the interfaces are read there).</summary>
    public Task<NeighborCard> ThisPcAsync()
    {
        var id = _sync.Settings.DeviceId;
        var name = _sync.Settings.DeviceName;
        var receives = Receives;
        return Task.Run(() => NeighborCards.Make(id, name, NeighborAddresses.OfThisPc(), DateTimeOffset.UtcNow, Version, receives()));
    }

    /// <summary>The card of <paramref name="id"/> as it is in the sync place now, read on a worker; none without a place.</summary>
    public Task<NeighborCard?> CardInPlaceAsync(string id) =>
        Place() is { } place ? Task.Run(() => NeighborBook.ReadOneAsync(place, id, CancellationToken.None)) : Task.FromResult<NeighborCard?>(null);

    /// <summary>
    /// Removes a PC from Neighbors (plan 42 WP2): gone from the map at once, and its card deleted from the sync place, so
    /// it stays gone until that PC writes its card again (the next time the program runs there). False when the card could
    /// not be deleted (it is gone from the map all the same until the next look finds it).
    /// </summary>
    public async Task<bool> RemoveAsync(string id)
    {
        // Only another PC's card, by its device id: this PC's goes by the switch, and anything else names no card (review 57 Q4).
        if (!FolderInbox.IsDeviceId(id) || string.Equals(id, _sync.Settings.DeviceId, StringComparison.OrdinalIgnoreCase))
        {
            AppLog.Default.Warning("Neighbors", "A removal was refused: it named no other PC");
            return false;
        }

        Forget(id);
        if (Place() is not { } place)
        {
            return false;
        }

        try
        {
            await Task.Run(() => place.DeleteAsync(id, CancellationToken.None));
            AppLog.Default.Info("Neighbors", $"The card of {id[..Math.Min(8, id.Length)]} was removed from the sync place");
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Default.Warning("Neighbors", $"The card of {id[..Math.Min(8, id.Length)]} could not be removed: {ex.Message}");
            return false;
        }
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
        _waiting.ForEach(done => done.TrySetResult());
        _waiting.Clear();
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

    /// <summary>
    /// The watcher failed (the folder deleted or renamed, a share that dropped): it is let go, so the next look makes a new
    /// one (review 56 N2), and a look comes soon.
    /// </summary>
    internal void OnFolderError(object sender, ErrorEventArgs e)
    {
        FileSystemWatcher? failed = null;
        lock (_watchLock)
        {
            if (ReferenceEquals(_watcher, sender))
            {
                failed = _watcher;
                _watcher = null;
            }
        }

        if (failed is not null)
        {
            AppLog.Default.Info("Neighbors", $"The sync folder's watcher stopped ({e.GetException().Message}); a new one is made at the next look");
            Drop(failed);
        }

        _dispatcher.InvokeAsync(() => Restart(_folderSettle), DispatcherPriority.Background);
    }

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

    /// <summary>The look, and then what waits for it (<see cref="RefreshAsync"/>) is told once no further look follows.</summary>
    private async void Look()
    {
        try
        {
            await LookAsync();
        }
        finally
        {
            if (!_busy && _waiting.Count > 0)
            {
                var waiting = _waiting.ToList();
                _waiting.Clear();
                waiting.ForEach(done => done.TrySetResult());
            }
        }
    }

    /// <summary>The look: this PC's card written or taken away, then the others' read. Never more than one at a time.</summary>
    private async Task LookAsync()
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
        if (place is null)
        {
            if (IsWatching)
            {
                _ = Task.Run(() => Watch(null)); // a watcher on a share that went away may take its time to go (review 56 N1)
            }

            _book.Clear();
            var firstLook = !_hasRead;
            _hasRead = true;
            if (_cards.Count > 0 || firstLook)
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
        try
        {
            // Everything that touches the sync folder or the network is on the worker: a share that does not answer must
            // not freeze the bar (review 56 N1).
            var changed = await Task.Run(async () =>
            {
                Watch((place as FolderNeighbors)?.Folder);
                var wanted = share ? ThisPc() : null;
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
            _lookFailed = false;
            var first = !_hasRead;
            _hasRead = true;
            if ((changed || first) && !_disposed)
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
            else if (!_lookFailed)
            {
                // Once until a look works again: a share that dropped fails every minute (review 57 Q3).
                AppLog.Default.Warning("Neighbors", $"The cards in the sync folder could not be looked at: {ex.Message}");
            }

            _lookFailed = true;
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

    /// <summary>Whether the folder exists; tests count where it is asked from.</summary>
    internal Func<string, bool> FolderExists { get; set; } = Directory.Exists;

    /// <summary>The watcher standing now, if any; for tests.</summary>
    internal FileSystemWatcher? CurrentWatcher
    {
        get
        {
            lock (_watchLock)
            {
                return _watcher;
            }
        }
    }

    private bool IsWatching
    {
        get
        {
            lock (_watchLock)
            {
                return _watched is not null;
            }
        }
    }

    /// <summary>
    /// Watches the sync folder's <c>neighbors</c> folder for cards that come, change or go; the minute's look stays as the
    /// safety net (a share does not always report). A folder that is not there yet is watched once a card made it. Runs on
    /// the look's worker, never on the dispatcher's thread: on a share that does not answer, asking whether the folder is
    /// there and making the watcher can each take many seconds (review 56 N1).
    /// </summary>
    /// <param name="folder">The cards' folder itself (<see cref="FolderNeighbors.Folder"/>), or none.</param>
    private void Watch(string? folder)
    {
        FileSystemWatcher? old;
        lock (_watchLock)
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
            lock (_watchLock)
            {
                if (!_disposed && _watcher is null && string.Equals(_watched, folder, StringComparison.OrdinalIgnoreCase))
                {
                    _watcher = watcher;
                    return;
                }
            }

            Drop(watcher); // the service ended or the place changed meanwhile
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            AppLog.Default.Info("Neighbors", $"The sync folder's cards are looked at once a minute only: {ex.Message}");
        }
    }

    private void Drop(FileSystemWatcher watcher)
    {
        try
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // it is let go either way
        }
    }
}
