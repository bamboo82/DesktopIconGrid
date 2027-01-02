using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows.Threading;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Resources;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.Services;

/// <param name="Takes">Its version takes a plugin.</param>
internal sealed record PluginPeer(string Id, string Name, bool Takes);

/// <summary>The PCs a plugin can be sent to now.</summary>
internal interface IPluginPeers
{
    IReadOnlyList<PluginPeer> Now();

    /// <returns>Why it did not go, in words; <see langword="null"/> when it is there.</returns>
    Task<string?> SendAsync(PluginPeer peer, string package, string fileName);
}

/// <summary>Those that are connected directly.</summary>
internal sealed class DirectPluginPeers(DirectService direct, INeighbors neighbors, PcSends sends) : IPluginPeers
{
    public IReadOnlyList<PluginPeer> Now() =>
        [.. direct.OnlineIds.Select(id => new PluginPeer(id, FolderInbox.ShownName(neighbors.Cards.FirstOrDefault(card => string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase))?.Name, id), direct.Files(id)?.TakesPlugins == true))
            .OrderBy(peer => peer.Name, StringComparer.CurrentCultureIgnoreCase)];

    public Task<string?> SendAsync(PluginPeer peer, string package, string fileName) => sends.SendPluginAsync(peer.Id, peer.Name, package, fileName);
}

/// <summary>
/// The plugins that are not installed here but could be (0.21.0 plan 56): in the folders the user named, in the sync place, and sent by
/// other PCs. It looks, puts this PC's own into the sync place when that is on, and tells of new ones. It installs and approves nothing.
/// </summary>
/// <remarks>Used on the bar's thread; files and the network are left to others.</remarks>
internal sealed class PluginExchange : IDisposable
{
    /// <summary>How long a folder may take; a share that does not answer holds nobody.</summary>
    internal static TimeSpan FolderTime { get; set; } = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan SharedTime = TimeSpan.FromSeconds(60);

    private readonly PluginHosts _hosts;
    private readonly LauncherViewModel _bar;
    private readonly SyncService _sync;
    private readonly Action<Notice> _show;
    private readonly Dispatcher _dispatcher;
    private readonly PluginScan _scan;
    private readonly DispatcherTimer _timer;
    private readonly SemaphoreSlim _uploads = new(1);
    private PluginPlaceResult? _received;
    private IReadOnlyList<PluginPlaceResult> _folders = [];
    private PluginPlaceResult? _shared;
    private (bool IsOn, string? Place) _was;
    private int _receivedLooks;
    private int _folderLooks;
    private int _sharedLooks;
    private int _looking;
    private bool _isDisposed;

    public PluginExchange(PluginHosts hosts, LauncherViewModel bar, SyncService sync, PluginInbox inbox, Action<Notice> show, Dispatcher dispatcher)
    {
        (_hosts, _bar, _sync, Inbox, _show, _dispatcher) = (hosts, bar, sync, inbox, show, dispatcher);
        _scan = new PluginScan(hosts.Store.App);
        _was = (IsSharing, _sync.SharedPlugins?.Key);
        inbox.IsHere = hash => hosts.Trust.ApprovalOf(hash) is not null && hosts.Store.List().Any(place => hash.StartsWith(place.HashStart, StringComparison.Ordinal));
        inbox.Arrived += OnArrived;
        sync.SettingsSaved += OnSyncSaved;
        hosts.Trust.Changed += OnTrustChanged;
        bar.LocalChanged += OnLocalChanged;
        _timer = new DispatcherTimer(TimeSpan.FromMinutes(30), DispatcherPriority.Background, (_, _) => _ = LookAndShareAsync(isSeen: false), dispatcher);
        _timer.Stop();
    }

    /// <summary>What was found changed, or a look began or ended; raised on the bar's thread.</summary>
    public event EventHandler? Changed;

    public PluginInbox Inbox { get; }

    public IPluginPeers? Peers { get; init; }

    public bool IsLooking => _looking > 0;

    /// <summary>What the packages in the sync place take together.</summary>
    public long SharedBytes => _shared is { } shared ? SharedPlugins.TotalOf(shared.Found.Select(found => found.Shared).Concat(shared.Refused.Select(refused => refused.Shared)).OfType<SharedPluginFile>()) : 0;

    /// <summary>The sync place as the last look found it, while <see cref="IsSharing"/>.</summary>
    public PluginPlaceResult? Shared => _shared;

    /// <summary>A searched folder as the last look found it; <see langword="null"/> before it was looked into.</summary>
    public PluginPlaceResult? FolderAt(string folder) => _folders.FirstOrDefault(result => result.Place.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<FoundPlugin> Found => Results.SelectMany(result => result.Found);

    public IEnumerable<RefusedPluginFile> Refused => Results.SelectMany(result => result.Refused);

    /// <summary>The package of one that lies in the sync place, as its name says; <see langword="null"/> when it does not.</summary>
    public SharedPluginFile? SharedOf(string hash) => _shared?.Found.FirstOrDefault(found => found.IsOrSaysItIs(hash))?.Shared;

    /// <summary>A sync place is set up, so that the plugins can be shared.</summary>
    public bool CanShare => _sync.SharedPlugins is not null;

    public bool IsSharing
    {
        get => _sync.Settings.SharePlugins;
        set
        {
            if (value != IsSharing)
            {
                _sync.Settings.SharePlugins = value;
                try
                {
                    _sync.SaveSettings(); // OnSyncSaved does the rest, as for the same tick in the window of the sync
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Default.Warning("Plugins", $"Whether the plugins are shared could not be saved: {ex.Message}");
                    _sync.Settings.SharePlugins = !value;
                }
            }
        }
    }

    /// <summary>What the last upload could not do, in words.</summary>
    public string? SharingProblem { get; private set; }

    private IEnumerable<PluginPlaceResult> Results => new[] { _received, _shared }.OfType<PluginPlaceResult>().Concat(_folders);

    /// <summary>Once the bar shows: what other PCs put into the sync place is told of from now on.</summary>
    public void Begin()
    {
        _timer.Start();
        _ = LookAndShareAsync(isSeen: false);
    }

    public void Dispose()
    {
        _isDisposed = true;
        _timer.Stop();
        Inbox.Arrived -= OnArrived;
        _sync.SettingsSaved -= OnSyncSaved;
        _hosts.Trust.Changed -= OnTrustChanged;
        _bar.LocalChanged -= OnLocalChanged;
    }

    /// <summary>Looks anew, each place by itself as quick as it is; done when all have answered or were given up.</summary>
    /// <param name="withFolders">Also into the folders the user named: only for the window.</param>
    /// <param name="isSeen">The user looks at the list now, so nothing of it is told.</param>
    public async Task LookAsync(bool withFolders, bool isSeen = false)
    {
        _looking++;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            await Task.WhenAll(ReceivedAsync(), SharedAsync(isSeen), withFolders ? FoldersAsync() : Task.CompletedTask);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Default.Error("Plugins", "Looking for plugins failed", ex);
        }
        finally
        {
            _looking--;
            Raise();
        }
    }

    /// <summary>Puts this PC's approved packages into the sync place, each once.</summary>
    public async Task ShareAsync()
    {
        await _uploads.WaitAsync();
        try
        {
            if (_isDisposed || !IsSharing || _sync.SharedPlugins is not { } place)
            {
                return;
            }

            var seen = SeenIn(place);
            string? problem = null;
            try
            {
                var upload = await Task.Run(() => SharedPlugins.UploadAsync(place, _scan, _hosts.Catalog(), seen, CancellationToken.None));
                See(place, upload.Seen);
                problem = upload.NoRoom.Count > 0 ? string.Format(Strings.Plugins_ShareNoRoom, SharedPlugins.MaxTotalBytes >> 20, string.Join(", ", upload.NoRoom)) : null;
                if (upload.Uploaded > 0)
                {
                    await SharedAsync(isSeen: false);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) // nothing a place answers may reach the window (review 93 X3)
            {
                AppLog.Default.Warning("Plugins", $"The plugins could not be put into the sync place; it is tried again later: {ex.Message}");
                problem = Strings.Plugins_ShareFailed;
            }

            SharingProblem = problem;
            Raise();
        }
        finally
        {
            _uploads.Release();
        }
    }

    /// <summary>Copies a package of the sync place to a file here.</summary>
    public async Task FetchAsync(SharedPluginFile file, string target)
    {
        var place = _sync.SharedPlugins ?? throw new PluginException(PluginProblem.NotReadable, file.Name);
        try
        {
            await Task.Run(async () =>
            {
                await using var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await place.FetchAsync(file, to, CancellationToken.None);
            });
        }
        catch (Exception ex) when (IsNoAnswer(ex) && ex is not (IOException or UnauthorizedAccessException))
        {
            throw new IOException(ex.Message, ex);
        }
    }

    /// <summary>Deletes a package from the sync place, for all PCs; the others do not put it there again.</summary>
    /// <returns>What went wrong, in words; <see langword="null"/> when all went well.</returns>
    public async Task<string?> DeleteSharedAsync(SharedPluginFile file)
    {
        if (_sync.SharedPlugins is not { } place)
        {
            return Strings.Plugins_ShareNoPlace;
        }

        // One that is refused says nothing of the package it has the name of: that one stays, and is not noted as deleted.
        var refused = _shared?.Refused ?? [];
        var isRefused = refused.Any(one => one.Shared?.Locator == file.Locator);
        List<SharedPluginFile>? lies = isRefused ? [.. refused.Where(one => one.Problem == PluginProblem.NameIsNotContent).Select(one => one.Shared).OfType<SharedPluginFile>()] : null;
        try
        {
            await Task.Run(() => place.DeleteAsync(file, lies, CancellationToken.None));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Default.Warning("Plugins", $"A plugin could not be deleted from the sync place: {ex.Message}");
            return ex.Message;
        }

        var isKept = file.ClaimedHash is not { } hash || isRefused || See(place, [hash]);

        AppLog.Default.Info("Plugins", $"{Core.SpecialIcons.ShowableText.Mend(file.Name, "\uFFFD")} was deleted from the sync place");
        await SharedAsync(isSeen: true);
        return isKept ? null : Strings.Plugins_SharedDeletedUnsaved;
    }

    /// <summary>What was found is not what its name says: the next look knows, and the list shows it. Trouble with that look is only logged: the finding counts.</summary>
    /// <param name="manifest">What the copy that was fetched is, with its hash.</param>
    public async Task FoundOutAsync(FoundPlugin found, PluginManifest manifest, string hash)
    {
        try
        {
            if (found.Shared is { } shared && shared.Locator != found.FilePath)
            {
                _scan.Learn(shared, manifest, hash);
            }
            else
            {
                await _scan.ReadWholeAsync(found).WaitAsync(FolderTime);
            }

            await (found.Place.Kind switch
            {
                PluginPlaceKind.Sync => SharedAsync(isSeen: true),
                PluginPlaceKind.Received => ReceivedAsync(),
                _ => FoldersAsync(),
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Default.Warning("Plugins", $"The list could not be read anew: {ex.Message}");
        }
    }

    /// <summary>A copy of a file of a searched folder or of the inbox, for an install.</summary>
    public Task CopyAsync(string path, string target) => Task.Run(() => _scan.CopyAsync(path, target));

    /// <summary>Removes one that another PC sent.</summary>
    public async Task<bool> RemoveReceivedAsync(string path)
    {
        var isGone = await Task.Run(() => Inbox.Remove(path));
        await ReceivedAsync();
        return isGone;
    }

    /// <summary>The look first: with the first one in a place, what was there before is no news.</summary>
    private async Task LookAndShareAsync(bool isSeen)
    {
        await LookAsync(withFolders: false, isSeen);
        if (IsSharing)
        {
            await ShareAsync();
        }
    }

    private static bool IsNoAnswer(Exception ex) => ex is IOException or UnauthorizedAccessException or HttpRequestException or DriveException or GoogleAuthException or InvalidOperationException;

    private async Task ReceivedAsync()
    {
        var look = ++_receivedLooks;
        var result = await Task.Run(async () =>
        {
            Inbox.Sweep();
            if (!Directory.Exists(Inbox.Folder))
            {
                return null;
            }

            var found = (await _scan.LookAsync([new PluginPlace(Inbox.Folder, PluginPlaceKind.Received)], FolderTime))[0];
            return await WithHashesAsync(found, _ => true); // who sent one is known by its hash
        });
        if (look == _receivedLooks)
        {
            _received = result;
            Raise();
        }
    }

    private async Task FoldersAsync()
    {
        var look = ++_folderLooks;
        var places = (_bar.Local.PluginFolders ?? []).Select(folder => new PluginPlace(folder, PluginPlaceKind.Folder)).ToList();
        var results = new List<PluginPlaceResult>();
        if (places.Count > 0)
        {
            var installed = await Task.Run(() => _hosts.Store.List().Select(place => (place.Id, place.Version)).ToHashSet());
            results = await Task.Run(async () =>
            {
                var all = new List<PluginPlaceResult>();
                foreach (var result in await _scan.LookAsync(places, FolderTime))
                {
                    all.Add(await WithHashesAsync(result, found => found.ClaimedHash is null && installed.Contains((found.Manifest.Id, found.Manifest.Version)))); // it may be the installed one itself
                }

                return all;
            });
        }

        if (look != _folderLooks)
        {
            return;
        }

        _folders = [.. results.Where(result => _bar.Local.PluginFolders?.Contains(result.Place.Folder, StringComparer.OrdinalIgnoreCase) == true)];
        Raise();
    }

    private async Task SharedAsync(bool isSeen)
    {
        var look = ++_sharedLooks;
        if (!IsSharing || _sync.SharedPlugins is not { } place)
        {
            _shared = null;
            return;
        }

        var result = await Task.Run(() => place.LookAsync(_scan, SharedTime, CancellationToken.None));
        if (_isDisposed || look != _sharedLooks || !IsSharing || _sync.SharedPlugins != place)
        {
            return;
        }

        _shared = result;
        if (result.State != PluginPlaceState.Looked)
        {
            Raise();
            return; // nothing is told of half a list
        }

        var isFirst = _sync.Settings.SharedPluginsPlace != place.Key;
        var seen = SeenIn(place);
        var found = result.Found.Where(one => !seen.Contains(one.ClaimedHash!)).ToList();
        if (found.Count > 0 || isFirst)
        {
            See(place, found.Select(one => one.ClaimedHash!));
            var here = await Task.Run(() => _hosts.Store.List().Select(plugin => plugin.HashStart).ToList());
            found.RemoveAll(one => here.Any(hash => one.ClaimedHash!.StartsWith(hash, StringComparison.Ordinal) || hash.StartsWith(one.ClaimedHash!, StringComparison.Ordinal)));
            if (!isSeen && !isFirst && found.Count > 0) // the first look is at what was there before this PC took part
            {
                var text = TextOf(found[0].Manifest);
                _show(new Notice(Strings.Plugins_SharedTitle, found.Count == 1 ? text : $"{text}\n{string.Format(Strings.Plugins_NoticeMore, found.Count - 1)}", NoticeKind.Information, NoticeTarget.Plugins, found[0].FilePath));
            }
        }

        Raise();
    }

    private static string TextOf(PluginManifest manifest) => string.Format(Strings.Plugins_NoticeText, manifest.Name.For(CultureInfo.CurrentUICulture), manifest.Version);

    /// <summary>Reads those whole of which the hash is needed.</summary>
    private async Task<PluginPlaceResult> WithHashesAsync(PluginPlaceResult result, Func<FoundPlugin, bool> isNeeded)
    {
        var found = new List<FoundPlugin>();
        var refused = result.Refused.ToList();
        foreach (var one in result.Found)
        {
            if (one.Hash is not null || !isNeeded(one))
            {
                found.Add(one);
            }
            else
            {
                try
                {
                    var (whole, problem) = await _scan.ReadWholeAsync(one).WaitAsync(FolderTime);
                    if (whole is not null)
                    {
                        found.Add(whole);
                    }
                    else
                    {
                        refused.Add(problem!);
                    }
                }
                catch (TimeoutException)
                {
                    found.Add(one); // a slow share: listed without it
                }
            }
        }

        return result with { Found = found, Refused = refused };
    }

    private HashSet<string> SeenIn(ISharedPlugins place) =>
        _sync.Settings.SharedPluginsPlace == place.Key ? (_sync.Settings.SharedPluginsSeen ?? []).ToHashSet(StringComparer.Ordinal) : [];

    private bool _isSeenUnsaved;

    /// <summary>Keeps in mind what was there: for this run in any case, and in the file unless that fails.</summary>
    private bool See(ISharedPlugins place, IEnumerable<string> hashes)
    {
        var before = SeenIn(place);
        var all = before.Union(hashes).ToList();
        if (all.Count != before.Count || _isSeenUnsaved || _sync.Settings.SharedPluginsPlace != place.Key)
        {
            (_sync.Settings.SharedPluginsPlace, _sync.Settings.SharedPluginsSeen) = (place.Key, [.. all.TakeLast(SharedPlugins.MaxSeen)]);
            try
            {
                _sync.SaveSettings();
                _isSeenUnsaved = false;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppLog.Default.Warning("Plugins", $"What is in the sync place could not be written down: {ex.Message}");
                _isSeenUnsaved = true; // tried again with the next
                return false;
            }
        }

        return true;
    }

    private void OnArrived(PluginArrived arrived) => _dispatcher.BeginInvoke(() =>
    {
        if (!_isDisposed)
        {
            if (arrived.IsTold)
            {
                _show(new Notice(string.Format(Strings.Plugins_ArrivedTitle, arrived.Pc), TextOf(arrived.Manifest), NoticeKind.Information, NoticeTarget.Plugins, arrived.Path));
            }

            _ = ReceivedAsync();
        }
    });

    /// <summary>The tick, here or in the window of the sync, or another sync place.</summary>
    private void OnSyncSaved(object? sender, EventArgs e) => _dispatcher.BeginInvoke(() =>
    {
        var now = (IsSharing, _sync.SharedPlugins?.Key);
        if (now == _was || _isDisposed)
        {
            return;
        }

        _was = now; // what was seen there stays in mind while this is off: what another PC deleted does not come back with the tick (review 93 X6)
        _shared = null;
        SharingProblem = null;
        Raise();
        _ = LookAndShareAsync(isSeen: true);
    });

    /// <summary>On whatever thread approved.</summary>
    private void OnTrustChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(() =>
    {
        if (IsSharing)
        {
            _ = ShareAsync();
        }
    });

    private void OnLocalChanged(object? sender, EventArgs e) =>
        _folders = [.. _folders.Where(result => _bar.Local.PluginFolders?.Contains(result.Place.Folder, StringComparer.OrdinalIgnoreCase) == true)];

    private void Raise()
    {
        if (!_isDisposed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            _hosts.SetFound(Found.Select(found => found.Manifest.Id));
        }
    }
}
