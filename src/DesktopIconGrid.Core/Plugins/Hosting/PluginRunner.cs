using System.Collections.Concurrent;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.SpecialIcons;

namespace DesktopIconGrid.Core.Plugins.Hosting;

/// <summary>A plugin's tile as the bar's layout has it.</summary>
/// <param name="Kind">The item's whole kind, <c>plugin:…/…</c>.</param>
public sealed record PluginBarTile(Guid Id, string Kind, string Name, IReadOnlyDictionary<string, string> Settings);

/// <summary>What this PC's user chose for its plugins.</summary>
/// <param name="BuildFolders">Those to run from in 開發模式.</param>
public sealed record PluginChoices(bool IsPaused, IReadOnlySet<string> Disabled, IReadOnlyList<string> BuildFolders);

/// <summary>What the runner asks of the bar, on any thread. None of it may wait for the bar's own thread, which may be waiting for the runner.</summary>
public interface IPluginBar
{
    bool IsAdministrator { get; }

    string Language { get; }

    PluginTheme Theme { get; }

    /// <summary>The pixels a picture is drawn at now.</summary>
    int PictureSize { get; }

    Task<IReadOnlyList<BarItem>> ItemsAsync();

    /// <summary>Starts a shortcut as a click does; false when there is none with this id.</summary>
    Task<bool> LaunchAsync(Guid item);

    void Notify(PluginManifest plugin, string title, string text);
}

public sealed record PluginRunnerParts(
    PluginStore Store, PluginTrust Trust, CommandTrust TileTrust, PluginSecrets Secrets, Func<PluginFolderRules> Rules, Func<PluginChoices> Choices, IPluginBar Bar,
    Func<string, IPluginProcess> StartProcess, string DataDirectory, AppLog Log, TimeProvider Time);

/// <summary>How a tile of a plugin stands.</summary>
public enum PluginTileState
{
    /// <summary>No such plugin is installed here.</summary>
    NotInstalled,

    /// <summary>The plugin is not approved on this PC.</summary>
    WaitsForPlugin,

    /// <summary>The plugin has no such kind of tile, or has none any more.</summary>
    NoSuchKind,

    /// <summary>Its kind acts by its settings, and these are not approved on this PC.</summary>
    WaitsForSettings,

    /// <summary>The settings are longer than a plugin is given.</summary>
    TooLong,
    Disabled,
    Paused,

    /// <summary>The bar runs as administrator, where no plugin runs.</summary>
    Administrator,

    /// <summary>The plugin's files are not the approved ones.</summary>
    Changed,

    /// <summary>It failed too often, and is not started again by itself.</summary>
    Stopped,
    Starting,
    Running,
}

/// <param name="Face">What it shows; <see langword="null"/> before its first.</param>
public sealed record PluginTileView(PluginTileState State, PluginFace? Face, IReadOnlyList<PluginMenuLine> Menu);

/// <summary>
/// Runs the plugins whose tiles are on the bar, each in a host of its own (plan 56). Nothing is started before <see cref="Begin"/>,
/// and nothing that is not approved, enabled and, at that moment, the approved files to the byte; one after another. A host that
/// fails is started again, at most <see cref="MostRestarts"/> times in <see cref="RestartWindow"/>.
/// <para>
/// All of it is decided on one thread of its own, which exists once there is a plugin's tile. What the bar calls only leaves word
/// there or reads what was published, so nothing of a plugin can hold up the bar.
/// </para>
/// </summary>
public sealed class PluginRunner : IPluginLinkOwner, IDisposable
{
    public const string CacheName = "plugin-cache";
    public const string DataName = "plugin-data";

    public const int MostRestarts = 3;

    /// <summary>The most memory one process may have: the host's, and each that a plugin starts.</summary>
    public const long MostBytes = 400L << 20;

    /// <summary>
    /// A host with this much for <see cref="NearLimitTime"/> counts as failed. Lower than it seems to need: inside a limit of 400 MB
    /// .NET gives a program about 310 MB of its own objects and then only exceptions (the trial's S2), so a leak comes to rest there.
    /// </summary>
    public const long NearLimit = 280L << 20;

    public static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan NearLimitTime = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan PingEvery = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan StartWithin = TimeSpan.FromSeconds(20);

    /// <summary>A build folder that is gone for this long is no longer run from; a build may take it away for a moment.</summary>
    public static readonly TimeSpan FolderGoneTime = TimeSpan.FromSeconds(30);

    private const int MaxName = 200;

    private static readonly TimeSpan[] RestartAfter = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20)];

    private readonly PluginRunnerParts _parts;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Plugin> _plugins = [];
    private readonly LinkedList<string> _queue = [];
    private readonly Dictionary<string, int> _holds = [];
    private BlockingCollection<Action>? _work;
    private Thread? _thread;
    private ITimer? _timer;
    private IReadOnlyList<PluginBarTile> _tiles = [];
    private volatile IReadOnlyDictionary<Guid, Shown> _shown = new Dictionary<Guid, Shown>();
    private volatile IReadOnlyDictionary<string, PluginRun> _runs = new Dictionary<string, PluginRun>();
    private volatile bool _isBegun;
    private bool _isDisposed;

    public PluginRunner(PluginRunnerParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        _parts = parts;
        parts.Trust.Changed += OnTrustChanged;
        parts.TileTrust.Changed += OnTrustChanged;
    }

    /// <summary>What <see cref="ViewOf"/> gives for this tile changed. Raised on any thread, at most a few times a second a tile.</summary>
    public event Action<Guid>? TileChanged;

    /// <summary>How each plugin that has tiles on the bar runs; for <see cref="PluginSituation"/>.</summary>
    public IReadOnlyDictionary<string, PluginRun> Runs => _runs;

    /// <summary>Hosts may start from now on: called once the bar shows.</summary>
    public void Begin()
    {
        _isBegun = true;
        Post(() => Reconcile(isTriedAgain: false), isNeeded: false);
    }

    /// <summary>The plugins' tiles on the bar now, with their settings.</summary>
    public void SetTiles(IReadOnlyList<PluginBarTile> tiles)
    {
        ArgumentNullException.ThrowIfNull(tiles);
        Post(() =>
        {
            _tiles = tiles;
            Reconcile(isTriedAgain: false);
        }, isNeeded: tiles.Count > 0);
    }

    /// <summary>Something was installed or removed, or this PC's choices changed: looks at everything again, also at what was refused.</summary>
    public void Refresh() => Post(() => Reconcile(isTriedAgain: true), isNeeded: false);

    /// <summary>The bar's language, colours or icon size changed.</summary>
    public void LookChanged() => Post(() =>
    {
        foreach (var plugin in _plugins.Values)
        {
            plugin.Link?.Send(new BarLook(_parts.Bar.Language, _parts.Bar.Theme, PictureSize));
        }
    }, isNeeded: false);

    /// <summary>The user wants one that failed to be tried again, with its count at nothing.</summary>
    public void TryAgain(string id) => Post(() =>
    {
        if (_plugins.TryGetValue(id, out var plugin) && plugin.Phase is Phase.Stopped or Phase.Changed or Phase.Waits)
        {
            plugin.Reset();
            Reconcile(isTriedAgain: false);
        }
    }, isNeeded: false);

    /// <summary>
    /// Ends a plugin's host and keeps it ended until the result is disposed: for an update or a removal, whose files must be free.
    /// The process is gone when the task ends.
    /// </summary>
    public async Task<IDisposable> HoldAsync(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await PostAsync(() =>
        {
            _holds[id] = _holds.GetValueOrDefault(id) + 1;
            Reconcile(isTriedAgain: false);
        }).ConfigureAwait(false);
        return new Hold(() => Post(() =>
        {
            if (--_holds[id] == 0)
            {
                _holds.Remove(id);
            }

            Reconcile(isTriedAgain: true);
        }, isNeeded: false));
    }

    public PluginTileView ViewOf(Guid tile) => _shown.TryGetValue(tile, out var shown)
        ? new PluginTileView(shown.State, shown.Link?.FaceOf(tile), shown.Link?.MenuOf(tile) ?? [])
        : new PluginTileView(PluginTileState.NotInstalled, null, []);

    /// <summary>The form of one of a running plugin's kinds; empty when it has none or does not run.</summary>
    public IReadOnlyList<PluginField> FormOf(PluginTile kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        lock (_gate)
        {
            return _plugins.GetValueOrDefault(kind.Id)?.Link?.Forms.GetValueOrDefault(kind.Kind) ?? [];
        }
    }

    /// <summary>A plugin's last lines, also after it stopped.</summary>
    public IReadOnlyList<string> LastLinesOf(string id)
    {
        lock (_gate)
        {
            return _plugins.GetValueOrDefault(id)?.Log.Last ?? [];
        }
    }

    /// <summary>A click on the tile; false when its plugin does not run.</summary>
    public bool Click(Guid tile, bool ctrl = false, bool shift = false, bool alt = false) => Tell(tile, new BarClick(tile, ctrl, shift, alt));

    /// <param name="steps">Up is positive.</param>
    public bool Wheel(Guid tile, int steps) => Tell(tile, new BarWheel(tile, steps));

    /// <summary>Files the user dropped on the tile: the only paths of the user's that a plugin is told.</summary>
    public bool Drop(Guid tile, IReadOnlyList<string> paths) => Tell(tile, new BarDrop(tile, paths));

    /// <summary>A text was dropped on the tile; false when it is longer than a plugin is told.</summary>
    public bool DropText(Guid tile, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length <= BarDropText.MaxLength && Tell(tile, new BarDropText(tile, text));
    }

    /// <summary>A line of the tile's own menu lines was chosen; one it does not have now, or in grey, is not told.</summary>
    public bool ChooseMenuLine(Guid tile, string line) => ViewOf(tile).Menu.Any(entry => entry.Id == line && entry.IsEnabled) && Tell(tile, new BarMenuLine(tile, line));

    /// <summary>Ends every host, all at once, waiting for none longer than it has to stop.</summary>
    public void Dispose()
    {
        _parts.Trust.Changed -= OnTrustChanged;
        _parts.TileTrust.Changed -= OnTrustChanged;
        BlockingCollection<Action>? work;
        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _timer?.Dispose();
            work = _work;
        }

        if (work is null)
        {
            return;
        }

        work.Add(() =>
        {
            var links = _plugins.Values.Select(plugin => plugin.Link).OfType<PluginLink>().ToList();
            links.ForEach(link => link.Stop());
            var until = _parts.Time.GetTimestamp();
            foreach (var link in links)
            {
                var left = PluginHostMain.StopTime - _parts.Time.GetElapsedTime(until);
                link.End(left > TimeSpan.Zero ? left : TimeSpan.Zero);
            }

            DeleteCopies();
        });
        work.CompleteAdding();
        _thread!.Join(TimeSpan.FromSeconds(5)); // what is left then ends with the bar's process, by its job
    }

    /// <summary>For tests: whether a ping of this plugin's has no answer yet.</summary>
    internal bool IsAsked(string id)
    {
        lock (_gate)
        {
            return _plugins.GetValueOrDefault(id) is { Link: { } link } plugin && link.Pong != plugin.Pings;
        }
    }

    /// <summary>For tests: done when everything asked until now was.</summary>
    internal Task IdleAsync() => PostAsync(() => { });

    // ----- the links' words, on their threads ------------------------------------------------------------

    void IPluginLinkOwner.Ready(PluginLink link) => Post(() => Ready(link), isNeeded: false);

    void IPluginLinkOwner.Lost(PluginLink link, string why) => Post(() => Lost(link, why), isNeeded: false);

    void IPluginLinkOwner.Shown(PluginLink link, Guid tile) => TileChanged?.Invoke(tile);

    void IPluginLinkOwner.Notice(PluginLink link, HostNotice notice)
    {
        if (Of(link) is not { Manifest: { } manifest } plugin)
        {
            return;
        }

        if (link.Notices.Take())
        {
            _parts.Bar.Notify(manifest, plugin.Log.Without(notice.Title), plugin.Log.Without(notice.Text)); // the bar logs its notices
        }
        else
        {
            plugin.Log.Plugin(true, $"Too many notices in a minute; not shown: {notice.Title}");
        }
    }

    async void IPluginLinkOwner.ReadBar(PluginLink link, int number)
    {
        IReadOnlyList<BarItem> items = [];
        try
        {
            items = await _parts.Bar.ItemsAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
        {
            // The bar closes.
        }

        link.Send(new BarItems(number, items));
    }

    async void IPluginLinkOwner.Launch(PluginLink link, HostLaunch launch)
    {
        var isDone = false;
        try
        {
            if (link.Launches.Take())
            {
                isDone = await _parts.Bar.LaunchAsync(launch.Item).ConfigureAwait(false);
                Of(link)?.Log.Bar(isDone ? $"It started the item {launch.Item}" : $"It asked to start {launch.Item}, which is no shortcut of the bar");
            }
            else
            {
                Of(link)?.Log.Plugin(true, "Too many starts in a minute; not started");
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
        {
            // The bar closes.
        }

        link.Send(new BarAnswer(launch.Number, isDone));
    }

    string? IPluginLinkOwner.SecretOf(PluginLink link, Guid tile, string field) => _parts.Secrets.Find(link.Id, tile, field);

    // ----- the runner's thread -------------------------------------------------------------------------------

    private void OnTrustChanged(object? sender, EventArgs e) => Refresh();

    private int PictureSize => Math.Clamp(_parts.Bar.PictureSize, 1, PluginFace.MaxSide);

    private Plugin? Of(PluginLink link)
    {
        lock (_gate)
        {
            return _plugins.GetValueOrDefault(link.Id) is { } plugin && plugin.Link == link ? plugin : null;
        }
    }

    /// <param name="isNeeded">False for what matters only to plugins there are: without any, no thread is made for it.</param>
    private void Post(Action action, bool isNeeded)
    {
        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }

            if (_work is null)
            {
                if (!isNeeded)
                {
                    return;
                }

                _work = [];
                _thread = new Thread(Run) { IsBackground = true, Name = "Plugins" };
                _thread.Start();
                _timer = _parts.Time.CreateTimer(_ => Post(Tick, isNeeded: false), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            }

            _work.Add(action);
        }
    }

    private Task PostAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_isDisposed)
            {
                return Task.CompletedTask;
            }

            Post(() =>
            {
                try
                {
                    action();
                }
                finally
                {
                    done.TrySetResult();
                }
            }, isNeeded: true);
        }

        return done.Task;
    }

    private void Run()
    {
        Empty(Path.Combine(_parts.DataDirectory, CacheName)); // copies a bar that was killed left behind
        foreach (var work in _work!.GetConsumingEnumerable())
        {
            try
            {
                work();
                Publish();
            }
            catch (Exception ex)
            {
                _parts.Log.Error("Plugins", "Something went wrong while the plugins were looked after", ex); // the others go on
            }
        }
    }

    /// <summary>Makes what runs what should run.</summary>
    /// <param name="isTriedAgain">Also what was refused for its files, as they may be others now.</param>
    private void Reconcile(bool isTriedAgain)
    {
        var tiles = _tiles.Select(tile => (Tile: tile, Kind: PluginTile.Parse(tile.Kind))).Where(pair => pair.Kind is not null).ToLookup(pair => pair.Kind!.Id, pair => (pair.Tile, pair.Kind!.Kind));
        if (tiles.Count == 0 && _plugins.Count == 0)
        {
            return;
        }

        var choices = _parts.Choices();
        var rules = _parts.Rules();
        var known = tiles.Count > 0 ? PluginCatalog.Known(_parts.Store, _parts.Trust) : [];
        foreach (var id in tiles.Select(group => group.Key).Union(_plugins.Keys).ToList())
        {
            var plugin = PluginOf(id);
            plugin.Tiles = [.. tiles[id]];
            var source = plugin.Tiles.Count == 0 ? null : SourceOf(plugin, known, choices, rules);
            plugin.NotRunning = _parts.Bar.IsAdministrator ? PluginTileState.Administrator
                : source is null ? known.Any(other => other.Place.Id == id) ? PluginTileState.WaitsForPlugin : PluginTileState.NotInstalled
                : choices.Disabled.Contains(id) ? PluginTileState.Disabled
                : choices.IsPaused ? PluginTileState.Paused
                : null;
            if (plugin.NotRunning is not null || source is null || !_isBegun || _holds.ContainsKey(id))
            {
                EndHost(plugin, plugin.Tiles.Count == 0 ? "no tile of it is left" : plugin.NotRunning is { } state ? state.ToString() : "its files are being changed");
                plugin.Reset();
                plugin.Source = source;
                continue;
            }

            if (source != plugin.Source)
            {
                EndHost(plugin, "another version takes its place");
                plugin.Reset();
                plugin.Source = source;
            }
            else if (isTriedAgain && plugin.Phase == Phase.Changed)
            {
                plugin.Reset();
            }

            if (plugin.Phase == Phase.Idle)
            {
                Enqueue(plugin);
            }
            else if (plugin.Link is not null)
            {
                GiveTiles(plugin);
            }
        }

        StartNext();
    }

    private Plugin PluginOf(string id)
    {
        lock (_gate)
        {
            return _plugins.TryGetValue(id, out var plugin) ? plugin : _plugins[id] = new Plugin(id, new PluginLog(id, _parts.Log, _parts.Time));
        }
    }

    /// <summary>What the plugin runs from: a build folder approved for it, else the latest version approved here; <see langword="null"/> for neither.</summary>
    private Source? SourceOf(Plugin plugin, IReadOnlyList<KnownPlugin> known, PluginChoices choices, PluginFolderRules rules)
    {
        foreach (var folder in choices.BuildFolders)
        {
            // While it runs from there, a manifest that is being written does not end it; a folder that stays away does.
            var isItsOwn = PluginBuildCopy.ManifestOf(folder)?.Id == plugin.Id || (plugin.Source == new Source(folder, null) && !plugin.IsFolderGone);
            if (isItsOwn && _parts.Trust.IsFolderApproved(folder, plugin.Id, rules))
            {
                return new Source(folder, null);
            }
        }

        return known.Where(other => other.Place.Id == plugin.Id && other.IsApproved).MaxBy(other => other.Place.Version) is { } installed ? new Source(installed.Place.Folder, installed.Hash) : null;
    }

    private void Enqueue(Plugin plugin)
    {
        plugin.Phase = Phase.Queued;
        if (!_queue.Contains(plugin.Id))
        {
            _queue.AddLast(plugin.Id);
        }
    }

    /// <summary>One after another: the next starts when the one before is ready or has failed.</summary>
    private void StartNext()
    {
        while (!_plugins.Values.Any(plugin => plugin.Phase == Phase.Starting) && _queue.First is { } first)
        {
            _queue.RemoveFirst();
            if (_plugins[first.Value] is { Phase: Phase.Queued } plugin)
            {
                Start(plugin);
            }
        }
    }

    private void Start(Plugin plugin)
    {
        var source = plugin.Source!;
        try
        {
            string folder;
            PluginManifest manifest;
            if (source.Hash is { } hash)
            {
                // At this moment: whatever was found out before may no longer be so.
                if (_parts.Trust.ApprovalOf(hash) is not { } approval)
                {
                    plugin.Phase = Phase.Changed;
                    return;
                }

                if (PluginStore.FirstChange(source.Folder, approval.Files) is { } change)
                {
                    plugin.Phase = Phase.Changed;
                    plugin.Log.Bar($"Not started: its files are not the approved ones ({change})", isProblem: true);
                    return;
                }

                folder = source.Folder;
                manifest = PluginManifest.Parse(File.ReadAllBytes(Path.Combine(folder, PluginManifest.FileName)));
            }
            else
            {
                if (plugin.Prepared is not { } copy)
                {
                    plugin.Signature = PluginBuildCopy.SignatureOf(source.Folder); // before the copy: a change while it is made is seen then
                    copy = CopyOf(plugin);
                }

                plugin.Prepared = null;
                plugin.Copy = copy;
                (folder, manifest) = (copy.Folder, copy.Manifest);
            }

            var data = Path.Combine(_parts.DataDirectory, DataName, plugin.Id);
            Directory.CreateDirectory(data);
            var link = new PluginLink(plugin.Id, _parts.StartProcess(data), manifest, plugin.Log, _parts.Time, this);
            lock (_gate)
            {
                plugin.Manifest = manifest;
                plugin.Link = link;
            }

            plugin.Phase = Phase.Starting;
            plugin.Since = _parts.Time.GetTimestamp();
            plugin.Log.Bar($"Started: version {manifest.Version}{(plugin.Copy is { } built ? $" from the build folder {source.Folder}, package hash {built.Hash}" : string.Empty)}");
            link.Send(new BarStart(PluginManifest.CurrentApi, folder, data, _parts.Bar.Language, _parts.Bar.Theme, PictureSize));
            GiveTiles(plugin);
            link.Begin();
        }
        catch (Exception ex) when (ex is PluginException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Fail(plugin, $"it could not be started: {ex.Message}");
        }
    }

    private PluginBuildCopy CopyOf(Plugin plugin)
    {
        if (!_parts.Trust.IsFolderApproved(plugin.Source!.Folder, plugin.Id, _parts.Rules()))
        {
            throw new PluginException(PluginProblem.FolderNotAllowed, plugin.Source.Folder);
        }

        var copy = PluginBuildCopy.Make(plugin.Source.Folder, Path.Combine(_parts.DataDirectory, CacheName));
        if (copy.Manifest.Id != plugin.Id || !copy.Manifest.RunsOn(_parts.Store.App))
        {
            PluginBuildCopy.Delete(copy.Folder);
            throw copy.Manifest.Id != plugin.Id ? new PluginException(PluginProblem.Changed, $"the folder has the plugin {copy.Manifest.Id} now")
                : new PluginException(PluginProblem.NeedsNewerBar, $"api {copy.Manifest.Api}, minApp {copy.Manifest.MinApp}");
        }

        return copy;
    }

    /// <summary>Tells the host what changed of its tiles; one whose settings wait for approval is taken from it.</summary>
    private void GiveTiles(Plugin plugin)
    {
        var link = plugin.Link!;
        var given = new HashSet<Guid>();
        foreach (var (tile, kind) in plugin.Tiles)
        {
            if (StateOf(plugin, tile, kind) is not null)
            {
                continue;
            }

            given.Add(tile.Id);
            var settings = PluginTile.Sent(tile.Settings);
            var name = tile.Name.Length <= MaxName ? tile.Name : tile.Name[..MaxName]; // a layout from elsewhere may have any
            if (!plugin.Given.TryGetValue(tile.Id, out var before) || before.Kind != kind || before.Name != name || !IsSame(before.Settings, settings))
            {
                if (link.Give(new BarTile(tile.Id, kind, name, settings)))
                {
                    plugin.Given[tile.Id] = (kind, name, settings);
                }
            }
        }

        foreach (var gone in plugin.Given.Keys.Where(id => !given.Contains(id)).ToList())
        {
            link.Take(gone);
            plugin.Given.Remove(gone);
        }
    }

    private static bool IsSame(IReadOnlyDictionary<string, string> one, IReadOnlyDictionary<string, string> other) =>
        one.Count == other.Count && one.All(pair => other.TryGetValue(pair.Key, out var value) && value == pair.Value);

    /// <summary>Why a running plugin is not given this tile, or <see langword="null"/>.</summary>
    private PluginTileState? StateOf(Plugin plugin, PluginBarTile tile, string kind)
    {
        if (plugin.Manifest!.Tiles.FirstOrDefault(other => other.Kind == kind) is not { } known)
        {
            return PluginTileState.NoSuchKind;
        }

        return new PluginTile(plugin.Id, kind).HashOf(tile.Settings, plugin.Source!.Hash is null ? plugin.Source.Folder : null) is not { } hash ? PluginTileState.TooLong
            : known.Acts && !_parts.TileTrust.IsApproved(hash) ? PluginTileState.WaitsForSettings
            : null;
    }

    private void Ready(PluginLink link)
    {
        if (Of(link) is { Phase: Phase.Starting } plugin)
        {
            plugin.Phase = Phase.Running;
            plugin.Since = _parts.Time.GetTimestamp();
            StartNext();
        }
    }

    private void Lost(PluginLink link, string why)
    {
        if (Of(link) is { } plugin)
        {
            Fail(plugin, why);
            StartNext();
        }
    }

    private void Fail(Plugin plugin, string why)
    {
        EndHost(plugin, why: null);
        plugin.Restarts.RemoveAll(at => _parts.Time.GetElapsedTime(at) >= RestartWindow);
        if (plugin.Restarts.Count >= MostRestarts)
        {
            plugin.Phase = Phase.Stopped;
            plugin.Log.Bar($"Stopped after {MostRestarts} restarts in {RestartWindow.TotalMinutes:0} minutes: {why}", isProblem: true);
            return;
        }

        plugin.Phase = Phase.Waits;
        plugin.Since = _parts.Time.GetTimestamp();
        plugin.Wait = RestartAfter[plugin.Restarts.Count];
        plugin.Log.Bar($"Failed, and is started again: {why}", isProblem: true);
    }

    /// <param name="why">For the log; <see langword="null"/> after a failure, whose process is not asked first.</param>
    private void EndHost(Plugin plugin, string? why)
    {
        PluginLink? link;
        lock (_gate)
        {
            link = plugin.Link;
            plugin.Link = null;
        }

        if (link is not null)
        {
            if (why is not null)
            {
                plugin.Log.Bar($"Ended: {why}");
                link.Stop();
            }

            link.End(why is null ? TimeSpan.Zero : PluginHostMain.StopTime);
        }

        plugin.Given.Clear();
        plugin.Pings = 0;
        plugin.PingedAt = null;
        plugin.NearLimitSince = null;
        plugin.IsEndSeen = false;
        if (plugin.Copy is { } copy)
        {
            plugin.Copy = null;
            PluginBuildCopy.Delete(copy.Folder);
        }
    }

    private void Tick()
    {
        foreach (var plugin in _plugins.Values.ToList())
        {
            plugin.Log.Flush();
            if (plugin.Source is { Hash: null } && plugin.Phase is not (Phase.Idle or Phase.Queued))
            {
                WatchFolder(plugin);
            }

            switch (plugin.Phase)
            {
                case Phase.Waits when _parts.Time.GetElapsedTime(plugin.Since) >= plugin.Wait:
                    plugin.Restarts.Add(_parts.Time.GetTimestamp());
                    Enqueue(plugin);
                    break;
                case Phase.Starting or Phase.Running:
                    LookAfter(plugin, plugin.Link!);
                    break;
            }
        }

        StartNext();
    }

    private void LookAfter(Plugin plugin, PluginLink link)
    {
        if (link.Process.HasEnded(TimeSpan.Zero))
        {
            // Its pipe says so first, with its last words. This is for a pipe somebody else holds open: a program the bar started in
            // the instant the handles could be inherited.
            if (plugin.IsEndSeen)
            {
                Fail(plugin, $"its process ended ({link.Process.Ending})");
            }

            plugin.IsEndSeen = true;
            return;
        }

        var isDebugged = plugin.Source!.Hash is null && (link.SaysDebugged || link.Process.IsDebugged);
        if (link.Process.PrivateBytes < NearLimit)
        {
            plugin.NearLimitSince = null;
        }
        else if (plugin.NearLimitSince is not { } since)
        {
            plugin.NearLimitSince = _parts.Time.GetTimestamp();
        }
        else if (_parts.Time.GetElapsedTime(since) >= NearLimitTime)
        {
            Fail(plugin, $"it had more than {NearLimit >> 20} MB of memory for a minute, close to its limit");
            return;
        }

        if (isDebugged)
        {
            // Stopped at a breakpoint it answers nothing: the time it has begins when the debugger lets go.
            plugin.Since = _parts.Time.GetTimestamp();
            plugin.PingedAt = plugin.PingedAt is null ? null : plugin.Since;
        }
        else if (plugin.Phase == Phase.Starting)
        {
            if (_parts.Time.GetElapsedTime(plugin.Since) >= StartWithin)
            {
                Fail(plugin, $"it was not ready after {StartWithin.TotalSeconds:0} seconds");
            }
        }
        else if (link.Pong != plugin.Pings)
        {
            if (_parts.Time.GetElapsedTime(plugin.PingedAt!.Value) >= AnswerWithin)
            {
                Fail(plugin, $"it did not answer for {AnswerWithin.TotalSeconds:0} seconds");
            }
        }
        else if (_parts.Time.GetElapsedTime(plugin.PingedAt ?? plugin.Since) >= PingEvery)
        {
            plugin.Pings++;
            plugin.PingedAt = _parts.Time.GetTimestamp();
            link.Send(new BarPing(plugin.Pings));
        }
    }

    /// <summary>
    /// A build that is done: the folder is another than the one that runs, and is the same as a look ago. A new one takes the old
    /// one's place only when it can be read; that is no failure and counts as none.
    /// </summary>
    private void WatchFolder(Plugin plugin)
    {
        var folder = plugin.Source!.Folder;
        if (Directory.Exists(folder))
        {
            plugin.FolderGoneSince = null;
        }
        else
        {
            plugin.FolderGoneSince ??= _parts.Time.GetTimestamp();
            if (!plugin.IsFolderGone && _parts.Time.GetElapsedTime(plugin.FolderGoneSince.Value) >= FolderGoneTime)
            {
                plugin.IsFolderGone = true;
                Reconcile(isTriedAgain: false);
            }

            return;
        }

        var now = PluginBuildCopy.SignatureOf(folder);
        var before = plugin.LastSeen;
        plugin.LastSeen = now;
        if (now is null || now != before || now == plugin.Signature || now == plugin.Refused)
        {
            return;
        }

        try
        {
            var copy = CopyOf(plugin);
            EndHost(plugin, "a new build takes its place");
            plugin.Reset();
            plugin.Prepared = copy;
            plugin.Signature = now;
            Enqueue(plugin);
        }
        catch (Exception ex) when (ex is PluginException or IOException or UnauthorizedAccessException)
        {
            plugin.Refused = now;
            plugin.Log.Bar($"The new build is not taken: {ex.Message}", isProblem: true);
        }
    }

    /// <summary>
    /// Tells a running tile what the user did with it. In its turn: after a change of the tile's settings that came before it, so that
    /// a click never acts on the settings of a moment ago, nor on new ones nobody approved.
    /// </summary>
    private bool Tell(Guid tile, BarMessage message)
    {
        if (LinkOf(tile) is null)
        {
            return false;
        }

        Post(() => LinkOf(tile)?.Send(message), isNeeded: false);
        return true;
    }

    private PluginLink? LinkOf(Guid tile) => _shown.TryGetValue(tile, out var shown) && shown.State == PluginTileState.Running ? shown.Link : null;

    private void Publish()
    {
        var shown = new Dictionary<Guid, Shown>();
        foreach (var plugin in _plugins.Values)
        {
            foreach (var (tile, kind) in plugin.Tiles)
            {
                var state = plugin.NotRunning ?? plugin.Phase switch
                {
                    Phase.Changed => PluginTileState.Changed,
                    Phase.Stopped => PluginTileState.Stopped,
                    Phase.Starting or Phase.Running when StateOf(plugin, tile, kind) is { } waits => waits,
                    Phase.Running => PluginTileState.Running,
                    _ => PluginTileState.Starting,
                };
                shown[tile.Id] = new Shown(state, plugin.Link);
            }
        }

        var before = _shown;
        _shown = shown;
        _runs = _plugins.Values.Where(plugin => plugin.Tiles.Count > 0).ToDictionary(plugin => plugin.Id, plugin => plugin.Phase switch
        {
            Phase.Running => PluginRun.Running,
            Phase.Stopped => PluginRun.Stopped,
            Phase.Changed => PluginRun.Changed,
            _ => PluginRun.None,
        });
        foreach (var tile in shown.Keys.Union(before.Keys).Where(tile => shown.GetValueOrDefault(tile) != before.GetValueOrDefault(tile)).ToList())
        {
            TileChanged?.Invoke(tile);
        }
    }

    private void DeleteCopies()
    {
        foreach (var plugin in _plugins.Values)
        {
            foreach (var copy in new[] { plugin.Copy, plugin.Prepared }.OfType<PluginBuildCopy>())
            {
                PluginBuildCopy.Delete(copy.Folder);
            }
        }
    }

    private static void Empty(string cache)
    {
        if (Directory.Exists(cache))
        {
            PluginBuildCopy.Delete(cache);
        }
    }

    private enum Phase
    {
        Idle,
        Queued,
        Starting,
        Running,

        /// <summary>Failed, and waits to be started again.</summary>
        Waits,
        Stopped,
        Changed,
    }

    /// <param name="Hash">The package's, or <see langword="null"/> for a build folder.</param>
    private sealed record Source(string Folder, string? Hash);

    private sealed record Shown(PluginTileState State, PluginLink? Link);

    private sealed class Plugin(string id, PluginLog log)
    {
        public string Id => id;

        public PluginLog Log => log;

        public Phase Phase { get; set; }

        public Source? Source { get; set; }

        public PluginManifest? Manifest { get; set; }

        public PluginLink? Link { get; set; }

        public IReadOnlyList<(PluginBarTile Tile, string Kind)> Tiles { get; set; } = [];

        /// <summary>Why it is not to run, whatever its phase.</summary>
        public PluginTileState? NotRunning { get; set; }

        public Dictionary<Guid, (string Kind, string Name, IReadOnlyDictionary<string, string> Settings)> Given { get; } = [];

        /// <summary>Since when it is in its phase.</summary>
        public long Since { get; set; }

        public TimeSpan Wait { get; set; }

        public List<long> Restarts { get; } = [];

        public int Pings { get; set; }

        public long? PingedAt { get; set; }

        public long? NearLimitSince { get; set; }

        public bool IsEndSeen { get; set; }

        public PluginBuildCopy? Copy { get; set; }

        /// <summary>A copy made before the old host was ended.</summary>
        public PluginBuildCopy? Prepared { get; set; }

        /// <summary>The build folder as it was when its copy was made.</summary>
        public string? Signature { get; set; }

        public string? LastSeen { get; set; }

        /// <summary>A build that could not be taken; not tried again until it changes.</summary>
        public string? Refused { get; set; }

        public long? FolderGoneSince { get; set; }

        public bool IsFolderGone { get; set; }

        /// <summary>As if it had never run; its host has ended.</summary>
        public void Reset()
        {
            Phase = Phase.Idle;
            Restarts.Clear();
            IsFolderGone = false;
            FolderGoneSince = null;
            if (Prepared is { } unused)
            {
                Prepared = null;
                PluginBuildCopy.Delete(unused.Folder);
            }
        }
    }

    private sealed class Hold(Action release) : IDisposable
    {
        private Action? _release = release;

        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
