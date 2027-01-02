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

/// <summary>What the runner asks of the bar, on any thread. None of it may wait for the
/// bar's own thread, which may be waiting for the runner; only a launch, an open and a notice, each few, may leave something there to do.</summary>
public interface IPluginBar
{
    bool IsAdministrator { get; }

    string Language { get; }

    PluginTheme Theme { get; }

    /// <summary>The pixels a picture is drawn at now.</summary>
    int PictureSize { get; }

    /// <summary>The bar's items as they were when the layout last changed: a plugin that asks often costs the bar's thread nothing.</summary>
    IReadOnlyList<BarItem> Items { get; }

    /// <summary>Starts a shortcut as a click does; false when there is none with this id.</summary>
    Task<bool> LaunchAsync(Guid item);

    /// <summary>Opens a page, a file or a folder as a double click in Explorer does; false when it is not there or cannot be opened now.</summary>
    /// <param name="target">As <see cref="PluginOpenTarget.Of"/> gives it.</param>
    Task<bool> OpenAsync(string target);

    void Notify(PluginManifest plugin, string title, string text);
}

/// <param name="StartProcess">Given the working folder; <see langword="null"/> where no host can be started (<see cref="PluginTileState.NoHost"/>).</param>
public sealed record PluginRunnerParts(
    PluginStore Store, PluginTrust Trust, CommandTrust TileTrust, PluginSecrets Secrets, Func<PluginFolderRules> Rules, Func<PluginChoices> Choices, IPluginBar Bar,
    Func<string, IPluginProcess>? StartProcess, string DataDirectory, AppLog Log, TimeProvider Time);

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

    /// <summary>The bar was not started from its own exe (<c>dotnet DesktopIconGrid.dll</c>), which is what a host is made of.</summary>
    NoHost,

    /// <summary>The plugin's files are not the approved ones.</summary>
    Changed,

    /// <summary>It failed too often, and is not started again by itself.</summary>
    Stopped,
    Starting,
    Running,
}

/// <param name="Face">What it shows; <see langword="null"/> before its first.</param>
/// <param name="Manifest">The plugin's, when one with this id is here, approved or not.</param>
/// <param name="BuildFolder">Where it runs from in 開發模式.</param>
/// <param name="Kind">The tile's, when the manifest has it.</param>
public sealed record PluginTileView(
    PluginTileState State, PluginFace? Face, IReadOnlyList<PluginMenuLine> Menu, PluginManifest? Manifest = null, string? BuildFolder = null, PluginTileKind? Kind = null);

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

    /// <summary>More than this between two looks, one a second, and the PC slept: no host had that time.</summary>
    public static readonly TimeSpan SleepGap = TimeSpan.FromSeconds(5);

    /// <summary>How long hosts have to stop when the bar ends, and how long its end waits for them; what is left ends with the bar, by its job.</summary>
    private static readonly TimeSpan ExitTime = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan ExitWait = TimeSpan.FromMilliseconds(500);

    private const int MaxName = 200;

    private static readonly TimeSpan[] RestartAfter = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20)];

    private readonly PluginRunnerParts _parts;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Plugin> _plugins = [];
    private readonly LinkedList<string> _queue = [];
    private readonly Dictionary<string, int> _holds = [];

    /// <summary>Held while a secret is read, and for these two: so that none is read with settings it does not go with.</summary>
    private readonly Lock _secretGate = new();
    private readonly HashSet<Guid> _edited = [];
    private readonly Dictionary<Guid, (int Number, string Settings)> _numbers = [];
    private readonly HashSet<int> _held = [];
    private int _lastNumber;
    private BlockingCollection<Action>? _work;
    private Thread? _thread;
    private ITimer? _timer;
    private IReadOnlyList<PluginBarTile> _tiles = [];
    private volatile IReadOnlyDictionary<Guid, Shown> _shown = new Dictionary<Guid, Shown>();
    private volatile IReadOnlyDictionary<string, PluginRun> _runs = new Dictionary<string, PluginRun>();
    private volatile bool _isBegun;
    private volatile bool _isDisposed;
    private readonly List<Leaving> _leaving = [];
    private IReadOnlyList<KnownPlugin>? _known;
    private int _trustVersion;
    private long? _lastTick;
    private bool _isNoHostSaid;

    public PluginRunner(PluginRunnerParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        _parts = parts;
        parts.Trust.Changed += OnTrustChanged;
        parts.TileTrust.Changed += OnTrustChanged;
    }

    /// <summary>What <see cref="ViewOf"/> gives for this tile changed. Raised on any thread, at most a few times a second a tile.</summary>
    public event Action<Guid>? TileChanged;

    /// <summary>A plugin failed too often and is not started again by itself. Raised on the runner's thread.</summary>
    public event Action<PluginManifest>? PluginStopped;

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
        lock (_gate)
        {
            _holds[id] = _holds.GetValueOrDefault(id) + 1; // also where no plugin runs yet, for which no thread is made
        }

        await PostAsync(() => Reconcile(isTriedAgain: false), isNeeded: false).ConfigureAwait(false);
        return new Hold(() =>
        {
            lock (_gate)
            {
                if (--_holds[id] == 0)
                {
                    _holds.Remove(id);
                }
            }

            Refresh();
        });
    }

    public PluginTileView ViewOf(Guid tile) => _shown.TryGetValue(tile, out var shown)
        ? new PluginTileView(shown.State, shown.Link?.FaceOf(tile), shown.Link?.MenuOf(tile) ?? [], shown.Manifest, shown.BuildFolder, shown.Kind)
        : new PluginTileView(PluginTileState.NotInstalled, null, []);

    /// <summary>False while nothing was found out about a tile yet, as it has just come.</summary>
    public bool Knows(Guid tile) => _shown.ContainsKey(tile);

    /// <summary>
    /// Stores what one OK changed of a tile, its settings and its secrets, so that the plugin has all of it at once: until the new settings
    /// were sent it is given no secret, and after that none with the settings of before. A password typed for a new server never
    /// goes to the old one, nor the old one to the new server (review 91 M2).
    /// </summary>
    /// <param name="store">Keeps the secrets and changes the layout; on the caller's thread.</param>
    /// <param name="isSecretChanged">No setting tells of a secret, so the plugin is told even when the settings are the same.</param>
    public void Edit(Guid tile, bool isSecretChanged, Action store)
    {
        ArgumentNullException.ThrowIfNull(store);
        lock (_secretGate)
        {
            _edited.Add(tile);
        }

        try
        {
            store();
        }
        finally
        {
            if (!Post(() => EndEdit(tile, isSecretChanged), isNeeded: false))
            {
                lock (_secretGate)
                {
                    _edited.Remove(tile); // no plugin runs
                }
            }
        }
    }

    private void EndEdit(Guid tile, bool isSecretChanged)
    {
        lock (_secretGate)
        {
            _edited.Remove(tile);
            if (isSecretChanged)
            {
                _numbers.Remove(tile); // the settings it has now get nothing more
            }
        }

        if (isSecretChanged)
        {
            foreach (var plugin in _plugins.Values)
            {
                plugin.Given.Remove(tile);
            }
        }

        Reconcile(isTriedAgain: false);
    }

    /// <summary>The form of one of a running plugin's kinds; <see langword="null"/> while the plugin has not said one or does not run.</summary>
    public IReadOnlyList<PluginField>? FormOf(PluginTile kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        lock (_gate)
        {
            return _plugins.GetValueOrDefault(kind.Id)?.Link?.Forms.GetValueOrDefault(kind.Kind);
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

    /// <summary>Whether the tile runs and its kind says that it takes this. What it does not take is not told.</summary>
    public bool Takes(Guid tile, PluginTakes what) => LinkOf(tile) is not null && _shown.GetValueOrDefault(tile)?.Kind?.Takes.HasFlag(what) == true;

    /// <param name="steps">Up is positive.</param>
    public bool Wheel(Guid tile, int steps) => Takes(tile, PluginTakes.Wheel) && Tell(tile, new BarWheel(tile, steps));

    /// <summary>Files the user dropped on the tile: the only paths of the user's that a plugin is told. False when they are more than one message holds.</summary>
    public bool Drop(Guid tile, IReadOnlyList<string> paths)
    {
        var message = new BarDrop(tile, paths);
        return Takes(tile, PluginTakes.Files) && !PluginLink.IsTooLong(message) && Tell(tile, message);
    }

    /// <summary>A text was dropped on the tile; false when it is longer than a plugin is told.</summary>
    public bool DropText(Guid tile, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length <= BarDropText.MaxLength && Takes(tile, PluginTakes.Text) && Tell(tile, new BarDropText(tile, text));
    }

    /// <summary>A line of the tile's own menu lines was chosen; one it does not have now, or in grey, is not told.</summary>
    public bool ChooseMenuLine(Guid tile, string line) => ViewOf(tile).Menu.Any(entry => entry.Id == line && entry.IsEnabled) && Tell(tile, new BarMenuLine(tile, line));

    /// <summary>Ends every host, all at once. Called on the bar's own thread, so it waits half a second at most.</summary>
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
            foreach (var plugin in _plugins.Values)
            {
                EndHost(plugin, "the bar ends");
                plugin.Reset(); // a copy that was prepared goes too
            }

            FinishEnds(ExitTime);
        });
        work.CompleteAdding();
        _thread!.Join(ExitWait);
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
    internal Task IdleAsync() => PostAsync(() => { }, isNeeded: true);

    /// <summary>For tests: whether there is a thread for it.</summary>
    internal bool HasThread => _thread is not null;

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

        if (link.Quotas.Notices.Take())
        {
            _parts.Bar.Notify(manifest, plugin.Log.Without(notice.Title), plugin.Log.Without(notice.Text)); // the bar logs its notices
        }
        else
        {
            plugin.Log.About($"{TooManyNotices}: {notice.Title}");
        }
    }

    void IPluginLinkOwner.ReadBar(PluginLink link, int number)
    {
        try
        {
            if (link.Quotas.Reads.Take())
            {
                link.Answer(number, new BarItems(number, [.. _parts.Bar.Items.Select(item => item.Name.Length <= MaxName ? item : item with { Name = item.Name[..MaxName] })]));
                return;
            }

            Of(link)?.Log.About("It read the bar too often in a minute; not answered");
        }
        catch (Exception ex)
        {
            Of(link)?.Log.Bar($"The bar could not be read: {ex.GetType().Name}: {ex.Message}", isProblem: true);
        }

        link.Answer(number, new BarAnswer(number, false));
    }

    void IPluginLinkOwner.Launch(PluginLink link, HostLaunch launch) => _ = AnswerAsync(
        link, launch.Number, link.Quotas.Launches, () => _parts.Bar.LaunchAsync(launch.Item), $"It started the item {launch.Item}", $"It asked to start {launch.Item}, which is no shortcut of the bar");

    void IPluginLinkOwner.Open(PluginLink link, int number, string target) => _ = AnswerAsync(
        link, number, link.Quotas.Opens, () => _parts.Bar.OpenAsync(target), $"It had this opened: {target}", $"Not opened for it (not there, or a dialog of the bar is open): {target}");

    /// <summary>Does something on the bar for a plugin. Whatever happens, nothing of it gets out of here and the plugin has its answer.</summary>
    private async Task AnswerAsync(PluginLink link, int number, Quota quota, Func<Task<bool>> does, string done, string notDone)
    {
        var isDone = false;
        try
        {
            if (quota.Take())
            {
                isDone = await does().ConfigureAwait(false);
                Of(link)?.Log.Bar(isDone ? done : notDone);
            }
            else
            {
                Of(link)?.Log.About($"Too often in a minute: {notDone}");
            }
        }
        catch (Exception ex)
        {
            Of(link)?.Log.Bar($"{notDone} ({ex.GetType().Name}: {ex.Message})", isProblem: true);
        }

        link.Answer(number, new BarAnswer(number, isDone));
    }

    internal const string TooManyNotices = "Too many notices in a minute; not shown";

    string? IPluginLinkOwner.SecretOf(PluginLink link, Guid tile, string field, int settings)
    {
        lock (_secretGate)
        {
            if (_edited.Contains(tile) || !_numbers.TryGetValue(tile, out var now) || now.Number != settings)
            {
                return null;
            }

            var secret = _parts.Secrets.Find(link.Id, tile, field, now.Settings);
            if (secret is null && _parts.Secrets.IsHeld(link.Id, tile, now.Settings) && _held.Add(settings))
            {
                Post(() => Of(link)?.Log.Bar("A password was not given: the tile's settings were not confirmed on this PC. Its Properties say so", isProblem: true), isNeeded: false);
            }

            return secret;
        }
    }

    // ----- the runner's thread -------------------------------------------------------------------------------

    private void OnTrustChanged(object? sender, EventArgs e) => Post(() =>
    {
        _trustVersion++;
        Reconcile(isTriedAgain: true);
    }, isNeeded: false);

    private int PictureSize => Math.Clamp(_parts.Bar.PictureSize, 1, PluginFace.MaxSide);

    private Plugin? Of(PluginLink link)
    {
        lock (_gate)
        {
            return _plugins.GetValueOrDefault(link.Id) is { } plugin && plugin.Link == link ? plugin : null;
        }
    }

    /// <param name="isNeeded">False for what matters only to plugins there are: without any, no thread is made for it.</param>
    /// <returns>Whether it will be done.</returns>
    private bool Post(Action action, bool isNeeded)
    {
        lock (_gate)
        {
            if (_isDisposed)
            {
                return false;
            }

            if (_work is null)
            {
                if (!isNeeded)
                {
                    return false;
                }

                _work = [];
                _thread = new Thread(Run) { IsBackground = true, Name = "Plugins" };
                _thread.Start();
                _timer = _parts.Time.CreateTimer(_ => Post(Tick, isNeeded: false), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            }

            _work.Add(action);
            return true;
        }
    }

    /// <param name="isNeeded">As for <see cref="Post"/>; what is not needed without a plugin is done then.</param>
    private Task PostAsync(Action action, bool isNeeded)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_isDisposed || (_work is null && !isNeeded))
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
            }, isNeeded);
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
        if (isTriedAgain)
        {
            _known = null; // read again only when something may have changed: a package that is not approved is hashed whole for it
        }

        var known = tiles.Count > 0 ? _known ??= PluginCatalog.Known(_parts.Store, _parts.Trust) : [];
        HashSet<string> held;
        lock (_gate)
        {
            held = [.. _holds.Keys];
        }

        if (_parts.StartProcess is null && tiles.Count > 0 && !_isNoHostSaid)
        {
            _isNoHostSaid = true;
            _parts.Log.Warning("Plugins", "No plugin runs: the bar was not started from its own exe, which a plugin's host is started from too");
        }

        foreach (var id in tiles.Select(group => group.Key).Union(_plugins.Keys).ToList())
        {
            var plugin = PluginOf(id);
            plugin.Tiles = [.. tiles[id]];
            foreach (var gone in plugin.States.Keys.Except(plugin.Tiles.Select(pair => pair.Tile.Id)).ToList())
            {
                plugin.States.Remove(gone);
            }

            var source = plugin.Tiles.Count == 0 ? null : SourceOf(plugin, known, choices, rules);
            plugin.NotRunning = _parts.Bar.IsAdministrator ? PluginTileState.Administrator
                : _parts.StartProcess is null ? PluginTileState.NoHost
                : source is null ? known.Any(other => other.Place.Id == id) ? PluginTileState.WaitsForPlugin : PluginTileState.NotInstalled
                : choices.Disabled.Contains(id) ? PluginTileState.Disabled
                : choices.IsPaused ? PluginTileState.Paused
                : null;
            plugin.Described = source is null ? known.Where(other => other.Place.Id == id).MaxBy(other => other.Place.Version)?.Manifest
                : source.Hash is { } hash ? known.First(other => other.Hash == hash).Manifest
                : source == plugin.Source && plugin.Described is { } same ? same
                : PluginBuildFolder.ManifestOf(source.Folder);
            if (plugin.NotRunning is not null || source is null || !_isBegun || held.Contains(id))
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
            var isItsOwn = PluginBuildFolder.ManifestOf(folder)?.Id == plugin.Id || (plugin.Source == new Source(folder, null) && !plugin.IsFolderGone);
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

    /// <summary>One after another: the next starts when the one before is ready or has failed, or a debugger holds it.</summary>
    private void StartNext()
    {
        FinishEnds(PluginHostMain.StopTime);
        while (!_isDisposed && !_plugins.Values.Any(plugin => plugin is { Phase: Phase.Starting, IsAside: false }) && _queue.First is { } first)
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
        IPluginProcess? process = null;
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
            process = _parts.StartProcess!(data);
            var link = new PluginLink(plugin.Id, process, manifest, plugin.Log, _parts.Time, this);
            lock (_gate)
            {
                plugin.Manifest = manifest;
                plugin.Link = link;
            }

            process = null; // the link's now
            plugin.Phase = Phase.Starting;
            plugin.IsAside = false;
            plugin.Since = _parts.Time.GetTimestamp();
            plugin.Log.Bar($"Started: version {manifest.Version}{(plugin.Copy is { } built ? $" from the build folder {source.Folder}, package hash {built.Hash}" : string.Empty)}");
            link.Send(new BarStart(PluginManifest.CurrentApi, folder, data, _parts.Bar.Language, _parts.Bar.Theme, PictureSize));
            GiveTiles(plugin);
            link.Begin();
        }
        catch (Exception ex)
        {
            // Of any kind: a plugin that is neither started nor failed would be "starting" for ever.
            if (process is not null)
            {
                process.End();
                process.Dispose();
            }

            Fail(plugin, $"it could not be started: {(ex is PluginException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception ? string.Empty : ex.GetType().Name + ": ")}{ex.Message}");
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
            lock (_secretGate)
            {
                if (_edited.Contains(tile.Id))
                {
                    continue; // all of the edit at once, when it is stored
                }
            }

            var settings = PluginTile.Sent(tile.Settings);
            var name = tile.Name.Length <= MaxName ? tile.Name : tile.Name[..MaxName]; // a layout from elsewhere may have any
            if (!plugin.Given.TryGetValue(tile.Id, out var before) || before.Kind != kind || before.Name != name || !IsSame(before.Settings, settings))
            {
                int number;
                lock (_secretGate)
                {
                    number = ++_lastNumber;
                    _numbers[tile.Id] = (number, new PluginTile(plugin.Id, kind).HashOf(tile.Settings, plugin.Source!.Hash is null ? plugin.Source.Folder : null)!); // StateOf has said that it has one
                }

                if (link.Give(new BarTile(tile.Id, kind, name, settings, number)))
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

    /// <summary>Why a running plugin is not given this tile, or <see langword="null"/>. Found out again only when the tile or an approval changed.</summary>
    private PluginTileState? StateOf(Plugin plugin, PluginBarTile tile, string kind)
    {
        if (!plugin.States.TryGetValue(tile.Id, out var known) || known.Trust != _trustVersion || known.Manifest != plugin.Manifest || known.Source != plugin.Source
            || (known.Tile != tile && (known.Tile.Kind != tile.Kind || !IsSame(known.Tile.Settings, tile.Settings))))
        {
            plugin.States[tile.Id] = known = new Known(tile, plugin.Source!, plugin.Manifest!, _trustVersion, LookAt(plugin, tile, kind));
        }

        return known.State;
    }

    private PluginTileState? LookAt(Plugin plugin, PluginBarTile tile, string kind)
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
        FinishEnds(PluginHostMain.StopTime);
        plugin.Restarts.RemoveAll(at => _parts.Time.GetElapsedTime(at) >= RestartWindow);
        if (plugin.Restarts.Count >= MostRestarts)
        {
            plugin.Phase = Phase.Stopped;
            plugin.Log.Bar($"Stopped after {MostRestarts} restarts in {RestartWindow.TotalMinutes:0} minutes: {why}", isProblem: true);
            if ((plugin.Manifest ?? plugin.Described) is { } manifest)
            {
                PluginStopped?.Invoke(manifest);
            }

            return;
        }

        plugin.Phase = Phase.Waits;
        plugin.Since = _parts.Time.GetTimestamp();
        plugin.Wait = RestartAfter[plugin.Restarts.Count];
        plugin.Log.Bar($"Failed, and is started again: {why}", isProblem: true);
    }

    /// <summary>
    /// Lets go of a plugin's host. It is asked to stop here, and <see cref="FinishEnds"/> waits: so that several have their time to stop
    /// together. Nothing is started before that.
    /// </summary>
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

            link.Leave();
            _leaving.Add(new Leaving(link, why is not null, plugin.Copy));
        }
        else if (plugin.Copy is { } unused)
        {
            PluginBuildCopy.Delete(unused.Folder);
        }

        plugin.Given.Clear();
        plugin.Pings = 0;
        plugin.PingedAt = null;
        plugin.NearLimitSince = null;
        plugin.IsEndSeen = false;
        plugin.IsAside = false;
        plugin.Copy = null;
    }

    /// <summary>Waits once for all that were let go; whoever takes longer is ended. Their files are free after this.</summary>
    private void FinishEnds(TimeSpan stopTime)
    {
        if (_leaving.Count == 0)
        {
            return;
        }

        var leaving = _leaving.ToList();
        _leaving.Clear();
        foreach (var failed in leaving.Where(one => !one.IsAsked))
        {
            failed.Link.Process.End();
        }

        var watch = System.Diagnostics.Stopwatch.StartNew(); // real time, as it is a process that is waited for
        foreach (var asked in leaving.Where(one => one.IsAsked && !one.Link.Process.HasEnded(Left(stopTime))))
        {
            asked.Link.Process.End();
        }

        watch.Restart();
        foreach (var (link, _, copy) in leaving)
        {
            link.Process.HasEnded(Left(TimeSpan.FromSeconds(5)));
            link.Dispose();
            if (copy is not null)
            {
                PluginBuildCopy.Delete(copy.Folder);
            }
        }

        TimeSpan Left(TimeSpan whole) => whole - watch.Elapsed is var left && left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    private void Tick()
    {
        var now = _parts.Time.GetTimestamp();
        var hasSlept = _lastTick is { } last && _parts.Time.GetElapsedTime(last, now) > SleepGap;
        _lastTick = now;
        foreach (var plugin in _plugins.Values.ToList())
        {
            try
            {
                if (hasSlept)
                {
                    BeginAnew(plugin, now);
                }

                Tick(plugin);
            }
            catch (Exception ex)
            {
                var why = $"something went wrong in the bar: {ex.GetType().Name}: {ex.Message}"; // the others have their turn
                if (plugin.Link is null)
                {
                    plugin.Log.About(why); // each second perhaps
                }
                else
                {
                    Fail(plugin, why);
                }
            }
        }

        StartNext();
    }

    private void Tick(Plugin plugin)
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

    /// <summary>The PC slept, and with it the host: what it has a time for begins now.</summary>
    private static void BeginAnew(Plugin plugin, long now)
    {
        if (plugin.Phase == Phase.Starting)
        {
            plugin.Since = now;
        }

        plugin.PingedAt = plugin.PingedAt is null ? null : now;
        plugin.NearLimitSince = plugin.NearLimitSince is null ? null : now;
        plugin.FolderGoneSince = plugin.FolderGoneSince is null ? null : now;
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
            plugin.IsAside = true; // the others need not wait for it to be ready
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
        catch (Exception ex)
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
                var manifest = (plugin.Link is null ? null : plugin.Manifest) ?? plugin.Described;
                shown[tile.Id] = new Shown(state, plugin.Link, manifest, plugin.Source is { Hash: null } built ? built.Folder : null, manifest?.Tiles.FirstOrDefault(other => other.Kind == kind));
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

    /// <param name="IsAsked">It was asked to stop, and has its time for it.</param>
    private sealed record Leaving(PluginLink Link, bool IsAsked, PluginBuildCopy? Copy);

    /// <summary>What was found out about a tile, and from what.</summary>
    private sealed record Known(PluginBarTile Tile, Source Source, PluginManifest Manifest, int Trust, PluginTileState? State);

    private sealed record Shown(PluginTileState State, PluginLink? Link, PluginManifest? Manifest, string? BuildFolder, PluginTileKind? Kind);

    private sealed class Plugin(string id, PluginLog log)
    {
        public string Id => id;

        public PluginLog Log => log;

        public Phase Phase { get; set; }

        public Source? Source { get; set; }

        /// <summary>Of what was started last.</summary>
        public PluginManifest? Manifest { get; set; }

        /// <summary>Of what is here, also when it was never started.</summary>
        public PluginManifest? Described { get; set; }

        public PluginLink? Link { get; set; }

        public IReadOnlyList<(PluginBarTile Tile, string Kind)> Tiles { get; set; } = [];

        /// <summary>Why it is not to run, whatever its phase.</summary>
        public PluginTileState? NotRunning { get; set; }

        public Dictionary<Guid, (string Kind, string Name, IReadOnlyDictionary<string, string> Settings)> Given { get; } = [];

        public Dictionary<Guid, Known> States { get; } = [];

        /// <summary>A debugger holds it, or did, while it starts.</summary>
        public bool IsAside { get; set; }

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
